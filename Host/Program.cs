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
agent.StartDiscord();
using var disconnect = ct.Register(agent.StopDiscord);
var capacity = new SemaphoreSlim(8);
IPAddress? remoteAddress = null;
X509Certificate2? cert = null;
if (cfg.Listen != "")
{
    var ip = IPAddress.Parse(cfg.Listen);
    var a = ip.GetAddressBytes();
    if (a.Length != 4 || !(a[0] == 100 && a[1] is >= 64 and <= 127 || IPAddress.IsLoopback(ip)))
        throw new InvalidDataException("Listen must be a Tailscale IPv4 address or loopback.");
    cert = Certificate(Path.Combine(root, "server.key"));
    remoteAddress = ip;
    agent.Endpoint = ip + " " + cert.GetCertHashString(HashAlgorithmName.SHA256);
}

try
{
    var workers = new List<Task> { Local(), Loop() };
    if (remoteAddress != null)
    {
        workers.Add(Remote(IPAddress.Loopback));
        if (!remoteAddress.Equals(IPAddress.Loopback))
        {
            if (cfg.TailscaleServe) workers.Add(Remote(IPAddress.Loopback, 17821));
            else workers.Add(Remote(remoteAddress));
        }
    }
    var ended = await Task.WhenAny(workers);
    exit.Cancel();
    await ended;
}
catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
finally { cert?.Dispose(); }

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
async Task Remote(IPAddress address, int port = 47821)
{
    using var listener = new TcpListener(address, port);
    while (true)
    {
        try { listener.Start(8); break; }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressNotAvailable or SocketError.AccessDenied or SocketError.AddressAlreadyInUse)
        {
            // Keep local pipes alive while Tailscale starts or Windows reserves the port.
            await Task.Delay(5000, ct);
        }
    }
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
            if (request.Op == "windows-update")
            {
                timeout.CancelAfter(180000);
                var updates = Path.Combine(root, "updates");
                var manifest = Path.Combine(updates, "windows.json");
                var release = File.Exists(manifest) ? JsonSerializer.Deserialize<WindowsRelease>(File.ReadAllText(manifest)) : null;
                if (release == null || Version.Parse(release.Build) <= Version.Parse(request.Id))
                    await Wire.Write(stream, new { Size = 0 }, timeout.Token);
                else
                {
                    await using var file = File.OpenRead(Path.Combine(updates, release.Build + ".exe"));
                    await Wire.Write(stream, new { Size = file.Length, release.Build, release.Signature }, timeout.Token);
                    // Wait for the client to consume the JSON frame before streaming binary data.
                    if (await stream.ReadAsync(new byte[1], timeout.Token) == 1)
                        await file.CopyToAsync(stream, timeout.Token);
                }
            }
            else if (!local && request.Op == "android-update")
            {
                timeout.CancelAfter(120000);
                await AndroidUpdate(stream, request.Id, timeout.Token);
            }
            else await Wire.Write(stream, state, timeout.Token);
        }
        catch (Exception ex) { Console.Error.WriteLine("Request refused · " + ex.GetType().Name); }
        finally { if (!local) capacity.Release(); }
}
async Task AndroidUpdate(Stream stream, string installed, CancellationToken token)
{
    if (!int.TryParse(installed, out var current) || current <= 0) throw new InvalidDataException();
    var folder = Path.Combine(root, "updates");
    var latest = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.apk")
        .Select(path => int.TryParse(Path.GetFileNameWithoutExtension(path), out var n) ? n : 0)
        .DefaultIfEmpty().Max() : 0;
    if (latest <= current)
    {
        await Wire.Write(stream, new { Size = 0 }, token);
        return;
    }
    await using var file = File.OpenRead(Path.Combine(folder, $"{latest}.apk"));
    var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
    file.Position = 0;
    await Wire.Write(stream, new { Size = file.Length, Code = latest, Sha256 = hash }, token);
    await file.CopyToAsync(stream, token);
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
record WindowsRelease(string Build, string Signature);
