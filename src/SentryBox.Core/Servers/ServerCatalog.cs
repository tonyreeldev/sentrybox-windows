namespace SentryBox.Core;

/// <summary>La lista de servidores en memoria, su archivo y sus contraseñas, siempre de acuerdo.</summary>
public sealed class ServerCatalog(ServerStore store, ISecretStore secrets)
{
    private List<Server> _servers = [];

    public IReadOnlyList<Server> Servers => _servers;
    public ISecretStore Secrets => secrets;

    public void Load() => _servers = [.. store.Load()];

    public Server? Find(Guid id) => _servers.Find(s => s.Id == id);

    /// <summary>
    /// Agrega o reemplaza (por id). Contraseña vacía o null = se mantiene la guardada.
    /// Primero se guarda el archivo: si falla, no cambia nada.
    /// </summary>
    public void Save(Server server, string? sshPassword, string? vncPassword)
    {
        var updated = _servers.ToList();
        var index = updated.FindIndex(s => s.Id == server.Id);
        if (index >= 0) updated[index] = server; else updated.Add(server);
        store.Save(updated);
        _servers = updated;

        if (!string.IsNullOrEmpty(sshPassword)) secrets.Set(sshPassword, SecretAccounts.Account(server.Id, SecretKind.Ssh));
        if (!string.IsNullOrEmpty(vncPassword)) secrets.Set(vncPassword, SecretAccounts.Account(server.Id, SecretKind.Vnc));
        if (server.Ssh?.Auth is not SshAuth.Password) secrets.Delete(SecretAccounts.Account(server.Id, SecretKind.Ssh));
        if (server.Vnc?.HasPassword != true) secrets.Delete(SecretAccounts.Account(server.Id, SecretKind.Vnc));
    }

    /// <summary>Importa hosts de ~/.ssh/config según el plan. Si no se puede guardar el archivo, no cambia nada.</summary>
    public void Import(IEnumerable<ImportPlanItem> items, string group, string defaultUser)
    {
        var updated = ImportPlan.Apply(_servers, items, group, defaultUser);
        store.Save(updated);
        _servers = [.. updated];
    }

    public void Delete(Guid id)
    {
        var updated = _servers.Where(s => s.Id != id).ToList();
        store.Save(updated);
        _servers = updated;
        SecretAccounts.ForgetServer(secrets, id);
    }
}
