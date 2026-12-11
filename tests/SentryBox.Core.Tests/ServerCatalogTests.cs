using SentryBox.Core;

namespace SentryBox.Core.Tests;

public sealed class ServerCatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-" + Guid.NewGuid());
    private readonly MemorySecretStore _secrets = new();
    private readonly ServerCatalog _catalog;

    public ServerCatalogTests()
    {
        Directory.CreateDirectory(_dir);
        _catalog = new ServerCatalog(new ServerStore(Path.Combine(_dir, "servers.json")), _secrets);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private static Server Linux(SshAuth auth) =>
        new(Guid.NewGuid(), "app-prod", "", "192.0.2.5", ServerOS.Linux, Ssh: new SshAccess(22, "root", auth));

    private string? Secret(Guid id, SecretKind kind) => _secrets.Get(SecretAccounts.Account(id, kind));

    [Fact]
    public void AddThenEditKeepsOrderAndPersists()
    {
        var a = Linux(new SshAuth.Agent());
        var b = Linux(new SshAuth.Agent()) with { Name = "b" };
        _catalog.Save(a, null, null);
        _catalog.Save(b, null, null);
        _catalog.Save(a with { Name = "a2" }, null, null);
        Assert.Equal(["a2", "b"], _catalog.Servers.Select(s => s.Name));
        var reloaded = new ServerCatalog(new ServerStore(Path.Combine(_dir, "servers.json")), _secrets);
        reloaded.Load();
        Assert.Equal(_catalog.Servers, reloaded.Servers);
    }

    [Fact]
    public void PasswordsGoToTheSecretStoreNeverToTheFile()
    {
        var s = Linux(new SshAuth.Password()) with { Vnc = new VncAccess(5900, true) };
        _catalog.Save(s, "clave-ssh", "clave-vnc");
        Assert.Equal("clave-ssh", Secret(s.Id, SecretKind.Ssh));
        Assert.Equal("clave-vnc", Secret(s.Id, SecretKind.Vnc));
        var file = File.ReadAllText(Path.Combine(_dir, "servers.json"));
        Assert.DoesNotContain("clave-", file);
    }

    [Fact]
    public void BlankPasswordKeepsTheSavedOne()
    {
        var s = Linux(new SshAuth.Password());
        _catalog.Save(s, "uno", null);
        _catalog.Save(s with { Name = "renombrado" }, "", null);
        Assert.Equal("uno", Secret(s.Id, SecretKind.Ssh));
    }

    [Fact]
    public void SwitchingAwayFromPasswordForgetsIt()
    {
        var s = Linux(new SshAuth.Password()) with { Vnc = new VncAccess(5900, true) };
        _catalog.Save(s, "uno", "dos");
        _catalog.Save(s with { Ssh = s.Ssh! with { Auth = new SshAuth.Agent() }, Vnc = new VncAccess(5900, false) }, null, null);
        Assert.Null(Secret(s.Id, SecretKind.Ssh));
        Assert.Null(Secret(s.Id, SecretKind.Vnc));
    }

    [Fact]
    public void DeleteForgetsTheServerAndItsPasswords()
    {
        var s = Linux(new SshAuth.Password());
        var other = Linux(new SshAuth.Password());
        _catalog.Save(s, "uno", null);
        _catalog.Save(other, "otro", null);
        _catalog.Delete(s.Id);
        Assert.Equal([other], _catalog.Servers);
        Assert.Null(Secret(s.Id, SecretKind.Ssh));
        Assert.Equal("otro", Secret(other.Id, SecretKind.Ssh));
    }

    [Fact]
    public void FailedSaveChangesNothing()
    {
        var file = Path.Combine(_dir, "servers.json");
        Directory.CreateDirectory(file); // lectura imposible → guardado bloqueado
        var catalog = new ServerCatalog(new ServerStore(file), _secrets);
        Assert.ThrowsAny<Exception>(() => catalog.Load());
        var s = Linux(new SshAuth.Password());
        Assert.Throws<ServerStoreException>(() => catalog.Save(s, "uno", null));
        Assert.Empty(catalog.Servers);
        Assert.Null(Secret(s.Id, SecretKind.Ssh));
    }
}
