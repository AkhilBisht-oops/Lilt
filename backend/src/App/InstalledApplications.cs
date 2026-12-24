using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DesktopUI;
using static Voice.App.CommandParser;

namespace Voice.App;

// Bind a display name to one Windows registration. Neither the model nor the
// user supplies a path, arguments, a protocol or a command line.
internal sealed record AppRegistration(string Name, string Id);
internal interface IAppCatalog
{
    AppRegistration[] Read();
    void Activate(AppRegistration app);
}

internal sealed class WindowsAppCatalog : IAppCatalog
{
    internal const string Step = "Launch registered app";
    static readonly Regex Identifier = new(@"^(?:[A-Za-z0-9.-]+_[A-Za-z0-9]{13}![A-Za-z0-9.-]+|[A-Za-z0-9][A-Za-z0-9._-]{1,180})$");
    static readonly Regex Blocked = new(@"\b(?:cmd|powershell|pwsh|terminal|command prompt|script|registry|installer|setup|uninstall|remove|reset|shutdown|restart|run|wsl|bash|developer shell|admin|spotify|whats ?app|g ?mail|browser|youtube)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static bool ValidName(string name) => name.Length is >= 2 and <= 90 && name == name.Trim() &&
        Regex.IsMatch(name, @"^[\p{L}\p{N}][\p{L}\p{M}\p{N} .()+&_-]*$") &&
        !name.Contains("..") && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !Blocked.IsMatch(name) && DesktopApps.Resolve(name) == null;
    internal static bool Eligible(AppRegistration app) => ValidName(app.Name) &&
        Identifier.IsMatch(app.Id) && !app.Id.Contains("..") && !app.Id.Any(char.IsControl) &&
        !Blocked.IsMatch(app.Id.Replace('.', ' ').Replace('!', ' '));

    public AppRegistration[] Read()
    {
        List<AppRegistration> entries = [];
        dynamic? shell = null, folder = null, items = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            folder = shell!.NameSpace("shell:AppsFolder");
            items = folder.Items();
            int count = Math.Min((int)items.Count, 2000);
            for (int i = 0; i < count; i++)
            {
                dynamic? item = null;
                try
                {
                    item = items.Item(i);
                    if (item is null) continue;
                    string? label = item.Name as string, id = item.Path as string;
                    if (label != null && id != null)
                    {
                        var entry = new AppRegistration(label, id);
                        if (Eligible(entry)) entries.Add(entry);
                    }
                }
                catch (COMException) { }
                finally { Release((object?)item); }
            }
            return entries.ToArray();
        }
        catch { return []; }
        finally { Release((object?)items); Release((object?)folder); Release((object?)shell); }

        static void Release(object? instance)
        {
            if (instance != null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance);
        }
    }

    public void Activate(AppRegistration app)
    {
        if (!Eligible(app)) throw new InvalidDataException();
        var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false };
        explorer.ArgumentList.Add(@"shell:AppsFolder\" + app.Id);
        using var request = Process.Start(explorer) ?? throw new IOException();
    }
}

public sealed partial class Host
{
    internal IAppCatalog? AppCatalog { get; init; }
    static AppRegistration? UniqueRegistration(IEnumerable<AppRegistration> apps, string name)
    {
        var matches = apps.Where(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            WindowsAppCatalog.Eligible(a)).Distinct().Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    async Task ActivateRegisteredAsync(AppRegistration expected, CancellationToken ct)
    {
        var catalog = AppCatalog ?? throw new InvalidOperationException();
        var found = await Task.Run(catalog.Read, ct);
        ct.ThrowIfCancellationRequested();
        if (UniqueRegistration(found, expected.Name) != expected)
            throw new InvalidOperationException("The reviewed app registration changed.");
        catalog.Activate(expected);
    }

    // A clean local request to launch a list of programs also works without an API key.
    static StepDraft[]? RegisteredLaunches(string instruction)
    {
        string request = Key(Normalize(instruction));
        if (!Regex.IsMatch(request, @"^(?:(?:please|can you|could you) )?(?:open|launch|start) ", RegexOptions.IgnoreCase) ||
            Negated.IsMatch(request) || AgentPlan.Unsupported(request)) return null;
        try
        {
            if (Parse(instruction, [], direct: true) != null) return null;
        }
        catch (ArgumentException) { /* Try an exact Windows registration below. */ }
        var steps = new List<StepDraft>();
        foreach (var part in Regex.Split(request, @"\s+(?:and then|then|and|aur|phir|और|फिर)\s+|,\s*", RegexOptions.IgnoreCase))
        {
            var name = Regex.Replace(part, @"^(?:(?:please|can you|could you) )?(?:open|launch|start) (?:the )?", "", RegexOptions.IgnoreCase);
            if (DesktopApps.Resolve(name) is string known && Steps.Contains("Open " + known))
                steps.Add(new("Open " + known, ""));
            else if (WindowsAppCatalog.ValidName(name) && !AgentPlan.Mentions(name, "type|write|calculate|play|search|look up|find|email|send|copy|draft|compose|paste|save|set|start|open|launch|remind|using|with|for|from|in")) steps.Add(new(WindowsAppCatalog.Step, name));
            else return null;
        }
        return steps.Any(s => s.Name == WindowsAppCatalog.Step) && steps.Count <= Limit ? steps.ToArray() : null;
    }
}
