using System.Security.Cryptography;
using Voice.Contracts;

namespace Voice.Core;

public sealed record ModelSpec(string Name, string File, string Digest, int Limit, string DisplaySize);
public sealed class Models(string directory, HttpClient http) : ISpeechModelService
{
    public static readonly ModelSpec Tiny = new("Whisper Tiny · multilingual", "ggml-tiny.bin",
        "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21", 80_000_000, "77.7 MB");
    public static readonly ModelSpec[] Catalog = [Tiny];
    readonly SemaphoreSlim gate = new(1);
    string PathFor(ModelSpec model) => Path.Combine(directory, model.File);
    public void RemoveInstalled()
    {
        foreach (var item in Catalog) if (Exists(item)) File.Delete(PathFor(item));
    }
    public bool Exists(ModelSpec model) => File.Exists(PathFor(model));

    public async Task<string?> ResolveAsync(string name, CancellationToken token)
    {
        var item = Catalog.FirstOrDefault(m => m.Name == name);
        if (item == null || !Exists(item)) return null;
        string path = PathFor(item);
        await using var input = File.OpenRead(path);
        if (input.Length > item.Limit) return null;
        var hash = await SHA256.HashDataAsync(input, token);
        return Convert.ToHexStringLower(hash) == item.Digest ? path : null;
    }
    public async Task InstallAsync(string name, string? source, IProgress<int> progress, CancellationToken token)
    {
        var item = Catalog.Single(m => m.Name == name);
        await gate.WaitAsync(token);
        try
        {
            Directory.CreateDirectory(directory);
            using var response = source == null ? await http.GetAsync(
                new Uri("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + item.File),
                HttpCompletionOption.ResponseHeadersRead, token) : null;
            response?.EnsureSuccessStatusCode();
            await using var input = source != null ? File.OpenRead(source) : await response!.Content.ReadAsStreamAsync(token);
            await WriteVerifiedAsync(input, PathFor(item), item, progress, token);
        }
        finally { gate.Release(); }
    }
    public static async Task WriteVerifiedAsync(Stream input, string path, ModelSpec spec, IProgress<int> progress, CancellationToken ct)
    {
        var partial = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long size = 0; int last = -1;
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true))
            {
                int count;
                while ((count = await input.ReadAsync(buffer, ct)) != 0)
                {
                    size += count;
                    if (size > spec.Limit) throw new InvalidDataException("Unexpected model size.");
                    sha.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    int percent = (int)Math.Min(99, size * 100 / spec.Limit);
                    if (last != percent) { last = percent; progress.Report(percent); }
                }
            }
            if (Convert.ToHexStringLower(sha.GetHashAndReset()) != spec.Digest)
                throw new InvalidDataException("The model differs from the expected file.");
            ct.ThrowIfCancellationRequested();
            File.Move(partial, path, true);
            progress.Report(100);
        }
        finally { File.Delete(partial); }
    }
}
