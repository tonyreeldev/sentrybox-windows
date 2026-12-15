using SentryBox.Core.Update;

namespace SentryBox.Core.Tests;

public class AppVersionTests
{
    [Fact]
    public void ComparesByNumbers()
    {
        Assert.True(AppVersion.Parse("v0.3.10")! > AppVersion.Parse("0.3.9")!);
        Assert.Equal(AppVersion.Parse("1.0"), AppVersion.Parse("1.0.0"));
        Assert.Equal(AppVersion.Parse("0.3.0"), AppVersion.Parse("0.3.0+abc123")); // versión informativa de .NET
        Assert.Null(AppVersion.Parse("beta"));
        Assert.Null(AppVersion.Parse(""));
        Assert.Null(AppVersion.Parse("1.x"));
        Assert.Equal("0.3.0", AppVersion.Parse("v0.3")!.ToString());
    }
}

public class UpdateFeedTests
{
    private static string Json(string tag = "v0.3.1", bool draft = false, bool pre = false, string? name = null, string url = "https://github.com/x/SentryBox-0.3.1-setup-x64.exe") =>
        $$"""
        {"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(pre ? "true" : "false")}},
         "assets":[{"name":"notas.txt","browser_download_url":"https://github.com/x/notas.txt"},
                   {"name":"{{name ?? "SentryBox-0.3.1-setup-x64.exe"}}","browser_download_url":"{{url}}"}]}
        """;

    [Fact]
    public void ReadsLatestRelease()
    {
        var r = UpdateFeed.Parse(Json())!;
        Assert.Equal(AppVersion.Parse("0.3.1"), r.Version);
        Assert.Equal("SentryBox-0.3.1-setup-x64.exe", r.AssetName);
        Assert.Equal("https", r.InstallerUrl.Scheme);
        Assert.NotNull(UpdateFeed.Parse(Json(url: "file:///C:/canal/SentryBox-0.3.1-setup-x64.exe")));
    }

    [Fact]
    public void RejectsDraftsPrereleasesBadTagsMissingAssetAndHttp()
    {
        Assert.Null(UpdateFeed.Parse(Json(draft: true)));
        Assert.Null(UpdateFeed.Parse(Json(pre: true)));
        Assert.Null(UpdateFeed.Parse(Json(tag: "ultima")));
        Assert.Null(UpdateFeed.Parse(Json(name: "SentryBox-0.3.0-setup-x64.exe"))); // otro número que el tag
        Assert.Null(UpdateFeed.Parse(Json(url: "http://github.com/x/SentryBox-0.3.1-setup-x64.exe")));
        Assert.Null(UpdateFeed.Parse("no es json"));
        Assert.Null(UpdateFeed.Parse("[]"));
    }

    [Fact]
    public void InstallScriptWaitsInstallsSilentlyAndRelaunches()
    {
        var s = UpdateInstallScript.Build(1234, @"C:\Users\O'Neil\Actualizaciones\SentryBox-0.3.1-setup-x64.exe", @"C:\Apps\SentryBox.exe");
        Assert.Contains("Wait-Process -Id 1234", s);
        Assert.Contains("'C:\\Users\\O''Neil\\Actualizaciones\\SentryBox-0.3.1-setup-x64.exe'", s);
        Assert.Contains("'/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-'", s);
        Assert.EndsWith("Start-Process -FilePath 'C:\\Apps\\SentryBox.exe'", s);
        Assert.DoesNotContain("SentryBox.exe'", UpdateInstallScript.Build(1, "i.exe", null).Replace("i.exe'", ""));
        Assert.StartsWith("-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand ", UpdateInstallScript.Arguments(s));
    }
}

public sealed class UpdaterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-upd-" + Guid.NewGuid());
    public UpdaterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private const string Mine = "AAAA1111";
    private static string Feed(string v) => $$"""
        {"tag_name":"v{{v}}","assets":[{"name":"SentryBox-{{v}}-setup-x64.exe","browser_download_url":"https://example.com/SentryBox-{{v}}-setup-x64.exe"}]}
        """;

    private Updater Make(string feed, string? signer = Mine, string? fileVersion = null, string? own = Mine) => new()
    {
        Current = AppVersion.Parse("0.3.0")!,
        OwnThumbprint = own,
        CacheDir = Path.Combine(_dir, "Actualizaciones"),
        FetchFeed = _ => Task.FromResult(feed),
        Download = (_, path, _) => { File.WriteAllText(path, "instalador"); return Task.CompletedTask; },
        SignerOf = _ => signer,
        FileVersionOf = _ => AppVersion.Parse(fileVersion ?? UpdateFeed.Parse(feed)!.Version.ToString()),
        Now = () => new DateTimeOffset(2026, 12, 15, 10, 15, 0, TimeSpan.Zero),
    };

    [Fact]
    public async Task DownloadsAndIsReady()
    {
        var u = Make(Feed("0.3.1"));
        var s = await u.Check();
        Assert.Equal(UpdateStateKind.Ready, s.Kind);
        Assert.Equal("La versión 0.3.1 está lista: se instala al cerrar SentryBox.", s.Message);
        Assert.True(File.Exists(s.Installer));
        string? cmd = null;
        Assert.True(u.InstallOnExit(42, null, (exe, args) => cmd = exe + " " + args));
        Assert.StartsWith("powershell.exe -NoProfile", cmd);
    }

    [Fact]
    public async Task SameVersionIsUpToDate()
    {
        var s = await Make(Feed("0.3.0")).Check();
        Assert.Equal(UpdateStateKind.UpToDate, s.Kind);
        Assert.StartsWith("Versión 0.3.0: es la última (revisado a las ", s.Message);
        Assert.False(Make(Feed("0.3.0")).InstallOnExit(1, null, (_, _) => throw new Exception("no debe instalar")));
    }

    [Fact]
    public async Task ForeignSignatureIsRejectedAndCacheDeleted()
    {
        foreach (var signer in new[] { "BBBB2222", null })
        {
            var u = Make(Feed("0.3.1"), signer: signer);
            var s = await u.Check();
            Assert.Equal(UpdateStateKind.Failed, s.Kind);
            Assert.Contains("no está firmada con el mismo certificado", s.Message);
            Assert.False(Directory.Exists(Path.Combine(_dir, "Actualizaciones", "0.3.1")));
        }
    }

    [Fact]
    public async Task WrongFileVersionIsRejected()
    {
        var s = await Make(Feed("0.3.1"), fileVersion: "0.3.5").Check();
        Assert.Equal(UpdateStateKind.Failed, s.Kind);
        Assert.Contains("no es la versión 0.3.1", s.Message);
    }

    [Fact]
    public async Task UnsignedBuildNeverChecks()
    {
        var u = Make(Feed("9.9.9"), own: null);
        Assert.False(u.CanUpdate);
        Assert.Equal(UpdateStateKind.Disabled, (await u.Check()).Kind);
    }

    [Fact]
    public async Task FeedOrDownloadErrorsFail()
    {
        var u = new Updater
        {
            Current = AppVersion.Parse("0.3.0")!, OwnThumbprint = Mine, CacheDir = _dir,
            FetchFeed = _ => throw new HttpRequestException("sin red"),
            Download = (_, _, _) => Task.CompletedTask, SignerOf = _ => Mine,
        };
        Assert.Equal("No se pudo consultar las versiones: sin red", (await u.Check()).Message);
        var broken = new Updater
        {
            Current = AppVersion.Parse("0.3.0")!, OwnThumbprint = Mine, CacheDir = Path.Combine(_dir, "c2"),
            FetchFeed = _ => Task.FromResult(Feed("0.3.1")),
            Download = (_, _, _) => throw new IOException("disco lleno"), SignerOf = _ => Mine,
        };
        Assert.Equal(UpdateStateKind.Failed, (await broken.Check()).Kind);
        Assert.False(Directory.Exists(Path.Combine(_dir, "c2", "0.3.1")));
    }

    [Fact]
    public void CleanOldRemovesCurrentAndOlderDownloads()
    {
        var cache = Path.Combine(_dir, "Actualizaciones");
        foreach (var v in new[] { "0.2.1", "0.3.0", "0.3.1", "basura" }) Directory.CreateDirectory(Path.Combine(cache, v));
        Make(Feed("0.3.1")).CleanOld();
        Assert.Equal(["0.3.1"], Directory.GetDirectories(cache).Select(Path.GetFileName));
    }

    [Fact]
    public void AuthenticodeAcceptsIntactSignatureAndRejectsTamperedOrUnsigned()
    {
        if (!OperatingSystem.IsWindows()) return;
        var signed = typeof(object).Assembly.Location; // System.Private.CoreLib.dll, firmada por Microsoft
        Assert.NotNull(Authenticode.SignerThumbprint(signed));
        var copy = Path.Combine(_dir, "alterada.dll");
        var bytes = File.ReadAllBytes(signed);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(copy, bytes);
        Assert.Null(Authenticode.SignerThumbprint(copy));
        var plain = Path.Combine(_dir, "sin-firma.exe");
        File.WriteAllText(plain, "MZ");
        Assert.Null(Authenticode.SignerThumbprint(plain));
    }
}
