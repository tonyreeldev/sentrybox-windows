using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SentryBox.Core.Tests;

public class ConnectionTestTests
{
    [Fact]
    public void ProbeDescriptions()
    {
        Assert.Equal(DiagnosisLine.Ok("SSH: el puerto 22 responde."), ConnectionTest.Describe(ProbeResult.Open, 22, "SSH"));
        Assert.Equal(DiagnosisLine.Failure("SSH: nada escucha en el puerto 22 (conexión rechazada)."),
            ConnectionTest.Describe(ProbeResult.Refused, 22, "SSH"));
        Assert.Equal(DiagnosisLine.Failure("VNC: sin respuesta en el puerto 5900 (firewall, equipo apagado o IP equivocada)."),
            ConnectionTest.Describe(ProbeResult.Timeout, 5900, "VNC"));
        Assert.Equal(DiagnosisLine.Failure("RDP: no hay ruta al servidor (Network is unreachable)."),
            ConnectionTest.Describe(ProbeResult.Unreachable("Network is unreachable"), 3389, "RDP"));
    }

    [Fact]
    public void BannerChecks()
    {
        Assert.Equal(DiagnosisLine.Ok("Es un servidor SSH (OpenSSH_9.6p1 Ubuntu)."),
            ConnectionTest.DescribeBanner("SSH-2.0-OpenSSH_9.6p1 Ubuntu\r\n", expectSsh: true));
        Assert.Equal(DiagnosisLine.Failure("En ese puerto responde algo que no es SSH."),
            ConnectionTest.DescribeBanner("HTTP/1.1 400 Bad Request", expectSsh: true));
        Assert.Equal(DiagnosisLine.Failure("El puerto respondió pero no envió el saludo SSH; puede no ser un servidor SSH."),
            ConnectionTest.DescribeBanner("", expectSsh: true));
        Assert.Equal(DiagnosisLine.Ok("Es un servidor VNC (RealVNC)."), ConnectionTest.DescribeBanner("RFB 005.000\n", expectSsh: false));
        Assert.Equal(DiagnosisLine.Ok("Es un servidor VNC (RFB 3.8)."), ConnectionTest.DescribeBanner("RFB 003.008\n", expectSsh: false));
        Assert.Equal(DiagnosisLine.Failure("En ese puerto responde algo que no es VNC."), ConnectionTest.DescribeBanner("SSH-2.0-x", expectSsh: false));
    }

    [Fact]
    public async Task NameResolution()
    {
        Assert.True(await ConnectionTest.Resolves("localhost"));
        Assert.True(await ConnectionTest.Resolves("10.1.2.3"));
        Assert.True(await ConnectionTest.Resolves("fe80::1%3"));
        Assert.False(await ConnectionTest.Resolves($"no-existe-{Guid.NewGuid():N}.invalid"));
    }

    [Fact]
    public async Task InvalidHostAndNothingEnabled()
    {
        Assert.Equal("Escribe el host o la IP.", (await ConnectionTest.Run(" ", null, null, null, null)).Lines.Single().Text);
        Assert.Contains("no es un host válido", (await ConnectionTest.Run("a b", null, null, null, null)).Lines.Single().Text);
        Assert.Equal(DiagnosisLine.Warning("Activa algún acceso (SSH, VNC o RDP) para probarlo."),
            (await ConnectionTest.Run("127.0.0.1", null, null, null, null)).Lines.Single());
    }

    [Fact]
    public async Task RefusedPortIsQuickAndStops()
    {
        var port = FreePort();
        var sw = Stopwatch.StartNew();
        var report = await ConnectionTest.Run("127.0.0.1", new SshAccess(port, "u", new SshAuth.Agent()), null, port, null);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal([$"SSH: nada escucha en el puerto {port} (conexión rechazada).", $"RDP: nada escucha en el puerto {port} (conexión rechazada)."],
            report.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task FakeSshServerPasswordStopsBeforeLogin()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                using var c = await listener.AcceptTcpClientAsync();
                await c.GetStream().WriteAsync("SSH-2.0-OpenSSH_for_Windows_9.5\r\n"u8.ToArray());
                await Task.Delay(200);
            }
        });
        var report = await ConnectionTest.Run("127.0.0.1", new SshAccess(port, "u", new SshAuth.Password()), null, null, null);
        await serve;
        listener.Stop();
        Assert.Equal(ServerOS.Windows, report.DetectedOs);
        Assert.Equal([DiagnosisLevel.Ok, DiagnosisLevel.Ok, DiagnosisLevel.Warning], report.Lines.Select(l => l.Level));
        Assert.Contains("no envía contraseñas", report.Lines[2].Text);
    }

    [Fact]
    public void KeyFileChecks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sbx-key-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Equal(KeyFileStatus.Missing, ConnectionTest.CheckKey(Path.Combine(dir, "nada")));
            File.WriteAllText(Path.Combine(dir, "id.pub"), "ssh-ed25519 AAAA x");
            Assert.Equal(KeyFileStatus.PublicKey, ConnectionTest.CheckKey(Path.Combine(dir, "id.pub")));
            File.WriteAllText(Path.Combine(dir, "pub-sin-extension"), "ssh-rsa AAAA x");
            Assert.Equal(KeyFileStatus.PublicKey, ConnectionTest.CheckKey(Path.Combine(dir, "pub-sin-extension")));
            File.WriteAllText(Path.Combine(dir, "notas.txt"), "hola");
            Assert.Equal(KeyFileStatus.NotAKey, ConnectionTest.CheckKey(Path.Combine(dir, "notas.txt")));

            var keygen = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh-keygen.exe");
            if (!File.Exists(keygen)) return;
            Generate(keygen, Path.Combine(dir, "plain"), "");
            Generate(keygen, Path.Combine(dir, "locked"), "frase-secreta");
            Assert.Equal(KeyFileStatus.Ok, ConnectionTest.CheckKey(Path.Combine(dir, "plain")));
            Assert.Equal(KeyFileStatus.NeedsPassphrase, ConnectionTest.CheckKey(Path.Combine(dir, "locked")));
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void Generate(string keygen, string path, string passphrase)
    {
        var psi = new ProcessStartInfo(keygen) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-q", "-t", "ed25519", "-N", passphrase, "-f", path }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit(10_000);
    }

    [Fact]
    public void DraftTestTarget()
    {
        var draft = new ServerDraft { Host = "srv", UseSsh = true, SshUser = "", AuthKind = SshAuthKind.Agent, UseRdp = true };
        var t = draft.TestTarget();
        Assert.Equal(Environment.UserName, t.Ssh!.User);
        Assert.True(t.DefaultUser);
        Assert.Equal(3389, t.RdpPort);
        Assert.Null(t.VncPort);
        draft.SshPort = "abc";
        Assert.Equal("El puerto de SSH no es válido.", Assert.Throws<ServerFormException>(() => draft.TestTarget()).Message);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
