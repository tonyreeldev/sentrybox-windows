using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SentryBox.Core;

/// <summary>
/// Lee y escribe servers.json con la misma forma que la versión de Mac (Swift Codable):
/// claves ordenadas, campos vacíos omitidos, ids en mayúsculas y
/// la autenticación como <c>{"key":{"path":…}}</c>, <c>{"password":{}}</c> o <c>{"agent":{}}</c>.
/// Así la lista se puede copiar entre equipos.
/// </summary>
public static class ServerJson
{
    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Encode(IEnumerable<Server> servers) =>
        new JsonArray(servers.Select(s => (JsonNode)ToNode(s)).ToArray()).ToJsonString(Pretty);

    /// <exception cref="JsonException">Si el texto no es una lista de servidores válida.</exception>
    public static List<Server> Decode(string json)
    {
        var root = JsonNode.Parse(json) as JsonArray ?? throw new JsonException("Se esperaba una lista de servidores.");
        return root.Select(n => FromNode(n as JsonObject ?? throw new JsonException("Servidor inválido."))).ToList();
    }

    private static JsonObject Sorted(params (string Key, JsonNode? Value)[] fields)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in fields.Where(f => f.Value is not null).OrderBy(f => f.Key, StringComparer.Ordinal))
            obj[key] = value;
        return obj;
    }

    private static JsonObject ToNode(Server s) => Sorted(
        ("id", s.Id.ToString("D").ToUpperInvariant()),
        ("name", s.Name),
        ("group", s.Group),
        ("host", s.Host),
        ("os", s.Os == ServerOS.Windows ? "windows" : "linux"),
        ("ssh", s.Ssh is null ? null : Sorted(
            ("port", s.Ssh.Port), ("user", s.Ssh.User), ("auth", AuthNode(s.Ssh.Auth)), ("proxyJump", s.Ssh.ProxyJump))),
        ("vnc", s.Vnc is null ? null : Sorted(
            ("port", s.Vnc.Port), ("hasPassword", s.Vnc.HasPassword), ("viewer", s.Vnc.Viewer), ("user", s.Vnc.User))),
        ("rdp", s.Rdp is null ? null : Sorted(
            ("port", s.Rdp.Port), ("user", s.Rdp.User), ("width", s.Rdp.Width), ("height", s.Rdp.Height),
            ("shareDrives", s.Rdp.ShareDrives))),
        ("watch", s.Watch));

    private static JsonObject AuthNode(SshAuth auth) => auth switch
    {
        SshAuth.Key k => new JsonObject { ["key"] = new JsonObject { ["path"] = k.Path } },
        SshAuth.Password => new JsonObject { ["password"] = new JsonObject() },
        _ => new JsonObject { ["agent"] = new JsonObject() },
    };

    private static Server FromNode(JsonObject o)
    {
        var ssh = o["ssh"] as JsonObject;
        var vnc = o["vnc"] as JsonObject;
        var rdp = o["rdp"] as JsonObject;
        return new Server(
            Guid.Parse(Req<string>(o, "id")),
            Req<string>(o, "name"),
            Req<string>(o, "group"),
            Req<string>(o, "host"),
            Req<string>(o, "os") switch
            {
                "linux" => ServerOS.Linux,
                "windows" => ServerOS.Windows,
                var other => throw new JsonException($"Sistema desconocido: {other}"),
            },
            ssh is null ? null : new SshAccess(Req<int>(ssh, "port"), Req<string>(ssh, "user"),
                ParseAuth(ssh["auth"] as JsonObject), Opt<string>(ssh, "proxyJump")),
            vnc is null ? null : new VncAccess(Req<int>(vnc, "port"), Req<bool>(vnc, "hasPassword"),
                Opt<string>(vnc, "viewer"), Opt<string>(vnc, "user")),
            rdp is null ? null : new RdpAccess(Req<int>(rdp, "port"), Opt<string>(rdp, "user"),
                OptInt(rdp, "width"), OptInt(rdp, "height"), Req<bool>(rdp, "shareDrives")),
            Req<bool>(o, "watch"));
    }

    private static SshAuth ParseAuth(JsonObject? auth)
    {
        if (auth is null || auth.Count != 1) throw new JsonException("Autenticación SSH inválida.");
        var (kind, value) = auth.First();
        return kind switch
        {
            "password" => new SshAuth.Password(),
            "agent" => new SshAuth.Agent(),
            "key" => new SshAuth.Key(Req<string>(value as JsonObject ?? throw new JsonException("Clave inválida."), "path")),
            _ => throw new JsonException($"Autenticación SSH desconocida: {kind}"),
        };
    }

    private static T Req<T>(JsonObject o, string key)
    {
        try
        {
            return o[key] is { } n ? n.GetValue<T>() : throw new JsonException($"Falta «{key}».");
        }
        catch (InvalidOperationException e) { throw new JsonException($"«{key}» tiene un tipo inválido.", e); }
        catch (FormatException e) { throw new JsonException($"«{key}» tiene un formato inválido.", e); }
    }

    private static T? Opt<T>(JsonObject o, string key) where T : class => o[key] is null ? null : Req<T>(o, key);

    private static int? OptInt(JsonObject o, string key) => o[key] is null ? null : Req<int>(o, key);
}
