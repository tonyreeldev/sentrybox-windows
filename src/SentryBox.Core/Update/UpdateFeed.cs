using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SentryBox.Core.Update;

/// <summary>Versión comparable por números: «v0.3.10» &gt; «0.3.9»; «1.0» = «1.0.0».</summary>
public sealed record AppVersion(IReadOnlyList<int> Parts) : IComparable<AppVersion>
{
    public static AppVersion? Parse(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        var plus = t.IndexOfAny(['+', '-']);
        if (plus >= 0) t = t[..plus];
        if (t.Length == 0) return null;
        var parts = new List<int>();
        foreach (var p in t.Split('.'))
        {
            if (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
            parts.Add(n);
        }
        while (parts.Count < 3) parts.Add(0);
        return new AppVersion(parts);
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < Math.Max(Parts.Count, other.Parts.Count); i++)
        {
            var a = i < Parts.Count ? Parts[i] : 0;
            var b = i < other.Parts.Count ? other.Parts[i] : 0;
            if (a != b) return a.CompareTo(b);
        }
        return 0;
    }

    public bool Equals(AppVersion? other) => other is not null && CompareTo(other) == 0;
    public override int GetHashCode() => string.Join('.', Parts.Reverse().SkipWhile(p => p == 0).Reverse()).GetHashCode();
    public override string ToString() => string.Join('.', Parts);

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;
    public static bool operator >=(AppVersion a, AppVersion b) => a.CompareTo(b) >= 0;
    public static bool operator <=(AppVersion a, AppVersion b) => a.CompareTo(b) <= 0;
}

/// <summary>Una versión publicada con su instalador.</summary>
public sealed record UpdateRelease(AppVersion Version, string Tag, Uri InstallerUrl, string AssetName);

/// <summary>Las releases de GitHub de sentrybox-windows (o un canal de prueba con SENTRYBOX_UPDATE_FEED).</summary>
public static class UpdateFeed
{
    public const string Repo = "tonyreeldev/sentrybox-windows";
    public static readonly Uri DefaultUrl = new($"https://api.github.com/repos/{Repo}/releases/latest");
    public const string FeedVariable = "SENTRYBOX_UPDATE_FEED";

    /// <summary>El canal: la variable de entorno (p. ej. file:///C:/canal/latest.json) o el de GitHub.</summary>
    public static Uri Url() =>
        Environment.GetEnvironmentVariable(FeedVariable) is { Length: > 0 } v && Uri.TryCreate(v, UriKind.Absolute, out var u) ? u : DefaultUrl;

    /// <summary>Nombre del instalador de una versión: SentryBox-0.3.0-setup-x64.exe.</summary>
    public static string AssetName(AppVersion v) => $"SentryBox-{v}-setup-x64.exe";

    /// <summary>
    /// Lee releases/latest. null si es borrador o preliminar, el tag no es una versión, falta el instalador de esa
    /// versión o su dirección no es https (ni file:, para el canal de prueba).
    /// </summary>
    public static UpdateRelease? Parse(string json)
    {
        try
        {
            var root = JsonDocument.Parse(json).RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
            var tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            if (AppVersion.Parse(tag) is not { } version) return null;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
            var wanted = AssetName(version);
            foreach (var a in assets.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object) continue;
                var name = a.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (!string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)) continue;
                var url = a.TryGetProperty("browser_download_url", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeFile))
                    return null;
                return new UpdateRelease(version, tag, uri, wanted);
            }
            return null;
        }
        catch (JsonException) { return null; }
    }

    private static bool Bool(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
}

/// <summary>Instalar al cerrar: un proceso aparte espera a que SentryBox termine y ejecuta el instalador en silencio.</summary>
public static class UpdateInstallScript
{
    public static readonly string[] SilentArgs = ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-"];

    /// <summary>
    /// Script de Windows PowerShell 5.1 (siempre presente): espera al proceso, instala y, si se pide, vuelve a abrir la app.
    /// Las rutas van entre comillas simples (las de dentro se duplican).
    /// </summary>
    public static string Build(int pid, string installer, string? relaunch)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var sb = new StringBuilder();
        sb.Append("$ErrorActionPreference='SilentlyContinue'; ");
        sb.Append($"Wait-Process -Id {pid.ToString(CultureInfo.InvariantCulture)} -Timeout 120; ");
        sb.Append($"$p = Start-Process -FilePath {Q(installer)} -ArgumentList {string.Join(',', SilentArgs.Select(Q))} -PassThru -Wait; ");
        if (relaunch is not null) sb.Append($"Start-Process -FilePath {Q(relaunch)}");
        return sb.ToString().TrimEnd(' ', ';');
    }

    /// <summary>Argumentos de powershell.exe con el script codificado (sin problemas de comillas).</summary>
    public static string Arguments(string script) =>
        "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
}
