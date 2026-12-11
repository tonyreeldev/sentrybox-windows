using SentryBox.Core;

namespace SentryBox.Core.Tests;

public sealed class TerminalAppearanceTests
{
    // Como el settings.json de Windows Terminal: con comentarios y coma final.
    private const string Settings = """
        {
          // comentario
          "defaultProfile": "{574e775e-4f2a-5b96-ac1e-a2962a402336}",
          "profiles": {
            "defaults": { "font": { "face": "JetBrainsMono Nerd Font" }, "colorScheme": "Bright (base16)" },
            "list": [
              { "guid": "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}", "name": "Windows PowerShell", "fontSize": 9 },
              { "guid": "{574e775e-4f2a-5b96-ac1e-a2962a402336}", "name": "PowerShell", "font": { "size": 11 }, "cursorColor": "#f0f" },
            ]
          },
          "schemes": [
            { "name": "Bright (base16)", "background": "#000000", "foreground": "#E0E0E0", "red": "#FB0120", "brightWhite": "#FFFFFF" }
          ]
        }
        """;

    [Fact]
    public void ReadsDefaultProfileOverDefaults()
    {
        var a = WindowsTerminalSettings.Parse(Settings)!;
        Assert.Equal("JetBrainsMono Nerd Font", a.Font);
        Assert.Equal(11, a.FontSizePt);
        Assert.Equal("#000000", a.Colors.Background);
        Assert.Equal("#E0E0E0", a.Colors.Foreground);
        Assert.Equal("#FF00FF", a.Colors.Cursor);
        Assert.Equal("#FB0120", a.Colors.Ansi[1]);
        Assert.Equal("#FFFFFF", a.Colors.Ansi[15]);
        Assert.Equal(TerminalColors.Campbell.Ansi[2], a.Colors.Ansi[2]);   // lo que el esquema no define: Campbell
    }

    [Fact]
    public void FallsBackToCampbellAndCascadia()
    {
        var a = WindowsTerminalSettings.Parse("""{ "profiles": { "list": [] } }""")!;
        Assert.Equal("Cascadia Mono", a.Font);
        Assert.Equal(12, a.FontSizePt);
        Assert.Equal(TerminalColors.Campbell, a.Colors);
    }

    [Fact]
    public void MissingFileUsesSentryBoxLook() =>
        Assert.Same(TerminalAppearance.Default, WindowsTerminalSettings.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")));
}
