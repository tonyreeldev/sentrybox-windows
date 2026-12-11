using SentryBox.Core;

namespace SentryBox.Core.Tests;

public sealed class ServerStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-" + Guid.NewGuid());

    public ServerStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    internal static Server Linux(string name = "app-prod", string group = "Oficina") =>
        new(Guid.NewGuid(), name, group, "192.0.2.5", ServerOS.Linux,
            Ssh: new SshAccess(22, "root", new SshAuth.Password()), Watch: true);

    internal static Server WindowsVnc(string name = "Servidor 30", string group = "Clientes") =>
        new(Guid.NewGuid(), name, group, "192.0.2.20", ServerOS.Windows, Vnc: new VncAccess(5900, true));

    [Fact]
    public void RoundTrip()
    {
        var store = new ServerStore(Path.Combine(_dir, "servers.json"));
        var servers = new[] { Linux(), WindowsVnc() };
        store.Save(servers);
        Assert.Equal(servers, store.Load());
    }

    [Fact]
    public void MissingFileIsEmpty()
    {
        var store = new ServerStore(Path.Combine(_dir, "nope", "servers.json"));
        Assert.Empty(store.Load());
    }

    [Fact]
    public void SaveCreatesTheFolder()
    {
        var file = Path.Combine(_dir, "nueva", "servers.json");
        new ServerStore(file).Save([Linux()]);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void CorruptFileIsSetAsideNeverOverwritten()
    {
        var file = Path.Combine(_dir, "servers.json");
        File.WriteAllText(file, "{no es json");
        var store = new ServerStore(file);
        Assert.Empty(store.Load());
        Assert.False(File.Exists(file));
        var corrupt = Directory.GetFiles(_dir, "servers.json.corrupt-*");
        Assert.Single(corrupt);
        Assert.Equal("{no es json", File.ReadAllText(corrupt[0]));
        // El original quedó a salvo: se puede volver a guardar.
        store.Save([Linux()]);
        Assert.Single(store.Load());
    }

    [Fact]
    public void UnreadableFileBlocksSaving()
    {
        var file = Path.Combine(_dir, "servers.json");
        Directory.CreateDirectory(file); // una carpeta con ese nombre: no se puede leer como archivo
        var store = new ServerStore(file);
        Assert.ThrowsAny<Exception>(() => store.Load());
        var ex = Assert.Throws<ServerStoreException>(() => store.Save([Linux()]));
        Assert.Contains("no se guarda nada", ex.Message);
    }

    [Fact]
    public void GroupedOrder()
    {
        var servers = new[]
        {
            Linux("srv10", "Oficina"), Linux("srv9", "Oficina"),
            WindowsVnc("a", "Clientes"), WindowsVnc("b", ""), WindowsVnc("c", "  "),
        };
        var grouped = ServerStore.Grouped(servers);
        Assert.Equal(["Clientes", "Oficina", "Sin grupo"], grouped.Select(g => g.Group));
        Assert.Equal(["srv9", "srv10"], grouped[1].Servers.Select(s => s.Name));
        Assert.Equal(["b", "c"], grouped[2].Servers.Select(s => s.Name));
    }

    [Fact]
    public void NaturalOrderIgnoresCaseAndAccents()
    {
        var names = new[] { "Zeta", "árbol", "srv2", "Srv10", "beta" };
        var sorted = names.Order(NaturalComparer.Instance).ToArray();
        Assert.Equal(["árbol", "beta", "srv2", "Srv10", "Zeta"], sorted);
    }
}
