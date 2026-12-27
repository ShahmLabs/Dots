using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Dots;

partial class MainWindow
{
    record Release(long Size, string Build, string Signature);
    static readonly string Executable = Environment.ProcessPath!;
    static readonly Version Installed = typeof(App).Assembly.GetName().Version!;
    const string Publisher = "MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAt3KxnpopCK9TXKbrjVzi0OtFp6UViuQ9LLcw2xU0t9/VbEM1cgAaST6r7aJhPCfK81uIGTbj/RitAuwJmdsEPOVsZjmONK2cw44kv/mnpY0QVqh3Ap+nd15eWQo0mrv7IIQ6g8UesfEod56yGDcZGPxxa5FHJPagoWnw4yBwwHAVh4elrAiS34Eyzmz4VT7e+KGLgORnKG8hgozydbwKAgvPsBJMFyXnPACw5nyWV0RMtKfadrPUcbAmd1SfQSjtKym+uX/3voKR2Df5Pm+pFTK4XN+xmGTdufqcuVx4GNLfMdhUe2tz4QF+I2I0unmX2NJMWnEkfnBcaP48PaLRDV3RSaZ4DfeRnQ4jrqGPX63EpXqjY7p+hKO0VA2m8lYawCMv8Ro+V7I5GcdElhYl4RS9TUSXS9h1Bt9yDnHZBVASu2fraYBzWMh8oclj7IRVgLzZhc+v24o9e9JHaaVwY9mFPFTW6Wcug2ru0W5SW9wwjYKds7ltOMJtJmhxGfe1AgMBAAE=";
    DateTime checkAfter;
    bool updating;
    readonly string initialChannel;

    bool CanRestart => !IsVisible && !exiting && !sending && Input.Text == "" && Fact.Text == "" &&
        Pairing.Text == "" && BotToken.Password.Length == 0 && ChannelLink.Text == initialChannel && OwnerId.Text == "" &&
        last != null && ProfileName.Text == last.Name && Instructions.Text == last.Instructions;

    async Task CheckUpdate(bool manual)
    {
        if (updating || !manual && (DateTime.UtcNow < checkAfter || !CanRestart)) return;
        updating = true;
        checkAfter = DateTime.UtcNow.AddHours(1);
        var temp = Executable + ".download";
        try
        {
            UpdateButton.Content = "Checking for updates…";
            bool ready = await link.Exchange(new("windows-update", Id: Installed.ToString()), null, async (stream, ct) =>
            {
                var release = await Wire.Read<Release>(stream, 4096, ct);
                if (release.Size == 0) return false;
                if (release.Size is < 1 or > 300_000_000 || Version.Parse(release.Build) <= Installed)
                    throw new InvalidDataException();
                await stream.WriteAsync(new byte[] { 1 }, ct);
                await using var file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 65536, true);
                byte[] buffer = new byte[65536];
                for (long left = release.Size; left > 0;)
                {
                    int count = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(left, buffer.Length)), ct).ConfigureAwait(false);
                    if (count == 0) throw new EndOfStreamException();
                    await file.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    left -= count;
                }
                file.Position = 0;
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Publisher), out _);
                if (!rsa.VerifyHash(await SHA256.HashDataAsync(file, ct), Convert.FromBase64String(release.Signature),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) throw new InvalidDataException();
                return true;
            });
            if (!ready) { UpdateButton.Content = $"Up to date · {Installed.ToString(3)}"; return; }
            if (Version.Parse(FileVersionInfo.GetVersionInfo(temp).FileVersion!) <= Installed) throw new InvalidDataException();
            if (!CanRestart)
            {
                checkAfter = DateTime.MinValue;
                UpdateButton.Content = "Update available · close to tray to install";
                return;
            }
            // Keep the single-file bundle intact until WPF has finished loading shutdown dependencies.
            var installer = Executable + ".update.exe";
            File.Move(temp, installer, true);
            Process.Start(new ProcessStartInfo(installer) { Arguments = $"--install {Environment.ProcessId}", UseShellExecute = false });
            exiting = true;
            Close();
        }
        catch (Exception)
        {
            checkAfter = DateTime.UtcNow.AddMinutes(5);
            UpdateButton.Content = "Update unavailable · retry";
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            updating = false;
        }
    }
    internal static int InstallUpdate(int pid)
    {
        const string suffix = ".update.exe";
        if (!Executable.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return 1;
        var target = Executable[..^suffix.Length];
        var temp = target + ".download";
        try
        {
            try
            {
                using var previous = Process.GetProcessById(pid);
                if (!previous.WaitForExit(30000)) return 1;
            }
            catch (ArgumentException) { } // Already exited.
            if (Version.Parse(FileVersionInfo.GetVersionInfo(target).FileVersion!) >= Installed) return 1;
            File.Copy(Executable, temp, true);
            File.Replace(temp, target, target + ".previous");
            try { StartClient(); }
            catch { File.Replace(target + ".previous", target, null); throw; }
            return 0;
        }
        catch (Exception)
        {
            try { StartClient(); } catch (Exception) { return 2; }
            return 1;
        }

        void StartClient() => Process.Start(new ProcessStartInfo(target) { Arguments = "--tray", UseShellExecute = false });
    }

    async void UpdateClick(object sender, System.Windows.RoutedEventArgs e) => await CheckUpdate(true);
}
