using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

// De KeyMapperTests.swift solo se portan las partes que existen en Windows: Keysym.forSpecial (códigos kVK_* de la Mac)
// y CommandMapping (atajos con ⌘) son propios de la Mac y no tienen equivalente en el port.
public sealed class KeyMapperTests
{
    [Fact]
    public void Keysyms()
    {
        Assert.Equal(0xF1u, Keysym.ForCharacter('ñ'));
        Assert.Equal(0x61u, Keysym.ForCharacter('a'));
        Assert.Equal(0x0100_20ACu, Keysym.ForCharacter('€'));
    }

    [Fact]
    public void ReleaseAllAfterFocusLoss()
    {
        var keys = new PressedKeys();
        keys.Down(0xFFE3);
        keys.Down(0x61);
        Assert.Equal([0x61u, 0xFFE3u], keys.ReleaseAll());
        Assert.Empty(keys.ReleaseAll());
        keys.Down(0x61); keys.Up(0x61);
        Assert.Empty(keys.ReleaseAll());
    }

    [Fact]
    public void CtrlAltDelSequence() =>
        Assert.Equal(["ffe3:True", "ffe9:True", "ffff:True", "ffff:False", "ffe9:False", "ffe3:False"],
            Keysym.CtrlAltDel.Select(k => $"{k.Keysym:x}:{k.Down}"));
}
