using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

string root = args is ["--data", var dir] ? Path.GetFullPath(dir) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dots");
Directory.CreateDirectory(root);
using var instance = new Mutex(true, @"Local\Dots.Host.v1", out bool first);
if (!first) return;
var config = Path.Combine(root, "settings.json");
var cfg = File.Exists(config) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(config))! : new Settings();
using var monitor = new MonitorHost(cfg);
var agent = new Agent(root, cfg, monitor.Sample);
using var exit = new CancellationTokenSource();

var ct = exit.Token;
string botFile = Path.Combine(root, "discord.key");
if (File.Exists(botFile) && File.ReadAllLines(botFile) is { Length: 4 } binding)
    _ = DiscordBot.Listen(agent, binding, ct);
var capacity = new SemaphoreSlim(8);
TcpListener? listener = null;
X509Certificate2? cert = null;
if (cfg.Listen != "")
{
    var ip = IPAddress.Parse(cfg.Listen);
    var a = ip.GetAddressBytes();
    if (a.Length != 4 || !(a[0] == 100 && a[1] is >= 64 and <= 127 || IPAddress.IsLoopback(ip)))
        throw new InvalidDataException("Listen must be a Tailscale IPv4 address or loopback.");
    cert = Certificate(Path.Combine(root, "server.key"));
    listener = new(ip, 47821);
    listener.Start(8);
    agent.Endpoint = ip + " " + cert.GetCertHashString(HashAlgorithmName.SHA256);
}

try
{
    var workers = new[] { Local(), Remote(), Loop() };
    var ended = await Task.WhenAny(workers);
    exit.Cancel();
    await ended;
}
catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
finally { listener?.Stop(); }

async Task Loop()
{
    while (!ct.IsCancellationRequested)
    {
        agent.Tick();
        await Task.Delay(1000, ct);
    }
}
async Task Local()
{
    var localSlots = new SemaphoreSlim(12);
    while (!ct.IsCancellationRequested)
    {
        await localSlots.WaitAsync(ct);
        var pipe = new NamedPipeServerStream(Wire.Pipe, PipeDirection.InOut, 16, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.WaitForConnectionAsync(ct);
        _ = Serve(pipe, true).ContinueWith(_ => localSlots.Release(), TaskScheduler.Default);
    }
}
async Task Remote()
{
    if (listener == null) { await Task.Delay(Timeout.Infinite, ct); return; }
    var times = new Queue<long>();
    while (!ct.IsCancellationRequested)
    {
        var client = await listener.AcceptTcpClientAsync(ct);
        while (times.Count > 0 && times.Peek() <= Store.Now - 60) times.Dequeue();
        if (times.Count >= 600 || !capacity.Wait(0)) { client.Dispose(); continue; }
        times.Enqueue(Store.Now);
        _ = Serve(new SslStream(client.GetStream()), false);
    }
}
async Task Serve(Stream stream, bool local)
{
    using (stream)
    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        try
        {
            timeout.CancelAfter(8000);
            if (stream is SslStream tls)
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, timeout.Token);
            var request = await Wire.Read<Request>(stream, 16384, timeout.Token);
            var state = agent.Handle(request, local);
            await Wire.Write(stream, state, timeout.Token);
        }
        catch (Exception ex) { Console.Error.WriteLine("Request refused · " + ex.GetType().Name); }
        finally { if (!local) capacity.Release(); }
}
static X509Certificate2 Certificate(string path)
{
    if (!File.Exists(path))
    {
        using var key = RSA.Create(3072);
        var req = new CertificateRequest("CN=Dots", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddYears(2));
        File.WriteAllBytes(path, ProtectedData.Protect(cert.Export(X509ContentType.Pfx), null, DataProtectionScope.CurrentUser));
    }
    return new(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser),
        (string?)null, X509KeyStorageFlags.UserKeySet);
}
