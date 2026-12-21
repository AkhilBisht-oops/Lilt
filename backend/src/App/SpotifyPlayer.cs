using System.Diagnostics;

namespace Voice.App;

// Windows PowerShell ships the WinRT projection for the Windows media API.
// Only these two constants reach the interpreter. No user or model input,
// song titles, session metadata or paths from speech cross this boundary.
internal static class SpotifyPlayer
{
    const string Script = """
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Runtime.WindowsRuntime
        $manager = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType=WindowsRuntime]
        $method = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
            $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and
            $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation' + [char]96 + '1'
        } | Select-Object -First 1
        function Get-LiltMediaResult($async, [type]$type) {
            $task = $method.MakeGenericMethod($type).Invoke($null, @($async))
            if (!$task.Wait(3000)) {throw 'Timeout'}
            $task.Result
        }
        $sessions = Get-LiltMediaResult ($manager::RequestAsync()) $manager
        $started = $false
        for ($i=0; $i -lt 40; $i++) {
            $players = @($sessions.GetSessions() | Where-Object {
                $_.SourceAppUserModelId -in @('SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify','Spotify.exe','Spotify')
            })
            if ($players.Count -gt 1) {exit 4}
            if ($players.Count -eq 1) {
                $player = $players[0]
                $state = $player.GetPlaybackInfo()
                if ($state.PlaybackStatus.ToString() -eq $goal) {exit 0}
                if (!$started -and $goal -eq 'Playing' -and $state.Controls.IsPlayEnabled) {
                    $started = Get-LiltMediaResult ($player.TryPlayAsync()) ([bool])
                    if (!$started) {exit 5}
                }
                if (!$started -and $goal -eq 'Paused' -and $state.Controls.IsPauseEnabled) {
                    $started = Get-LiltMediaResult ($player.TryPauseAsync()) ([bool])
                    if (!$started) {exit 5}
                }
            }
            Start-Sleep -Milliseconds 300
        }
        exit 6
        """;

    public static void Open()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false };
        info.ArgumentList.Add(@"shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify");
        using var process = Process.Start(info) ?? throw new IOException();
    }

    public static async Task SetPlayingAsync(bool play, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (play && !Running()) Open();
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add((play ? "$goal='Playing'\n" : "$goal='Paused'\n") + Script);
        using var helper = Process.Start(info) ?? throw new IOException();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(22));
        try { await helper.WaitForExitAsync(limit.Token); }
        finally { if (!helper.HasExited) helper.Kill(); }
        if (helper.ExitCode != 0) throw new IOException("Spotify playback not verified.");
    }

    static bool Running()
    {
        var players = Process.GetProcessesByName("Spotify");
        foreach (var process in players) process.Dispose();
        return players.Length != 0;
    }
}
