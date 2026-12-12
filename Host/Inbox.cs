using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

static class Inbox
{
    public static bool Private(string text) => Tools.Sensitive(text) ||
        Regex.IsMatch(text, @"(?i)\b(otp|passcode|verification|authenticator|security code|sign.in code|one.time|2fa|رمز|كود|\d{4,8})\b");

    public static async Task<string> Outlook(CancellationToken ct)
    {
        var task = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { task.SetResult(ReadInbox(ct)); }
            catch (Exception ex) { task.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await task.Task.WaitAsync(ct);
    }

    static string ReadInbox(CancellationToken ct)
    {
        var processes = Process.GetProcessesByName("OUTLOOK");
        foreach (var process in processes) process.Dispose();
        if (processes.Length == 0 || Type.GetTypeFromProgID("Outlook.Application") is not Type outlook)
            return "Open classic Outlook on this desktop first, or use Outlook previews from Android.";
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
