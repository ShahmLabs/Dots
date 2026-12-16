using static Store;

sealed partial class Agent : IDisposable
{
    readonly Settings cfg;
    readonly string root;
    readonly Store db;
    readonly Broker broker;
    readonly Func<Context> observe;
    readonly object sync = new();
    Context context;
    string gate = "", active = "", code = "";
    readonly string session = Random(6);
    string draft = "";
    long acknowledgeAt;
    int acknowledgment;
    static readonly string[] Acknowledgments = ["Let me take a look.", "On it.", "Give me a moment.", "Got it."];
    long cooldown;
    (string Device, string Status, long Time) phone;
    string PhonePreviews(string source, string request)
    {
        var status = phone.Time > Now - 300 && db.Find(phone.Device) is { Kind: "device" } ? phone.Status : "";
        string Read(string app) => Inbox.Latest(db, app, status, request);
        return source == "Both" ? Read("WhatsApp") + "\n\n" + Read("Outlook") : Read(source);
    }
    long expires, nextHealth, nextClean, nextReview;
    CancellationTokenSource? work;
    bool stopped, paused;
    string name = "Dot", instructions = "", model = "";
    readonly Dictionary<string, string> timelines = new();
    Item TaskItem(Entry e)
    {
        string key = e.Id + e.Status;
        if (!timelines.TryGetValue(key, out var detail)) timelines[key] = detail = db.Timeline(e.Id);
        if (timelines.Count > 256) timelines.Clear();
        var item = e.Display() with { Body = Broker.Describe(e.Body) };
        if (e.Digest.Length == 64 && e.Body.StartsWith("["))
        {
            var change = Change.Parse(e);
            item = item with { Body = $"{change.Kind} · {change.Name}\n{Broker.Describe(change.Content)}" };
        }
        return item with { Detail = detail };
    }
    bool monitorServer;
    long nextIncident;
    Func<Change, CancellationToken, Task<string>>? sendReply;

    volatile Func<string, CancellationToken, bool, ulong, Task<string>>? readDiscord;
    public void RegisterReader(CancellationToken connection, Func<string, CancellationToken, bool, ulong, Task<string>> read)
    {
        lock (sync) if (!connection.IsCancellationRequested) readDiscord = read;
    }
    Task<string> ReadDiscord(string command, CancellationToken ct, bool linksOnly = false, ulong questionId = 0)
    {
        if (command.StartsWith("preview "))
        {
            command = command[8..];
            linksOnly = true;
        }
        return readDiscord?.Invoke(command, ct, linksOnly, questionId) ?? Task.FromResult("I’m still waiting for Discord to connect. Try again in a moment.");
    }

    public void RegisterReplies(CancellationToken connection, Func<Change, CancellationToken, Task<string>> send)
    {
        lock (sync) if (!connection.IsCancellationRequested) sendReply = send;
    }

    public void FlagIncident(CancellationToken connection, ulong server, ulong channel, ulong message, string body)
    {
        var draft = DiscordBot.Draft(body);
        if (draft.Length == 0) return;
        lock (sync)
        {
            if (connection.IsCancellationRequested || !monitorServer || Now < nextIncident || Refresh() != "") return;
            var target = $"{server}/{channel}/{message}";
            if (db.Find("incident-" + message) != null) return;
            string proposal = broker.Reply(target, draft, Hash(body));
            if (!proposal.StartsWith("Review") || RunPending() != "") return;
            nextIncident = Now + 120;
            db.Add("chat", name, $"[Possible Discord incident](https://discord.com/channels/{target}) · Reply queued for #agent.", digest: "alert", id: "incident-" + message);
        }
    }

    public bool CheckIncidentEdit(CancellationToken connection, ulong message, string update)
    {
        lock (sync) return !connection.IsCancellationRequested && monitorServer &&
            (db.Find("incident-" + message) != null || Now >= nextIncident && DiscordBot.Incident(update)) && Refresh() == "";
    }

    public void IncidentChanged(CancellationToken connection, ulong channel, ulong message, string? body)
    {
        lock (sync)
        {
            if (connection.IsCancellationRequested || !monitorServer || db.Find("incident-" + message) is not { } alert) return;
            foreach (var pending in db.Rows("kind='approval' or status='Approved'"))
            {
                if (Change.Parse(pending) is not { Kind: "Reply" } reply ||
                    !reply.Name.EndsWith($"/{channel}/{message}", StringComparison.Ordinal) ||
                    body != null && reply.Before == Hash(body)) continue;
                db.Atomic(() =>
                {
                    db.Move(pending, "Cancelled");
                    var reason = body == null ? "The Discord message was deleted." :
                        $"The [Discord message](https://discord.com/channels/{reply.Name}) changed.";
                    db.Move(alert, alert.Status, reason + " I cancelled the reply.", "chat");
                });
            }
        }
    }

    volatile string BotState = "Not connected";
    CancellationTokenSource? bot;
    string BotFile => Path.Combine(root, "discord.key");
    public void StartDiscord()
    {
        if (!File.Exists(BotFile)) return;
        var binding = File.ReadAllLines(BotFile);
        if (binding.Length != 4) { BotState = binding.Length == 2 ? "Channel only" : "Check bot setup"; return; }
        BotState = gate is "Gaming" or "Resource pressure" ? "Saved · waiting for resources" : "Connecting";
        bot = new();
        var token = bot.Token;
        bool monitor = monitorServer;
        _ = Task.Run(() => DiscordBot.Listen(this, binding, token, monitor));
    }
    public void StopDiscord()
    {
        lock (sync)
        {
            readDiscord = null;
            sendReply = null;
            bot?.Cancel();
            bot?.Dispose();
            bot = null;
            if (active == "discord") work?.Cancel();
            BotState = "Not connected";
        }
    }
    public void ReportDiscord(CancellationToken token, string status)
    {
        lock (sync) if (!token.IsCancellationRequested) BotState = status;
    }
    public bool Allowed { get { lock (sync) return Refresh() == ""; } }
    public async Task<string?> DiscordReply(string question, bool direct, CancellationToken connection, ulong questionId = 0,
        DiscordConversation? conversation = null, Func<string, Task>? acknowledge = null)
    {
        Context snapshot;
        CancellationToken ct;
        lock (sync)
        {
            if (connection.IsCancellationRequested || Refresh() != "") return null;
            if (string.IsNullOrWhiteSpace(question) || question.Length > 1200 || DiscordReads.Sensitive(question)) return "Please ask a short question without credentials.";
            if (Tools.Thanks(question) is string thanks) return thanks;
            if (active != "") return "I’m busy. Please ask again shortly.";
            if (direct && question.Equals("status", StringComparison.OrdinalIgnoreCase)) return Status;
            snapshot = context;
            active = "discord";
            work = CancellationTokenSource.CreateLinkedTokenSource(connection);
            work.CancelAfter(TimeSpan.FromSeconds(65));
            ct = work.Token;
        }
        try
        {
            if (DiscordSearch.PageRequest(question))
                return direct ? "Repeat your private search with page:2. Private questions aren’t saved." :
                    "Reply to a recent search result, or repeat your search with page:2.";
            if (question.StartsWith("!dots ", StringComparison.OrdinalIgnoreCase))
            {
                if (direct) return "Private questions are read-only. Use #agent to request a change.";
                var command = question[6..].Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (command.Length != 2 || !DiscordReads.IsWrite(command[0]))
                    return "Use help for Discord actions. Ask read-only questions directly.";
                lock (sync)
                {
                    if (ct.IsCancellationRequested || Refresh() != "") return null;
                    var request = "/discord " + command[0].ToLowerInvariant() + " " + command[1];
                    if (DiscordChannel.IsPost(request))
                    {
                        var result = QuickRequest(request);
                        return result == "" ? "Queued for #agent." : result;
                    }
                    var notice = broker.Suggest(request);
                    return broker.PendingId != "" ? "Review this change in Dots → Approvals. I haven’t applied it yet." : notice;
                }
            }
            var query = DiscordReads.Command(question, inDiscord: true);
            if (query == "help") return DiscordReads.Help;
            async Task Confirm(string text)
            {
                if (direct || acknowledge == null) return;
                try { await acknowledge(text); }
                catch (Exception ex) when (ex is Discord.Net.HttpException or HttpRequestException or InvalidDataException) { }
                acknowledge = null;
                ct.ThrowIfCancellationRequested();
            }
            if (query != null && (!cfg.Inference || await Tools.RequestsDiscordRead(question, conversation?.Quote ?? "", ct)))
            {
                await Confirm("I’ll check Discord now.");
                return await ReadDiscord(query, ct, linksOnly: !direct, questionId: questionId);
            }
            if (direct) conversation = null;
            string proposal = "", memory = "", fact = "";
            Item[] history = [];
            if (conversation != null && cfg.Inference)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(question, @"(?i)^(?:(?:can|could|would) you |please )?(?:find|look up|search|check|compare|explain|summari[sz]e|write)\b"))
                    await Confirm("Let me take a look.");
                history = await conversation.Lookup("", ct);
                var previous = history.LastOrDefault(m => m.Title == "Owner")?.Body;
                lock (sync) memory = db.Recall($"{question} {conversation.Quote} {previous}", conversation.Scope);
            }
            async Task<Item[]> Search(string term)
            {
                await Confirm("Let me look back through our chat.");
                return await conversation!.Lookup(term, ct);
            }
            var answer = await Tools.Ask(cfg, question, memory, history, name, "", snapshot, _ => { }, s => proposal = s, ct,
                discord: true, publicChat: !direct, quotedMessage: conversation?.Quote ?? "",
                searchChat: conversation == null ? null : Search, remember: value => fact = value);
            if (!direct && proposal != "" && DiscordReads.Command(proposal) is string lookup)
            {
                await Confirm("I’ll check Discord now.");
                return await ReadDiscord(lookup, ct, linksOnly: true, questionId: questionId);
            }
            lock (sync)
            {
                if (ct.IsCancellationRequested || Refresh() != "") return null;
                if (conversation != null && fact != "") LearnDiscordFact(conversation.Scope, question, fact);
                return proposal == "" ? answer : "Please use Dots for tasks or changes. This question stays private.";
            }
        }
        catch (OperationCanceledException) { return connection.IsCancellationRequested ? null : "The request timed out. Please try again."; }
        catch (Discord.Net.HttpException) { return "Discord couldn’t provide that item. Check the link and my access to that channel."; }
        catch (HttpRequestException) { return "I couldn’t reach the service. Please try again."; }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        { return "I couldn’t read the model’s reply. Please try rephrasing your question."; }
        catch (Exception) { return "I couldn’t answer that right now."; }
        finally { lock (sync) { active = ""; work?.Dispose(); work = null; } }
    }
    public string Endpoint = "";
    public Agent(string root, Settings cfg, Func<Context> observe)
    {
        this.root = root;
        this.cfg = cfg;
        this.observe = observe;
        Directory.CreateDirectory(root);
        db = new(Path.Combine(root, "dots.db"));
        monitorServer = db.Find("monitor-server")?.Body == "on";
        if (db.Find("observe") is Entry preference) cfg.ObserveApps = preference.Body == "on";
        context = observe();
        stopped = db.Find("stop") != null;
        paused = db.Find("pause") != null;
        name = db.Find("name")?.Body ?? "Dot";
        instructions = db.Find("instructions")?.Body ?? "";
        broker = new(db, root, () => Refresh() == "", text => Send(text, approved: true));
        foreach (var e in db.Rows("status in ('Executing','Verifying')"))
        {
            try { broker.Verify(e); } catch { db.Move(e, "Failed · inspect target"); }
        }
        foreach (var e in db.Rows("status in ('Investigating','Approved')")) db.Move(e, e.Digest.Length == 64 ? "Interrupted" : "Paused");
        nextReview = (db.Find("review")?.Created ?? Now - 540) + 600;
        Refresh();
    }
    string Refresh()
    {
        context = observe();
        gate = stopped ? "Stopped" : paused ? "Paused" : context.Gate(cfg);
        if (gate is "Gaming" or "Resource pressure") cooldown = Now + 5;
        if (gate == "" && Now < cooldown) gate = "Resource pressure";
        if (gate != "" && active != "") { draft = ""; work?.Cancel(); }
        return gate;
    }
    string Status => gate != "" ? gate : active != "" ? draft != "" ? "Responding" : "Investigating" :
        db.Scalar("select id from entries where (status='Queued' and due<=$p0) or status='Approved' limit 1", Now) != "" ? "Queued" :
        db.Scalar("select id from entries where kind='approval' limit 1") != "" ? "Awaiting approval" :
        cfg.Inference ? "Ready" : "Ready · offline tools";

    public State Handle(Request q, bool local)
    {
        lock (sync)
        {
            if (q.Text == null || q.Id == null || q.Op == null || q.Token == null || q.Digest == null ||
                q.Text.Length > 1500 || q.Id.Length > (q.Op == "state" ? 128 : 64)) throw new InvalidDataException();
            string notice = "", secret = "";
            if (!local)
            {
                if (q.Op == "pair")
                {
                    if (code == "" || expires <= Now || q.Text != code || Refresh() != "" ||
                        !System.Text.RegularExpressions.Regex.IsMatch(q.Id, @"^[a-zA-Z0-9 _-]{1,40}$"))
                        throw new UnauthorizedAccessException();
                    code = "";
                    secret = Random(32);
                    db.Add("device", "Paired", q.Id, id: Hash(secret));
                }
                else if (db.Find(Hash(q.Token)) is not { Kind: "device" }) throw new UnauthorizedAccessException();
                else if (q.Op is "state" or "send" && System.Text.RegularExpressions.Regex.IsMatch(q.Digest, @"^previews:(on|waiting):[W-][O-]$"))
                    phone = (Hash(q.Token), q.Digest, Now);
            }
            if (local && q.Op == "is-host")
                return new(Status, [], [], [], [], [], Unchanged: q.Id.Length == 64 && Endpoint.EndsWith(" " + q.Id, StringComparison.Ordinal));
            if (q.Op == "history") return new(Status, db.Chat(q.Id), [], [], [], []);
            if (q.Op is "android-update" or "windows-update") return new(Status, [], [], [], [], [], Unchanged: true);
            broker.Expire();
            if (q.Op == "stop")
            {
                if (!stopped) db.Add("setting", "Stopped", "", id: "stop");
                stopped = true;
                work?.Cancel();
                foreach (var e in db.Rows("kind in ('task','approval','schedule') and status in ('Queued','Paused','Investigating','Pending','Recurring','Suspended','Approved')")) db.Move(e, "Cancelled");
                db.Run("delete from entries where kind='plan'");
                code = "";
                Refresh();
            }
            else if (q.Op == "pause" && !paused && !stopped)
            {
                db.Add("setting", "Paused", "", id: "pause");
                paused = true;
                Refresh();
            }
            else if (q.Op == "resume" && paused && !stopped)
            {
                db.Remove(db.Find("pause")!);
                paused = false;
                Refresh();
            }
            else if (local && q.Op == "resume" && db.Find("stop") is Entry stop)
            {
                db.Remove(stop);
                stopped = false;
                Refresh();
            }
            else if (local && q.Op == "monitor-server" && q.Text is "on" or "off")
            {
                db.Atomic(() =>
                {
                    if (db.Find("monitor-server") is Entry old) db.Remove(old);
                    db.Add("setting", "Server monitoring", q.Text, id: "monitor-server");
                    foreach (var pending in db.Rows("kind='approval' or status='Approved'"))
                        if (Change.Parse(pending).Kind == "Reply") db.Move(pending, "Cancelled");
                });
                monitorServer = q.Text == "on";
                StopDiscord();
                StartDiscord();
            }
            else if (local && q.Op == "observe" && q.Text is "on" or "off")
            {
                db.Atomic(() =>
                {
                    if (db.Find("observe") is Entry old) db.Remove(old);
                    db.Add("setting", "Observe apps", q.Text, id: "observe");
                    if (q.Text == "off") db.Run("delete from entries where kind='sample'");
                });
                cfg.ObserveApps = q.Text == "on";
                Refresh();
            }
            else if (local && q.Op == "revoke" && db.Find(q.Id) is { Kind: "device" } device) db.Remove(device);
            else if (q.Op is not ("state" or "pair"))
            {
                Refresh();
                bool lightweight = gate is "Gaming" or "Resource pressure" && (q.Op == "react" || local && q.Op == "code");
                if (gate != "" && !lightweight && !(gate == "Gaming" && local && q.Op is "discord-connect" or "discord-disconnect"))
                    notice = "Paused · " + gate;
                else if (local && q.Op == "discord-connect")
                {
                    if (File.Exists(BotFile)) notice = "Disconnect the current bot first.";
                    else if (!DiscordChannel.Configure(BotFile, q)) notice = "Check the channel link, user ID and bot token.";
                    else StartDiscord();
                }
                else if (local && q.Op == "discord-disconnect")
                {
                    File.Delete(BotFile);
                    StopDiscord();
                }
                else if (q.Op == "code" && local)
                {
                    if (Endpoint == "") notice = "Remote access is disabled in settings.";
                    else { code = Random(8); expires = Now + 120; secret = Endpoint + " " + code; }
                }
                else if (q.Op == "profile" && System.Text.RegularExpressions.Regex.IsMatch(q.Id, @"^[\p{L}\p{N} _-]{1,24}$")
                    && q.Id.Trim() != "" && q.Id.Trim() != "You" && !Tools.Sensitive(q.Text + " " + q.Id))
                {
                    db.Atomic(() =>
                    {
                        foreach (var old in db.Rows("id in ('name','instructions')")) db.Remove(old);
                        db.Add("setting", "Name", q.Id.Trim(), id: "name");
                        db.Add("setting", "Instructions", q.Text, id: "instructions");
                    });
                    name = q.Id.Trim();
                    instructions = q.Text;
                    notice = "Profile saved.";
                }
                else if (q.Op == "backup" && local)
                {
                    string file = Path.Combine(root, $"backup-{Now}.db");
                    db.Backup(file);
                    notice = "Saved " + file;
                }
                else if (q.Op == "revise-reply") notice = broker.ReviseReply(q);
                else if (q.Op is "approve" or "deny")
                {
                    notice = DecideChange(q);
                    if (db.Scalar("select id from entries where kind='plan' and digest=$p0", q.Id) != "") FollowUp(q.Id);
                    else if (notice is not ("Request unavailable or changed." or "Approval unavailable." or "Check approved." or "Research approved." or "Discord approved." or "Reply approved.")) db.Add("chat", name, notice);
                }
                else if (q.Op is "toggle" or "cancel" && db.Find(q.Id) is { Kind: "task" or "schedule", Status: "Paused" or "Queued" or "Investigating" or "Recurring" or "Suspended" } job && (q.Op == "cancel" || job.Kind == "schedule"))
                {
                    if (job.Id == active) work?.Cancel();
                    if (job.Kind == "schedule")
                        foreach (var linked in db.Rows("kind='task' and digest=$p0 and status in ('Queued','Investigating','Paused')", job.Id))
                        {
                            if (linked.Id == active) work?.Cancel();
                            db.Move(linked, "Cancelled");
                        }
                    if (q.Op == "cancel") db.Move(job, "Cancelled");
                    else if (job.Status == "Suspended")
                    {
                        db.Move(job, "Recurring", kind: "schedule");
                        db.Run("update entries set due=$p1 where id=$p0", job.Id, Now + 60 * int.Parse(job.Digest));
                    }
                    else db.Move(job, "Suspended", kind: "schedule");
                }
                else if (q.Op is "forget" or "edit" && db.Find(q.Id) is { Kind: "memory" } m)
                {
                    if (q.Op == "edit" && (Tools.Sensitive(q.Text) || string.IsNullOrWhiteSpace(q.Text))) notice = "Invalid memory.";
                    else db.Atomic(() => { db.Remove(m); if (q.Op == "edit") db.Add("memory", m.Status, q.Text, digest: m.Digest.StartsWith("discord:") ? "" : m.Digest); });
                }
                else if (q.Op == "react" && db.Find(q.Id) is { Kind: "chat" } rated && q.Text is "🩷" or "👍" or "👎" or "🦋" or "😂" or "✅" or "❤️" or "🔥" or "🎉" or "👀")
                    db.Atomic(() =>
                    {
                        db.Run("insert into messages(id,parent,receipt,reaction) values($p0,'','',$p1) on conflict(id) do update set reaction=case when reaction=$p1 then '' else $p1 end", q.Id, q.Text);
                        if (rated.Digest == "answer") LearnRating(rated, q.Text);
                        if (q.Id.StartsWith("tip-"))
                        {
                            string key = "feedback-" + q.Id.Split('-')[1];
                            if (db.Find(key) is Entry old)
                            {
                                if (old.Body != q.Id && q.Text is not ("👍" or "👎")) return;
                                db.Remove(old);
                            }
                            if (db.Scalar("select reaction from messages where id=$p0", q.Id) == "👎")
                                db.Add("feedback", "Muted", q.Id, Now + 7 * 86400, id: key);
                        }
                    });
                else if (!local && q.Op == "inbox" && q.Id is "WhatsApp" or "Outlook")
                {
                    if (q.Text.Length is > 0 and <= 480 && !Inbox.Private(q.Text))
                    {
                        var posted = long.TryParse(q.Digest, out var stamp) && stamp > 0 && stamp <= (Now + 300) * 1000 ? stamp : 0;
                        var key = posted == 0 ? DateTime.Today.ToString("yyyyMMdd") : posted.ToString();
                        var id = "inbox-" + Hash($"{key}|{q.Id}|{q.Text}")[..24];
                        if (db.Find(id) == null) db.Add("chat", q.Id, $"{q.Id} · {q.Text}", due: posted, digest: "inbox", id: id);
                    }
                    return new(Status, [], [], [], [], [], Unchanged: true);
                }
                else if (q.Op == "send")
                {
                    if (q.Id != "" && db.Find(q.Id) is not { Kind: "chat" }) notice = "That message is no longer available.";
                    else notice = Send(q.Text.Trim(), q.Id);
                }
                else notice = "Action unavailable.";
            }
            string status = Status;
            string version = session + BotState + ":" + db.Scalar("select total_changes()") + ":" + status + ":" + context.Quiet;
            if (q.Op == "state" && q.Id == version)
                return new(status, [], [], [], [], [], Version: version, Draft: draft, Unchanged: true, Quiet: context.Quiet || gate != "");
            return new(status, db.Chat(), db.Rows("kind='task' order by rowid desc limit 40").Select(TaskItem).ToArray(),
                db.Rows("kind='approval' order by rowid").Select(Preview).ToArray(), db.Recent("memory", 100),
                local ? db.Recent("device") : [], notice, secret, context.Quiet || gate != "", name, instructions, model,
                db.Rows("kind='schedule' or (status='Queued' and due>$p0) order by due", Now)
                    .Select(e => new Item(e.Id, (e.Status == "Suspended" ? "Paused" : e.Status == "Recurring" ? $"Every {e.Digest} min" : "Once") + " · " +
                        DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime.ToString("g"), Broker.Describe(e.Body))).ToArray(), version, draft, DiscordStatus: BotState, ObserveApps: local && cfg.ObserveApps, MonitorServer: local && monitorServer);
        }
    }

    const string Help = """
        /read path   /mkdir path   /delete path
        /discord help   /discord alerts   /discord channels   /discord search words   /discord summary #channel
        /outlook   /outlook desktop   /whatsapp   /health   /processes   /inspect PID   /services   /windows   /focus PID
        /remember text   /note name text   /undo operation-id
        /skill name /health   /run name   /in minutes /health
        /every minutes /health   /in minutes reminder text
        /help   ·   Use Approvals to review proposed changes.
        """;
    string Send(string text, string parent = "", bool approved = false)
    {
        if (text == "" || (text.StartsWith("/discord ") || DiscordReads.Command(text) != null ? DiscordReads.Sensitive(text) : Tools.Sensitive(text)))
            return "Empty or sensitive text refused. Keep secrets out of chat.";
        var source = approved ? null : Inbox.Source(text, db, parent);
        if (!approved && text == "/outlook desktop") return Queue(text, Now, parent, "classic-outlook");
        if (!approved && (source != null ? PhonePreviews(source, text) :
            Inbox.Retry(text) ? "What should I check again?" : Tools.Thanks(text)) is string reply)
        {
            db.Atomic(() =>
            {
                var id = db.Add("task", "Investigating", text, digest: source == null ? "" : "read-" + source);
                db.RecordMessage(id, text, parent);
                db.Move(db.Find(id)!, "Completed");
                db.Add("chat", name, reply, digest: source == null ? "answer" : "inbox",
                    id: source == null ? null : "read-" + source + "-" + id);
            });
            return "";
        }
        var v = text.Split(' ', 2);
        string arg = v.Length == 2 ? v[1].Trim() : "";
        if (!approved && parent == "" && QuickFiles.Run(text, root) is string fileAnswer)
        {
            var id = db.Add("task", "Investigating", text);
            db.RecordMessage(id, text, "");
            db.Move(db.Find(id)!, "Completed");
            db.Add("chat", name, fileAnswer, digest: "inbox");
            return "";
        }
        if (DiscordReads.Command(text) != null) return Queue(text, Now, parent);
        if (v[0] == "/plan")
        {
            if (arg.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Length < 2) return "Include at least two steps, one per line.";
            var proposal = Propose(arg);
            if (!proposal.StartsWith("**")) return proposal;
            db.Add("chat", name, proposal, digest: "review");
            return proposal.StartsWith("**I’ll") ? "" : "Review the full plan.";
        }
        if (!approved && (v[0] is "/every" or "/watch" or "/at" or "/move")) return broker.Suggest(text);
        if (!approved && (v[0] is "/note" or "/open" or "/focus"))
        {
            var result = QuickRequest(text);
            if (result is not ("Change verified." or "Window focused.") && !result.StartsWith("Windows started ")) return result;
            db.Add("chat", name, result == "Change verified." ? $"Done! I saved **{arg.Split(' ')[0]}** in Notes." : result);
            return "";
        }
        switch (v[0])
        {
            case "/help": db.Add("chat", "Dots", Help); return "";
            case "/remember":
                if (arg == "") return "Include a fact to remember.";
                if (db.Rows("kind='memory'").Length >= 100) return "Memory is full. Remove an entry first.";
                if (!db.Rows("kind='memory'").Any(e => e.Body == arg)) db.Add("memory", "User", arg);
                return "Remembered.";
            case "/undo": return broker.Undo(arg);
            case "/skill": return broker.Propose("Skill", arg);
            case "/run":
                text = broker.Skill(arg) ?? "";
                if (text == "") return "No approved skill with that name.";
                break;
            case "/at":
            case "/move":
                if (!Broker.TimedReminder(text, out var target, out var due, out var body)) return "Choose a future local date and time.";
                if (target == "") return Queue(body, due);
                if (!broker.CanMove(target, body)) return "That reminder is no longer pending.";
                db.Run("update entries set due=$p1 where id=$p0", target, due);
                return "Scheduled.";
            case "/watch":
            case "/every":
            case "/in":
                var parts = arg.Split(' ', 2);
                if (parts.Length != 2 || !int.TryParse(parts[0], out int minutes) || minutes is < 1 or > 1440 || parts[1].Trim() == "" || (parts[1].StartsWith('/') && !Broker.ValidSkill(parts[1])))
                    return "Use /in 15 /health, /processes or /services.";
                if (parts[1].StartsWith("reminder ", StringComparison.OrdinalIgnoreCase)) parts[1] = parts[1][9..];
                if (string.IsNullOrWhiteSpace(parts[1])) return "Include the reminder text.";
                var action = v[0] == "/watch" ? "Watch · " + parts[1] : Broker.ValidSkill(parts[1]) ? parts[1] : "Reminder · " + parts[1];
                if (v[0] == "/in") return Queue(action, Now + minutes * 60);
                var schedules = db.Rows("kind='schedule'");
                if (schedules.Length >= 12 || schedules.Any(x => x.Body == action && x.Digest == minutes.ToString())) return "Duplicate or full schedule.";
                db.Add("schedule", "Recurring", action, v[0] == "/watch" ? Now : Now + minutes * 60, minutes.ToString());
                return "Scheduled.";
            case "/outlook":
            case "/discord":
            case "/research": return ReadOnlyStep(text) || DiscordChannel.IsPost(text) ? QuickRequest(text) : broker.Suggest(text);
            case "/inspect":
                if (!int.TryParse(arg, out int pid) || pid <= 0) return "Use /inspect PID.";
                break;
            default:
                if (text.StartsWith('/') && !ReadOnlyStep(text)) return "Unknown command. Use /help.";
                break;
        }
        if (text.StartsWith('/')) return ReadOnlyStep(text) ? QuickRequest(text) : broker.Suggest(text);
        if (!approved && parent == "" && text.Length < 100 && StyleRequest(text) is string preference) return preference;
        return Queue(text, Now, parent);
    }
    string Queue(string text, long due, string parent = "", string digest = "")
    {
        var pending = db.Rows("kind='task' and status in ('Queued','Investigating','Paused')");
        if (pending.Length >= 16) return "Queue full.";
        if (pending.Any(x => x.Body == text && Math.Abs(x.Due - due) < 60)) return "Already queued.";
        db.Atomic(() =>
        {
            var id = db.Add("task", "Queued", text, due, digest);
            if (due <= Now) db.RecordMessage(id, text, parent);
        });
        return due > Now ? "Scheduled." : "";
    }
    void Observe()
    {
        if (Now >= nextClean)
        {
            db.Run("delete from entries where kind in ('chat','task','sample') and status not in ('Queued','Paused','Investigating') and (kind='sample' or length(digest)<>64) and created<$p0",
                Now - 86400L * Math.Clamp(cfg.RetentionDays, 1, 3650));
            db.Run("delete from messages where not exists (select 1 from entries where entries.id=messages.id)");
            nextClean = Now + 3600;
        }
        if (Now >= nextHealth)
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.AvailableFreeSpace < d.TotalSize / 20))
            {
                string id = "disk-" + d.Name + DateTime.Today.ToString("yyyyMMdd");
                if (db.Find(id) != null) continue;
                db.Add("task", "Finding", $"{d.Name} below 5% free", id: id);
                string alert = $"{d.Name} has {d.AvailableFreeSpace >> 20} MiB free (under 5%).";
                if (cfg.Proactive && !DeclinedSuggestion("disk"))
                {
                    broker.Suggest("/in 60 /health");
                    if (broker.PendingId != "") alert += "\n\nWant me to run a PC health check in an hour and report free space on all fixed drives?";
                }
                db.Add("chat", "Alert", alert, digest: "alert", id: "tip-disk-" + id);
            }
            nextHealth = Now + 300;
        }
    }
    public void Tick()
    {
        lock (sync)
        {
            broker.Expire();
            if (Refresh() != "") return;
            foreach (var link in db.Rows("kind='plan' and not exists (select 1 from entries e where e.id=entries.digest and (e.kind='approval' or e.status in ('Approved','Investigating')))"))
                FollowUp(link.Digest);
            Observe();
            if (cfg.Proactive && Now >= nextReview && active == "" && db.Scalar("select id from entries where status in ('Queued','Paused') and kind='task' and due<=$p0", Now) == "")
            {
                nextReview = Now + 600;
                db.Add("task", "Queued", "Review desktop and homelab health", Now, "review");
            }
            foreach (var schedule in db.Rows("kind='schedule' and status='Recurring' and due<=$p0", Now))
            {
                db.Atomic(() =>
                {
                    db.Run("update entries set due=$p1 where id=$p0", schedule.Id, Now + 60 * int.Parse(schedule.Digest));
                    if (db.Scalar("select id from entries where status in ('Queued','Paused','Investigating') and digest=$p0", schedule.Id) == "")
                        db.Add("task", "Queued", schedule.Body, Now, schedule.Id);
                });
            }
            if (active != "")
            {
                if (acknowledgeAt != 0 && Environment.TickCount64 >= acknowledgeAt)
                {
                    acknowledgeAt = 0;
                    if (draft == "" && work?.IsCancellationRequested == false &&
                        db.Scalar("select job from messages where id=(select id from entries where kind='chat' order by rowid desc limit 1)") == active)
                    {
                        db.Add("chat", name, Acknowledgments[acknowledgment], digest: "ack");
                        acknowledgment = (acknowledgment + 1) % Acknowledgments.Length;
                    }
                }
                return;
            }
            var job = db.Rows("kind='task' and (status='Approved' or (status in ('Queued','Paused') and due<=$p0)) order by status='Approved' desc,due limit 1", Now).FirstOrDefault();
            if (job == null) return;
            if (job.Status == "Approved" ? Now >= job.Due : Now - job.Due > 86400) { db.Move(job, "Expired"); return; }
            if (job.Status != "Approved" && Broker.ValidSkill(job.Body))
            {
                db.Atomic(() =>
                {
                    string notice = QuickRequest(job.Body);
                    db.Move(job, notice == "" ? "Scheduled" : "Skipped");
                });
                return;
            }
            active = job.Id;
            acknowledgeAt = job.Status != "Approved" && Tools.NeedsAcknowledgment(job.Body)
                ? Environment.TickCount64 + 2000 : 0;
            work = new(TimeSpan.FromSeconds(70));
            draft = "";
            var question = job.Status == "Approved" && cfg.Inference
                ? db.Rows("kind='task' and status='Completed' and digest=$p0", "question-" + job.Id).SingleOrDefault()
                : null;
            var requestId = question?.Id ?? job.Id;
            var parent = db.Quote(requestId);
            db.Atomic(() => db.Move(job, "Investigating"));
            string memory = db.Recall(job.Body);
            var history = db.Rows("""
                kind='chat' and digest not in ('ack','inbox','review','discord')
                and rowid < (select rowid from entries where id=(select id from messages where job=$p0))
                order by rowid desc limit 8
                """, requestId)
                .Where(i => !Tools.Sensitive(i.Body)).Reverse().Select(i => i.Display()).ToArray();
            if (Tools.Sensitive(parent)) parent = "";
            var snapshot = context;
            var reminders = db.Rows("kind='task' and status='Queued' and digest='' and body like 'Reminder · %' and due>$p0 order by due", Now)
                .Where(e => !Tools.Sensitive(e.Body)).Select(e => new Item(e.Id,
                    DateTimeOffset.FromUnixTimeSeconds(e.Due).LocalDateTime.ToString("yyyy-MM-ddTHH:mm"), e.Body[11..])).ToArray();
            var style = ReplyStyle();
            _ = Task.Run(() => Execute(job, memory, history, reminders, style, question?.Body, snapshot, parent, work.Token));
        }
    }
    async Task Execute(Entry job, string memory, Item[] history, Item[] reminders, string style, string? question, Context snapshot, string parent, CancellationToken ct)
    {
        string answer, status = "Completed", suggestion = "";
        var reads = new List<string>();
        var command = job.Status == "Approved" ? null : DiscordReads.Command(job.Body);
        bool discordRead = job.Status == "Approved" &&
            Change.Parse(job) is { Kind: "Discord" } actionRead && DiscordReads.Command("/discord " + actionRead.Content) != null;
        bool outlook = job.Digest is "classic-outlook" or "read-Outlook" or "read-Both" || job.Status == "Approved" && Change.Parse(job) is { Kind: "Check", Content: "/outlook" };
        string ReadPhone()
        {
            lock (sync) return PhonePreviews(job.Digest == "read-Both" ? "Both" : "Outlook", job.Body);
        }
        bool review = job.Digest == "review";
        bool watch = job.Body.StartsWith("Watch · ") && job.Digest.Length == 16;
        void Selected(string selected) { lock (sync) model = selected; }
        void Progress(string part) { lock (sync) if (!ct.IsCancellationRequested) draft = part; }
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!watch && command != null)
                discordRead = !cfg.Inference || await Tools.RequestsDiscordRead(job.Body, parent, ct);
            answer = job.Body switch
            {
                _ when job.Digest == "classic-outlook" => await Inbox.Outlook(ct) ?? "I couldn’t reach classic Outlook.",
                _ when outlook => ReadPhone(),
                _ when job.Status == "Approved" => Change.Parse(job) switch
                {
                    { Kind: "Check" } check => check.Content switch
                    {
                        "/health" => Tools.Health(snapshot, cfg),
                        "/processes" => Tools.Processes(),
                        "/windows" => Tools.Windows(),
                        "/services" => await Tools.Services(cfg, ct),
                        var s when s.StartsWith("/app ") => await DesktopApps.Status(s[5..], ct),
                        var s when s.StartsWith("/inspect ") => await Tools.Inspect(int.Parse(s[9..]), ct),
                        _ => throw new InvalidDataException()
                    },
                    { Kind: "Reply" } reply when monitorServer && sendReply is { } send => await send(reply, ct),
                    { Kind: "Research" } query => await Research.Search(query.Content, ct),
                    { Kind: "Discord" } read when DiscordReads.Command("/discord " + read.Content) is string operation => await ReadDiscord(operation, ct),
                    { Kind: "Discord" } target when DiscordChannel.ParseTarget(target.Content) != null =>
                        sendReply is { } write && DiscordChannel.Preview(root, target.Content) == target
                            ? await write(target, ct) : throw new InvalidOperationException(),
                    { Kind: "Discord" } action => await DiscordChannel.Run(root, action, job.Id, ct),
                    _ => throw new InvalidDataException()
                },
                _ when discordRead && command != null => await ReadDiscord(command, ct),
                _ when review => await Tools.Services(cfg, ct),
                _ when watch => await Tools.Ask(cfg, job.Body[8..], memory, [], name, instructions, snapshot, Selected, _ => { }, ct, true),
                _ when job.Body.StartsWith("Reminder · ") => job.Body,
                _ => await Tools.Ask(cfg, job.Body, memory, history, name, instructions, snapshot,
                    Selected, command => suggestion = command, ct, progress: Progress, replyStyle: style, quotedMessage: parent, onRead: reads.Add, reminders: reminders)
            };
            if (command != null && !discordRead && suggestion.StartsWith("/discord "))
            {
                suggestion = "";
                answer = "Did you want me to look something up on Discord?";
            }
            if (suggestion.StartsWith("/discord ") && DiscordReads.Command(suggestion) is string discordQuery)
            {
                suggestion = "";
                discordRead = true;
                answer = await ReadDiscord(discordQuery, ct);
            }
            if (job.Status == "Approved" && (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(answer) ||
                answer.StartsWith("I couldn't find a Wikipedia article") || answer == "Invalid application name.")) status = "Failed";
            if (answer.StartsWith("AWAC unavailable") || answer.StartsWith("Inference is off")) status = "Unavailable";
            if (!outlook && question != null && status == "Completed" && !ct.IsCancellationRequested)
            {
                var summary = await Tools.Explain(question, answer, style, Selected, Progress, ct, parent, history);
                if (summary != "") answer = summary;
            }
        }
        catch (Exception ex) when (parent != "" && job.Status != "Approved" && ex is System.Text.Json.JsonException or InvalidDataException)
        {
            answer = "I couldn’t interpret the response to your reply. What would you like me to do with that message?";
            status = "Failed";
        }
        catch (Exception) { answer = job.Status == "Approved" ? "I couldn't confirm the external request. Check its destination before retrying." : "I couldn't complete the check. Please try again."; status = "Failed"; }
        lock (sync)
        {
            if (db.Find(job.Id)?.Status == "Investigating")
            {
                if (Refresh() != "" && job.Status != "Approved")
                {
                    if (gate is "Gaming" or "Resource pressure" && db.Scalar("select count(*) from receipts where id=$p0 and outcome='Paused'", job.Id) == "2")
                    {
                        db.Move(job, "Resource limit");
                        db.Add("chat", name, "I stopped this request after repeated high resource use. You can retry it when the PC has more headroom.");
                    }
                    else db.Move(job, "Paused");
                }
                else db.Atomic(() =>
                {
                    if (suggestion != "" && !ct.IsCancellationRequested && status == "Completed")
                    {
                        bool quick = DiscordChannel.RequestedPost(job.Body, suggestion) || !suggestion.Contains('\n') && db.Quote(job.Id) == "" && (
                            suggestion.StartsWith("/note ") && System.Text.RegularExpressions.Regex.IsMatch(job.Body, @"(?i)\b(save|create|write|take)\b.*\bnote\b") ||
                            suggestion.StartsWith("/in ") && System.Text.RegularExpressions.Regex.IsMatch(job.Body, @"(?i)\bremind me\b") ||
                            suggestion.StartsWith("/open ") && System.Text.RegularExpressions.Regex.IsMatch(job.Body, @"(?i)^(?:please )?(?:open|launch|start) "));
                        answer = quick ? QuickRequest(suggestion) switch
                        {
                            "Change verified." => $"Done! I saved **{suggestion.Split(' ')[1]}** in Notes.",
                            "Scheduled." => "You got it. I’ll remind you in " + suggestion.Split(' ')[1] + " minutes.",
                            var outcome => outcome
                        } : Propose(suggestion);
                        if (answer == "" && broker.PendingId != "" && !suggestion.Contains('\n') &&
                            (suggestion is "/processes" or "/services" || suggestion.StartsWith("/research ")))
                            db.Run("update entries set digest=$p1 where id=$p0", job.Id, "question-" + broker.PendingId);
                    }
                    if (review && status == "Completed") answer = ReviewServices(answer);
                    if (watch)
                    {
                        string key = "watch-" + job.Digest;
                        var previous = db.Find(key);
                        if (previous != null) db.Remove(previous);
                        db.Add("observation", "Observed", answer, id: key);
                        if (answer == previous?.Body || answer == "QUIET") answer = "";
                    }
                    db.Move(job, status);
                    if (answer != "") db.Add("chat", name, answer, digest:
                        discordRead ? "discord" : outlook ? "inbox" :
                        suggestion != "" && (answer.StartsWith("Review") || answer.StartsWith("**Here’s my plan")) ? "review" : review || watch ? "alert" :
                        job.Body.StartsWith("Reminder · ") ? "reminder" :
                        status == "Completed" && job.Status != "Approved" && suggestion == "" ? "answer" : "",
                        id: outlook ? (job.Digest == "read-Both" ? "read-Both-" : "read-Outlook-") + job.Id :
                            review && answer.StartsWith("I found a change") ? "tip-homelab-" + job.Id : null);
                    if (job.Status == "Approved")
                    {
                        if (db.Scalar("select id from entries where kind='plan' and digest=$p0", job.Id) != "") FollowUp(job.Id, answer);
                        else if (status == "Completed" && Change.Parse(job) is { Kind: "Check" } check) LearnCheck(check.Content);
                    }
                    else if (status == "Completed")
                    {
                        foreach (var read in reads) LearnCheck(read);
                    }
                });
            }
            draft = "";
            acknowledgeAt = 0;
            active = "";
            work?.Dispose();
            work = null;
        }
    }
    public void Dispose() { lock (sync) { StopDiscord(); work?.Cancel(); db.Dispose(); } }
}
