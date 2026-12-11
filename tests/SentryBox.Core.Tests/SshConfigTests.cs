using SentryBox.Core;

namespace SentryBox.Core.Tests;

public sealed class SshConfigParserTests
{
    private const string Sample = """
        # comentario
        Host *
            ServerAliveInterval 30

        Host app app-prod
            HOSTNAME 192.0.2.5
            User root

        Host bastion
            HostName bastion.example.com
            Port 2222
            IdentityFile ~/.ssh/id_ed25519
            ProxyJump salto

        Match host x
            User nadie

        Include ~/.ssh/otros
        """;

    [Fact]
    public void ParsesHosts()
    {
        Assert.Equal(
        [
            new ImportedHost("app", "192.0.2.5", "root", 22, null, null),
            new ImportedHost("app-prod", "192.0.2.5", "root", 22, null, null),
            new ImportedHost("bastion", "bastion.example.com", null, 2222, "~/.ssh/id_ed25519", "salto"),
        ], SshConfigParser.Parse(Sample));
    }

    [Fact]
    public void MatchBlockIgnored() => Assert.DoesNotContain(SshConfigParser.Parse(Sample), h => h.User == "nadie");

    [Fact]
    public void HostNameDefaultsToAlias()
    {
        var h = Assert.Single(SshConfigParser.Parse("Host solo\n  User x\n"));
        Assert.Equal("solo", h.HostName);
        Assert.Equal(22, h.Port);
    }

    [Fact]
    public void EqualsSeparator()
    {
        var h = Assert.Single(SshConfigParser.Parse("Host a\n  HostName=1.2.3.4\n  Port = 2200\n"));
        Assert.Equal("1.2.3.4", h.HostName);
        Assert.Equal(2200, h.Port);
    }

    [Fact]
    public void WindowsLineEndingsAndQuotes()
    {
        var h = Assert.Single(SshConfigParser.Parse("Host a\r\n  HostName 1.2.3.4\r\n  IdentityFile \"C:\\Users\\x y\\.ssh\\k\"\r\n"));
        Assert.Equal(@"C:\Users\x y\.ssh\k", h.IdentityFile);
    }

    [Fact]
    public void FirstValueWins()
    {
        var h = Assert.Single(SshConfigParser.Parse("Host a\n  User uno\n  User dos\n"));
        Assert.Equal("uno", h.User);
    }

    [Fact]
    public void Includes() =>
        Assert.Equal(["work_config", "conf.d/*", "otro"], SshConfigParser.Includes("Include work_config\n# Include no\nInclude conf.d/* otro\n"));

    [Fact]
    public void AccessUsesKeyOrAgentAndLocalUser()
    {
        var withKey = new ImportedHost("a", "1.1.1.1", null, 22, "~/.ssh/k", "salto").SshAccess("local");
        Assert.Equal(new SshAccess(22, "local", new SshAuth.Key("~/.ssh/k"), "salto"), withKey);
        Assert.IsType<SshAuth.Agent>(new ImportedHost("a", "1.1.1.1", "u", 22, null, null).SshAccess("local").Auth);
    }
}

public sealed class SshConfigLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbssh-" + Guid.NewGuid().ToString("N")[..6]);

    public SshConfigLoaderTests() => Directory.CreateDirectory(Path.Combine(_dir, "conf.d"));
    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void FollowsRelativeInclude()
    {
        var config = Write("config", "Include trabajo_config\nHost propio\n  HostName 1.1.1.1\n");
        Write("trabajo_config", "Host servidor26\n  HostName 192.0.2.26\n  User admin\n");
        var hosts = SshConfigLoader.Load(config);
        Assert.Equal(["propio", "servidor26"], hosts.Select(h => h.Alias).Order());
        Assert.Equal("admin", hosts.Single(h => h.Alias == "servidor26").User);
    }

    [Fact]
    public void IncludeWithWildcard()
    {
        var config = Write("config", "Include conf.d/*\n");
        Write(Path.Combine("conf.d", "uno"), "Host a\n  HostName 1.1.1.1\n");
        Write(Path.Combine("conf.d", "dos"), "Host b\n  HostName 2.2.2.2\n");
        Assert.Equal(["a", "b"], SshConfigLoader.Load(config).Select(h => h.Alias).Order());
    }

    [Fact]
    public void IncludeCycleStops()
    {
        var config = Write("config", "Include otro\nHost a\n  HostName 1.1.1.1\n");
        Write("otro", "Include config\nHost b\n  HostName 2.2.2.2\n");
        Assert.Equal(["a", "b"], SshConfigLoader.Load(config).Select(h => h.Alias).Order());
    }

    [Fact]
    public void AbsoluteWindowsInclude()
    {
        var other = Write("absoluto", "Host z\n  HostName 9.9.9.9\n");
        var config = Write("config", $"Include \"{other}\"\n");
        Assert.Equal("z", Assert.Single(SshConfigLoader.Load(config)).Alias);
    }

    [Fact]
    public void MergesAliasesOfSameHost()
    {
        var config = Write("config", "Host produccion servidor30\n  HostName 192.0.2.30\n  User admin\n");
        Assert.Equal(["produccion"], SshConfigLoader.Load(config).Select(h => h.Alias));
    }

    [Fact]
    public void MissingFileGivesNothing() => Assert.Empty(SshConfigLoader.Load(Path.Combine(_dir, "no", "existe")));

    [Fact]
    public void MatchByAliasOrAddress()
    {
        var hosts = new[]
        {
            new ImportedHost("server26", "192.0.2.26", "Administrador", 22, "~/.ssh/work_ed25519", null),
            new ImportedHost("otro", "192.0.2.30", null, 2222, null, null),
        };
        Assert.Equal("server26", SshConfigLoader.Match(hosts, "server26", 22)?.Alias);
        Assert.Equal("server26", SshConfigLoader.Match(hosts, "192.0.2.26", 22)?.Alias);
        Assert.Null(SshConfigLoader.Match(hosts, "192.0.2.30", 22));
        Assert.Equal("otro", SshConfigLoader.Match(hosts, "192.0.2.30", 2222)?.Alias);
    }

    [Theory]
    [InlineData("*", "abc", true)]
    [InlineData("*.conf", "a.conf", true)]
    [InlineData("*.conf", "a.txt", false)]
    [InlineData("h?st", "host", true)]
    [InlineData("[ab]x", "bx", true)]
    [InlineData("[!ab]x", "bx", false)]
    public void Glob(string glob, string name, bool matches) =>
        Assert.Equal(matches, System.Text.RegularExpressions.Regex.IsMatch(name, "^" + SshConfigLoader.GlobToRegex(glob) + "$"));
}

public sealed class ImportPlanTests
{
    private static readonly ImportedHost H30 = new("produccion", "192.0.2.30", "admin", 22, "~/.ssh/trabajo_ed25519", null);

    [Fact]
    public void AddsSshToExistingByAddress()
    {
        var s30 = new Server(Guid.NewGuid(), "Servidor 30", "Oficina", "192.0.2.30", ServerOS.Windows, Vnc: new VncAccess(5900, true));
        Assert.Equal([new ImportPlanItem(H30, ImportAction.AddSsh(s30.Id))], ImportPlan.Make([H30], [s30]));
    }

    [Fact]
    public void MatchesByNameToo()
    {
        var s = new Server(Guid.NewGuid(), "produccion", "", "produccion.local", ServerOS.Windows, Rdp: new RdpAccess());
        Assert.Equal(ImportAction.AddSsh(s.Id), Assert.Single(ImportPlan.Make([H30], [s])).Action);
    }

    [Fact]
    public void SkipsServerThatAlreadyHasSsh()
    {
        var s = new Server(Guid.NewGuid(), "x", "", "192.0.2.30", ServerOS.Windows, Ssh: new SshAccess(22, "a", new SshAuth.Agent()));
        Assert.Empty(ImportPlan.Make([H30], [s]));
    }

    [Fact]
    public void NewForUnknown() => Assert.Equal([new ImportPlanItem(H30, ImportAction.New)], ImportPlan.Make([H30], []));

    [Fact]
    public void ApplyKeepsVncAndOsAndAddsNewToGroup()
    {
        var s30 = new Server(Guid.NewGuid(), "Servidor 30", "Oficina", "192.0.2.30", ServerOS.Windows, Vnc: new VncAccess(5900, true));
        var n = new ImportedHost("app", "192.0.2.5", "deployer", 22, null, null);
        var result = ImportPlan.Apply([s30], ImportPlan.Make([H30, n], [s30]), "Nuevos", "local");

        Assert.Equal(2, result.Count);
        var merged = result.Single(s => s.Id == s30.Id);
        Assert.Equal(s30 with { Ssh = new SshAccess(22, "admin", new SshAuth.Key("~/.ssh/trabajo_ed25519")) }, merged);
        Assert.Equal(("app", ServerOS.Linux, "Nuevos"), (result[1].Name, result[1].Os, result[1].Group));
    }
}

public sealed class SshBannerTests
{
    [Theory]
    [InlineData("SSH-2.0-OpenSSH_for_Windows_9.5", ServerOS.Windows)]
    [InlineData("SSH-2.0-OpenSSH_9.6p1 Ubuntu-3ubuntu13", ServerOS.Linux)]
    [InlineData("hola\nSSH-2.0-dropbear_2022.83", ServerOS.Linux)]
    public void Detects(string banner, ServerOS os) => Assert.Equal(os, SshBanner.OsFromBanner(banner));

    [Fact]
    public void NoBanner() => Assert.Null(SshBanner.OsFromBanner("HTTP/1.1 400 Bad Request"));
}

public sealed class SshPathsTests
{
    [Fact]
    public void ExpandsHome()
    {
        Assert.Equal(Path.Combine(SshPaths.Home, ".ssh", "k"), SshPaths.ExpandHome("~/.ssh/k"));
        Assert.Equal(@"C:\x", SshPaths.ExpandHome(@"C:\x"));
    }

    [Fact]
    public void JumpSpec()
    {
        Assert.Equal(("admin", "salto.example.com", 2222), SshConnector.ParseJump("admin@salto.example.com:2222"));
        Assert.Equal(((string?)null, "salto", (int?)null), SshConnector.ParseJump("salto"));
        Assert.Equal(("u", "fe80::1", 22), SshConnector.ParseJump("u@[fe80::1]:22"));
        Assert.Equal(((string?)null, "fe80::1", (int?)null), SshConnector.ParseJump("fe80::1"));
    }
}
