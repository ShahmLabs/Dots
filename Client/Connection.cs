using System;
using System.IO;
using System.IO.Pipes;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Dots;

class Connection
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dots");
    static readonly string FileName = Path.Combine(Dir, "client.key");
    public bool Remote => File.Exists(FileName);
    public void Local() => File.Delete(FileName);

    public async Task<State> Call(Request q, Action? written = null)
    {
        using var timeout = new CancellationTokenSource(7000);
        var ct = timeout.Token;
        if (!Remote && q.Op != "pair")
        {
            using var pipe = new NamedPipeClientStream(".", Wire.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                System.Security.Principal.TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(1200, ct);
            await Wire.Write(pipe, q, ct);
            written?.Invoke();
            return await Wire.Read<State>(pipe, 4 * 1024 * 1024, ct);
        }
        if (q.Op is "discord-connect" or "discord-disconnect") throw new InvalidOperationException();
        var parts = (q.Op == "pair" ? q.Text : Encoding.UTF8.GetString(ProtectedData.Unprotect(await File.ReadAllBytesAsync(FileName, ct), null, DataProtectionScope.CurrentUser))).Split(' ');
        if (parts.Length != 3 || parts[1].Length != 64) throw new InvalidDataException();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(System.Net.IPAddress.Parse(parts[0]), 47821, ct);
        using var tls = new SslStream(tcp.GetStream(), false, (_, cert, _, _) => cert?.GetCertHashString(HashAlgorithmName.SHA256) == parts[1]);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "Dots" }, ct);
        await Wire.Write(tls, q.Op == "pair" ? new Request("pair", parts[2], Environment.MachineName) : q with { Token = parts[2] }, ct);
        written?.Invoke();
        var result = await Wire.Read<State>(tls, 4 * 1024 * 1024, ct);
        if (q.Op == "pair" && result.Secret.Length == 64)
        {
            Directory.CreateDirectory(Dir);
            parts[2] = result.Secret;
            await File.WriteAllBytesAsync(FileName, ProtectedData.Protect(Encoding.UTF8.GetBytes(string.Join(" ", parts)), null, DataProtectionScope.CurrentUser), ct);
        }
        return result;
    }
}
