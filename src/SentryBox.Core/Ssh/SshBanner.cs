using System.Net.Sockets;
using System.Text;

namespace SentryBox.Core;

/// <summary>
/// Sistema del servidor según el saludo de su servidor SSH (sin iniciar sesión):
/// «SSH-2.0-OpenSSH_for_Windows_…» → Windows; cualquier otro → Linux/Unix.
/// </summary>
public static class SshBanner
{
    public static ServerOS? OsFromBanner(string text)
    {
        foreach (var line in text.Split('\n'))
            if (line.TrimStart().StartsWith("SSH-"))
                return line.Contains("windows", StringComparison.OrdinalIgnoreCase) ? ServerOS.Windows : ServerOS.Linux;
        return null;
    }

    /// <summary>Lee el saludo (la primera línea que manda el servidor) y lo cierra. null si no responde a tiempo.</summary>
    public static async Task<string?> ReadBanner(string host, int port, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(4));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(Server.NormalizeHost(host), port, cts.Token);
            var stream = client.GetStream();
            var buffer = new byte[512];
            var text = new StringBuilder();
            // Antes del saludo, el servidor puede mandar otras líneas (RFC 4253 §4.2).
            while (text.Length < 4096)
            {
                var n = await stream.ReadAsync(buffer, cts.Token);
                if (n == 0) break;
                text.Append(Encoding.ASCII.GetString(buffer, 0, n));
                var s = text.ToString();
                var i = s.IndexOf("SSH-", StringComparison.Ordinal);
                if (i >= 0 && s.IndexOf('\n', i) > 0) return s[i..s.IndexOf('\n', i)].TrimEnd('\r');
            }
            return null;
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or IOException) { return null; }
    }

    public static async Task<ServerOS?> Detect(string host, int port) =>
        await ReadBanner(host, port) is { } banner ? OsFromBanner(banner) : null;
}
