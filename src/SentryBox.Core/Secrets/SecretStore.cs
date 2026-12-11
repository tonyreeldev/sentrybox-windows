namespace SentryBox.Core;

public enum SecretKind { Ssh, Vnc }

/// <summary>
/// Dónde se guardan las contraseñas. En Windows: el Administrador de credenciales
/// (<see cref="WindowsCredentialStore"/>); en las pruebas: <see cref="MemorySecretStore"/>.
/// Nunca en archivos, argumentos, variables de entorno ni registros.
/// </summary>
public interface ISecretStore
{
    string? Get(string account);
    void Set(string secret, string account);
    /// <summary>Borrar algo que no está no es un error.</summary>
    void Delete(string account);
    IReadOnlyList<string> Accounts();
}

public static class SecretAccounts
{
    /// <summary>Mismo nombre que en la versión de Mac: "&lt;UUID en mayúsculas&gt;-ssh" / "-vnc".</summary>
    public static string Account(Guid id, SecretKind kind) =>
        $"{id.ToString("D").ToUpperInvariant()}-{(kind == SecretKind.Ssh ? "ssh" : "vnc")}";

    /// <summary>Al borrar un servidor se olvidan sus dos contraseñas.</summary>
    public static void ForgetServer(ISecretStore store, Guid id)
    {
        store.Delete(Account(id, SecretKind.Ssh));
        store.Delete(Account(id, SecretKind.Vnc));
    }
}

public sealed class MemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _items = [];
    private readonly Lock _lock = new();

    public string? Get(string account) { lock (_lock) return _items.GetValueOrDefault(account); }
    public void Set(string secret, string account) { lock (_lock) _items[account] = secret; }
    public void Delete(string account) { lock (_lock) _items.Remove(account); }
    public IReadOnlyList<string> Accounts() { lock (_lock) return _items.Keys.ToList(); }
}
