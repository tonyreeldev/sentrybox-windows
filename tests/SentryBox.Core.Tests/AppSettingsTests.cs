namespace SentryBox.Core.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sbx-set-" + Guid.NewGuid());
    public AppSettingsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void RoundTripsAndToleratesMissingOrBrokenFiles()
    {
        var store = new SettingsStore(Path.Combine(_dir, "sub", "settings.json"));
        Assert.Equal(new AppSettings(), store.Load());
        store.Save(new AppSettings { WelcomeShown = true, LocalShell = LocalShellKind.Cmd });
        Assert.Equal(new AppSettings { WelcomeShown = true, LocalShell = LocalShellKind.Cmd }, store.Load());
        Assert.Contains("\"localShell\": \"cmd\"", File.ReadAllText(store.FilePath));
        File.WriteAllText(store.FilePath, "{ roto");
        Assert.Equal(new AppSettings(), store.Load());
    }

    [Fact]
    public void ShellChoice()
    {
        bool With(string exe) => exe == "pwsh.exe";
        bool Without(string _) => false;
        Assert.Equal("pwsh.exe", new AppSettings().ShellExecutable(With));
        Assert.Equal("powershell.exe", new AppSettings().ShellExecutable(Without));
        Assert.Equal("powershell.exe", new AppSettings { LocalShell = LocalShellKind.Pwsh }.ShellExecutable(Without));
        Assert.Equal("powershell.exe", new AppSettings { LocalShell = LocalShellKind.WindowsPowerShell }.ShellExecutable(With));
        Assert.Equal("cmd.exe", new AppSettings { LocalShell = LocalShellKind.Cmd }.ShellExecutable(With));
    }
}
