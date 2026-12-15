using System.Net;
using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using SshNet.Agent;

namespace SentryBox.Core;

public enum SecretPurpose { Password, Passphrase }

/// <param name="CanSave">Se ofrece «Guardar en el Administrador de credenciales» (solo contraseñas de servidor).</param>
/// <param name="Retry">La anterior no sirvió.</param>
public sealed record SecretRequest(Server Server, SecretPurpose Purpose, string Title, string Message, bool CanSave, bool Retry);

public sealed record SecretAnswer(string Secret, bool Save);

/// <summary>Lo que la conexión le pregunta a la persona (la interfaz lo implementa con ventanas).</summary>
public interface ISshPrompts
{
    /// <summary>Clave nueva o cambiada. true = confiar, guardarla en known_hosts y seguir.</summary>
    Task<bool> ConfirmHostKey(Server server, string host, int port, HostKeyStatus status);

    /// <summary>Contraseña o frase de una clave. null = cancelado.</summary>
    Task<SecretAnswer?> AskSecret(SecretRequest request);
}

/// <summary>Error de conexión con un mensaje ya listo para mostrar.</summary>
public sealed class SshConnectException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Una conexión SSH abierta (con su salto, si lo hay). La comparten terminal y, más adelante, archivos y monitor.</summary>
public sealed class SshSession : IDisposable
{
    private readonly SshClient? _jump;
    private readonly ForwardedPortLocal? _forward;

    internal SshSession(SshClient client, HostKey? hostKey, SshClient? jump = null, ForwardedPortLocal? forward = null)
    {
        Client = client;
        HostKey = hostKey;
        _jump = jump;
        _forward = forward;
        client.ErrorOccurred += (_, _) => Disconnected?.Invoke(this, EventArgs.Empty);
    }

    public SshClient Client { get; }

    /// <summary>La clave del servidor, ya verificada contra known_hosts.</summary>
    public HostKey? HostKey { get; }
    public bool IsConnected => Client.IsConnected && (_jump?.IsConnected ?? true);
    public string? ServerVersion => Client.ConnectionInfo.ServerVersion;

    public event EventHandler? Disconnected;

    public ShellStream OpenShell(int columns, int rows) =>
        Client.CreateShellStream("xterm-256color", (uint)Math.Max(columns, 1), (uint)Math.Max(rows, 1), 0, 0, 64 * 1024);

    public void Dispose()
    {
        try { Client.Dispose(); } catch { /* ya cerrada */ }
        try { _forward?.Dispose(); } catch { /* ya cerrado */ }
        try { _jump?.Dispose(); } catch { /* ya cerrada */ }
    }
}

/// <summary>
/// Abre conexiones SSH con SSH.NET, como lo haría ssh.exe: verifica la clave del servidor en known_hosts
/// (preguntando la primera vez o si cambió), usa la contraseña guardada, la clave indicada o el agente
/// (OpenSSH de Windows o Pageant, más IdentityFile de ~/.ssh/config y las claves por defecto) y sigue ProxyJump
/// (un salto). Las contraseñas solo pasan de la bóveda a SSH.NET: nunca a archivos, argumentos ni registros.
/// </summary>
public sealed class SshConnector(
    KnownHosts knownHosts,
    ISecretStore secrets,
    Func<IReadOnlyList<Server>> servers,
    Func<IReadOnlyList<ImportedHost>> sshConfig)
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(12);
    public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(10);

    public static string DefaultUser => Environment.UserName;

    public string KnownHostsPath => knownHosts.FilePath;

    /// <summary>
    /// Copia para «Probar conexión»: otro known_hosts (temporal) y sin contraseñas guardadas, para que la prueba
    /// nunca envíe una contraseña ni toque el known_hosts real.
    /// </summary>
    public SshConnector ForTest(KnownHosts temporary) => new(temporary, new MemorySecretStore(), servers, sshConfig);

    public async Task<SshSession> Connect(Server server, ISshPrompts prompts, CancellationToken ct = default)
    {
        var access = server.Ssh ?? throw new SshConnectException($"{server.Name} no tiene SSH configurado.");
        var host = Server.NormalizeHost(server.Host);

        if (string.IsNullOrWhiteSpace(access.ProxyJump))
        {
            var (direct, key) = await ConnectClient(server, access, host, access.Port, host, access.Port, prompts, ct);
            return new SshSession(direct, key);
        }

        var hops = access.ProxyJump.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hops.Length != 1)
            throw new SshConnectException("Por ahora solo se admite un salto en ProxyJump (sin comas).");
        var (jumpServer, jumpAccess, jumpHost) = ResolveJump(hops[0]);

        var (jump, _) = await ConnectClient(jumpServer, jumpAccess, jumpHost, jumpAccess.Port, jumpHost, jumpAccess.Port, prompts, ct);
        ForwardedPortLocal? forward = null;
        try
        {
            var localPort = FreeLocalPort();
            forward = new ForwardedPortLocal("127.0.0.1", localPort, host, (uint)access.Port);
            jump.AddForwardedPort(forward);
            forward.Start();
            // Se conecta a 127.0.0.1, pero la clave se verifica con el nombre real del servidor.
            var (client, key) = await ConnectClient(server, access, "127.0.0.1", (int)localPort, host, access.Port, prompts, ct);
            return new SshSession(client, key, jump, forward);
        }
        catch
        {
            forward?.Dispose();
            jump.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Se puede comprobar la huella sin conectar (como ssh-keyscan en la Mac): no, si va por un bastión.
    /// </summary>
    public static bool CanProbeHostKey(Server server) => server.Ssh is { } ssh && string.IsNullOrWhiteSpace(ssh.ProxyJump);

    /// <summary>
    /// Pide la clave del servidor y la compara con known_hosts, sin autenticarse (se corta tras recibirla).
    /// null = no se pudo contactar (o va por un bastión).
    /// </summary>
    public Task<HostKeyStatus?> ProbeHostKey(Server server, CancellationToken ct = default) =>
        CanProbeHostKey(server) ? Task.Run(() => ProbeHostKeyCore(server, ct), ct) : Task.FromResult<HostKeyStatus?>(null);

    /// <remarks>En segundo plano: el intercambio de claves no debe pasar por el hilo de la interfaz.</remarks>
    private async Task<HostKeyStatus?> ProbeHostKeyCore(Server server, CancellationToken ct)
    {
        var access = server.Ssh!;
        var host = Server.NormalizeHost(server.Host);
        var info = new ConnectionInfo(host, access.Port, access.User, new NoneAuthenticationMethod(access.User))
        {
            Timeout = TimeSpan.FromSeconds(6),
        };
        PreferKnownHostKeyTypes(info, knownHosts.KnownTypes(host, access.Port));
        using var client = new SshClient(info);
        HostKeyStatus? status = null;
        client.HostKeyReceived += (_, e) =>
        {
            status = HostKey.FromBlob(e.HostKey) is { } key ? knownHosts.Check(host, access.Port, key) : null;
            e.CanTrust = false; // solo interesa la clave: no se sigue
        };
        try { await client.ConnectAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { /* esperado: se cortó a propósito, o no responde */ }
        return status;
    }

    /// <summary>Guarda en known_hosts la clave que mostró <see cref="ProbeHostKey"/> (huella aceptada).</summary>
    public void TrustHostKey(Server server, HostKeyStatus status)
    {
        var (key, replacing) = status switch
        {
            HostKeyStatus.Unknown u => (u.Received, false),
            HostKeyStatus.Changed c => (c.Received, true),
            _ => (null, false),
        };
        if (key is null || server.Ssh is null) return;
        knownHosts.Trust(Server.NormalizeHost(server.Host), server.Ssh.Port, key, replacing);
    }

    /// <summary>
    /// El salto puede ser otro servidor de la lista (por nombre o dirección, con su autenticación), un alias de
    /// ~/.ssh/config o "usuario@host:puerto" (con el agente).
    /// </summary>
    internal (Server Server, SshAccess Access, string Host) ResolveJump(string spec)
    {
        var (user, host, port) = ParseJump(spec);
        var known = servers().FirstOrDefault(s => s.Ssh is not null &&
            (string.Equals(s.Name, host, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(Server.NormalizeHost(s.Host), host, StringComparison.OrdinalIgnoreCase)));
        if (known is { Ssh: { } ka })
        {
            var access = ka with { User = user ?? ka.User, Port = port ?? ka.Port, ProxyJump = null };
            return (known, access, Server.NormalizeHost(known.Host));
        }
        if (SshConfigLoader.Match(sshConfig(), host, port ?? 22) is { } imported)
        {
            var access = imported.SshAccess(DefaultUser) with { ProxyJump = null };
            access = access with { User = user ?? access.User, Port = port ?? access.Port };
            return (Placeholder(imported.Alias, imported.HostName, access), access, imported.HostName);
        }
        var plain = new SshAccess(port ?? 22, user ?? DefaultUser, new SshAuth.Agent());
        return (Placeholder(host, host, plain), plain, host);
    }

    private static Server Placeholder(string name, string host, SshAccess access) =>
        new(Guid.Empty, name, "", host, ServerOS.Linux, Ssh: access);

    /// <summary>"usuario@host:puerto", "host:puerto", "[ipv6]:puerto", "host".</summary>
    internal static (string? User, string Host, int? Port) ParseJump(string spec)
    {
        string? user = null;
        var rest = spec.Trim();
        if (rest.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) rest = rest[6..];
        var at = rest.LastIndexOf('@');
        if (at > 0) { user = rest[..at]; rest = rest[(at + 1)..]; }
        int? port = null;
        if (rest.StartsWith('['))
        {
            var close = rest.IndexOf(']');
            if (close > 0)
            {
                if (close + 1 < rest.Length && rest[close + 1] == ':' && int.TryParse(rest[(close + 2)..], out var p6)) port = p6;
                rest = rest[1..close];
            }
        }
        else if (rest.Count(c => c == ':') == 1)
        {
            var colon = rest.IndexOf(':');
            if (int.TryParse(rest[(colon + 1)..], out var p)) { port = p; rest = rest[..colon]; }
        }
        return (user, rest, port);
    }

    private static uint FreeLocalPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return (uint)port;
    }

    /// <param name="endpointHost">Adónde se abre el TCP (127.0.0.1 si va por un salto).</param>
    /// <param name="identityHost">Con qué nombre se busca la clave en known_hosts.</param>
    private async Task<(SshClient Client, HostKey? Key)> ConnectClient(Server server, SshAccess access, string endpointHost, int endpointPort,
        string identityHost, int identityPort, ISshPrompts prompts, CancellationToken ct)
    {
        string? password = null;
        var passwordRetry = false;
        var hostKeyAsked = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            if (access.Auth is SshAuth.Password && password is null)
            {
                var account = SecretAccounts.Account(server.Id, SecretKind.Ssh);
                password = passwordRetry || server.Id == Guid.Empty ? null : secrets.Get(account);
                if (password is null)
                {
                    var answer = await prompts.AskSecret(new SecretRequest(server, SecretPurpose.Password,
                        $"Contraseña de {access.User}@{server.Name}",
                        passwordRetry ? "La contraseña no fue aceptada. Escríbela de nuevo." : $"{access.User}@{identityHost}:{identityPort}",
                        CanSave: server.Id != Guid.Empty, Retry: passwordRetry));
                    if (answer is null) throw new OperationCanceledException();
                    password = answer.Secret;
                    if (answer.Save) secrets.Set(password, account);
                }
            }

            var methods = await AuthMethods(server, access, identityHost, identityPort, password, prompts);
            var info = new ConnectionInfo(endpointHost, endpointPort, access.User, [.. methods]) { Timeout = ConnectTimeout };
            PreferKnownHostKeyTypes(info, knownHosts.KnownTypes(identityHost, identityPort));

            var client = new SshClient(info) { KeepAliveInterval = KeepAlive };
            HostKeyStatus? status = null;
            HostKey? presented = null;
            client.HostKeyReceived += (_, e) =>
            {
                presented = HostKey.FromBlob(e.HostKey);
                status = presented is { } key ? knownHosts.Check(identityHost, identityPort, key) : null;
                e.CanTrust = status is HostKeyStatus.Known;
            };

            try
            {
                await client.ConnectAsync(ct);
                return (client, presented);
            }
            catch (Exception e) when (status is HostKeyStatus.Unknown or HostKeyStatus.Changed && e is not OperationCanceledException)
            {
                client.Dispose();
                if (hostKeyAsked++ > 0 || !await prompts.ConfirmHostKey(server, identityHost, identityPort, status))
                    throw new OperationCanceledException();
                var received = status switch
                {
                    HostKeyStatus.Unknown u => u.Received,
                    HostKeyStatus.Changed c => c.Received,
                    _ => throw new InvalidOperationException(),
                };
                knownHosts.Trust(identityHost, identityPort, received, replacing: status is HostKeyStatus.Changed);
            }
            catch (SshAuthenticationException e)
            {
                client.Dispose();
                if (access.Auth is SshAuth.Password)
                {
                    // Contraseña guardada o escrita que no sirvió: se vuelve a pedir.
                    passwordRetry = true;
                    password = null;
                    continue;
                }
                throw new SshConnectException(AuthFailureMessage(access, e), e);
            }
            catch (OperationCanceledException) { client.Dispose(); throw; }
            catch (SshOperationTimeoutException e) { client.Dispose(); throw new SshConnectException($"{endpointHost}:{endpointPort} no respondió a tiempo.", e); }
            catch (SocketException e) { client.Dispose(); throw new SshConnectException(SocketMessage(identityHost, identityPort, e), e); }
            catch (SshConnectionException e) { client.Dispose(); throw new SshConnectException($"La conexión SSH falló: {e.Message}", e); }
        }
    }

    private static string AuthFailureMessage(SshAccess access, Exception e) => access.Auth switch
    {
        SshAuth.Key k => $"El servidor no aceptó la clave {Path.GetFileName(k.Path)} para {access.User}.",
        SshAuth.Agent => $"El servidor no aceptó ninguna clave del agente ni de ~/.ssh para {access.User}.",
        _ => $"Autenticación rechazada: {e.Message}",
    };

    private static string SocketMessage(string host, int port, SocketException e) => e.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => $"{host}:{port} rechazó la conexión (¿SSH apagado o puerto equivocado?).",
        SocketError.HostNotFound or SocketError.NoData => $"No se encuentra el servidor «{host}».",
        SocketError.TimedOut => $"{host}:{port} no respondió a tiempo.",
        _ => $"No se pudo conectar a {host}:{port}: {e.Message}",
    };

    /// <summary>
    /// Como ssh: si ya hay claves guardadas del host, se le piden esos tipos primero, para no recibir otra clave
    /// válida que parecería «cambiada».
    /// </summary>
    internal static void PreferKnownHostKeyTypes(ConnectionInfo info, IReadOnlyList<string> knownTypes)
    {
        if (knownTypes.Count == 0) return;
        var keep = info.HostKeyAlgorithms.Keys.Where(a => knownTypes.Contains(KeyTypeOfAlgorithm(a))).ToList();
        if (keep.Count == 0) return;
        foreach (var name in info.HostKeyAlgorithms.Keys.Except(keep).ToList()) info.HostKeyAlgorithms.Remove(name);
    }

    internal static string KeyTypeOfAlgorithm(string algorithm) => algorithm switch
    {
        "rsa-sha2-512" or "rsa-sha2-256" => "ssh-rsa",
        _ => algorithm,
    };

    private async Task<List<AuthenticationMethod>> AuthMethods(Server server, SshAccess access, string host, int port,
        string? password, ISshPrompts prompts)
    {
        switch (access.Auth)
        {
            case SshAuth.Password:
                var keyboard = new KeyboardInteractiveAuthenticationMethod(access.User);
                keyboard.AuthenticationPrompt += (_, e) =>
                {
                    foreach (var p in e.Prompts) p.Response = password;
                };
                return [new PasswordAuthenticationMethod(access.User, password), keyboard];

            case SshAuth.Key key:
                var file = await LoadKey(server, SshPaths.ResolveKeyPath(key.Path), prompts, required: true);
                return [new PrivateKeyAuthenticationMethod(access.User, file!)];

            default:
                var sources = new List<IPrivateKeySource>();
                sources.AddRange(AgentKeys());
                if (SshConfigLoader.Match(sshConfig(), server.Host, port) is { IdentityFile: { } configured }
                    && await LoadKey(server, SshPaths.ResolveKeyPath(configured), prompts, required: false) is { } fromConfig)
                    sources.Add(fromConfig);
                foreach (var path in SshPaths.DefaultIdentities)
                    if (TryLoadKey(path) is { } k) sources.Add(k);
                if (sources.Count == 0)
                    throw new SshConnectException(
                        "No hay claves para entrar: el agente SSH no está activo (ni Pageant) y no hay claves sin frase en ~/.ssh.");
                return [new PrivateKeyAuthenticationMethod(access.User, [.. sources])];
        }
    }

    /// <summary>Claves del agente de OpenSSH de Windows y de Pageant; si no están activos, ninguna.</summary>
    private static IEnumerable<IPrivateKeySource> AgentKeys()
    {
        var keys = new List<IPrivateKeySource>();
        try { keys.AddRange(new SshAgent(TimeSpan.FromSeconds(2)).RequestIdentities()); } catch { /* sin agente */ }
        if (OperatingSystem.IsWindows())
            try { keys.AddRange(new Pageant(TimeSpan.FromSeconds(2)).RequestIdentities()); } catch { /* sin Pageant */ }
        return keys;
    }

    private static PrivateKeyFile? TryLoadKey(string path)
    {
        try { return new PrivateKeyFile(path); }
        catch { return null; } // con frase o en un formato que SSH.NET no lee: ssh también la saltaría sin agente
    }

    private static async Task<PrivateKeyFile?> LoadKey(Server server, string path, ISshPrompts prompts, bool required)
    {
        if (!File.Exists(path))
            return required ? throw new SshConnectException($"No se encuentra la clave {path}.") : null;
        try { return new PrivateKeyFile(path); }
        catch (SshPassPhraseNullOrEmptyException) { /* tiene frase: se pide abajo */ }
        catch (Exception e) when (e is SshException or InvalidOperationException or NotSupportedException or FormatException)
        {
            return required ? throw new SshConnectException($"No se pudo leer la clave {Path.GetFileName(path)}: {e.Message}", e) : null;
        }

        var retry = false;
        while (true)
        {
            var answer = await prompts.AskSecret(new SecretRequest(server, SecretPurpose.Passphrase,
                $"Frase de la clave {Path.GetFileName(path)}",
                retry ? "La frase no es correcta. Escríbela de nuevo." : path, CanSave: false, Retry: retry));
            if (answer is null) throw new OperationCanceledException();
            try { return new PrivateKeyFile(path, answer.Secret); }
            catch (Exception e) when (e is SshException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
            {
                retry = true;
            }
        }
    }
}

/// <summary>
/// Una conexión por servidor, compartida por todo lo que la use (equivale a ControlMaster en la versión de Mac,
/// que el OpenSSH de Windows no tiene). Se cierra cuando la suelta el último que la usaba.
/// </summary>
public sealed class SshSessionPool(SshConnector connector)
{
    private sealed class Entry
    {
        public required Task<SshSession> Session { get; init; }
        public int Users;
    }

    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Lock _lock = new();

    public SshConnector Connector => connector;

    public async Task<SshLease> Acquire(Server server, ISshPrompts prompts, CancellationToken ct = default)
    {
        Entry entry;
        lock (_lock)
        {
            if (_entries.TryGetValue(server.Id, out var existing) &&
                (!existing.Session.IsCompleted || existing.Session is { IsCompletedSuccessfully: true, Result.IsConnected: true }))
            {
                entry = existing;
            }
            else
            {
                if (existing is { Session.IsCompletedSuccessfully: true, Users: 0 }) existing.Session.Result.Dispose();
                entry = new Entry { Session = connector.Connect(server, prompts, ct) };
                _entries[server.Id] = entry;
            }
            entry.Users++;
        }

        try
        {
            var session = await entry.Session;
            return new SshLease(session, () => Release(server.Id, entry));
        }
        catch
        {
            lock (_lock)
            {
                entry.Users--;
                if (_entries.TryGetValue(server.Id, out var current) && current == entry) _entries.Remove(server.Id);
            }
            throw;
        }
    }

    /// <summary>La conexión ya abierta (por una terminal), sin abrir otra ni preguntar nada; null si no hay.</summary>
    public SshLease? TryAcquireOpen(Guid serverId)
    {
        Entry entry;
        lock (_lock)
        {
            if (!_entries.TryGetValue(serverId, out var e) || e.Session is not { IsCompletedSuccessfully: true, Result.IsConnected: true })
                return null;
            entry = e;
            entry.Users++;
        }
        return new SshLease(entry.Session.Result, () => Release(serverId, entry));
    }

    /// <summary>¿Hay una conexión abierta con este servidor?</summary>
    public bool IsOpen(Guid serverId)
    {
        lock (_lock)
            return _entries.TryGetValue(serverId, out var e) && e.Session is { IsCompletedSuccessfully: true, Result.IsConnected: true };
    }

    private void Release(Guid id, Entry entry)
    {
        lock (_lock)
        {
            if (--entry.Users > 0) return;
            if (_entries.TryGetValue(id, out var current) && current == entry) _entries.Remove(id);
        }
        if (entry.Session.IsCompletedSuccessfully) entry.Session.Result.Dispose();
    }

    public void CloseAll()
    {
        List<Entry> all;
        lock (_lock) { all = [.. _entries.Values]; _entries.Clear(); }
        foreach (var e in all.Where(e => e.Session.IsCompletedSuccessfully)) e.Session.Result.Dispose();
    }
}

/// <summary>Uso de una conexión compartida: al soltarlo (Dispose) se cierra si nadie más la usa.</summary>
public sealed class SshLease(SshSession session, Action release) : IDisposable
{
    private int _released;
    public SshSession Session { get; } = session;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) release();
    }
}
