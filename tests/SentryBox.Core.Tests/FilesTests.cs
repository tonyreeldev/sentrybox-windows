using System.Diagnostics;
using System.Text;
using SentryBox.Core.Files;

namespace SentryBox.Core.Tests;

/// <summary>Archivos en memoria, con permisos y fallas a pedido (como MemoryRemoteFiles de la Mac).</summary>
internal sealed class MemoryRemoteFiles : IRemoteFiles
{
    public sealed record Node(byte[] Data, int Mode, bool IsDirectory = false);

    public readonly Dictionary<string, Node> Nodes = [];
    public readonly List<string> Calls = [];
    public HashSet<string> FailUpload = [];
    public HashSet<string> FailChmod = [];

    public void Put(string path, string text, int mode = 0b110_100_100) => Nodes[path] = new Node(Encoding.UTF8.GetBytes(text), mode);
    public string? Text(string path) => Nodes.TryGetValue(path, out var n) ? Encoding.UTF8.GetString(n.Data) : null;
    public Node? File(string path) => Nodes.GetValueOrDefault(path);

    private static RemoteEntry Entry(string path, Node n) =>
        new(RemotePath.Name(path), n.IsDirectory, false, n.Data.Length, Permissions.String(n.Mode, n.IsDirectory ? 'd' : '-'), null);

    public Task<string> Home() => Task.FromResult("/home/u");

    public Task<IReadOnlyList<RemoteEntry>> List(string dir)
    {
        // Las carpetas existen si se crearon o si tienen algo dentro.
        if (dir != "/" && !(Nodes.TryGetValue(dir, out var d) && d.IsDirectory) && !Nodes.Keys.Any(k => RemotePath.Parent(k) == dir))
            throw new RemoteFilesException(RemoteFilesErrorKind.NotFound);
        return Task.FromResult<IReadOnlyList<RemoteEntry>>([.. Nodes.Where(kv => RemotePath.Parent(kv.Key) == dir).Select(kv => Entry(kv.Key, kv.Value))]);
    }

    public Task<RemoteEntry?> Stat(string path) => Task.FromResult(Nodes.TryGetValue(path, out var n) ? Entry(path, n) : null);

    public Task<byte[]> Download(string path) => Nodes.TryGetValue(path, out var n)
        ? Task.FromResult(n.Data) : throw new RemoteFilesException(RemoteFilesErrorKind.NotFound);

    public Task DownloadTo(string path, string localPath) => throw new NotSupportedException();

    public Task Upload(byte[] data, string path)
    {
        Calls.Add("upload " + path);
        if (FailUpload.Contains(path)) throw new RemoteFilesException(RemoteFilesErrorKind.PermissionDenied);
        // Sobrescribir conserva el modo; un archivo nuevo nace 0644.
        Nodes[path] = new Node(data, Nodes.TryGetValue(path, out var old) ? old.Mode : 0b110_100_100);
        return Task.CompletedTask;
    }

    public Task UploadFrom(string localPath, string path) => throw new NotSupportedException();

    public Task Rename(string from, string to)
    {
        Calls.Add($"rename {from} {to}");
        Nodes[to] = Nodes[from];
        Nodes.Remove(from);
        return Task.CompletedTask;
    }

    public Task Remove(string path)
    {
        Calls.Add("remove " + path);
        Nodes.Remove(path);
        return Task.CompletedTask;
    }

    public Task RemoveRecursively(string path) => Remove(path);
    public Task MakeDirectory(string path) { Nodes[path] = new Node([], 0b111_101_101, true); return Task.CompletedTask; }

    public Task Chmod(string path, int mode)
    {
        Calls.Add("chmod " + path);
        if (FailChmod.Contains(path)) throw new RemoteFilesException(RemoteFilesErrorKind.PermissionDenied);
        Nodes[path] = Nodes[path] with { Mode = mode };
        return Task.CompletedTask;
    }

    public Task<bool> IsDirectory(string path) => Task.FromResult(Nodes.TryGetValue(path, out var n) && n.IsDirectory);
}

public class RemoteSaveTests
{
    private const string Env = "/home/u/app/.env";
    private const int M600 = 0b110_000_000;
    private static byte[] D(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void BackupNamesAndModes()
    {
        Assert.Equal(["/a/.env.bak", "/a/.env.bak.1", "/a/.env.bak.2", "/a/.env.bak.3", "/a/.env.bak.4"], RemoteSave.BackupNames("/a/.env"));
        Assert.Equal(M600, RemoteSave.NewFileMode(".env.local"));
        Assert.Equal(M600, RemoteSave.NewFileMode("id.pem"));
        Assert.Equal(M600, RemoteSave.NewFileMode("server.KEY"));
        Assert.Equal(0b110_100_100, RemoteSave.NewFileMode("docker-compose.yml"));
    }

    [Fact]
    public async Task FirstSaveCreatesBakWithSamePermissions()
    {
        var m = new MemoryRemoteFiles();
        m.Put(Env, "v1", M600);
        Assert.Equal(new SaveOutcome.Saved(".env.bak"), await RemoteSave.Save(D("v2"), Env, D("v1"), m));
        Assert.Equal("v2", m.Text(Env));
        Assert.Equal(M600, m.File(Env)!.Mode);
        Assert.Equal("v1", m.Text(Env + ".bak"));
        Assert.Equal(M600, m.File(Env + ".bak")!.Mode);
    }

    [Fact]
    public async Task RotatesFiveBackupsDroppingOldest()
    {
        var m = new MemoryRemoteFiles();
        m.Put(Env, "v1", M600);
        for (var i = 2; i <= 7; i++) await RemoteSave.Save(D($"v{i}"), Env, D($"v{i - 1}"), m);
        Assert.Equal("v7", m.Text(Env));
        Assert.Equal("v6", m.Text(Env + ".bak"));
        Assert.Equal("v5", m.Text(Env + ".bak.1"));
        Assert.Equal("v4", m.Text(Env + ".bak.2"));
        Assert.Equal("v3", m.Text(Env + ".bak.3"));
        Assert.Equal("v2", m.Text(Env + ".bak.4"));
        Assert.Null(m.File(Env + ".bak.5"));
    }

    [Fact]
    public async Task ConflictAndForce()
    {
        var m = new MemoryRemoteFiles();
        m.Put(Env, "otro");
        var r = Assert.IsType<SaveOutcome.Conflict>(await RemoteSave.Save(D("v2"), Env, D("v1"), m));
        Assert.Equal(D("otro"), r.Current);
        Assert.DoesNotContain(m.Calls, c => c.StartsWith("rename") || c.StartsWith("upload") || c.StartsWith("chmod"));
        Assert.Equal(new SaveOutcome.Saved(".env.bak"), await RemoteSave.Save(D("v2"), Env, D("v1"), m, force: true));
        Assert.Equal("otro", m.Text(Env + ".bak"));
        Assert.Equal("v2", m.Text(Env));
    }

    [Fact]
    public async Task DeletedOnServer()
    {
        var m = new MemoryRemoteFiles();
        Assert.IsType<SaveOutcome.DeletedOnServer>(await RemoteSave.Save(D("v2"), Env, D("v1"), m));
        Assert.Equal(new SaveOutcome.Saved(null), await RemoteSave.Save(D("v2"), Env, D("v1"), m, force: true));
        Assert.Equal("v2", m.Text(Env));
        Assert.Equal(M600, m.File(Env)!.Mode);
    }

    [Fact]
    public async Task ChmodFailureRemovesBakAndAborts()
    {
        var m = new MemoryRemoteFiles { FailChmod = [Env + ".bak"] };
        m.Put(Env, "v1", M600);
        await Assert.ThrowsAsync<RemoteFilesException>(() => RemoteSave.Save(D("v2"), Env, D("v1"), m));
        Assert.Null(m.File(Env + ".bak"));
        Assert.Equal("v1", m.Text(Env));
    }

    [Fact]
    public async Task CannotBackupAsksUser()
    {
        var m = new MemoryRemoteFiles { FailUpload = [Env + ".bak"] };
        m.Put(Env, "v1");
        Assert.IsType<SaveOutcome.CannotBackup>(await RemoteSave.Save(D("v2"), Env, D("v1"), m));
        Assert.Equal("v1", m.Text(Env));
        Assert.Equal(new SaveOutcome.Saved(null), await RemoteSave.Save(D("v2"), Env, D("v1"), m, skipBackup: true));
        Assert.Equal("v2", m.Text(Env));
    }

    [Fact]
    public async Task UploadFailureKeepsBackup()
    {
        var m = new MemoryRemoteFiles { FailUpload = [Env] };
        m.Put(Env, "v1", M600);
        await Assert.ThrowsAsync<RemoteFilesException>(() => RemoteSave.Save(D("v2"), Env, D("v1"), m));
        Assert.Equal("v1", m.Text(Env + ".bak"));
    }

    [Fact]
    public async Task NewFileAndBackupsInOrder()
    {
        var m = new MemoryRemoteFiles();
        Assert.Equal(new SaveOutcome.Saved(null), await RemoteSave.Save(D("A=1"), "/h/.env.test", null, m));
        Assert.Equal(M600, m.File("/h/.env.test")!.Mode);

        m.Put(Env, "v1");
        for (var i = 2; i <= 4; i++) await RemoteSave.Save(D($"v{i}"), Env, D($"v{i - 1}"), m);
        m.Put("/home/u/app/otro.bak", "x");
        Assert.Equal([".env.bak", ".env.bak.1", ".env.bak.2"], (await RemoteSave.Backups(Env, m)).Select(e => e.Name));
    }
}

public class TextDocumentTests
{
    private static TextDocument? Doc(byte[] d, string name = "a.txt") => TextDocument.Decode(d, name).Document;
    private static byte[] U(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void RoundTripIsByteIdentical()
    {
        byte[][] cases = [U("a\nb\n"), U("a\r\nb\r\n"), U("a\nb"), [0xEF, 0xBB, 0xBF, .. U("x\n")], [0x63, 0x61, 0xF1, 0x0A],
            U("a\r\nb\nc"), [], U("ñandú 🦤\n")];
        foreach (var c in cases) Assert.Equal(c, Doc(c)!.Encoded());
    }

    [Fact]
    public void DetectsFormat()
    {
        Assert.Equal(LineEnding.CrLf, Doc(U("a\r\nb\r\n"))!.LineEnding);
        Assert.Equal(LineEnding.Lf, Doc(U("a\nb"))!.LineEnding);
        Assert.Equal(LineEnding.Mixed, Doc(U("a\r\nb\n"))!.LineEnding);
        Assert.Equal(TextEncodingKind.Utf8Bom, Doc([0xEF, 0xBB, 0xBF, 0x78])!.Encoding);
        Assert.Equal(TextEncodingKind.Latin1, Doc([0x63, 0x61, 0xF1])!.Encoding);
        Assert.True(Doc(U("a\n"))!.EndsWithNewline);
        Assert.False(Doc(U("a"))!.EndsWithNewline);
        Assert.Equal("a\nb\n", Doc(U("a\r\nb\r\n"))!.Text);
    }

    [Fact]
    public void EditKeepsLineEndingAndEncoding()
    {
        Assert.Equal(U("a\r\nb\r\nc\r\n"), (Doc(U("a\r\nb\r\n"))! with { Text = "a\nb\nc\n" }).Encoded());
        var latin = Doc([0x63, 0x61, 0xF1, 0x0A])!;
        Assert.Equal([0x63, 0x61, 0xF1, 0xF3, 0x6E, 0x0A], (latin with { Text = "cañón\n" }).Encoded());
        Assert.Throws<TextEncodeException>(() => (latin with { Text = "🦤" }).Encoded());
    }

    [Fact]
    public void BinaryTooLargeIndentAndLabel()
    {
        Assert.Equal(TextDocument.DecodeStatus.Binary, TextDocument.Decode([0x50, 0x4B, 0x03, 0x04, 0x00, 0x01], "a.zip").Status);
        Assert.Equal(TextDocument.DecodeStatus.Binary, TextDocument.Decode([0x01, 0x02, 0x03, 0x41], "x").Status);
        Assert.Equal(TextDocument.DecodeStatus.TooLarge, TextDocument.Decode(Enumerable.Repeat((byte)0x61, TextDocument.MaxBytes + 1).ToArray(), "a").Status);
        Assert.NotNull(Doc(Enumerable.Repeat((byte)0x61, TextDocument.MaxBytes).ToArray()));
        Assert.Null(Doc(U("a:\n\tb\n\tc\n"))!.IndentSpaces);
        Assert.Equal(4, Doc(U("a\n    b\n        c\n"))!.IndentSpaces);
        Assert.Equal(2, Doc(U("a:\n  b: 1\n"), "x.yml")!.IndentSpaces);
        Assert.Equal(2, Doc(U("services:\n"), "docker-compose.yml")!.IndentSpaces);
        Assert.Equal(4, Doc(U("A=1\n"), ".env")!.IndentSpaces);
        Assert.Equal("LF · UTF-8", Doc(U("a\n"))!.Label);
        Assert.Equal("CRLF · UTF-8", Doc(U("a\r\n"))!.Label);
        Assert.Equal("LF · Latin-1", Doc([0xF1])!.Label);
    }
}

public class LineDiffAndKindTests
{
    private static LineDiff.Line S(string t) => new(LineDiff.Change.Same, t);
    private static LineDiff.Line A(string t) => new(LineDiff.Change.Added, t);
    private static LineDiff.Line R(string t) => new(LineDiff.Change.Removed, t);

    [Fact]
    public void Diffs()
    {
        Assert.Equal([S("a"), R("b"), A("x"), S("c")], LineDiff.Diff("a\nb\nc", "a\nx\nc"));
        Assert.Equal([S("a"), S("b")], LineDiff.Diff("a\nb", "a\nb"));
        Assert.Equal([A("a")], LineDiff.Diff("", "a"));
        Assert.Equal([R("a")], LineDiff.Diff("a", ""));
        Assert.Equal(2, LineDiff.ChangedLines("a\nb\nc", "a\nx\nc\nd"));
    }

    [Fact]
    public void LargeFilesStayFast()
    {
        var old = string.Join("\n", Enumerable.Range(0, 30_000).Select(i => $"l{i}"));
        var changed = old.Replace("l15000\n", "cambio\n");
        var sw = Stopwatch.StartNew();
        Assert.Equal(2, LineDiff.Diff(old, changed).Count(l => l.Change != LineDiff.Change.Same));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void ClassifiesKindsAndPaths()
    {
        (string, bool, FileKind)[] cases =
        [
            (".env", false, FileKind.Config), (".env.production", false, FileKind.Config), ("docker-compose.prod.yml", false, FileKind.Config),
            ("Dockerfile", false, FileKind.Config), ("nginx.conf", false, FileKind.Config), ("deploy.sh", false, FileKind.Code),
            ("data.JSON", false, FileKind.Data), ("README", false, FileKind.Document), ("app.log", false, FileKind.Document),
            ("backup.tar.gz", false, FileKind.Archive), ("logo.svg", false, FileKind.Image), (".env.bak", false, FileKind.Backup),
            ("docker-compose.yml.bak.3", false, FileKind.Backup), ("data", true, FileKind.Folder), ("sin_extension", false, FileKind.Other),
        ];
        foreach (var (name, dir, kind) in cases) Assert.Equal(kind, FileKinds.Of(name, dir));
        Assert.Equal("/var/www", RemotePath.Parent("/var/www/api"));
        Assert.Equal("/", RemotePath.Parent("/var"));
        Assert.Equal("api", RemotePath.Name("/var/www/api"));
        Assert.Equal("/var/x", RemotePath.Join("/var", "x"));
        Assert.Equal("/x", RemotePath.Join("/", "x"));
        Assert.Equal(0b110_000_000, Permissions.Octal("-rw-------"));
        Assert.Equal("-rwxr-xr-x", Permissions.String(0b111_101_101, '-'));
        var sorted = EntrySort.Sorted([new("file10", false, false, 1, "", null), new("file2", false, false, 1, "", null), new("zdir", true, false, 0, "", null)]);
        Assert.Equal(["zdir", "file2", "file10"], sorted.Select(e => e.Name));
    }
}
