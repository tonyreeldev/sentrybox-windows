using System.Diagnostics;

namespace SentryBox.Core.Tests;

public sealed class SshFileImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-imp-" + Guid.NewGuid());
    public SshFileImportTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    internal const string Tabby = """
        version: 8
        profiles:
          - id: ssh:custom:app-prod:deployer
            name: App Prod (deployer)
            type: ssh
            options:
              host: 192.0.2.5
              user: deployer
              port: 22
              privateKeys:
                - >-
                  /keys/deployer_openssh
              keepaliveInterval: 5000
              algorithms:
                hmac:
                  - hmac-sha1
          - id: serial:x
            name: Puerto serie
            type: serial
            options:
              port: /dev/tty.usb
          - name: Web
            type: ssh
            options:
              host: web.example.com
              port: 2222
        """;

    internal const string Note = """
        # Sesión SSH creada en Tabby
        ## Perfil creado
        - **Nombre:** App Prod (deployer)
        - **Host:** 192.0.2.5 *(corregido; `app-prod` no resolvía en DNS local)*
        - **Puerto:** 22
        - **Usuario:** deployer
        - **Llave privada:** `/keys/deployer_openssh`
        """;

    private ProfileSources Sources(string? tabby = null) =>
        new(Path.Combine(_dir, "no-config"), tabby ?? Path.Combine(_dir, "no-tabby.yaml"));

    [Fact]
    public void TabbyProfilesOnlySsh()
    {
        Assert.Equal(
        [
            new ImportedHost("App Prod (deployer)", "192.0.2.5", "deployer", 22, "/keys/deployer_openssh", null),
            new ImportedHost("Web", "web.example.com", null, 2222, null, null),
        ], SshFileImport.TabbyProfiles(Tabby));
    }

    [Fact]
    public void TabbyFileUrlKeys()
    {
        const string yaml = "profiles:\n  - name: A\n    type: ssh\n    options:\n      host: 1.2.3.4\n      privateKeys:\n        - file:///keys/a\n";
        Assert.Equal("/keys/a", SshFileImport.TabbyProfiles(yaml)[0].IdentityFile);
        const string win = "profiles:\r\n  - name: A\r\n    type: ssh\r\n    options:\r\n      host: 1.2.3.4\r\n      privateKeys:\r\n        - file:///C:/Users/x/.ssh/a\r\n";
        Assert.Equal("C:/Users/x/.ssh/a", SshFileImport.TabbyProfiles(win)[0].IdentityFile);
    }

    [Fact]
    public void LabeledNoteGivesHostUserPortAndKey() =>
        Assert.Equal([new ImportedHost("App Prod (deployer)", "192.0.2.5", "deployer", 22, "/keys/deployer_openssh", null)],
            SshFileImport.LabeledText(Note));

    [Fact]
    public void PlainTextFallsBackToFirstIp()
    {
        Assert.Equal([new ImportedHost("10.0.0.9", "10.0.0.9", "root", 2200, null, null)],
            SshFileImport.LabeledText("conéctate con ssh root@10.0.0.9 -p 2200"));
        Assert.Equal(["192.168.1.20"], SshFileImport.LabeledText("el servidor nuevo es 192.168.1.20").Select(h => h.HostName));
        Assert.Empty(SshFileImport.LabeledText("nada útil aquí"));
        Assert.Equal(@"C:\Users\x\.ssh\k", SshFileImport.LabeledText("IP: 10.0.0.1\r\nClave: C:\\Users\\x\\.ssh\\k")[0].IdentityFile);
    }

    [Fact]
    public void CommentSplitsUserAndHost()
    {
        Assert.Equal(("deployer", "app-prod"), SshFileImport.ParseComment("deployer@app-prod"));
        Assert.Equal((null, null), SshFileImport.ParseComment("laptop-casa"));
        Assert.Equal((null, null), SshFileImport.ParseComment(""));
    }

    [Fact]
    public void KindDetection()
    {
        Assert.Equal(SshFileKind.PrivateKey, SshFileImport.Kind("-----BEGIN OPENSSH PRIVATE KEY-----\nabc"));
        Assert.Equal(SshFileKind.PublicKey, SshFileImport.Kind("ssh-ed25519 AAAA x@y"));
        Assert.Equal(SshFileKind.PuttyKey, SshFileImport.Kind("PuTTY-User-Key-File-3: ssh-ed25519\nComment: a@b"));
        Assert.Equal(SshFileKind.Tabby, SshFileImport.Kind(Tabby));
        Assert.Equal(SshFileKind.SshConfig, SshFileImport.Kind("Host app\n  HostName 192.0.2.5"));
        Assert.Equal(SshFileKind.Text, SshFileImport.Kind(Note));
    }

    // La .ppk dice "deployer@app-prod": se completa con el perfil del mismo usuario cuyo nombre coincide,
    // y en Windows la .ppk queda como clave (SSH.NET la lee).
    [Fact]
    public void PuttyCommentMatchesProfileAndKeepsKey()
    {
        var ppk = Path.Combine(_dir, "deployer.ppk");
        File.WriteAllText(ppk, "PuTTY-User-Key-File-3: ssh-ed25519\r\nEncryption: none\r\nComment: deployer@app-prod\r\n");
        var tabby = Path.Combine(_dir, "config.yaml");
        File.WriteAllText(tabby, Tabby);
        var hosts = SshFileImport.Load(ppk, Sources(tabby));
        Assert.Equal(["192.0.2.5"], hosts.Select(h => h.HostName));
        Assert.Equal(SshPaths.Abbreviate(ppk), hosts[0].IdentityFile);
        // Sin perfil: lo que dice el comentario.
        Assert.Equal([new ImportedHost("app-prod", "app-prod", "deployer", 22, SshPaths.Abbreviate(ppk), null)],
            SshFileImport.Load(ppk, Sources()));
    }

    // Clave sin frase: el comentario da usuario y nombre; el perfil de Tabby que usa esa clave da la IP.
    [Fact]
    public void KeyFileUsesProfileThatReferencesIt()
    {
        var keygen = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh-keygen.exe");
        if (!File.Exists(keygen)) return;
        var key = Path.Combine(_dir, "deployer_openssh");
        Run(keygen, "-q", "-t", "ed25519", "-N", "", "-C", "deployer@app-prod", "-f", key);
        File.Delete(key + ".pub"); // obliga a leer el comentario de la privada
        var tabby = Path.Combine(_dir, "config.yaml");
        File.WriteAllText(tabby, Tabby.Replace("/keys/deployer_openssh", key.Replace('\\', '/')));

        var hosts = SshFileImport.Load(key, Sources(tabby));
        Assert.Equal([new ImportedHost("App Prod (deployer)", "192.0.2.5", "deployer", 22, SshPaths.Abbreviate(key), null)], hosts);
        Assert.Equal([new ImportedHost("app-prod", "app-prod", "deployer", 22, SshPaths.Abbreviate(key), null)],
            SshFileImport.Load(key, Sources()));

        // Elegir la .pub equivale a elegir la privada.
        File.WriteAllText(key + ".pub", "ssh-ed25519 AAAAC3Nza deployer@app-prod\n");
        Assert.Equal(hosts, SshFileImport.Load(key + ".pub", Sources(tabby)));
    }

    [Fact]
    public void AbbreviateHome()
    {
        Assert.Equal("~/.ssh/id", SshPaths.Abbreviate(Path.Combine(SshPaths.Home, ".ssh", "id")));
        var outside = Path.Combine(Path.GetPathRoot(SshPaths.Home)!, "sbx-fuera", "k");
        Assert.Equal(outside, SshPaths.Abbreviate(outside));
    }

    private static void Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit(10_000);
    }
}
