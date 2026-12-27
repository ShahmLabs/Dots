using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

static class QuickFiles
{
    // Only direct, single-path messages reach this handler. Model output and plans never do.
    public static string? Run(string text, string data)
    {
        var match = Regex.Match(text, @"(?i)\A(?:please )?(/read|read(?: file)?|/delete|delete(?: file)?|/mkdir|create (?:an? )?(?:empty )?folder) (.+)\z");
        if (!match.Success) return null;
        string verb = match.Groups[1].Value.TrimStart('/').ToLowerInvariant();
        string path = match.Groups[2].Value.Trim().Trim('"');
        if (verb.StartsWith("create") && path.StartsWith("in ", StringComparison.OrdinalIgnoreCase)) path = path[3..].Trim('"');
        var named = Regex.Match(path, @"(?i)^([^\\/:*?""<>|]+) in ""?([a-z]:[\\/].*)$");
        if (named.Success) path = Path.Combine(named.Groups[2].Value, named.Groups[1].Value.Trim());
        if (!Regex.IsMatch(path, @"^[A-Za-z]:[\\/]")) return text.StartsWith('/') ? "Give me one full local path." : null;
        try
        {
            if (path[2..].IndexOfAny(['*','?',':','"','\r','\n']) >= 0 || path.Split('\\','/').Any(p => p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ')))
                return "Please specify one exact path without wildcards or relative segments.";
            path = Path.GetFullPath(path);
            var parent = Directory.GetParent(path);
            if (parent == null || !parent.Exists || new DriveInfo(path).DriveType != DriveType.Fixed) return "I need an existing local parent folder.";
            foreach (var protectedPath in new[] { data, AppContext.BaseDirectory, Environment.SystemDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
                if (protectedPath != "" && path.StartsWith(Path.TrimEndingDirectorySeparator(protectedPath) + "\\", StringComparison.OrdinalIgnoreCase))
                    return "That’s a protected application or system location.";
            for (var dir = parent; dir != null; dir = dir.Parent)
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "Please use the original folder instead of a link.";
            if (Directory.Exists(path)) return "That folder already exists. I left it alone.";
            if (!File.Exists(path))
            {
                if (!(verb == "mkdir" || verb.StartsWith("create"))) return "I couldn’t find that file. Can you check the path?";
                Directory.CreateDirectory(path);
                return Directory.Exists(path) ? $"Done! I created **{Path.GetFileName(path)}** in {parent.FullName}." : "I couldn’t verify the new folder.";
            }
            var file = new FileInfo(path);
            if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden)) != 0)
                return "I left that linked, hidden or system file alone.";
            if (verb.StartsWith("delete"))
            {
                FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                return File.Exists(path) ? "I couldn’t confirm removal." : $"I removed **{file.Name}** using Windows’ Recycle Bin option.";
            }
            if (!verb.StartsWith("read")) return "There’s already a file with that name.";
            if (file.Length > 16000 || !Regex.IsMatch(file.Extension, @"(?i)^\.(txt|md|csv|log|json|xml|cs|java|js|py|yaml|yml)$"))
                return "I can preview text files up to 16 KB. I left the file untouched.";
            string body = File.ReadAllText(path);
            if (Tools.Sensitive(body) || Inbox.Private(body) || body.Contains('\0')) return "That file may contain private information, so I didn’t post it here.";
            return file.Name + "\n\n" + body[..Math.Min(body.Length, 4000)] + (body.Length > 4000 ? "\n… (preview)" : "");
        }
        catch (Exception) { return "I couldn’t finish that file request. Please check the path and permissions."; }
    }
}
