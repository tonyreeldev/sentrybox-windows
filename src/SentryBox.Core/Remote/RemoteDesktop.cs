using System.Diagnostics;
using System.Text;

namespace SentryBox.Core;

/// <summary>Escritorio remoto (RDP): el mismo archivo .rdp que arma la versión de Mac, abierto con mstsc.exe.</summary>
public static class RemoteDesktop
{
    /// <summary>Contenido del .rdp (líneas con CRLF, como lo escribe Windows).</summary>
    public static string FileContents(string host, RdpAccess rdp)
    {
        var h = Server.NormalizeHost(host);
        var address = h.Contains(':') ? $"[{h}]" : h;
        var lines = new List<string> { $"full address:s:{address}:{rdp.Port}" };
        if (!string.IsNullOrEmpty(rdp.User)) lines.Add($"username:s:{rdp.User}");
        if (rdp.Width is { } w && rdp.Height is { } hgt)
            lines.AddRange(["screen mode id:i:1", $"desktopwidth:i:{w}", $"desktopheight:i:{hgt}"]);
        else
            lines.Add("screen mode id:i:2");
        if (rdp.ShareDrives) lines.Add("drivestoredirect:s:*");
        return string.Concat(lines.Select(l => l + "\r\n"));
    }

    /// <summary>Nombre de archivo a partir del nombre del servidor (sin / : \ ni caracteres de control).</summary>
    public static string FileName(string serverName)
    {
        var cleaned = new string([.. serverName.Select(c => c is '/' or ':' or '\\' || char.IsControl(c) ? '-' : c)]).Trim();
        foreach (var bad in Path.GetInvalidFileNameChars()) cleaned = cleaned.Replace(bad, '-');
        return (cleaned.Length == 0 ? "servidor" : cleaned) + ".rdp";
    }

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SentryBox", "rdp");

    /// <summary>Escribe el .rdp en %LOCALAPPDATA%\SentryBox\rdp y lo abre con Conexión a Escritorio remoto.</summary>
    public static string Open(Server server, string? folder = null)
    {
        var rdp = server.Rdp ?? throw new InvalidOperationException($"{server.Name} no tiene RDP configurado.");
        var dir = folder ?? Folder;
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, FileName(server.Name));
        // mstsc lee el .rdp en UTF-16 con BOM sin problemas con tildes en usuario o nombre.
        File.WriteAllText(file, FileContents(server.Host, rdp), Encoding.Unicode);
        Process.Start(new ProcessStartInfo("mstsc.exe", $"\"{file}\"") { UseShellExecute = false });
        return file;
    }
}
