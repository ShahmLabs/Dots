using System.Text.Json;

var root = Path.Combine(Path.GetTempPath(), "Dots-" + Guid.NewGuid());
var cfg = new Settings { Inference = false };
static object Loaded(string name, string parameters, long size = 1) =>
    new { name, size, residency_epoch = 42, details = new { parameter_size = parameters } };
static string? Pick(params object[] models) => Tools.SelectModel(JsonSerializer.SerializeToElement(models));
var small = Loaded("qwen", "4.2B", 3);
var medium = Loaded("gemma", "12B");
Check(Pick(small, medium) == "gemma" && Pick(medium, small, Loaded("new", "27.3B")) == "new", "largest AWAC model regardless of name or order");
Check(Pick(Loaded("tiny", "900M"), small, Loaded("higher", "4.2B", 5)) == "higher", "parameter units and larger weights on ties");
Check(Pick(new { name = "unloaded", details = new { parameter_size = "72B" } }, small) == "qwen" &&
    Pick(Loaded("unknown", "?")) == null, "require AWAC residency and valid parameter count");
var context = new Context(false, false, false, 8192, "", true, false, 5, 0);
var boundary = context with { Cpu = 94, Ram = 97, FreeMB = 2000, FreeVramMiB = 512 };
Check(boundary.Gate(cfg) == "" && (boundary with { Cpu = 95 }).Gate(cfg) == "Resource pressure" &&
    (boundary with { FreeMB = 1999 }).Gate(cfg) == "Resource pressure" &&
    (boundary with { FreeVramMiB = 511 }).Gate(cfg) == "Resource pressure", "CPU and free memory boundaries");
Check(Tools.Health(boundary, cfg).StartsWith("No resource pressure") &&
    Tools.Health(boundary with { FreeVramMiB = 511 }, cfg).StartsWith("Resource pressure is high"), "health conclusion matches the pause threshold");
Check((context with { Gaming = true, Cpu = 94, Ram = 94 }).Gate(cfg) == "" &&
    (context with { Gaming = true, FreeMB = cfg.MinFreeMB - 1 }).Gate(cfg) == "Gaming", "games alone do not pause work, low free memory still does");
Check(DiscordBot.Addressed(DiscordBot.AgentChannel, false, false) && DiscordBot.Addressed(2, false, true) &&
    DiscordBot.Addressed(2, true, false) && !DiscordBot.Addressed(2, false, false) &&
    DiscordBot.PublicReply(1, 2, 3, "answer").Contains("https://discord.com/channels/1/2/3") &&
    DiscordBot.PublicReply(1, DiscordBot.AgentChannel, 3, "answer") == "answer", "agent channel, replies and cross-channel links");
Check(DiscordBot.Accept(1, 2, 1, 2, false) && !DiscordBot.Accept(1, 2, 3, 2, false) && !DiscordBot.Accept(1, 2, 1, 3, false) && !DiscordBot.Accept(1, 2, 1, 2, true), "Discord owner and server boundary");
Check(Tools.Partial("{\"tool\":\"none\",\"answer\":\"hello") == "hello" && Tools.Partial("{\"tool\":\"app\",\"answer\":\"name") == "" && Tools.Partial("{\"answer\":\"/note foo") == "", "only stream answer content");
Agent Start() => new(root, cfg, () => context);
static void Check(bool ok, string label)
{
    if (!ok) { Console.Error.WriteLine("FAIL " + label); Environment.Exit(1); }
    Console.WriteLine("PASS " + label);
}
Check(new[] { "/health", "/windows", "/services", "/processes", "/app Code", "/drive D:" }.All(Tools.IsLocalRead) &&
    !new[] { "/open Code", "/drive D:\\file", "/app X\n/open Y", "/note test hi", "/discord send hi" }.Any(Tools.IsLocalRead),
    "only validated local reads can enter the evidence step");

if (args.Contains("--live-chat"))
{
    var reads = new List<string>();
    async Task<string> Ask(string question, string quote = "", Item[]? history = null)
    {
        reads.Clear();
        var answer = await Tools.Ask(new Settings(), question, "", history ?? [], "Dot", "", context with { Ram = 71 }, _ => { },
            cmd => throw new Exception("Unexpected proposal " + cmd), CancellationToken.None, quotedMessage: quote, onRead: reads.Add);
        Console.WriteLine(question + " => " + answer);
        return answer;
    }
    var volume = await Ask("what about D drive", "O: (ObsidianVault) is a local fixed NTFS volume. 99.5% free. Top level: 2 folders.");
    Check(reads.Any(r => r.StartsWith("/drive D")) && volume.Contains("GiB") && !volume.Contains("CPU") && !volume.Contains("ObsidianVault"), "quoted follow-up switches target");
    var audit = await Ask("audit it", "", [new("1", "You   ", "what is this O drive"), new("2", "Dot", "O: is full.", "answer")]);
    Check(reads.Any(r => r.StartsWith("/drive O")) && audit.Contains("GiB"), "fresh evidence replaces an earlier guess");
    var usage = await Ask("now only RAM usage as a percentage", "", [new("1", "You   ", "how busy is the CPU?"), new("2", "Dot", "5%", "answer")]);
    Check(reads.Contains("/health") && usage.Trim() == "71%", "new metric and exact output format");
    var rewrite = await Ask("make that uppercase, only the result", "summer rain");
    Check(reads.Count == 0 && rewrite.Trim() == "SUMMER RAIN", "transform a quoted reply without running a check");
    var checks = await Ask("Check the CPU percentage and whether Dots.Host is running. Give me both in one line.");
    Check(reads.Contains("/health") && reads.Contains("/app Dots.Host") &&
        checks.Contains("5%") && checks.Contains("running", StringComparison.OrdinalIgnoreCase) && !checks.Contains("not running", StringComparison.OrdinalIgnoreCase) && !checks.Contains('\n'), "combine multiple reads");
    string proposal = "";
    var reminderAnswer = await Tools.Ask(new Settings(), "Remind me in 12 minutes to call Sam", "", [], "Dot", "", context, _ => { },
        command => proposal = command, CancellationToken.None);
    Console.WriteLine(reminderAnswer + " " + proposal);
    Check(proposal.StartsWith("/in 12 ") && proposal.Contains("Sam"), "action routed to proposal without executing");
    proposal = "";
    var tomorrow = DateTime.Today.AddDays(1);
    var correction = await Tools.Ask(new Settings(), "Move it to 6:30 pm tomorrow and add another at 6:15 pm tomorrow for my English listening exam",
        "", [new("1", "Dot", "Move your call with Sam?")], "Dot", "", context, _ => { }, command => proposal = command, default,
        reminders: [new("ABCDEF0123456789", $"{tomorrow:yyyy-MM-dd}T15:00", "Call Sam")]);
    Console.WriteLine(correction + " " + proposal);
    Check(proposal.Contains($"/move ABCDEF0123456789 {tomorrow:yyyy-MM-dd}T18:30 reminder Call Sam") &&
        proposal.Contains($"/at {tomorrow:yyyy-MM-dd}T18:15 reminder "), "resolve a correction and second clock reminder");
    using (var agent = new Agent(root, new Settings { Proactive = false }, () => context))
    {
        var queries = new List<string>();
        agent.RegisterReader(default, (command, _, _, _) => { queries.Add(command); return Task.FromResult("read complete"); });
        var chat = new DiscordConversation("discord:test", "", (_, _) => Task.FromResult<Item[]>([
            new("1", "Dots", "Did the application restart successfully?")]));
        int acknowledgements = 0;
        var reply = await agent.DiscordReply("Im developing something so you can ignore .NET failures as normal", false, default,
            conversation: chat, acknowledge: _ => { acknowledgements++; return Task.CompletedTask; });
        Console.WriteLine(reply);
        Check(queries.Count == 0 && acknowledgements == 0 && reply != null && reply.Contains(".NET"), "context updates stay conversational");
        Check(!await Tools.RequestsDiscordRead("I already looked at the images in #ops yesterday", "", default) &&
            !await Tools.RequestsDiscordRead("What does this error mean?", "Dots: disk quota exceeded", default),
            "past activity and explanations do not trigger searches");
        await agent.DiscordReply("can you check for failures in #ops?", false, default, conversation: chat);
        await agent.DiscordReply("anything new?", false, default, conversation: chat);
        Check(queries.SequenceEqual(["alerts #ops", "catchup"]), "real requests still reach scoped Discord reads");
        var followUp = await agent.DiscordReply("Do the same for the other one we discussed", false, default,
            conversation: chat with { Quote = "Dots: I summarized #ops. The other channel is #news." });
        Console.WriteLine(followUp + " " + queries.Last());
        Check(followUp == "read complete" && queries.Last().Contains("#news"), "resolve an implicit Discord read from a quote");
    }
    Directory.Delete(root, true);
    return;
}
string path = Path.Combine(root, "Notes", "meeting.txt");
string dbFile = Path.Combine(root, "dots.db");
string backup = "", created = "";
using (var a = Start())
{
    State Call(string op = "state", string text = "", string id = "", string digest = "") => a.Handle(new(op, text, id, "", digest), true);
    State Send(string text) => Call("send", text);
    State Decide(Item item, string op = "approve") => Call(op, "", item.Id, item.Digest);
    Check(Send("/note ../escape foo").Approvals.Length == 0 && Send("/skill unsafe /delete").Approvals.Length == 0, "path and skill boundary");
    Check(Send("/remember password=hunter2").Memory.Length == 0, "sensitive input refused");
    Item PendingNote(string text)
    {
        using var store = new Store(dbFile);
        new Broker(store, root, () => true, _ => "").Propose("Note", text);
        return Call().Approvals.Single();
    }
    var proposal = PendingNote("meeting draft");
    Check(Decide(proposal, "deny").Approvals.Length == 0 && !File.Exists(path), "denial");
    Check(Decide(proposal).Approvals.Length == 0 && !File.Exists(path), "replay after denial");
    proposal = PendingNote("meeting approved");
    Check(Decide(proposal with { Digest = "tampered" }).Approvals.Length == 1 && !File.Exists(path), "wrong digest");
    context = context with { Locked = true };
    Check(Decide(proposal).Status == "Locked" && !File.Exists(path), "lock blocks execution");
    context = context with { Locked = false, Gaming = true };
    Check(a.Allowed && Call().Status == "Awaiting approval", "light gaming allows work and Discord");
    context = context with { Gaming = false };
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, "user");
    Check(Decide(proposal).Approvals.Length == 0 && File.ReadAllText(path) == "user", "changed target preserved");
    File.Delete(path);
    proposal = PendingNote("meeting approved");
    created = proposal.Id;
    var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => Decide(proposal))));
    Check(results.Count(x => x.Notice == "Change verified.") == 1 && File.ReadAllText(path) == "approved", "concurrent approval executes once");
    var undo = Send("/undo " + proposal.Id).Approvals.Single();
    Check(Decide(undo).Notice == "Change verified." && !File.Exists(path), "approved archive rollback");
    var skill = Send("/skill daily /health").Approvals.Single();
    Decide(skill, "deny");
    Check(!Directory.Exists(Path.Combine(root, "Skills")), "rejected skill stays inactive");
    Decide(Send("/skill daily /health").Approvals.Single());
    Check(Tools.NeedsAcknowledgment("Can you investigate the Kuma alerts?") &&
        !Tools.NeedsAcknowledgment("no its ok, imma leave it to AWAC and HomeLab") &&
        !Tools.NeedsAcknowledgment("Explain this in one sentence"), "reserve acknowledgments for longer requests");
    var queued = Send("Hello");
    Check(queued.Accepted && queued.Chat[^1].Receipt == "Received" && Call("state", id: queued.Version).Unchanged, "persisted delivery and unchanged poll");
    var duplicate = Send("Hello");
    Check(duplicate.Notice == "Already queued." && duplicate.Chat.Last().Id == queued.Chat.Last().Id, "duplicate sends do not repeat the message");
    a.Tick();
    for (int i = 0; i < 100 && Call().Status == "Investigating"; i++) await Task.Delay(25);
    Check(Send("/run daily").Approvals.Length == 0, "read-only skills run directly");
    a.Tick();
    for (int i = 0; i < 100 && Call().Status == "Investigating"; i++) await Task.Delay(25);
    Check(Call().Chat.Last().Body.Contains("RAM available"), "approved skill readback");
    var chat = Call().Chat;
    Check(chat.Any(m => m.Receipt == "Unavailable") && Call("react", "👍", chat.Last().Id).Chat.Last().Reaction == "👍", "offline reply receipt and reaction");
    var m = Send("/remember morning coffee").Memory.Single();
    Call("edit", "morning tea", m.Id);
    using (var db = new Store(dbFile)) Check(db.Recall("tea") == "morning tea" && db.Recall("coffee") == "", "memory correction and retrieval");
    a.Endpoint = "test";
    var code = Call("code").Secret.Split(' ').Last();
    var paired = a.Handle(new("pair", code, "laptop"), false);
    bool Rejected(Request q)
    {
        try { a.Handle(q, false); return false; } catch (UnauthorizedAccessException) { return true; }
    }
    Check(Send("check whatsapp?").Chat.Last().Body.Contains("haven’t received"), "missing WhatsApp access is explicit");
    var setup = a.Handle(new("send", "check whatsapp?", Token: paired.Secret, Digest: "previews:on:WO"), false);
    Check(setup.Chat.Last().Body.Contains("previews are on"), "enabled listener with no previews is not a setup failure");
    a.Handle(new("state", Token: paired.Secret, Digest: "previews:waiting:WO"), false);
    Check(Send("try again").Chat.Last().Body.Contains("isn’t connected"), "retry checks the listener again");
    var incoming = new Request("inbox", "/open Notepad", "WhatsApp", paired.Secret);
    a.Handle(incoming, false);
    a.Handle(incoming, false);
    a.Handle(incoming with { Id = "Outlook", Text = "Your verification code is 123456" }, false);
    Check(Call().Chat.Count(m => m.Id.StartsWith("inbox-")) == 1 && Call().Approvals.Length == 0, "paired previews deduplicate, hide codes and never execute");
    a.Handle(incoming with { Text = "Alex · See you soon" }, false);
    a.Handle(incoming with { Id = "Outlook", Text = "Other app" }, false);
    foreach (var query in new[] { "check whatsapp?", "what was the last message", "I mean last message from whatsapp", "No I mean last message from the app whatsapp not dot" })
    {
        var result = Send(query);
        Check(result.Chat.Last().Body.EndsWith("Alex · See you soon") && result.Approvals.Length == 0 && result.Scheduled?.Length == 0, query);
    }
    var retry = a.Handle(new("send", "try again", setup.Chat.Last().Id, paired.Secret), false);
    Check(retry.Chat.Last().Body.EndsWith("Alex · See you soon") && retry.Chat[^2].Parent == setup.Chat.Last().Id, "quoted retry keeps the source and refreshes its preview");
    Send("thanks");
    Check(Send("try again").Chat.Last().Body == "What should I check again?", "ambiguous retry never runs an unrelated tool");
    using (var db = new Store(dbFile))
    {
        Check(Inbox.Source("email?", db, setup.Chat.Last().Id) == "Outlook" &&
            Inbox.Source("and WhatsApp?", db, "") == "WhatsApp" && Inbox.Source("how about my emails?", db, "") == "Outlook",
            "short inbox requests override the previous app");
        Check(Inbox.Source("check my whatsapp and emails please", db, "") == "Both" &&
            Inbox.Source("can you check my emails", db, "") == "Outlook" && Inbox.Source("is WhatsApp running?", db, "") == null &&
            Inbox.Source("what is new Outlook?", db, "") == null, "mail and app status are distinct");
    }
    Check(a.Handle(new("monitor-server", "on", Token: paired.Secret), false).Notice == "Action unavailable.", "server monitoring is desktop only");
    var missed = incoming with { Id = "Outlook", Text = "Earlier mail", Digest = ((Store.Now - 60) * 1000).ToString() };
    a.Handle(missed, false);
    a.Handle(missed, false);
    var mail = Send("email?");
    Check(mail.Chat.Last().Body.EndsWith("Other app") && mail.Chat[^2].Receipt == "Responded" && mail.Approvals.Length == 0,
        "email reads the latest phone preview immediately even after delayed delivery");
    var combined = Send("check my phone’s outlook and whatsapp").Chat.Last().Body;
    Check(combined.Contains("Alex · See you soon") && combined.Contains("Other app"), "combined phone check reads both apps");
    var recent = Send("/outlook").Chat.Last().Body;
    Check(recent.Contains("Earlier mail") && recent.IndexOf("Earlier mail") == recent.LastIndexOf("Earlier mail") &&
        recent.IndexOf("Other app") < recent.IndexOf("Earlier mail"), "Outlook lists synced phone previews once in notification order");
    Check(Rejected(new("pair", code, "copy")) && Rejected(new("state")), "one-time pairing and unauthorized access");
    Check(a.Handle(new("state", Token: paired.Secret), false).Memory.Length == 1, "paired client synchronized");
    var synced = a.Handle(new("state", Token: paired.Secret), false).Chat;
    Check(synced.SequenceEqual(Call().Chat) && synced.Length > 1 &&
        a.Handle(new("history", Id: synced[^1].Id, Token: paired.Secret), false).Chat.Last().Id == synced[^2].Id &&
        Rejected(new("history", Id: synced[^1].Id)), "paired history is shared, authenticated and excludes the cursor");
    var reference = synced[^1];
    var response = a.Handle(new("send", "thanks!", reference.Id, paired.Secret), false);
    Check(response.Chat[^2].Receipt == "Responded" && response.Chat[^2].Quote.Length > 0 &&
        response.Chat[^1].Body.StartsWith("Anytime") && Tools.Thanks("thanks, check Discord") == null, "short gratitude reply keeps its reference without inference");
    var messageId = response.Chat[^1].Id;
    Item Vote(string symbol) => a.Handle(new("react", symbol, messageId, paired.Secret), false).Chat.Single(m => m.Id == messageId);
    Check(Vote("👍").Reaction == "👍" && Call().Chat.Single(m => m.Id == messageId).Reaction == "👍" &&
        Vote("😂").Reaction == "😂" && Vote("😂").Reaction == "", "paired reactions add, replace and toggle across clients");
    var botFile = Path.Combine(root, "discord.key");
    const string ids = "123456789012345678 123456789012345678 123456789012345678";
    Check(Call("discord-connect", "invalid", ids).Notice.StartsWith("Check") && !File.Exists(botFile), "reject invalid bot setup before saving");
    var protectedValue = Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
        System.Text.Encoding.UTF8.GetBytes("local-fixture-only-00000"), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
    Check(a.Handle(new("discord-connect", protectedValue, ids, paired.Secret), false).Notice == "Action unavailable." &&
        !File.Exists(botFile), "a paired device cannot connect a bot");
    Check(!DiscordChannel.Configure(botFile, new("discord-connect", protectedValue, "0 0 0")) &&
        DiscordChannel.Configure(botFile, new("discord-connect", protectedValue, "0 123456789012345678 0")) &&
        File.ReadAllLines(botFile)[0] == "123456789012345678", "derive server and personal owner only when a channel is supplied");
    Call("discord-disconnect");
    Check(DiscordChannel.Configure(botFile, new("discord-connect", protectedValue, ids)) &&
        File.ReadAllLines(botFile).SequenceEqual(new[] { ids.Split(' ')[1], protectedValue, ids.Split(' ')[0], ids.Split(' ')[2] }), "protected Discord binding and channel order");
    Check(a.Handle(new("discord-disconnect", Token: paired.Secret), false).Notice == "Action unavailable." &&
        Call("discord-connect", protectedValue, ids).Notice.StartsWith("Disconnect") && File.Exists(botFile), "reject remote disconnect and silent replacement");
    Check(Call("discord-disconnect").DiscordStatus == "Not connected" && !File.Exists(botFile), "local disconnect forgets the binding");
    using (var busy = new Agent(Path.Combine(root, "busy"), cfg, () => context))
    {
        State Local(string op, string text = "", string id = "", string digest = "") => busy.Handle(new(op, text, id, "", digest), true);
        var note = Local("send", "/plan /note busy draft\n/remember busy").Approvals.Single();
        context = context with { Gaming = true, FreeVramMiB = 511 };
        Check(Local("approve", "", note.Id, note.Digest).Status == "Gaming" && !File.Exists(Path.Combine(root, "busy", "Notes", "busy.txt")), "gaming under VRAM pressure blocks execution");
        busy.Endpoint = "127.0.0.1 " + new string('A', 64);
        Check(Local("code").Secret.Length > 0 && Local("react", "😂", Local("state").Chat.Last().Id).Chat.Last().Reaction == "😂",
            "pairing and reaction UI still work under load");
        var blocked = Local("send", "Check my PC");
        Check(!blocked.Accepted && blocked.Chat.All(m => !m.Mine), "busy gaming rejects a send without claiming receipt");
        Check(Local("discord-connect", protectedValue, "0 123456789012345678 0").DiscordStatus.StartsWith("Saved") &&
            Local("discord-disconnect").DiscordStatus == "Not connected", "bot setup waits for resource pressure to clear");
        context = context with { FreeVramMiB = 512 };
        busy.Tick();
        Check(Local("state").Status == "Resource pressure", "gaming status clears during the short recovery period");
        await Task.Delay(5000);
        Check(busy.Allowed, "work resumes without closing the game");
        context = context with { Gaming = false };
    }
    Call("revoke", id: Call().Devices.Single().Id);
    Check(Rejected(new("state", Token: paired.Secret)), "revocation");
    var expired = PendingNote("expired x");
    using (var db = new Store(dbFile)) db.Run("update entries set due=0 where id=$p0", expired.Id);
    Check(Decide(expired).Tasks.Any(t => t.Title.StartsWith("Expired")), "expiration");
    Send("/health");
    Call("stop");
    Check(Call().Status == "Stopped" && Call().Tasks.First().Title.StartsWith("Cancelled"), "emergency stop");
    Call("resume");
    Call("pause");
    Check(Send("/health").Status == "Paused" && Call("cancel", id: "pause").Status == "Paused", "pause persists until explicit resume");
    Call("resume");
    Call("profile", "Use short replies", "Birch");
    Decide(Send("/every 10 /health").Approvals.Single());
    Send("/in 5 coffee");
    Check(Call().Scheduled?.Length == 2, "one-time and recurring schedules");
    using (var db = new Store(dbFile))
    {
        var broker = new Broker(db, root, () => true, _ => throw new Exception("Unexpected execution"));
        broker.Suggest("/delete all");
        broker.Suggest("/every 5 /run script");
        Check(Call().Approvals.Length == 0, "untrusted commands cannot run or schedule arbitrary tools");
        broker.Suggest("/in 15 bring keys");
        Check(Call().Scheduled?.Length == 2, "model suggestion is pending only");
        Check(Decide(Call().Approvals.Single()).Scheduled?.Length == 3, "approved model reminder");
        broker.Suggest("/remember hello");
        Check(Decide(Call().Approvals.Single(), "deny").Memory.Length == 1, "denied model memory");
    }
    var reminder = Call().Scheduled!.Single(t => t.Body.Contains("coffee"));
    using (var db = new Store(dbFile)) db.Run("update entries set due=$p1 where id=$p0", reminder.Id, Store.Now);
    a.Tick();
    for (int i = 0; i < 100 && Call().Status == "Investigating"; i++) await Task.Delay(25);
    Check(Call().Chat.Last() is { Digest: "reminder", Body: "Reminder · coffee" }, "due reminder uses its own notification channel");
    var timer = Call().Scheduled!.Single(t => t.Title.StartsWith("Every"));
    using (var db = new Store(dbFile)) db.Run("update entries set due=$p1 where id=$p0", timer.Id, Store.Now);
    a.Tick();
    Check(Call().Approvals.Length == 0 && Call().Tasks.Any(t => t.Title.StartsWith("Approved")), "scheduled reads run without another approval");
    Check(Call("toggle", id: timer.Id).Scheduled!.Any(t => t.Title.StartsWith("Paused")), "pause an individual recurring check");
    Check(Tools.Findings("WUD:4302 · HTTP 200\napp - Up 4 days (healthy)") == "", "healthy checks remain silent");
    Check(Tools.Findings("app - Up 2 hours (unhealthy)") == Tools.Findings("app - Up 3 hours (unhealthy)") && Tools.Findings("app - Up 3 hours (unhealthy)") != "", "ignore uptime changes in alerts");
    Check(Send("/research Saturn").Approvals.Length == 0, "research runs directly");
    File.WriteAllLines(Path.Combine(root, "discord.key"), [DiscordBot.AgentChannel.ToString(), "fixture"]);
    int ApprovedPosts() => Call().Tasks.Count(t => t.Title.StartsWith("Approved") && t.Body.Contains("Discord"));
    int beforePosts = ApprovedPosts();
    Check(Send("/discord send Hello").Approvals.Length == 0 && ApprovedPosts() == beforePosts + 1,
        "requested Discord message queues without review");
    var post = DiscordChannel.Preview(root, "send Hello");
    File.WriteAllLines(Path.Combine(root, "discord.key"), ["123456789012345678", "fixture"]);
    Check(post != null && DiscordChannel.Preview(root, post.Content) != post, "changed Discord destination invalidates queued post");
    File.WriteAllLines(Path.Combine(root, "discord.key"), [DiscordBot.AgentChannel.ToString(), "fixture", "123456789012345678", "123456789012345678"]);
    Check(Send("/discord poll Incomplete|One").Approvals.Length == 0 && ApprovedPosts() == beforePosts + 1, "reject incomplete Discord polls");
    Check(Send("/discord poll Ready?|Yes|No").Approvals.Length == 0 && ApprovedPosts() == beforePosts + 2, "requested polls queue directly");
    const string sourceLink = "https://discord.com/channels/123456789012345678/123456789012345678/123456789012345678";
    var requested = await a.DiscordReply("!dots reply " + sourceLink + " Thanks", false, default);
    Check(requested == "Queued for #agent." && Call().Approvals.Length == 0 && ApprovedPosts() == beforePosts + 3,
        "owner-requested replies queue in #agent without review");
    Check(DiscordChannel.RequestedPost("Please send this to Discord", "/discord send Hello") &&
        !DiscordChannel.RequestedPost("Explain this Discord message", "/discord send Hello") &&
        !DiscordChannel.RequestedPost("Send this to Discord", "/discord delete 123") &&
        Decide(Send("/discord react 123456789012345678 👍").Approvals.Single(), "deny").Approvals.Length == 0,
        "only explicit posting requests skip review");
    Check((await a.DiscordReply("!dots delete 123456789012345678", true, default))?.Contains("read-only") == true &&
        Call().Approvals.Length == 0 && DiscordChannel.Preview(root, "edit " + sourceLink + " Hi") == null &&
        DiscordChannel.Preview(root, "reply " + sourceLink.Replace("123456789012345678", "123456789012345678") + " Hi") == null &&
        DiscordChannel.Preview(root, "react 123456789012345678 👍") != null,
        "private requests stay read-only and changes stay inside #agent on the configured server");
    var newCode = Call("code").Secret.Split(' ').Last();
    a.Handle(new("pair", newCode, "test"), false);
    PendingNote("pending approval");
    Call("backup");
    backup = Directory.GetFiles(root, "backup-*.db").Single();
    using var store = new Store(dbFile);
    store.Run("update entries set status='Executing' where id=$p0", proposal.Id);
}
using (var a = Start())
{
    var state = a.Handle(new("state"), true);
    var paused = state.Scheduled!.Single(t => t.Title.StartsWith("Paused"));
    Check(a.Handle(new("toggle", Id: paused.Id), true).Scheduled!.Any(t => t.Title.StartsWith("Every")), "schedule pause survives restart and resumes");
    Check(!File.Exists(path) && state.Tasks.Single(t => t.Id == created).Title.StartsWith("Failed"), "restart reconciles missing target without replay");
    Check(a.Handle(new("forget", Id: state.Memory.Single().Id), true).Memory.Length == 0, "memory deletion");
}
File.Copy(backup, dbFile, true);
using (var a = Start())
{
    var state = a.Handle(new("state"), true);
    Check(state.Scheduled?.Length == 0 && state.Devices.Length == 0 && state.Name == "Birch", "restore invalidates devices and timers, keeps profile");
    Check(state.Memory.Single().Body == "morning tea" && state.Approvals.Length == 0 && state.Tasks.Length > 0, "backup restore");
}
var plannerRoot = Path.Combine(root, "planner");
var plannerSettings = new Settings { Inference = false, Proactive = false };
Agent Planner() => new(plannerRoot, plannerSettings, () => context with { App = "Editor" });
Item pending;
using (var agent = Planner())
{
    State SendPlan(string command) => agent.Handle(new("send", "/plan " + command), true);
    Check(SendPlan("/health\n/delete files").Approvals.Length == 0, "reject unsupported steps before starting a plan");
    var plan = SendPlan("/health\n/note snapshot {result}\n/in 20 reminder Review snapshot");
    pending = plan.Approvals.Single();
    agent.Tick();
    Check(pending.Title.Contains("3 steps") && pending.Body.Contains("snapshot") && pending.Body.Contains("Review snapshot") && agent.Handle(new("state"), true).Tasks.Length == 0, "planning runs nothing before approval");
}
using (var agent = Planner())
{
    State State() => agent.Handle(new("state"), true);
    State Decide(Item item, string op = "approve") => agent.Handle(new(op, Id: item.Id, Digest: item.Digest), true);
    Decide(pending);
    agent.Tick();
    for (int i = 0; i < 100 && State().Status == "Investigating"; i++) await Task.Delay(25);
    var snapshot = Path.Combine(plannerRoot, "Notes", "snapshot.txt");
    Check(File.ReadAllText(snapshot).Contains("RAM available") && State().Scheduled!.Length == 1 &&
        State().Approvals.Length == 0 && State().Chat.Last().Body.Contains("All done"), "one approval carries results through the full plan after restart");
    var pair = agent.Handle(new("send", "/plan /remember prefers tea\n/in 10 reminder Tea"), true);
    Check(Decide(pair.Approvals.Single(), "deny").Chat.Last().Body.Contains("stopped") && State().Memory.Length == 0, "denial prevents the whole plan");
    pair = agent.Handle(new("send", "/plan /remember prefers tea\n/in 10 reminder Tea"), true);
    Check(Decide(pair.Approvals.Single()).Chat.Last().Body.Contains("All done") && State().Scheduled!.Length == 2, "verified completion follows up in chat");
    var tea = State().Scheduled!.Single(t => t.Body.EndsWith("Tea"));
    var day = DateTime.Today.AddDays(1);
    var move = $"/move {tea.Id} {day:yyyy-MM-dd}T18:30 reminder Tea";
    var early = $"/at {day:yyyy-MM-dd}T18:15 reminder English listening exam";
    Check(agent.Handle(new("send", $"/plan {move}\n/at 2000-01-01T10:00 reminder Old"), true).Approvals.Length == 0,
        "reject elapsed clock times before moving anything");
    var timed = agent.Handle(new("send", $"/plan {move}\n{early}"), true).Approvals.Single();
    Check(timed.Body.Contains("18:30") && timed.Body.Contains("18:15") && State().Scheduled!.Length == 2, "preview both clock times");
    var scheduled = Decide(timed).Scheduled!;
    using (var timers = new Store(Path.Combine(plannerRoot, "dots.db")))
        Check(scheduled.Length == 3 && timers.Find(tea.Id)!.Due == new DateTimeOffset(day.AddHours(18.5)).ToUnixTimeSeconds() &&
            timers.Find(scheduled.Single(t => t.Body.EndsWith("exam")).Id)!.Due == new DateTimeOffset(day.AddHours(18.25)).ToUnixTimeSeconds(),
            "move in place and add a second reminder at exact local times");
    var expiring = agent.Handle(new("send", "/plan /health\n/remember stale"), true).Approvals.Single();
    using var store = new Store(Path.Combine(plannerRoot, "dots.db"));
    store.Run("update entries set due=0 where id=$p0", expiring.Id);
    agent.Tick();
    Check(State().Approvals.Length == 0 && State().Chat.Last().Body.Contains("Expired"), "expired plans do not continue");
    var slot = Store.Hash("Editor:" + DateTime.Now.Hour);
    store.Add("sample", "Observed", "Editor", digest: slot, id: slot + DateTime.Today.AddDays(-2).ToString("yyyyMMdd"));
    store.Add("sample", "Observed", "Editor", digest: slot, id: slot + DateTime.Today.AddDays(-1).ToString("yyyyMMdd"));
    agent.Handle(new("observe", "on"), true);
    agent.Tick();
    Check(State().ObserveApps && State().Approvals.Length == 0 && State().Memory.Length == 1 &&
        store.Scalar("select count(*) from entries where kind='sample'") == "2", "app usage creates no new samples or reminder plans");
    agent.Handle(new("observe", "off"), true);
    Check(!State().ObserveApps && store.Scalar("select count(*) from entries where kind='sample'") == "0", "disabling observation clears samples");
}
using (var learner = Planner())
using (var store = new Store(Path.Combine(plannerRoot, "dots.db")))
{
    const string scope = "discord:test", fact = "AWAC is my local model gateway";
    const string uncertain = "I may have forgotten maintenance mode";
    learner.LearnDiscordFact(scope, uncertain, uncertain);
    learner.LearnDiscordFact(scope, "I was running models", fact);
    Check(store.Rows("digest=$p0", scope).Length == 0, "skip uncertain and invented Discord memories");
    learner.LearnDiscordFact(scope, fact + ".", fact);
    learner.LearnDiscordFact(scope, fact, fact);
    var learned = store.Rows("digest=$p0", scope).Single();
    Check(store.Recall("AWAC tea", scope) == fact && store.Recall("AWAC", "discord:other") == "",
        "Discord recall excludes private facts, duplicates and other bindings");
    learner.Handle(new("edit", "AWAC private correction", Id: learned.Id), true);
    Check(store.Recall("AWAC", scope) == "" && store.Recall("AWAC").Contains("private correction"),
        "private edits stay out of public recall");
    learner.Handle(new("forget", Id: store.Rows("kind='memory'").Single(e => e.Body == "AWAC private correction").Id), true);
}
const string scan = "**Windows Alerts | Critical Event Monitor**\nLog: Application Alerted events: 0 Routine suppressed: 0 Critical events: 0";
const string failure = "Event ID: 1026 Source: .NET Runtime Level: Error\nThe process was terminated due to an unhandled exception.";
const string upCard = "Kuma | Up | Shop API\nWent Offline: yesterday\nError: HTTP 502";
const string downCard = "Kuma | Down | Shop API\nError: Request failed with status code 502";
Check(DiscordBot.Classify(upCard) == ("Shop API", false, true) && DiscordBot.Draft(upCard) == "" &&
    !DiscordBot.Incident("✅ Your service Shop API is back up! ✅\nWent Offline: yesterday") &&
    !DiscordBot.Incident("Backup | SUCCESS\nPrevious failure: yesterday") &&
    !DiscordBot.Incident("Kuma | WARNING | Shop API\nTimeout") &&
    DiscordBot.Incident("Kuma | Down | Shop API") &&
    DiscordBot.Draft("Kuma | Down | https://private.example\nError: ECONNREFUSED").Contains("connection refused") &&
    !DiscordBot.Draft("Kuma | Down | https://private.example").Contains("private"),
    "monitor status takes precedence over historical errors and replies omit URLs");
Check(DiscordReads.PublicDetail(scan + " " + failure, true, false) == "Windows event 1026 · .NET Runtime · Error · No critical events reported" &&
    DiscordReads.PublicDetail(scan.Replace("Critical events: 0", "Critical events: 2") + " " + failure, true, false).EndsWith("Critical events reported"),
    "Windows summaries separate event IDs and critical counts without exposing event text");
Check(!DiscordBot.Incident(scan) && DiscordBot.Incident(scan.Replace("Critical events: 0", "Critical events: 1")) &&
    DiscordBot.Incident(failure) && DiscordBot.Incident(scan + "\n" + failure) &&
    DiscordBot.Draft(failure).Contains("restart") && !DiscordBot.Incident("Resolved: " + failure),
    "ignore Windows monitor headings but recognize application failures and recovery");
Check(!DiscordBot.Incident("Critical events: 0, errors: 0") && DiscordBot.Incident("Critical events: 0, backup failed") &&
    DiscordBot.Draft("Backup failed").Contains("last successful backup"), "distinguish routine counts and actual failures");
Check(DiscordBot.Incident("The API is down") && DiscordBot.Incident("الخادم مش شغال") &&
    !DiscordBot.Incident("Outage resolved") && !DiscordBot.Incident("hello") &&
    !DiscordBot.Incident("password reset failed"), "incident matching excludes secrets and recovery notices");
using (var agent = Planner())
{
    var countBefore = agent.Handle(new("state"), true).Chat.Length;
    Check((await agent.DiscordReply("help", true, default))?.Contains("one-time") == true &&
        agent.Handle(new("state"), true).Chat.Length == countBefore, "private slash answers stay out of chat");
    agent.RegisterReader(default, (command, _, linksOnly, questionId) =>
        Task.FromResult($"{command}|{linksOnly}" + (questionId == 0 ? "" : $"|skip:{questionId}")));
    Check(await agent.DiscordReply("anything new?", false, default, 42) == "catchup|True|skip:42" &&
        await agent.DiscordReply("what’s new in #ops?", true, default) == "catchup #ops|False" &&
        DiscordReads.Command("what did I miss in the last 2 hours?", true) == "catchup 120" &&
        DiscordReads.Command("anything new in #ops in the last 15 minutes?", true) == "catchup #ops 15" &&
        DiscordReads.Command("alerts in the last hour", true) == "timed-alerts 60" &&
        DiscordReads.Command("any updates today?", true) == "history-summary today" &&
        DiscordReads.Command("anything new?") == null && DiscordReads.Command("any updates on my laptop?", true) == null,
        "Discord catch-ups use live reads and pass the triggering message ID without hijacking unrelated questions");
    Check(DiscordBot.Classify("Kuma | Down | Ollama | API Availability\nError 502").Monitor ==
            DiscordBot.Classify("Kuma | Up | Ollama | API Availability\nRecovery").Monitor &&
        DiscordBot.Classify("Kuma | Up | Ollama").Monitor != DiscordBot.Classify("Kuma | Up | Discord").Monitor &&
        DiscordReads.IsRecap("Nothing new since 01:20.") && !DiscordReads.IsRecap("**Updates since 01:20**\nPartial scan"),
        "compare complete monitor names and ignore incomplete catch-up checkpoints");
    const string screenshot = "can you check <#123456789012345678> and summarise?";
    Check(DiscordBot.Contextualize("check this channel", 123456789012345678) == "check <#123456789012345678>" &&
        DiscordReads.Command("summarise my emails", true) == null, "scope local channel reads without hijacking other apps");
    var chat = new DiscordConversation("discord:test", "Dots: check #other", (_, _) => throw new InvalidOperationException());
    int confirmations = 0;
    Task Confirm(string text) { confirmations++; return Task.CompletedTask; }
    Check(await agent.DiscordReply(screenshot, false, default) == "summary #123456789012345678|True" &&
        await agent.DiscordReply(screenshot, false, default, conversation: chat, acknowledge: Confirm) == "summary #123456789012345678|True" &&
        await agent.DiscordReply("summarize #system-alerts", true, default, acknowledge: Confirm) == "summary #system-alerts|False" &&
        await agent.DiscordReply("thanks", false, default, acknowledge: Confirm) == Tools.Thanks("thanks") && confirmations == 1,
        "channel mentions, reply context and private summaries route to Discord before the model");
    Check(await agent.DiscordReply("/discord preview " + screenshot, true, default) == "summary #123456789012345678|True" &&
        DiscordReads.Command("/discord preview send hello") == null && DiscordReads.Command("/discord coverage") == "coverage",
        "private previews use public formatting and accept reads only");
    const string messageUrl = "https://discord.com/channels/123456789012345678/123456789012345678/123456789012345678";
    Check(await agent.DiscordReply("<#123456789012345678> summarise the last message?", false, default, 42) ==
            "latest-summary #123456789012345678|True|skip:42" &&
        DiscordReads.Command("summarize the newest post in #wud-alerts", true) == "latest-summary #wud-alerts" &&
        DiscordReads.Command(DiscordBot.Contextualize("read the latest message", 123456789012345678), true) == "latest #123456789012345678" &&
        DiscordReads.Command("summarize the last message in #ops yesterday", true) == "history-latest-summary #ops yesterday" &&
        DiscordReads.Command("summarise " + messageUrl, true) == "summarize-message 123456789012345678/123456789012345678/123456789012345678" &&
        DiscordReads.Command("post the last message in #ops", true) == null &&
        DiscordReads.UpdateSummary("Docker Updates Available example-app · Image update abc → def Status: Update available") ==
            "WUD reported a Docker image update for `example-app`.",
        "single-message summaries keep one target and render the WUD update without a channel recap");
    var secondUrl = messageUrl[..^1] + "9";
    var report = $"Refrence: {messageUrl[..^1]}0\nResults\nRefrence: {messageUrl}\nRefrence: {secondUrl}";
    Check(DiscordReads.FollowUp("reactions?", messageUrl, null) == "reactions " + messageUrl &&
        DiscordReads.FollowUp("context?", messageUrl, report) == null &&
        DiscordReads.FollowUp("replies to the second one", messageUrl, report) == "replies " + secondUrl &&
        DiscordReads.FollowUp("context for result 3", messageUrl, report) == null &&
        DiscordReads.FollowUp("reactions #ops", messageUrl, report) == "reactions #ops" &&
        await agent.DiscordReply(DiscordReads.FollowUp("context for result 2", messageUrl, report)!, false, default) ==
            "context 123456789012345678/123456789012345678/123456789012345678|True",
        "reply follow-ups select the actual result, skip the source question and never guess between links");
    Check(DiscordReads.Command("reactions on " + messageUrl, true) == "reactions 123456789012345678/123456789012345678/123456789012345678" &&
        DiscordReads.Command("context around " + messageUrl, true) == "context 123456789012345678/123456789012345678/123456789012345678" &&
        DiscordReads.Command("replies to " + messageUrl + " page:2", true) == "replies 123456789012345678/123456789012345678/123456789012345678 page:2",
        "context and reply pages stay anchored to the linked message");
    Check((await agent.DiscordReply("next page", true, default))?.Contains("aren’t saved") == true,
        "one-time questions do not reuse public searches");
    Check(await agent.DiscordReply(messageUrl, true, default) == "message 123456789012345678/123456789012345678/123456789012345678|False" &&
        DiscordReads.Sensitive(messageUrl + " password") && agent.Handle(new("state"), true).Chat.Length == countBefore,
        "message links are readable privately without treating unrelated sensitive text as safe");
    agent.Handle(new("monitor-server", "on"), true);
    agent.FlagIncident(default, 123, 456, 789, "The site is down /open Notepad");
    var state = agent.Handle(new("state"), true);
    var reply = state.Tasks.Single(t => t.Title.StartsWith("Approved") && t.Body.StartsWith("Reply"));
    Check(state.Approvals.All(a => a.Title != "Reply in Discord") && reply.Body.Contains("123/456/789") && !reply.Body.Contains("Notepad"),
        "incident queues a source-bound reply without executing message contents");
    agent.IncidentChanged(default, 456, 789, "The site is down /open Notepad");
    Check(agent.Handle(new("state"), true).Tasks.Single(t => t.Id == reply.Id).Title.StartsWith("Approved"), "unchanged incident stays queued");
    agent.IncidentChanged(default, 456, 789, "Back online");
    Check(agent.Handle(new("state"), true).Tasks.Single(t => t.Id == reply.Id).Title.StartsWith("Cancelled"),
        "a changed alert cancels its queued reply even during cooldown");
}
using (var agent = Planner())
{
    agent.FlagIncident(default, 123, 456, 790, "The API is down");
    var reply = agent.Handle(new("state"), true).Tasks.Single(t => t.Title.StartsWith("Approved") && t.Body.StartsWith("Reply"));
    agent.IncidentChanged(default, 456, 790, null);
    Check(agent.Handle(new("state"), true).Tasks.Single(t => t.Id == reply.Id).Title.StartsWith("Cancelled"),
        "deleted sources cancel queued incident replies");
}
using (var agent = Planner())
{
    agent.FlagIncident(default, 123, 456, 791, "The API is down");
    var reply = agent.Handle(new("state"), true).Tasks.Single(t => t.Title.StartsWith("Approved") && t.Body.StartsWith("Reply"));
    agent.Handle(new("monitor-server", "off"), true);
    Check(agent.Handle(new("state"), true).Tasks.Single(t => t.Id == reply.Id).Title.StartsWith("Cancelled"),
        "turning off monitoring cancels pending server replies");
}
using (var agent = Planner())
{
    agent.Handle(new("monitor-server", "on"), true);
    var sent = new List<Change>();
    agent.RegisterReplies(default, (change, _) => { sent.Add(change); return Task.FromResult("Posted in #agent."); });
    agent.FlagIncident(default, 123, 456, 794, upCard);
    agent.FlagIncident(default, 123, 456, 792, downCard);
    agent.FlagIncident(default, 123, 456, 793, "The API is down");
    agent.Tick();
    for (int i = 0; i < 100 && agent.Handle(new("state"), true).Status == "Investigating"; i++) await Task.Delay(25);
    Check(sent.Count == 1 && sent[0].Name == "123/456/792" && sent[0].Before == Store.Hash(downCard) &&
        sent[0].Content == "Kuma marked **Shop API** down (HTTP 502).",
        "monitoring dispatches one automatic reply and respects the cooldown");
}
using (var agent = new Agent(Path.Combine(root, "reviews"), plannerSettings, () => context))
using (var store = new Store(Path.Combine(root, "reviews", "dots.db")))
{
    const string failed = "WUD:4302 · HTTP 503";
    const string passed = "WUD:4302 · HTTP 204";
    Check(agent.ReviewServices(failed).Contains("only if the problem persists") && agent.ReviewServices(failed) == "",
        "a repeated finding proposes one conditional plan");
    var check = store.Rows("kind='approval'").Single();
    store.Move(check, "Completed");
    agent.FollowUp(check.Id, passed);
    Check(store.Chat().Last().Body.Contains("skipped") && store.Rows("kind='approval'").Length == 0, "recovery skips the diagnostic note");
    Check(agent.ReviewServices("WUD:4302 · HTTP 302").Contains("didn’t confirm") &&
        agent.ReviewServices("Other:443 · HTTP 200") == "" && agent.ReviewServices(passed).Contains("passed"),
        "missing services and redirects cannot prove recovery");
    Check(Tools.Recovered("app - needs attention", "app - Up 15 minutes (healthy)") &&
        !Tools.Recovered("app - needs attention", "app - Up 10 seconds"), "container recovery needs its own healthy status");
    var tip = store.Add("chat", "Alert", "Service issue", digest: "alert", id: "tip-homelab-test");
    agent.Handle(new("react", "👎", tip), true);
    Check(agent.ReviewServices(failed).Contains(failed) && store.Rows("kind='approval'").Length == 0,
        "negative feedback suppresses suggestions without hiding alerts");
    agent.Handle(new("react", "👍", tip), true);
    agent.ReviewServices(passed);
    Check(agent.ReviewServices(failed).Contains("plan"), "positive feedback restores suggestions");
    check = store.Rows("kind='approval'").Single();
    store.Move(check, "Completed");
    agent.FollowUp(check.Id, failed);
    Check(store.Rows("kind='approval'").Length == 0 && File.ReadAllText(Directory.GetFiles(Path.Combine(root, "reviews", "Notes")).Single()) == failed,
        "the approved conditional plan records only persistent evidence");
}
using (var agent = new Agent(Path.Combine(root, "learning"), plannerSettings, () => context))
using (var store = new Store(Path.Combine(root, "learning", "dots.db")))
{
    State Rate(string id) => agent.Handle(new("react", "👍", id), true);
    State Accept(Item item) => agent.Handle(new("approve", Id: item.Id, Digest: item.Digest), true);
    var first = store.Add("chat", "Dot", "First answer. " + new string('a', 80), digest: "answer");
    var second = store.Add("chat", "Dot", "Second answer. " + new string('b', 80), digest: "answer");
    Rate(first);
    Rate(first);
    Check(Rate(first).Approvals.Length == 0, "toggling one rating cannot teach a preference");
    var review = Rate(second);
    var preference = review.Approvals.Single();
    Check(review.Memory.Length == 0 && preference.Body.Contains("Keep answers short") && !preference.Body.Contains("First answer"),
        "two ratings propose a presentation rule without saving reply content");
    var saved = Accept(preference).Memory.Single();
    Check(saved.Digest == "style:Length" && store.Recall("answers short") == "", "approved style is separate from factual recall");
    var change = agent.Handle(new("send", "I prefer detailed answers"), true).Approvals.Single();
    agent.Handle(new("edit", "Use one paragraph.", saved.Id), true);
    Check(Accept(change).Memory.Single().Body == "Use one paragraph.", "stale approval cannot overwrite an edit");
    change = agent.Handle(new("send", "Always be more detailed"), true).Approvals.Single();
    var denied = agent.Handle(new("deny", Id: change.Id, Digest: change.Digest), true);
    Check(denied.Memory.Single().Body == "Use one paragraph." &&
        agent.Handle(new("forget", Id: denied.Memory.Single().Id), true).Memory.Length == 0, "decline and forget learned style");
}
using (var agent = new Agent(Path.Combine(root, "patterns"), new Settings { ObserveApps = true, Inference = false }, () => context))
using (var store = new Store(Path.Combine(root, "patterns", "dots.db")))
{
    State Read() => agent.Handle(new("state"), true);
    State Approve(Item item) => agent.Handle(new("approve", Id: item.Id, Digest: item.Digest), true);
    async Task<State> Health()
    {
        agent.Handle(new("send", "/health"), true);
        agent.Tick();
        for (int i = 0; i < 100 && Read().Status == "Investigating"; i++) await Task.Delay(25);
        return Read();
    }
    var topic = Store.Hash("check:/health");
    foreach (int day in new[] { 1, 3 })
    {
        var date = DateTime.Today.AddDays(-day);
        var id = store.Add("sample", "Checked", "/health", digest: topic, id: topic + date.ToString("yyyyMMdd"));
        store.Run("update entries set created=$p1 where id=$p0", id, new DateTimeOffset(date).ToUnixTimeSeconds());
    }
    var offered = await Health();
    var daily = offered.Approvals.Single();
    Check(offered.Scheduled!.Length == 0 && daily.Body.Contains("Runs automatically") && offered.Chat.Last().Id.StartsWith("tip-checks-"),
        "three days of manual checks suggest a daily prompt without scheduling it");
    Check(Approve(daily).Scheduled!.Length == 1 && (await Health()).Approvals.Length == 0, "an existing schedule prevents duplicate prompts");
    store.Run("update entries set due=$p0 where kind='schedule'", Store.Now);
    agent.Tick();
    Check(Read().Approvals.Length == 0 && Read().Tasks.Any(t => t.Title.StartsWith("Approved")), "approved routine proceeds without another prompt");
}
var card = new Discord.ContainerBuilder().AddComponent(new Discord.TextDisplayBuilder().WithContent("Windows application error"));
Check(DiscordBot.VisibleText(card.Build()).Single() == "Windows application error" &&
    !DiscordBot.VisibleText(card.WithSpoiler(true).Build()).Any(), "read card text while skipping concealed components");
Check(DiscordReads.MediaType("image/png", "camera") == "image" && DiscordReads.MediaType(null, "Clip.MP4") == "video" &&
    DiscordReads.Command("voice messages in #general", true) == "voice-notes #general" &&
    DiscordReads.Command("images in #ops yesterday", true) == "history-images #ops yesterday" &&
    DiscordReads.Command("forwarded messages in #news", true) == "forwards #news", "media and forwarded message filters preserve scope");
Check(DiscordSearch.TurnPage("search #alerts outage from:bots", "next page") == "search #alerts outage from:bots page:2" &&
    DiscordSearch.TurnPage("summary #ops yesterday page:3", "previous") == "summary #ops yesterday page:2" &&
    DiscordSearch.TurnPage("search #ops timeout page:2", "page 5") == "search #ops timeout page:5" &&
    DiscordSearch.TurnPage("search #ops timeout", "show me something else") == null &&
    DiscordReads.Command("reactions #news yesterday", true) == "history-reactions #news yesterday", "page navigation preserves search filters and scope");
var discordHistory = DiscordSearch.Parse("outage from:me mentions:<@123456789012345678> after:2025-05-01 before:2025-05-03 page:2", 42, 5, out var historyPage);
Check(discordHistory != null && discordHistory.AuthorIds.Value.Single() == 42 && discordHistory.UserMentionIds.Value.Single() == 123456789012345678 &&
    discordHistory.Content.Value == "outage" && discordHistory.MinMessageId.Value < discordHistory.MaxMessageId.Value &&
    historyPage == 2 && discordHistory.Offset.Value == 5, "indexed search combines authors, mentions, date bounds and offsets");
Check(DiscordSearch.Parse("before:2025-02-30", 42, 5, out _) == null &&
    DiscordSearch.Parse("after:2025-05-03 before:2025-05-01", 42, 5, out _) == null &&
    DiscordSearch.Parse("from:someone", 42, 5, out _) == null && DiscordSearch.Parse("page:401", 42, 25, out _) == null,
    "invalid history filters do not widen a query");
Check(DiscordReads.Command("messages from <@123456789012345678> in #ops yesterday", true) == "history-search #ops from:<@123456789012345678> yesterday" &&
    DiscordReads.Command("summarise #ops on 2025-05-01", true) == "history-summary #ops on:2025-05-01" &&
    DiscordReads.Command("alerts in #ops yesterday", true) == "history-alerts #ops yesterday" &&
    DiscordReads.Command("search discord for backup from:bots page:3") == "search backup from:bots page:3",
    "Discord date and author filters reach history search");
Check(DiscordReads.Command("can you check #system-alerts and summarise?") == "summary #system-alerts" &&
    DiscordReads.Command("recap #alerts and #news", true) == "summary #alerts,news" &&
    DiscordReads.Command("search #alerts for outage", true) == "search #alerts outage" &&
    DiscordReads.Command("pins #news", true) == "pins #news" && DiscordReads.Command("/discord poll files|one|two") == null &&
    DiscordReads.Command("delete #alerts", true) == null, "scope Discord reads and keep writes separate");
var names = Enumerable.Range(1, 10).Select(i => "room-" + i);
Check(DiscordReads.Command("channels page:2", true) == "channels page:2" &&
    DiscordReads.Command("archived threads #agent page:2 before:2026-01-01", true) == "archived #agent before:2026-01-01 page:2" &&
    DiscordReads.ListPage("Channels", names, 2, false).Contains("room-10") &&
    !DiscordReads.ListPage("Channels", names, 2, true).Contains("room-"),
    "private list paging preserves archive filters and keeps names out of public replies");
const string threadUrl = "https://discord.com/channels/123456789012345678/123456789012345678";
Check(DiscordReads.Command("archived posts #support", true) == "archived #support" &&
    DiscordReads.Command("list active threads in #ops", true) == "threads #ops" &&
    DiscordReads.Command("search " + threadUrl + " for outage", true) == "search #123456789012345678/123456789012345678 outage" &&
    DiscordReads.Command("search " + threadUrl + " #ops for outage", true) == null,
    "scope forum and archived thread queries without widening mixed searches");
Check(DiscordBot.PublicReply(1,2,3,"text") == "Refrence: https://discord.com/channels/1/2/3\ntext" &&
    DiscordReads.PublicDetail("Kuma private details status code 502",true,false) == "Kuma · Possible incident · HTTP 502",
    "public replies reference sources without copying message content");
Check(DiscordReads.Command("can you check discord for any alerts?") == "alerts" &&
    DiscordReads.Command("search discord for outage") == "search outage" &&
    DiscordReads.Command("post alerts to discord") == null, "route server-wide reads without swallowing writes");
Directory.Delete(root, true);
