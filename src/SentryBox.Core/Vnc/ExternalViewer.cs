namespace SentryBox.Core.Vnc;

/// <summary>Visores VNC de Windows que hablan el cifrado de RealVNC: respaldo cuando el visor integrado no puede.</summary>
public enum ExternalVncViewer { TigerVnc, RealVnc }

public static class ExternalViewers
{
    /// <summary>Orden de preferencia (como en la Mac): TigerVNC es libre y no pide cuenta; RealVNC Viewer sí.</summary>
    public static readonly IReadOnlyList<ExternalVncViewer> Preferred = [ExternalVncViewer.TigerVnc, ExternalVncViewer.RealVnc];

    public static string DisplayName(ExternalVncViewer v) => v switch
    {
        ExternalVncViewer.TigerVnc => "TigerVNC",
        _ => "RealVNC Viewer",
    };

    public static string DownloadUrl(ExternalVncViewer v) => v switch
    {
        ExternalVncViewer.TigerVnc => "https://tigervnc.org",
        _ => "https://www.realvnc.com/es/connect/download/viewer/",
    };

    /// <summary>Dónde suele instalarse cada visor (64 y 32 bits).</summary>
    public static IEnumerable<string> Candidates(ExternalVncViewer v, string programFiles, string programFilesX86) => v switch
    {
        ExternalVncViewer.TigerVnc =>
        [
            Path.Combine(programFiles, "TigerVNC", "vncviewer.exe"),
            Path.Combine(programFilesX86, "TigerVNC", "vncviewer.exe"),
        ],
        _ =>
        [
            Path.Combine(programFiles, "RealVNC", "VNC Viewer", "vncviewer.exe"),
            Path.Combine(programFilesX86, "RealVNC", "VNC Viewer", "vncviewer.exe"),
        ],
    };

    /// <summary>El ejecutable instalado de ese visor, o null.</summary>
    public static string? Find(ExternalVncViewer v, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return Candidates(v, pf, pf86).FirstOrDefault(exists);
    }

    /// <summary>El primer visor capaz que esté instalado.</summary>
    public static (ExternalVncViewer Viewer, string Path)? FirstInstalled(Func<string, bool>? exists = null)
    {
        foreach (var v in Preferred)
            if (Find(v, exists) is { } path) return (v, path);
        return null;
    }

    /// <summary>"host::puerto" («::» es puerto, no número de pantalla); IPv6 entre corchetes.
    /// TigerVNC muestra la flecha del sistema cuando el servidor (RealVNC) manda un cursor invisible.</summary>
    public static IReadOnlyList<string> Arguments(ExternalVncViewer v, string host, int port)
    {
        var h = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        var address = $"{h}::{port}";
        return v == ExternalVncViewer.TigerVnc ? ["-AlwaysCursor=1", "-CursorType=System", address] : [address];
    }
}
