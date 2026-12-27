using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

static class Inbox
{
    public static bool Private(string text) => Tools.Sensitive(text) ||
        Regex.IsMatch(text, @"(?i)\b(otp|passcode|verification|authenticator|security code|sign.in code|one.time|2fa|رمز|كود|\d{4,8})\b");

    public static string? Source(string text, Store db, string parent)
    {
        if (text == "/whatsapp") return "WhatsApp";
        if (text == "/outlook") return "Outlook";
        text = Regex.Replace(text, @"(?i)\b(?:on|from) (?:my |the )?(?:phone|android|mobile)\b|\b(?:phone(?:’s|'s)?|android|mobile)\s+", "").Trim();
        if (text.StartsWith('/') || Regex.IsMatch(text, @"(?i)\b(send|write|draft|delete|reply|forward|schedule|remind|watch|monitor|every|running|install|launch|status|how(?! about)|discord|gmail|settings|version|updates?|file|folder|don't|do not)\b"))
            return null;
        if (Regex.IsMatch(text, @"(?i)^(?:(?:and|what about|how about|any|my)\s+)*(?:e-?mails?|outlook|mail|inbox|whats\s*app)(?:\s+(?:and|&)\s+(?:e-?mails?|outlook|mail|inbox|whats\s*app))?(?:\s+please)?[?!. ]*$") ||
            Regex.IsMatch(text, @"(?i)\b(check|read|show|fetch|get)\s+(?:(?:me|my|the|for|any|new|latest|last|recent|unread)\s+)*(?:whats\s*app|outlook|e-?mails?|mail|inbox|messages?)\b(?!\.\w)|\b(any|new|latest|last|recent|unread)\s+(?:(?:whats\s*app|outlook)\s+)?(?:messages?|e-?mails?|mail|previews?)\b"))
        {
            bool whatsapp = Regex.IsMatch(text, @"(?i)\bwhats\s*app\b");
            bool mail = Regex.IsMatch(text, @"(?i)\b(outlook|e-?mails?|mail|inbox)\b");
            if (whatsapp && mail) return "Both";
            if (whatsapp) return "WhatsApp";
            if (mail) return "Outlook";
        }
        if (!Retry(text) && !Regex.IsMatch(text, @"(?i)^(?:(?:what was|what is|what's|show me|read|and) )?(?:the |my )?(?:last|latest|most recent) (?:message|one|preview)[?.! ]*$"))
            return null;
        if (parent != "" && db.Find(parent) is { Digest: "inbox" } preview)
        {
            if (preview.Status is "WhatsApp" or "Outlook") return preview.Status;
            if (parent.StartsWith("read-")) return parent.Split('-')[1];
        }
        return db.Scalar("select digest from entries where id=(select job from messages where job is not null and ($p0='' or id=$p0) order by rowid desc limit 1) and created>=$p1", parent, Store.Now - 900)
            switch { "read-WhatsApp" => "WhatsApp", "read-Outlook" => "Outlook", "read-Both" => "Both", _ => null };
    }

    public static bool Retry(string text) => Regex.IsMatch(text, @"(?i)^(?:please )?(?:retry|try again|check again)(?: please)?[?.! ]*$");

    public static string Latest(Store db, string source, string phone, string request)
    {
        int limit = Regex.IsMatch(request, @"(?i)\b(emails|messages|previews|recent)\b|^/outlook$") ? 5 : 1;
        var previews = db.Rows("kind='chat' and digest='inbox' and id like 'inbox-%' and status=$p0 order by case when due>0 then due else created*1000 end desc,rowid desc limit $p1", source, limit);
        if (previews.Length == 0)
        {
            if (phone == "") return $"I haven’t received any {source} previews. I can’t confirm the phone’s current settings.";
            if (!phone.EndsWith(source == "WhatsApp" ? "W-" : "-O") && !phone.EndsWith("WO"))
                return $"{source} previews are off in Connected apps.";
            if (phone.StartsWith("previews:waiting:")) return $"{source} previews are enabled, but Android’s notification listener isn’t connected.";
            return $"{source} previews are on. I haven’t received any yet. Try Sync active notifications in Connected apps.";
        }
        var rows = previews.Select(preview =>
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(preview.Due > 0 ? preview.Due : preview.Created * 1000).ToLocalTime();
            return $"{time:MMM d, HH:mm} · {preview.Body[(source.Length + 3)..]}";
        });
        return $"{source} · Synced phone previews\n" + string.Join("\n", rows);
    }

    public static async Task<string?> Outlook(CancellationToken ct)
    {
        var task = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { task.SetResult(ReadInbox(ct)); }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or System.Reflection.TargetInvocationException)
            { task.TrySetResult(null); }
            catch (Exception ex) { task.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { return await task.Task.WaitAsync(TimeSpan.FromSeconds(12), ct); }
        catch (TimeoutException) { return null; }
    }

    static string? ReadInbox(CancellationToken ct)
    {
        if (Type.GetTypeFromProgID("Outlook.Application") is not Type outlook) return null;
        var objects = new Stack<object>();
        dynamic Keep(object item) { objects.Push(item); return item; }
        try
        {
            ct.ThrowIfCancellationRequested();
            dynamic app = Keep(Activator.CreateInstance(outlook)!);
            dynamic session = Keep(app.GetNamespace("MAPI"));
            dynamic folder = Keep(session.GetDefaultFolder(6));
            dynamic items = Keep(folder.Items);
            items.Sort("[ReceivedTime]", true);
            int count = Math.Min(5, (int)items.Count);
            List<string> rows = ["Outlook · Recent inbox"];
            for (int i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                dynamic message = Keep(items[i]);
                if ((int)message.Class != 43) continue;
                string line = $"{message.SenderName} · {message.Subject}".ReplaceLineEndings(" ");
                rows.Add(Private(line) ? "[Private message hidden]" : line[..Math.Min(240, line.Length)]);
            }
            if (rows.Count == 1) rows.Add("No recent mail found.");
            return string.Join("\n", rows);
        }
        finally
        {
            foreach (var item in objects) if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
        }
    }
}
