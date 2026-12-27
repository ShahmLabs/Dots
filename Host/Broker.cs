using System.Text.Json;
using System.Text.RegularExpressions;
using static Store;

record Change(string Kind, string Name, string Content, string Before)
{
    public string Json => JsonSerializer.Serialize(new[] { Kind, Name, Content, Before });
    public static Change Parse(Entry e)
    {
        var v = JsonSerializer.Deserialize<string[]>(e.Body)!;
        return new(v[0], v[1], v[2], v[3]);
    }
    public string Digest(string id, long due) => Hash($"{id}|{due}|{Json}");
}

class Broker(Store db, string root, Func<bool> allowed, Func<string, string> apply)
{
    string Target(Change c) => Path.Combine(root, c.Kind == "Skill" ? "Skills" : "Notes", c.Name + ".txt");
    static string Version(string path)
    {
        if (!File.Exists(path)) return "absent";
        var info = new FileInfo(path);
        if (info.Length > 8192 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        return Hash(File.ReadAllText(path));
    }
    public string Propose(string kind, string input)
    {
        var v = input.Split(' ', 2, StringSplitOptions.TrimEntries);
        if (v.Length != 2 || !Regex.IsMatch(v[0], @"^[a-zA-Z0-9_-]{1,40}$") ||
            Regex.IsMatch(v[0], "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$", RegexOptions.IgnoreCase) || v[1] == "")
            return "Use a short filename without an extension, then a space and the content.";
        if (kind == "Skill" && !ValidSkill(v[1])) return "Skills can use /health, /processes or /services only.";
        var c = new Change(kind, v[0], v[1], "absent");
        if (Version(Target(c)) != "absent") return "That name already exists. Choose another.";
        return Queue(c);
    }
    public static bool ValidSkill(string value) => value is "/health" or "/processes" or "/services";
    public string Focus(string input)
    {
        if (!int.TryParse(input, out var pid) || pid <= 0) return "Use /focus PID with a window from /windows.";
        try
        {
            string state = Tools.WindowState(pid);
            return Queue(new("Focus", state.Split('|')[0], pid.ToString(), state));
        }
        catch (Exception) { return "Window unavailable."; }
    }
    public string Undo(string id)
    {
        if (db.Find(id) is not { Kind: "task", Status: "Completed" } entry || entry.Digest.Length != 64) return "Choose a completed creation.";
        var c = Change.Parse(entry);
        if (c.Kind is not ("Note" or "Skill") || c.Before != "absent" || Version(Target(c)) != Hash(c.Content)) return "Target has changed.";
        return Queue(c with { Before = Hash(c.Content) });
    }
    internal static bool TimedReminder(string command, out string id, out long due, out string body)
    {
        var match = Regex.Match(command, @"\A/(?:at|move ([A-F0-9]{16})) (\S+) reminder (\S[^\r\n]*)\z");
        id = match.Groups[1].Value;
        body = "Reminder · " + match.Groups[3].Value;
        due = 0;
        if (!DateTime.TryParseExact(match.Groups[2].Value, "yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var local) ||
            TimeZoneInfo.Local.IsInvalidTime(local) || TimeZoneInfo.Local.IsAmbiguousTime(local)) return false;
        due = new DateTimeOffset(local).ToUnixTimeSeconds();
        return due > Now;
    }

    public static string Describe(string text)
    {
        if (text.StartsWith("/at ")) return "At " + text[4..].Replace(" reminder ", " · ");
        if (text.StartsWith("/move ")) return "Move to " + text.Split(' ', 3)[2].Replace(" reminder ", " · ");
        if (text.StartsWith("reminder ")) return "Remind me to " + text[9..];
        if (text.StartsWith("/remember ")) return "Remember " + text[10..];
        if (DiscordReads.Command(text) is string read) return "Check Discord · " + read;
        if (text == "/outlook") return "Read synced Outlook previews from your phone";
        if (text.StartsWith("/app ")) return "Check whether " + text[5..] + " is running";
        if (text.StartsWith("/inspect ")) return "Inspect process " + text[9..];
        if (text.StartsWith("/note ")) return "Create note " + text[6..].Split(' ')[0] + (text.EndsWith(" {result}") ? " from the previous result" : "");
        if (text.StartsWith("/open ")) return "Open " + text[6..];
        if (text.StartsWith("/research ")) return "Research " + text[10..];
        var parts = text.Split(' ', 3);
        if (parts.Length == 3 && parts[0] is "/in" or "/every" or "/watch")
            return (parts[0] == "/in" ? "In " : "Every ") + parts[1] + " min · " + Describe(parts[2]);
        return text switch { "/health" => "Check computer health", "/services" => "Check my homelab", "/processes" => "Review running apps", "/windows" => "List desktop windows", _ => text };
    }
    internal bool CanMove(string id, string body) =>
        db.Find(id) is { Kind: "task", Status: "Queued", Digest: "" } entry && entry.Due > Now && entry.Body == body;

    public string PendingId { get; private set; } = "";
    public string Suggest(string command)
    {
        PendingId = "";
        if (command.StartsWith("/discord ") ? DiscordReads.Sensitive(command) : Tools.Sensitive(command))
            return "I can’t propose that with sensitive text.";
        if (ValidSkill(command) || command is "/windows" or "/outlook" || Regex.IsMatch(command, @"^/app [\p{L}\p{N} ._+-]{1,60}$") ||
            command.StartsWith("/inspect ") && int.TryParse(command[9..], out int pid) && pid > 0)
            return Queue(new("Check", Describe(command), command, "local"));
        if (command.StartsWith("/open "))
        {
            var app = DesktopApps.Prepare(command[6..].Trim());
            return app == null ? "That app isn’t available. I can open " + DesktopApps.Available + "." : Queue(app);
        }
        if (command.StartsWith("/discord "))
        {
            var external = DiscordChannel.Preview(root, command[9..]);
            return external == null ? "Discord is disconnected or the request is unsupported." : Queue(external);
        }
        if (command.StartsWith("/focus ")) return Focus(command[7..]);
        if (command.StartsWith("/research ") && Regex.IsMatch(command[10..], @"^[\p{L}\p{N} ,()'-]{2,120}$") && !Tools.Sensitive(command))
            return Queue(new("Research", "Search Wikipedia", command[10..], "en.wikipedia.org"));
        if (command.StartsWith("/note ")) return Propose("Note", command[6..]);
        if (command.StartsWith("/remember ") && command[10..].Trim() != "")
            return Queue(new("Memory", "Save preference", command, "internal"));
        if (command.StartsWith("/at ") || command.StartsWith("/move "))
        {
            if (!TimedReminder(command, out var id, out _, out var body)) return "Choose a future local date and time.";
            if (id != "" && !CanMove(id, body)) return "That reminder is no longer pending. Check Scheduled.";
            return Queue(new("Schedule", "Schedule reminder", command, "internal"));
        }
        if (Regex.IsMatch(command, @"^/(in|every|watch) ([1-9][0-9]{0,3}) (/(health|services|processes)|[^/\s].*)$") &&
            int.Parse(command.Split(' ')[1]) <= 1440)
            return Queue(new("Schedule", "Schedule work", command, "internal"));
        return "I couldn't validate the suggested command. Try /help.";
    }
    public string Reply(string target, string reply, string hash) => Queue(new("Reply", target, reply, hash));
    public string ReviseReply(Request req)
    {
        if (db.Find(req.Id) is not { Kind: "approval", Status: "Pending" } entry || entry.Digest != req.Digest ||
            entry.Due <= Now || Change.Parse(entry) is not { Kind: "Reply" } draft || draft.Digest(entry.Id, entry.Due) != req.Digest)
            return "This draft expired or changed. Review the current request.";
        string text = req.Text.Trim();
        if (text.Length is 0 or > 1500 || Inbox.Private(text)) return "Use a short reply without private codes or credentials.";
        if (text == draft.Content) return "Draft unchanged.";
        var updated = draft with { Content = text };
        string digest = updated.Digest(entry.Id, entry.Due);
        db.Atomic(() =>
        {
            db.Move(entry, "Pending", updated.Json, "approval");
            db.Run("update entries set digest=$p1 where id=$p0", entry.Id, digest);
            db.Audit(entry.Id, "Revised " + digest);
        });
        return "Draft saved. Review it before posting.";
    }
    Entry? Style(string topic) => db.Rows("kind='memory' and digest=$p0", "style:" + topic).SingleOrDefault();
    public string Preference(string topic, string style)
    {
        var old = Style(topic);
        if (old?.Body == style) return "That reply preference is already saved.";
        if (db.Rows("kind='approval'").Select(Change.Parse).Any(c => c.Kind == "Preference" && c.Name == topic))
            return "A preference for this is already awaiting review.";
        return Queue(new("Preference", topic, style, old?.Id ?? "absent"));
    }
    string Queue(Change c)
    {
        if (db.Scalar("select count(*) from entries where kind='approval'") == "16") return "Too many pending changes.";
        if (db.Rows("kind='approval'").Any(e => e.Body == c.Json)) return "Already awaiting approval.";
        var id = Random(8);
        long due = Now + 300;
        db.Add("approval", "Pending", c.Json, due, c.Digest(id, due), id);
        PendingId = id;
        return "Review the proposed change before I go ahead.";
    }
    public Item Preview(Entry e)
    {
        var c = Change.Parse(e);
        bool add = c.Before == "absent";
        if (c.Kind == "Preference")
        {
            var before = add ? "" : $"Replaces: {db.Find(c.Before)?.Body}\n\n";
            return new(e.Id, "Reply style · " + c.Name, $"{before}{c.Content}\n\nApplies to future private chats. Forget it in Memory at any time.\nExpires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}", e.Digest);
        }
        if (c.Kind == "Reply")
            return new(e.Id, "Reply in Discord", $"Post in #agent referencing https://discord.com/channels/{c.Name}\nExpires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}\n\n{c.Content}", e.Digest, Detail: c.Content);
        if (c.Kind == "Check")
            return new(e.Id, c.Name, $"Read once and show the results in your paired chats.\nExpires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}", e.Digest);
        if (c.Kind == "Open")
            return new(e.Id, "Open " + c.Name, $"Start this application on the desktop without arguments. It may restore prior windows. Close it manually to exit.\n{e.Id} · Expires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}\n\n{c.Content}", e.Digest);
        if (c.Kind == "Discord")
        {
            var effect = c.Content.Split(' ', 2)[0] switch
            {
                "delete" => "Permanently delete this Dots post from #agent.",
                "edit" => "Replace the text of this Dots post in #agent.",
                "pin" or "unpin" => "Change the pin on this Dots post in #agent.",
                "endpoll" => "Close this Dots poll in #agent. Voting cannot be reopened.",
                "react" or "unreact" => "Change Dots’ own reaction in #agent.",
                "reply" => "Reply in #agent. Messages from other channels are linked.",
                _ => "Visible in #agent. Notifications cannot be recalled."
            };
            return new(e.Id, "Discord · #agent", $"{effect}\n{e.Id} · Expires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}\n\n{c.Content}", e.Digest);
        }
        if (c.Kind == "Research")
            return new(e.Id, c.Name, $"Send this topic to en.wikipedia.org for public sources. A sent query cannot be withdrawn.\n{e.Id} · Expires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}\n\n{c.Content}", e.Digest);
        if (c.Kind == "Focus")
            return new(e.Id, "Switch to " + c.Name, $"Desktop window · PID {c.Content}\nBring this app forward. Its content may become visible. Switch back with Alt+Tab.\n{e.Id} · Expires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}", e.Digest);
        if (c.Before == "internal")
        {
            string effect = c.Kind == "Memory" ? "Adds a fact to local memory. Remove it in Memory." :
                c.Content.StartsWith("/every ") && ValidSkill(c.Content.Split(' ', 3)[2]) ? "Runs automatically. Cancel future checks in Scheduled." :
                "Starts a timer on the desktop. Cancel future runs in Scheduled.";
            return new(e.Id, c.Name, $"Proposed by your dot · {e.Id}\n{effect}\nExpires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}\n\n{Describe(c.Content)}", e.Digest);
        }
        var action = add ? "Create" : "Archive";
        var detail = add ? "Creates a new local file. Other local apps may read it. Reverse with /undo " + e.Id + "." :
            "Moves this exact file into Archive. The original path will disappear. Restore manually from " + Archive(e) + ".";
        return new(e.Id, action + " " + c.Kind + " · " + c.Name,
            $"Local change · {e.Id}\n{action} {Target(c)}\n{detail}\nExpires {DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime:T}\n\n{c.Content}", e.Digest);
    }
    string Archive(Entry e) => Path.Combine(root, "Archive", e.Id + ".txt");
    public void Expire()
    {
        foreach (var e in db.Rows("kind='approval' and due<=$p0", Now)) db.Move(e, "Expired");
    }
    public string Decide(Request req)
    {
        if (db.Find(req.Id) is not { Kind: "approval" } e || e.Digest != req.Digest) return "Request unavailable or changed.";
        if (req.Op == "deny") { db.Move(e, "Denied"); return "Denied. No action taken."; }
        var c = Change.Parse(e);
        if (req.Op != "approve" || c.Digest(e.Id, e.Due) != req.Digest || e.Due <= Now || !allowed())
            return "Approval unavailable.";
        if (c.Kind == "Preference")
        {
            var old = Style(c.Name);
            if ((old?.Id ?? "absent") != c.Before) { db.Move(e, "Invalidated"); return "Reply preference changed. Please ask again."; }
            if (old == null && db.Rows("kind='memory'").Length >= 100) return "Memory is full. Remove an entry first.";
            db.Atomic(() =>
            {
                if (old != null) db.Remove(old);
                db.Add("memory", "Reply style · " + c.Name, c.Content, digest: "style:" + c.Name);
                if (Style(c.Name)?.Body != c.Content) throw new InvalidDataException();
                db.Move(e, "Completed");
            });
            return "Saved your reply style. You can change it in Memory.";
        }
        if (c.Kind is "Research" or "Discord" or "Check" or "Reply")
        {
            if (c.Kind == "Discord" && DiscordChannel.Preview(root, c.Content) != c) { db.Move(e, "Invalidated"); return "Discord connection changed."; }
            db.Move(e, "Approved");
            return c.Kind + " approved.";
        }
        if (c.Kind == "Open")
        {
            db.Move(e, "Executing");
            string result = "";
            try { result = DesktopApps.Launch(c, () => allowed() && e.Due > Now); } catch (Exception) { }
            db.Move(e, result == "" ? "Unconfirmed" : "Completed");
            return result == "" ? "Could not confirm launch. Check the desktop." : result;
        }
        if (c.Kind == "Focus")
        {
            db.Move(e, "Executing");
            bool ok = false;
            try { ok = allowed() && Tools.Focus(int.Parse(c.Content), c.Before); }
            catch (Exception) { }
            db.Move(e, ok ? "Completed" : "Failed");
            return ok ? "Window focused." : "Windows blocked focus or the target changed.";
        }
        if (c.Before == "internal" && c.Kind is "Memory" or "Schedule")
        {
            if (!Regex.IsMatch(c.Content, @"^/(remember|every|in|watch|at|move) ")) return "Invalid command.";
            string result = "";
            db.Atomic(() =>
            {
                db.Audit(e.Id, "Approved " + e.Digest);
                result = apply(c.Content);
                db.Move(e, result is "Scheduled." or "Remembered." ? "Completed" : "Failed");
            });
            return result;
        }
        var path = Target(c);
        bool add = c.Before == "absent";
        var stage = Path.Combine(root, "Staging", e.Id + ".tmp");
        try
        {
            if (c.Kind is not ("Note" or "Skill") || (c.Kind == "Skill" && !ValidSkill(c.Content))) throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            if (add)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stage)!);
                using var writer = new StreamWriter(new FileStream(stage, FileMode.CreateNew));
                writer.Write(c.Content);
            }
            else Directory.CreateDirectory(Path.GetDirectoryName(Archive(e))!);
            if (!allowed() || e.Due <= Now || Version(path) != c.Before)
            {
                db.Move(e, "Invalidated");
                return "State changed. Request invalidated.";
            }
            db.Atomic(() => { db.Audit(e.Id, "Approved " + req.Digest); db.Move(e, "Executing"); });
            if (add) File.Move(stage, path);
            else File.Move(path, Archive(e));
            db.Move(e, "Verifying");
            return Verify(e);
        }
        catch (Exception)
        {
            db.Move(e, "Failed · inspect target");
            return "Could not verify change. Check the target before retrying.";
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
    public string Verify(Entry e)
    {
        var c = Change.Parse(e);
        if (c.Kind is not ("Note" or "Skill")) { db.Move(e, "Interrupted"); return "No replay."; }
        var version = Version(Target(c));
        bool ok = c.Before == "absent" ? version == Hash(c.Content) : version == "absent" && Version(Archive(e)) == c.Before;
        db.Move(e, ok ? "Completed" : "Failed · inspect target");
        return ok ? "Change verified." : "Could not verify change.";
    }
    public string? Skill(string name)
    {
        if (!Regex.IsMatch(name, @"^[a-zA-Z0-9_-]{1,40}$")) return null;
        var path = Path.Combine(root, "Skills", name + ".txt");
        if (!File.Exists(path)) return null;
        var value = File.ReadAllText(path);
        return ValidSkill(value) && db.Rows("kind='task' and status='Completed' and digest<>''")
            .Any(e => e.Body == new Change("Skill", name, value, "absent").Json) ? value : null;
    }
}
