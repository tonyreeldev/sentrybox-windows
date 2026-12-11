using System.Text.Json.Nodes;
using SentryBox.Core;

namespace SentryBox.Core.Tests;

public class ServerJsonTests
{
    // Así escribe servers.json la versión de Mac (Swift Codable, claves ordenadas, nil omitido).
    private const string MacJson = """
    [
      {
        "group" : "Oficina",
        "host" : "192.0.2.5",
        "id" : "6F9619FF-8B86-D011-B42D-00C04FC964FF",
        "name" : "app-prod",
        "os" : "linux",
        "ssh" : {
          "auth" : { "key" : { "path" : "\/Users\/demo\/.ssh\/id_ed25519" } },
          "port" : 22,
          "proxyJump" : "bastion",
          "user" : "deployer"
        },
        "watch" : true
      },
      {
        "group" : "",
        "host" : "192.0.2.20",
        "id" : "0B5D1F3E-1C2A-4B7E-9C11-2F6D7A8B9C00",
        "name" : "Servidor 30",
        "os" : "windows",
        "rdp" : { "port" : 3389, "shareDrives" : false, "user" : "admin" },
        "ssh" : { "auth" : { "password" : {} }, "port" : 22, "user" : "admin" },
        "vnc" : { "hasPassword" : true, "port" : 5900, "viewer" : "realVNC" },
        "watch" : false
      },
      {
        "group" : "Casa",
        "host" : "192.0.2.30",
        "id" : "A1B2C3D4-0000-4000-8000-000000000001",
        "name" : "nas",
        "os" : "linux",
        "ssh" : { "auth" : { "agent" : {} }, "port" : 2222, "user" : "root" },
        "watch" : false
      }
    ]
    """;

    [Fact]
    public void ReadsTheMacFile()
    {
        var servers = ServerJson.Decode(MacJson);
        Assert.Equal(3, servers.Count);

        var a = servers[0];
        Assert.Equal(Guid.Parse("6F9619FF-8B86-D011-B42D-00C04FC964FF"), a.Id);
        Assert.Equal("app-prod", a.Name);
        Assert.Equal(ServerOS.Linux, a.Os);
        Assert.True(a.Watch);
        Assert.Equal(new SshAccess(22, "deployer", new SshAuth.Key("/Users/demo/.ssh/id_ed25519"), "bastion"), a.Ssh);
        Assert.Null(a.Vnc);
        Assert.Null(a.Rdp);

        var b = servers[1];
        Assert.Equal(ServerOS.Windows, b.Os);
        Assert.IsType<SshAuth.Password>(b.Ssh!.Auth);
        Assert.Null(b.Ssh.ProxyJump);
        Assert.Equal(new VncAccess(5900, true, "realVNC", null), b.Vnc);
        Assert.Equal(new RdpAccess(3389, "admin", null, null, false), b.Rdp);

        Assert.IsType<SshAuth.Agent>(servers[2].Ssh!.Auth);
        Assert.Equal(2222, servers[2].Ssh!.Port);
    }

    [Fact]
    public void RoundTripKeepsEverything()
    {
        var servers = ServerJson.Decode(MacJson);
        Assert.Equal(servers, ServerJson.Decode(ServerJson.Encode(servers)));
    }

    [Fact]
    public void WritesTheSameShapeAsTheMac()
    {
        var mac = JsonNode.Parse(MacJson)!;
        var ours = JsonNode.Parse(ServerJson.Encode(ServerJson.Decode(MacJson)))!;
        Assert.True(JsonNode.DeepEquals(mac, ours), ours.ToJsonString());
    }

    [Fact]
    public void KeysAreSortedAndNullsOmitted()
    {
        var s = new Server(Guid.Parse("A1B2C3D4-0000-4000-8000-000000000001"), "x", "", "192.0.2.1", ServerOS.Linux,
            Rdp: new RdpAccess(3389, null, null, null, true));
        var json = ServerJson.Encode([s]);
        Assert.DoesNotContain("null", json);
        Assert.True(json.IndexOf("\"group\"") < json.IndexOf("\"host\"") && json.IndexOf("\"host\"") < json.IndexOf("\"id\""));
        Assert.Contains("\"A1B2C3D4-0000-4000-8000-000000000001\"", json);
        Assert.Contains("\"shareDrives\": true", json);
    }

    [Fact]
    public void UnknownAuthIsRejected()
    {
        var bad = MacJson.Replace("\"agent\" : {}", "\"magic\" : {}");
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ServerJson.Decode(bad));
    }
}
