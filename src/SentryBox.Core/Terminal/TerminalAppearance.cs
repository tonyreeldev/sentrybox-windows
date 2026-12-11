using System.Text.Json;
using System.Text.Json.Nodes;

namespace SentryBox.Core;

/// <summary>Esquema de colores de terminal: fondo, texto, cursor, selección y los 16 colores ANSI (#RRGGBB).</summary>
public sealed record TerminalColors(string Background, string Foreground, string Cursor, string Selection, IReadOnlyList<string> Ansi)
{
    /// <summary>Campbell: el esquema predeterminado de Windows Terminal.</summary>
    public static readonly TerminalColors Campbell = new("#0C0C0C", "#CCCCCC", "#FFFFFF", "#FFFFFF",
    [
        "#0C0C0C", "#C50F1F", "#13A10E", "#C19C00", "#0037DA", "#881798", "#3A96DD", "#CCCCCC",
        "#767676", "#E74856", "#16C60C", "#F9F1A5", "#3B78FF", "#B4009E", "#61D6D6", "#F2F2F2",
    ]);

    internal static readonly string[] AnsiKeys =
    [
        "black", "red", "green", "yellow", "blue", "purple", "cyan", "white",
        "brightBlack", "brightRed", "brightGreen", "brightYellow", "brightBlue", "brightPurple", "brightCyan", "brightWhite",
    ];
}

/// <summary>Fuente y colores de la terminal. Font es null si no hay preferencia (se usa la de la app).</summary>
public sealed record TerminalAppearance(string? Font, double FontSizePt, TerminalColors Colors, string Source)
{
    /// <summary>De qué perfil de Windows Terminal salió (null = apariencia propia de SentryBox).</summary>
    public string? ProfileName { get; init; }

    public static readonly TerminalAppearance Default = new(null, 10, new TerminalColors("#101218", "#F3F4F6", "#FB923C", "#FB923C",
        TerminalColors.Campbell.Ansi), "SentryBox");
}

/// <summary>Lee la personalización de Windows Terminal (fuente, tamaño y esquema de colores del perfil predeterminado),
/// para que las pestañas de SentryBox se vean como tu terminal.</summary>
public static class WindowsTerminalSettings
{
    /// <summary>settings.json de Windows Terminal (tienda, Preview o instalación sin paquete), el primero que exista.</summary>
    public static string? FindSettings()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] candidates =
        [
            Path.Combine(local, "Packages", "Microsoft.WindowsTerminal_8wekyb3d8bbwe", "LocalState", "settings.json"),
            Path.Combine(local, "Packages", "Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe", "LocalState", "settings.json"),
            Path.Combine(local, "Microsoft", "Windows Terminal", "settings.json"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>La apariencia de un perfil de Windows Terminal (null = el predeterminado), o la de SentryBox si no hay
    /// configuración o no se puede leer. Se lee cada vez: un cambio en Windows Terminal vale para la próxima pestaña.</summary>
    public static TerminalAppearance Load(string? path = null, string? profileId = null)
    {
        path ??= FindSettings();
        if (path is null) return TerminalAppearance.Default;
        try { return Parse(File.ReadAllText(path), profileId) ?? TerminalAppearance.Default; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return TerminalAppearance.Default; }
    }

    /// <summary>Los perfiles de Windows Terminal (visibles e invisibles) y el id del predeterminado; vacío si no hay.</summary>
    public static WtProfiles LoadProfiles(string? path = null)
    {
        path ??= FindSettings();
        if (path is null) return WtProfiles.None;
        try { return ParseProfiles(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return WtProfiles.None; }
    }

    private static JsonObject? Root(string json) => JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    }) as JsonObject;

    private static (List<JsonObject> List, JsonObject? Defaults, string? DefaultId) ProfileNodes(JsonObject root)
    {
        var profiles = root["profiles"];
        var defaults = (profiles as JsonObject)?["defaults"] as JsonObject;
        var list = (profiles is JsonArray a ? a : (profiles as JsonObject)?["list"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        return (list, defaults, Str(root, "defaultProfile"));
    }

    private static bool Matches(JsonObject p, string? id) =>
        id is not null && (string.Equals(Str(p, "guid"), id, StringComparison.OrdinalIgnoreCase)
                           || string.Equals(Str(p, "name"), id, StringComparison.OrdinalIgnoreCase));

    public static WtProfiles ParseProfiles(string json)
    {
        if (Root(json) is not { } root) return WtProfiles.None;
        var (list, defaults, defaultId) = ProfileNodes(root);
        var profiles = list.Select(p => new WtProfile(
            Str(p, "guid") ?? Str(p, "name") ?? "",
            Str(p, "name") ?? "Sin nombre",
            Str(p, "commandline") ?? (defaults is null ? null : Str(defaults, "commandline")),
            Str(p, "startingDirectory") ?? (defaults is null ? null : Str(defaults, "startingDirectory")),
            p["hidden"] is JsonValue h && h.TryGetValue<bool>(out var hidden) && hidden,
            Str(p, "source"))).Where(p => p.Id.Length > 0).ToList();
        var def = profiles.FirstOrDefault(p => string.Equals(p.Id, defaultId, StringComparison.OrdinalIgnoreCase)
                                               || string.Equals(p.Name, defaultId, StringComparison.OrdinalIgnoreCase));
        return new WtProfiles(profiles, def?.Id);
    }

    /// <summary>El perfil pedido (o el predeterminado si no existe o es null) sobre «defaults»; fuente con el formato
    /// nuevo (font.face/size) o el antiguo (fontFace/fontSize).</summary>
    public static TerminalAppearance? Parse(string json, string? profileId = null)
    {
        if (Root(json) is not { } root) return null;
        var (list, defaults, defaultGuid) = ProfileNodes(root);
        var profile = list.FirstOrDefault(p => Matches(p, profileId)) ?? list.FirstOrDefault(p => Matches(p, defaultGuid));

        string? Pick(Func<JsonObject, string?> get) => (profile is null ? null : get(profile)) ?? (defaults is null ? null : get(defaults));
        var face = Pick(p => Str(p["font"] as JsonObject, "face") ?? Str(p, "fontFace"));
        var size = Pick(p => Num(p["font"] as JsonObject, "size") ?? Num(p, "fontSize"));
        var schemeName = Pick(p => p["colorScheme"] is JsonValue v ? Str(v) : Str(p["colorScheme"] as JsonObject, "dark")) ?? "Campbell";

        var colors = FindScheme(root["schemes"] as JsonArray, schemeName) ?? TerminalColors.Campbell;
        // El perfil puede cambiar fondo, texto y cursor por encima del esquema.
        colors = colors with
        {
            Background = Color(Pick(p => Str(p, "background"))) ?? colors.Background,
            Foreground = Color(Pick(p => Str(p, "foreground"))) ?? colors.Foreground,
            Cursor = Color(Pick(p => Str(p, "cursorColor"))) ?? colors.Cursor,
            Selection = Color(Pick(p => Str(p, "selectionBackground"))) ?? colors.Selection,
        };
        var pt = double.TryParse(size, System.Globalization.CultureInfo.InvariantCulture, out var s) && s is > 4 and < 72 ? s : 12;
        var name = profile is null ? null : Str(profile, "name");
        return new TerminalAppearance(face ?? "Cascadia Mono", pt, colors, "Windows Terminal") { ProfileName = name };
    }

    private static TerminalColors? FindScheme(JsonArray? schemes, string name)
    {
        var o = schemes?.OfType<JsonObject>().FirstOrDefault(x => string.Equals(Str(x, "name"), name, StringComparison.OrdinalIgnoreCase));
        if (o is null) return null;
        var c = TerminalColors.Campbell;
        var ansi = TerminalColors.AnsiKeys.Select((k, i) => Color(Str(o, k)) ?? c.Ansi[i]).ToList();
        var fg = Color(Str(o, "foreground")) ?? c.Foreground;
        return new TerminalColors(Color(Str(o, "background")) ?? c.Background, fg,
            Color(Str(o, "cursorColor")) ?? fg, Color(Str(o, "selectionBackground")) ?? fg, ansi);
    }

    private static string? Str(JsonObject? o, string key) => o?[key] is JsonValue v ? Str(v) : null;
    private static string? Str(JsonValue v) => v.TryGetValue<string>(out var s) ? s : null;
    private static string? Num(JsonObject? o, string key) =>
        o?[key] is JsonValue v ? v.TryGetValue<double>(out var d) ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : Str(v) : null;

    /// <summary>Solo #RGB o #RRGGBB (Windows Terminal también admite nombres como «terminalBackground»: se ignoran).</summary>
    private static string? Color(string? s)
    {
        if (s is null || !s.StartsWith('#')) return null;
        if (s.Length == 4) return $"#{s[1]}{s[1]}{s[2]}{s[2]}{s[3]}{s[3]}".ToUpperInvariant();
        return s.Length == 7 && s[1..].All(Uri.IsHexDigit) ? s.ToUpperInvariant() : null;
    }
}
