using System.Security.Cryptography;
using Voice.Contracts;

namespace Voice.Core;

public sealed record ModelSpec(string Name, string File, string Digest, long Limit, string DisplaySize,
    string? OnlyLanguage = null)
{
    public string SourceFile { get; init; } = File;
    public bool Supports(string language) => language == Models.Roman ? this == Models.Tara
        : OnlyLanguage == null || OnlyLanguage == language;
}
public sealed class Models(string directory, HttpClient http) : ISpeechModelService, IDisposable
{
    public string ProfileRoot => Path.GetFullPath(Path.Combine(directory, ".."));
    public static readonly ModelSpec Tiny = new("Whisper Tiny · multilingual", "ggml-tiny.bin",
        "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21", 80_000_000, "77.7 MB");
    public static readonly ModelSpec Small = new("Whisper Small · multilingual", "ggml-small.bin",
        "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b", 490_000_000, "488 MB");
    public static readonly ModelSpec Turbo = new("Whisper Turbo · multilingual Q5", "ggml-large-v3-turbo-q5_0.bin",
        "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2", 580_000_000, "574 MB");
    // Collabora whisper-base-hindi, GGML Q8 conversion by WinShades, CC BY 4.0.
    // See backend/README.md for provenance. No weights are distributed with Lilt.
    public static readonly ModelSpec Hindi = new("Hindi Base · Collabora Q8", "ggml-whisper-base-hindi-q8_0.bin",
        "9b33b6720f0a5ee7e979ecc63765e995ef932d9c24d259639aca32b7f005d955", 81_768_602, "81.8 MB", "Hindi");
    // AltSlate Whisper Small Hinglish Q5_0. Reserve a unique local name so
    // that a generic ggml-q5_0.bin in the data folder is never overwritten.
    public static readonly ModelSpec Hinglish = new("Roman Hinglish · AltSlate Q5", "ggml-altslate-hinglish-q5_0.bin",
        "51b03b728717ab8329cab858f5c2b01cd4f24917659eef1c7fec65471b5d86f3", 175_209_680, "175.2 MB", "Hinglish")
        { SourceFile = "ggml-q5_0.bin" };
    // Optional Oriserve Swift Q8, converted by anish2305. No weights bundled.
    public static readonly ModelSpec Swift = new("Hinglish Swift · Oriserve Q8", "ggml-oriserve-hinglish-q8_0.bin",
        "8550803dc10fa9f0b3db5cb884f8580c61067b062a67ee169d5789bcd0faec90", 81_768_585, "81.8 MB", "Hinglish");
    public const string Roman = "Hinglish (Roman)";
    // Raw safetensors, isolated from whisper.cpp's GGML loader. One set of
    // weights serves English, Hindi and mixed-code Hindi/English.
    public static readonly ModelSpec Tara = new("Tara · Trelis", "trelis-tara-v1.safetensors",
        "48722cacd4a64028d785484b4d336ded216c401b52dc1f45a1686050835eac9b", 3_087_229_512L, "3.09 GB")
        { SourceFile = "model.safetensors" };
    public static readonly ModelSpec[] Catalog = [Tiny, Small, Turbo, Hindi, Hinglish, Swift, Tara];
    public bool TaraReady
    {
        get
        {
            var root = Path.Combine(Path.GetFullPath(directory), "..", "TaraRuntime");
            return File.Exists(Path.Combine(root, "Scripts", "python.exe"))
                && File.Exists(Path.Combine(root, "assets", "ready-v1"));
        }
    }
    static Uri DownloadUrl(ModelSpec item)
    {
        if (item == Tara)
            return new Uri($"https://huggingface.co/Trelis/tara/resolve/23ff1cf8e761ffcb8eb26840c3c8d78f16d8b219/{item.SourceFile}");
        if (item == Swift)
            return new Uri($"https://huggingface.co/anish2305/airnote-hinglish-stt-ggml/resolve/d4f718b3eb4f3f8026a54c315bcfc54277225b02/{item.File}");
        if (item == Hinglish)
            return new Uri($"https://huggingface.co/altslate/whisper-small-hinglish/resolve/43dc207c15d541270444e22cc94d19b0fed5d74c/{item.SourceFile}");
        string repo = item == Hindi ? "winshades/whisper-base-hindi-ggml" : "ggerganov/whisper.cpp";
        return new Uri($"https://huggingface.co/{repo}/resolve/main/{item.File}");
    }
    readonly SemaphoreSlim gate = new(1);
    readonly object lifetime = new();
    readonly Dictionary<string, FileStream> verified = new(StringComparer.OrdinalIgnoreCase);
    bool disposed;
    void Unlock(ModelSpec? item = null)
    {
        lock (lifetime)
        {
            if (item != null)
            {
                if (verified.Remove(item.Name, out var stream)) stream.Dispose();
                return;
            }
            foreach (var handle in verified.Values) handle.Dispose();
            verified.Clear();
        }
    }
    public void Dispose()
    {
        lock (lifetime)
        {
            disposed = true;
            Unlock();
        }
    }
    string PathFor(ModelSpec model) => Path.Combine(directory, model.File);
    public void RemoveInstalled()
    {
        if (!gate.Wait(0)) throw new IOException("Model verification or installation in progress.");
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Unlock();
            foreach (var item in Catalog) if (Exists(item)) File.Delete(PathFor(item));
        }
        finally { gate.Release(); }
    }
    public bool Exists(ModelSpec model) => File.Exists(PathFor(model));

    public async Task<string?> ResolveAsync(string name, CancellationToken token)
    {
        var item = Catalog.FirstOrDefault(m => m.Name == name);
        if (item == null || (item == Tara && !TaraReady)) return null;
        await gate.WaitAsync(token);
        try
        {
            string path = Path.GetFullPath(PathFor(item));
            // Windows denies writes and deletes while this read handle stays open.
            // Never cache a verdict by path, length or timestamp alone.
            lock (lifetime)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (verified.ContainsKey(item.Name) && File.Exists(path)) return path;
            }
            Unlock(item);
            if (!File.Exists(path)) return null;
            FileStream? input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 262144,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            try
            {
                if (input.Length > item.Limit) return null;
                var hash = await SHA256.HashDataAsync(input, token);
                if (Convert.ToHexStringLower(hash) != item.Digest) return null;
                lock (lifetime)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    token.ThrowIfCancellationRequested();
                    verified[item.Name] = input;
                    input = null;
                }
                return path;
            }
            finally { input?.Dispose(); }
        }
        finally { gate.Release(); }
    }
    public async Task InstallAsync(string name, string? source, IProgress<int> progress, CancellationToken token)
    {
        var item = Catalog.Single(m => m.Name == name);
        if (item == Tara && !TaraReady) throw new InvalidOperationException("Install the local Tara runtime first.");
        // Re-importing the installed file must not try to replace an open Windows file.
        if (source != null && string.Equals(Path.GetFullPath(source), Path.GetFullPath(PathFor(item)), StringComparison.OrdinalIgnoreCase))
        {
            if (await ResolveAsync(name, token) == null) throw new InvalidDataException("Invalid installed model.");
            progress.Report(100);
            return;
        }
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Directory.CreateDirectory(directory);
            Unlock(item);
            using var response = source == null ? await http.GetAsync(
                DownloadUrl(item),
                HttpCompletionOption.ResponseHeadersRead, token) : null;
            response?.EnsureSuccessStatusCode();
            await using var input = source != null ? File.OpenRead(source) :
                await response!.Content.ReadAsStreamAsync(token);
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
