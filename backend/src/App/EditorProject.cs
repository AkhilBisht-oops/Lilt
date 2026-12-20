using System.Text.RegularExpressions;

namespace Voice.App;

// Only the development workspace belonging to this Lilt build is eligible.
// Spoken words select the action and never become a path or an argument.
internal static class EditorProject
{
    public const string Editor = "Antigravity IDE";
    public const string Launch = "Open " + Editor;
    public const string Step = "Open Lilt workspace in " + Editor;
    public const string FileName = "Lilt.code-workspace";

    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex Workspace = new(
        @"^(?:(?:the|my) )?(?:(?:project )?(?:file|folder|workspace) (?:of|for) (?:the )?)?" +
        @"(?:(?:lilt|lit|lead|lid|लिल्ट|लिट|लीड) (?:project|workspace|प्रोजेक्ट)(?: file| folder| workspace)?|lilt(?:\.code-workspace| code workspace)?)$",
        Flags, TimeSpan.FromMilliseconds(100));
    static readonly Regex Destination = new(
        @"^(?:(?<item>.+?) (?:in|with|using|on) (?<editor>.+)|(?<editor>.+?) (?:mein|me|में) (?<item>.+))$",
        Flags, TimeSpan.FromMilliseconds(100));

    public static bool Matches(string target, bool followsEditor)
    {
        var destination = Destination.Match(target);
        if (!destination.Success) return followsEditor && Workspace.IsMatch(target);
        return DesktopApps.Resolve(destination.Groups["editor"].Value) == Editor &&
            Workspace.IsMatch(destination.Groups["item"].Value);
    }

    public static string? Find()
    {
        // The desktop and test builds both live below backend/. Stop at
        // that source root, even if another checkout contains this one.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; dir != null && i <= 6; i++, dir = dir.Parent)
        {
            if (!dir.Name.Equals("backend", StringComparison.OrdinalIgnoreCase) || dir.Parent == null) continue;
            string file = Path.Combine(dir.Parent.FullName, FileName);
            if (!File.Exists(Path.Combine(dir.FullName, "src", "App", "App.csproj")) || !File.Exists(file)) return null;
            try { return File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) ? null : file; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        return null;
    }
}
