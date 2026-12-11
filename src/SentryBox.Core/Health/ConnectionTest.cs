using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace SentryBox.Core;

public enum DiagnosisLevel { Ok, Warning, Failure }

public sealed record DiagnosisLine(DiagnosisLevel Level, string Text)
{
    public static DiagnosisLine Ok(string text) => new(DiagnosisLevel.Ok, text);
    public static DiagnosisLine Warning(string text) => new(DiagnosisLevel.Warning, text);
    public static DiagnosisLine Failure(string text) => new(DiagnosisLevel.Failure, text);
}

public sealed record ConnectionReport(IReadOnlyList<DiagnosisLine> Lines, ServerOS? DetectedOs);

public enum KeyFileStatus { Ok, Missing, PublicKey, NotAKey, NeedsPassphrase }

/// <summary>
/// «Probar conexión» (como la Mac): dice qué falla y por qué, antes de guardar el servidor.
/// Nunca envía contraseñas: con contraseña solo se comprueba hasta el saludo SSH. La clave del servidor
/// se verifica contra una copia temporal de known_hosts: una clave nueva se acepta solo durante la prueba
/// (se confirmará al conectar) y el known_hosts real no se toca.
/// </summary>
public static partial class ConnectionTest
{
    public static async Task<ConnectionReport> Run(string rawHost, SshAccess? ssh, int? vncPort, int? rdpPort,
        SshConnector? connector, CancellationToken ct = default)
    {
        var host = Server.NormalizeHost(rawHost);
        if (host.Length == 0) return new([DiagnosisLine.Failure("Escribe el host o la IP.")], null);
        if (!Server.IsValidHost(host)) return new([DiagnosisLine.Failure($"«{host}» no es un host válido.")], null);
        var lines = new List<DiagnosisLine>();
        ServerOS? os = null;
        var jump = string.IsNullOrWhiteSpace(ssh?.ProxyJump) ? null : ssh!.ProxyJump!.Trim();

        if ((jump is null || vncPort is not null || rdpPort is not null) && !await Resolves(host))
            return new([DiagnosisLine.Failure($"No se encuentra el nombre «{host}» (DNS). Usa la IP o revisa el nombre.")], null);

        if (ssh is not null)
        {
            var (sshLines, detected) = await TestSsh(host, ssh, jump, connector, ct);
            lines.AddRange(sshLines);
            os = detected;
        }
        if (vncPort is { } vp)
        {
            var result = await PortProbe.Probe(host, vp);
            lines.Add(Describe(result, vp, "VNC"));
            if (result.Outcome == ProbeOutcome.Open) lines.Add(DescribeBanner(await ReadGreeting(host, vp, 12), expectSsh: false));
        }
        if (rdpPort is { } rp) lines.Add(Describe(await PortProbe.Probe(host, rp), rp, "RDP"));
        if (lines.Count == 0) lines.Add(DiagnosisLine.Warning("Activa algún acceso (SSH, VNC o RDP) para probarlo."));
        return new(lines, os);
    }

    private static async Task<(List<DiagnosisLine>, ServerOS?)> TestSsh(string host, SshAccess ssh, string? jump,
        SshConnector? connector, CancellationToken ct)
    {
        var lines = new List<DiagnosisLine>();
        ServerOS? os = null;
        if (jump is not null)
        {
            lines.Add(DiagnosisLine.Warning(
                $"Con bastión ({jump}) el servidor no se ve desde aquí: se prueba el inicio de sesión a través del bastión."));
        }
        else
        {
            var result = await PortProbe.Probe(host, ssh.Port);
            lines.Add(Describe(result, ssh.Port, "SSH"));
            if (result.Outcome != ProbeOutcome.Open) return (lines, null);
            var banner = await SshBanner.ReadBanner(host, ssh.Port) ?? "";
            var bannerLine = DescribeBanner(banner, expectSsh: true);
            lines.Add(bannerLine);
            if (bannerLine.Level != DiagnosisLevel.Ok) return (lines, null);
            os = SshBanner.OsFromBanner(banner);
        }

        switch (ssh.Auth)
        {
            case SshAuth.Password:
                lines.Add(DiagnosisLine.Warning("Con contraseña, el inicio de sesión se comprueba al conectar (la prueba no envía contraseñas)."));
                return (lines, os);
            case SshAuth.Key key:
                switch (CheckKey(SshPaths.ResolveKeyPath(key.Path)))
                {
                    case KeyFileStatus.Missing: lines.Add(DiagnosisLine.Failure($"No se encuentra la clave {key.Path}.")); return (lines, os);
                    case KeyFileStatus.PublicKey: lines.Add(DiagnosisLine.Failure("La clave elegida es la pública (.pub).")); return (lines, os);
                    case KeyFileStatus.NotAKey:
                        lines.Add(DiagnosisLine.Failure("El archivo de clave no es una clave privada SSH (o su formato no se puede leer)."));
                        return (lines, os);
                    case KeyFileStatus.NeedsPassphrase:
                        lines.Add(DiagnosisLine.Warning("La clave tiene frase: se pedirá al conectar (o cárgala antes en el agente con ssh-add)."));
                        return (lines, os);
                }
                break;
        }

        if (connector is null) return (lines, os);
        lines.AddRange(await TestLogin(host, ssh, connector, ct));
        return (lines, os);
    }

    /// <summary>Inicia sesión de verdad (clave o agente) con un known_hosts temporal y sin pedir nada.</summary>
    private static async Task<List<DiagnosisLine>> TestLogin(string host, SshAccess ssh, SshConnector connector, CancellationToken ct)
    {
        var lines = new List<DiagnosisLine>();
        var dir = Path.Combine(Path.GetTempPath(), "sbx-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var copy = Path.Combine(dir, "known_hosts");
            if (File.Exists(connector.KnownHostsPath)) File.Copy(connector.KnownHostsPath, copy);
            var probe = connector.ForTest(new KnownHosts(copy));
            var prompts = new TestPrompts(lines);
            var server = new Server(Guid.Empty, host, "", host, ServerOS.Linux, Ssh: ssh);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                using var session = await Task.Run(() => probe.Connect(server, prompts, cts.Token), cts.Token);
                lines.Add(DiagnosisLine.Ok("Inicio de sesión correcto."));
            }
            catch (OperationCanceledException) when (prompts.Stopped) { /* ya se explicó */ }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lines.Add(DiagnosisLine.Failure("La prueba de inicio de sesión no terminó a tiempo."));
            }
            catch (SshConnectException e) { lines.Add(DiagnosisLine.Failure(e.Message)); }
            catch (Exception e) when (e is not OperationCanceledException) { lines.Add(DiagnosisLine.Failure($"ssh falló: {e.Message}")); }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* temporal */ }
        }
        return lines;
    }

    private sealed class TestPrompts(List<DiagnosisLine> lines) : ISshPrompts
    {
        public bool Stopped { get; private set; }

        public Task<bool> ConfirmHostKey(Server server, string host, int port, HostKeyStatus status)
        {
            switch (status)
            {
                case HostKeyStatus.Unknown u:
                    lines.Add(DiagnosisLine.Warning($"Primera conexión a {host}: la huella {u.Received.Fingerprint} se confirmará al conectar."));
                    return Task.FromResult(true);
                default:
                    lines.Add(DiagnosisLine.Failure($"La clave de {host} CAMBIÓ respecto a la guardada. No se prueba el inicio de sesión."));
                    Stopped = true;
                    return Task.FromResult(false);
            }
        }

        public Task<SecretAnswer?> AskSecret(SecretRequest request)
        {
            lines.Add(DiagnosisLine.Warning(request.Purpose == SecretPurpose.Passphrase
                ? $"{request.Title}: se pedirá al conectar."
                : $"{request.Title}: se pedirá al conectar (la prueba no envía contraseñas)."));
            Stopped = true;
            return Task.FromResult<SecretAnswer?>(null);
        }
    }

    // ── Comprobaciones locales ──

    public static KeyFileStatus CheckKey(string path)
    {
        if (!File.Exists(path)) return KeyFileStatus.Missing;
        string head;
        try
        {
            using var reader = new StreamReader(path);
            var buffer = new char[64];
            head = new string(buffer, 0, reader.Read(buffer, 0, buffer.Length));
        }
        catch { return KeyFileStatus.NotAKey; }
        if (path.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) || PublicKeyRegex().IsMatch(head)) return KeyFileStatus.PublicKey;
        try
        {
            using var _ = new PrivateKeyFile(path);
            return KeyFileStatus.Ok;
        }
        catch (SshPassPhraseNullOrEmptyException) { return KeyFileStatus.NeedsPassphrase; }
        catch { return KeyFileStatus.NotAKey; }
    }

    [GeneratedRegex(@"^(ssh-(rsa|dss|ed25519)|ecdsa-sha2-|sk-)")]
    private static partial Regex PublicKeyRegex();

    /// <summary>true si el nombre se resuelve (las IP literales siempre).</summary>
    public static async Task<bool> Resolves(string host)
    {
        if (IPAddress.TryParse(host.Split('%')[0], out _)) return true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return (await Dns.GetHostAddressesAsync(host, cts.Token)).Length > 0;
        }
        catch { return false; }
    }

    private static async Task<string> ReadGreeting(string host, int port, int max)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, cts.Token);
            var buffer = new byte[max];
            var read = 0;
            var stream = client.GetStream();
            while (read < max)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read), cts.Token);
                if (n == 0) break;
                read += n;
                if (Array.IndexOf(buffer, (byte)'\n', 0, read) >= 0) break;
            }
            return Encoding.ASCII.GetString(buffer, 0, read);
        }
        catch { return ""; }
    }

    // ── Interpretación (mismos textos que la Mac) ──

    public static DiagnosisLine Describe(ProbeResult result, int port, string service) => result.Outcome switch
    {
        ProbeOutcome.Open => DiagnosisLine.Ok($"{service}: el puerto {port} responde."),
        ProbeOutcome.Refused => DiagnosisLine.Failure($"{service}: nada escucha en el puerto {port} (conexión rechazada)."),
        ProbeOutcome.Timeout => DiagnosisLine.Failure($"{service}: sin respuesta en el puerto {port} (firewall, equipo apagado o IP equivocada)."),
        _ => DiagnosisLine.Failure($"{service}: no hay ruta al servidor ({result.Detail})."),
    };

    public static DiagnosisLine DescribeBanner(string raw, bool expectSsh)
    {
        var text = raw.Trim();
        if (expectSsh)
        {
            if (text.Length == 0) return DiagnosisLine.Failure("El puerto respondió pero no envió el saludo SSH; puede no ser un servidor SSH.");
            if (!text.StartsWith("SSH-")) return DiagnosisLine.Failure("En ese puerto responde algo que no es SSH.");
            var parts = text.Split('-', 3);
            return DiagnosisLine.Ok($"Es un servidor SSH ({(parts.Length == 3 ? parts[2] : text)}).");
        }
        if (text.Length == 0) return DiagnosisLine.Failure("El puerto respondió pero no envió el saludo VNC.");
        var m = RfbRegex().Match(text);
        if (!m.Success) return DiagnosisLine.Failure("En ese puerto responde algo que no es VNC.");
        int major = int.Parse(m.Groups[1].Value), minor = int.Parse(m.Groups[2].Value);
        return DiagnosisLine.Ok(major >= 4 ? "Es un servidor VNC (RealVNC)." : $"Es un servidor VNC (RFB {major}.{minor}).");
    }

    [GeneratedRegex(@"^RFB (\d{3})\.(\d{3})")]
    private static partial Regex RfbRegex();
}
