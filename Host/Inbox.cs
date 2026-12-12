using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

static class Inbox
{
    public static bool Private(string text) => Tools.Sensitive(text) ||
        Regex.IsMatch(text, @"(?i)\b(otp|passcode|verification|authenticator|security code|sign.in code|one.time|2fa|رمز|كود|\d{4,8})\b");

    public static string? Source(string text, Store db, string parent)
    {
        if (text == "/whatsapp") return "WhatsApp";
        if (text.StartsWith('/') || Regex.IsMatch(text, @"(?i)\b(send|write|draft|delete|reply|forward|schedule|remind|watch|monitor|every|running|install|launch|status|how|discord|gmail|settings|version|updates?|file|folder|don't|do not)\b"))
            return null;
        if (Regex.IsMatch(text, @"(?i)\b(check|read|show|fetch|get)\s+(?:(?:me|my|the|for|any|new|latest|last|recent|unread)\s+)*(?:whats\s*app|outlook|e-?mails?|mail|inbox|messages?)\b(?!\.\w)|\b(any|new|latest|last|recent|unread)\s+(?:(?:whats\s*app|outlook)\s+)?(?:messages?|e-?mails?|mail|previews?)\b"))
        {
            if (Regex.IsMatch(text, @"(?i)\bwhats\s*app\b")) return "WhatsApp";
            if (Regex.IsMatch(text, @"(?i)\b(outlook|e-?mails?|mail|inbox)\b")) return "Outlook";
        }
        if (!Regex.IsMatch(text, @"(?i)^(?:(?:what was|what is|what's|show me|read|and) )?(?:the |my )?(?:last|latest|most recent) (?:message|one|preview)[?.! ]*$"))
            return null;
        if (parent != "" && db.Find(parent) is { Digest: "inbox", Status: "WhatsApp" or "Outlook" } preview)
            return preview.Status;
        return db.Scalar("select digest from entries where id=(select job from messages where ($p0='' or id=$p0) order by rowid desc limit 1) and created>=$p1", parent, Store.Now - 900)
            switch { "read-WhatsApp" => "WhatsApp", "read-Outlook" => "Outlook", _ => null };
    }

    public static string Latest(Store db, string source)
    {
        var preview = db.Rows("kind='chat' and digest='inbox' and id like 'inbox-%' and status=$p0 order by rowid desc limit 1", source).FirstOrDefault();
        if (preview == null)
            return $"I haven’t received any {source} previews. On your paired phone, open Dots → Settings → Connected apps, allow notification access and enable {source}. I can only see new previews.";
        var received = DateTimeOffset.FromUnixTimeSeconds(preview.Created).ToLocalTime();
        return $"Latest {source} preview · received {received:MMM d, HH:mm}\n{preview.Body[(source.Length + 3)..]}";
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
