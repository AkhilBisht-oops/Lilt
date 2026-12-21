using System.Diagnostics;
using System.Security.Cryptography;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Voice.App;

// One private local server per request. Neither an existing daemon nor a user-defined
// endpoint may receive a transcript. No CLI prompts, pulls, plug-ins or arbitrary paths.
public sealed class NotesRuntime(string profileRoot) : INoteCleaner, IDisposable
{
    readonly CancellationTokenSource shutdown = new();
    readonly string root = Path.Combine(profileRoot, "NotesAI");
    Process? owned;

    string Executable => Path.Combine(root, "ollama.exe");
    public bool Available => File.Exists(Executable) && File.Exists(Path.Combine(root, "models",
        "manifests-v2", "ollama.com", "library", "lilt-notes", "q5"));

    public Task<string> CleanAsync(string transcript, CancellationToken ct) =>
        WithLocalModelAsync((client, token) => OllamaNoteClient.RequestAsync(client, transcript, token), ct);

    internal async Task<string> WithLocalModelAsync(Func<HttpClient, CancellationToken, Task<string>> operation, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token, ct);
        limit.CancelAfter(TimeSpan.FromSeconds(65));
        var token = limit.Token;
        token.ThrowIfCancellationRequested();
        string exe = Executable;
        if (!Available)
            throw new FileNotFoundException("Install the local Notes model.");
        await using var verified = File.OpenRead(exe);
        var digest = await SHA256.HashDataAsync(verified, token).ConfigureAwait(false);
        if (Convert.ToHexString(digest) != "78B3535503C3A79D6B8CD6EB1AE5819497B31B4CE73EAC458A7C0BB1BE1130FF")
            throw new InvalidDataException("Unrecognized Notes runtime.");
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        var start = new ProcessStartInfo(exe, "serve")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (string k in start.Environment.Keys.Where(k => k.StartsWith("OLLAMA_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(k);
        var env = start.Environment;
        env["OLLAMA_HOST"] = $"127.0.0.1:{port}";
        env["OLLAMA_MODELS"] = Path.Combine(root, "models");
        env["OLLAMA_NO_CLOUD"] = "1";
        env["OLLAMA_NOHISTORY"] = "1";
        env["OLLAMA_NOPRUNE"] = "1";
        env["OLLAMA_NUM_PARALLEL"] = "1";
        env["HOME"] = env["USERPROFILE"] = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
        using var http = OllamaNoteClient.Connect(port);
        using var server = new Process { StartInfo = start };
        if (Interlocked.CompareExchange(ref owned, server, null) != null) throw new InvalidOperationException();
        try
        {
            probe.Stop();
            server.Start();
            server.BeginErrorReadLine();
            server.BeginOutputReadLine();
            for (int i = 0; i < 100; i++)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
                if (server.HasExited) throw new InvalidOperationException();
                try
                {
                    using var check = await http.GetAsync("api/version", token).ConfigureAwait(false);
                    check.EnsureSuccessStatusCode();
                }
                catch (System.Net.Http.HttpRequestException) { continue; }
                if (server.HasExited) throw new InvalidOperationException();
                return await operation(http, token).ConfigureAwait(false);
            }
            throw new TimeoutException();
        }
        finally
        {
            Stop(server);
            Interlocked.CompareExchange(ref owned, null, server);
        }
    }

    static void Stop(Process? server)
    {
        try { if (server is { HasExited: false }) server.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        Stop(owned);
        shutdown.Dispose();
    }
}
