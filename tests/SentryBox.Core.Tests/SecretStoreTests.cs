using SentryBox.Core;

namespace SentryBox.Core.Tests;

public class SecretStoreTests
{
    public static IEnumerable<object[]> Stores()
    {
        yield return [new MemorySecretStore()];
        // El Administrador de credenciales solo existe en Windows; en Mac esta fila no se agrega.
        if (OperatingSystem.IsWindows())
            yield return [new WindowsCredentialStore("SentryBoxTest-" + Guid.NewGuid().ToString("N"))];
    }

    [Theory]
    [MemberData(nameof(Stores))]
    public void SetGetDelete(ISecretStore store)
    {
        var account = SecretAccounts.Account(Guid.NewGuid(), SecretKind.Ssh);
        Assert.Null(store.Get(account));
        store.Set("contraseña con ñ y \"comillas\"", account);
        Assert.Equal("contraseña con ñ y \"comillas\"", store.Get(account));
        store.Set("otra", account);
        Assert.Equal("otra", store.Get(account));
        Assert.Contains(account, store.Accounts());
        store.Delete(account);
        Assert.Null(store.Get(account));
        Assert.DoesNotContain(account, store.Accounts());
        store.Delete(account); // borrar algo que no está no falla
    }

    [Fact]
    public void ForgetServerDeletesBothSecrets()
    {
        var store = new MemorySecretStore();
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        store.Set("a", SecretAccounts.Account(id, SecretKind.Ssh));
        store.Set("b", SecretAccounts.Account(id, SecretKind.Vnc));
        store.Set("c", SecretAccounts.Account(other, SecretKind.Ssh));
        SecretAccounts.ForgetServer(store, id);
        Assert.Equal([SecretAccounts.Account(other, SecretKind.Ssh)], store.Accounts());
    }
}
