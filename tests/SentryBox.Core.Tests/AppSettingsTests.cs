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

    private const string Wt = """
        {
          // comentario como los de Windows Terminal
          "defaultProfile": "{574e775e-4f2a-5b96-ac1e-a2962a402336}",
          "profiles": {
            "defaults": { "font": { "face": "JetBrainsMono Nerd Font", "size": 12 } },
            "list": [
              { "guid": "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}", "name": "Windows PowerShell",
                "commandline": "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe", "colorScheme": "One Half Dark" },
              { "guid": "{0caa0dad-35be-5f56-a8ff-afceeeaa6101}", "name": "Command Prompt", "commandline": "%SystemRoot%\\System32\\cmd.exe", "font": { "size": 14 } },
              { "guid": "{574e775e-4f2a-5b96-ac1e-a2962a402336}", "name": "PowerShell", "source": "Windows.Terminal.PowershellCore" },
              { "guid": "{b453ae62-4e3d-5e58-b989-0a998ec441b8}", "name": "Azure Cloud Shell", "source": "Windows.Terminal.Azure" },
              { "guid": "{aaaa0000-0000-0000-0000-000000000001}", "name": "Ubuntu", "source": "Windows.Terminal.Wsl", "hidden": true },
              { "guid": "{aaaa0000-0000-0000-0000-000000000002}", "name": "Con args", "commandline": "\"C:\\Program Files\\Git\\bin\\bash.exe\" --login -i" },
            ]
          },
          "schemes": [ { "name": "One Half Dark", "background": "#282C34", "foreground": "#DCDFE4" } ]
        }
        """;

    private static string Expand(string s) => s.Replace("%SystemRoot%", @"C:\Windows");

    [Fact]
    public void ReadsWindowsTerminalProfiles()
    {
        var wt = WindowsTerminalSettings.ParseProfiles(Wt);
        Assert.Equal(6, wt.List.Count);
        Assert.Equal("PowerShell", wt.Default!.Name);
        Assert.True(wt.Find("{aaaa0000-0000-0000-0000-000000000001}")!.Hidden);

        var cmd = wt.Find("{0caa0dad-35be-5f56-a8ff-afceeeaa6101}")!.Command(Expand)!;
        Assert.Equal((@"C:\Windows\System32\cmd.exe", "Command Prompt"), (cmd.App, cmd.Name));
        Assert.Empty(cmd.Args);
        Assert.Equal("pwsh.exe", wt.Default.Command(Expand)!.App);
        Assert.Null(wt.Find("{b453ae62-4e3d-5e58-b989-0a998ec441b8}")!.Command(Expand));
        Assert.Equal(["-d", "Ubuntu"], wt.Find("{aaaa0000-0000-0000-0000-000000000001}")!.Command(Expand)!.Args);
        var bash = wt.Find("{aaaa0000-0000-0000-0000-000000000002}")!.Command(Expand)!;
        Assert.Equal(@"C:\Program Files\Git\bin\bash.exe", bash.App);
        Assert.Equal(["--login", "-i"], bash.Args);
        Assert.Empty(WindowsTerminalSettings.ParseProfiles("[]").List);
        Assert.Empty(WindowsTerminalSettings.ParseProfiles("{}").List);
    }

    [Fact]
    public void AppearanceOfTheChosenProfile()
    {
        var def = WindowsTerminalSettings.Parse(Wt)!;
        Assert.Equal(("PowerShell", "JetBrainsMono Nerd Font", 12.0), (def.ProfileName, def.Font, def.FontSizePt));
        var winps = WindowsTerminalSettings.Parse(Wt, "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}")!;
        Assert.Equal("#282C34", winps.Colors.Background);
        Assert.Equal(14, WindowsTerminalSettings.Parse(Wt, "{0caa0dad-35be-5f56-a8ff-afceeeaa6101}")!.FontSizePt);
        Assert.Equal("PowerShell", WindowsTerminalSettings.Parse(Wt, "{ya-no-existe}")!.ProfileName);
    }

    [Fact]
    public void ShellChoice()
    {
        bool With(string exe) => exe == "pwsh.exe";
        bool Without(string _) => false;
        LocalCommand Cmd(AppSettings s, Func<string, bool> onPath) => s.LocalCommand(WtProfiles.None, onPath);
        Assert.Equal("pwsh.exe", Cmd(new AppSettings(), With).App);
        Assert.Equal("powershell.exe", Cmd(new AppSettings(), Without).App);
        Assert.Equal("powershell.exe", Cmd(new AppSettings { LocalShell = LocalShellKind.Pwsh }, Without).App);
        Assert.Equal("powershell.exe", Cmd(new AppSettings { LocalShell = LocalShellKind.WindowsPowerShell }, With).App);
        var plain = Cmd(new AppSettings { LocalShell = LocalShellKind.Cmd }, With);
        Assert.Equal(("cmd.exe", "Símbolo del sistema"), (plain.App, plain.Name));

        // Automática con perfiles: la shell del perfil elegido; si no se puede abrir (Azure), la de siempre.
        var wt = WindowsTerminalSettings.ParseProfiles(Wt);
        Assert.Equal("pwsh.exe", new AppSettings().LocalCommand(wt, With).App);
        Assert.Equal("PowerShell", new AppSettings().LocalCommand(wt, With).Name);
        var azure = new AppSettings { TerminalProfile = "{b453ae62-4e3d-5e58-b989-0a998ec441b8}" };
        Assert.Equal("pwsh.exe", azure.LocalCommand(wt, With).App);
        Assert.Equal("PowerShell 7", azure.LocalCommand(wt, With).Name);
        var wsl = new AppSettings { TerminalProfile = "{aaaa0000-0000-0000-0000-000000000001}" };
        Assert.Equal("wsl.exe", wsl.LocalCommand(wt, e => e is "wsl.exe" or "pwsh.exe").App);
        Assert.Equal("pwsh.exe", wsl.LocalCommand(wt, With).App);   // WSL no instalado
        // Una shell elegida a mano gana al perfil.
        Assert.Equal("cmd.exe", (wsl with { LocalShell = LocalShellKind.Cmd }).LocalCommand(wt, With).App);
    }

    [Fact]
    public void SplitsCommandLines()
    {
        Assert.Equal(["a.exe"], CommandLineParts.Split("a.exe"));
        Assert.Equal([@"C:\Program Files\x.exe", "-a", "b c"], CommandLineParts.Split("\"C:\\Program Files\\x.exe\"  -a \"b c\""));
        Assert.Empty(CommandLineParts.Split("   "));
    }
}
