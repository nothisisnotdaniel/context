namespace Context.Tests;

// 688: the key-binding registry: parse, stored form, reserved keys, matching and clash resolution.
public sealed class KeyBindingsTests
{
    // AC-1: the registry order, the stored ids and the six defaults.
    [Fact]
    public void Defaults_AreTheSixKeysOfToday()
    {
        Assert.Equal(
            ["commandPalette", "quickSwitcher", "focusMode", "search", "openSource", "saveNote"],
            KeyBindings.Actions.Select(KeyBindings.Id).ToArray());
        Assert.Equal(
            ["Mod+K", "Mod+P", "Mod+Shift+F", "Mod+Shift+U", "Mod+Shift+O", "Mod+S"],
            KeyBindings.Actions.Select(a => KeyBindingMap.Default.Of(a).Stored).ToArray());
        Assert.Equal(KeyBindings.Actions.Select(KeyBindings.Default), KeyBindings.Actions.Select(a => KeyBindings.Defaults[a]));
        Assert.True(KeyBindingMap.Default.IsValid);
        Assert.True(KeyBindingMap.Default.IsAllDefault);
        Assert.All(KeyBindings.Actions, a => Assert.Equal(a, KeyBindings.ActionOf(KeyBindings.Id(a))));
        Assert.Null(KeyBindings.ActionOf("FocusMode"));
        Assert.Null(KeyBindings.ActionOf("newNote"));
    }

    // Parse and Stored round trip; anything but Mod+X or Mod+Shift+X with an upper-case letter is null.
    [Theory]
    [InlineData("Mod+F", false, 'F')]
    [InlineData("Mod+Shift+G", true, 'G')]
    [InlineData("Mod+A", false, 'A')]
    [InlineData("Mod+Shift+Z", true, 'Z')]
    public void Parse_WellFormed_RoundTrips(string stored, bool shift, char letter)
    {
        KeyBinding binding = Assert.IsType<KeyBinding>(KeyBinding.Parse(stored));
        Assert.Equal(shift, binding.Shift);
        Assert.Equal(letter, binding.Letter);
        Assert.Equal(stored, binding.Stored);
    }

    // AC-3: malformed values.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mod+Alt+J")]
    [InlineData("Mod+1")]
    [InlineData("J")]
    [InlineData("Mod+JJ")]
    [InlineData("Mod+j")]
    [InlineData("mod+J")]
    [InlineData("Mod+Shift+")]
    [InlineData("Mod+")]
    [InlineData("Ctrl+J")]
    [InlineData("Mod+Shift+Shift+J")]
    [InlineData(" Mod+J")]
    [InlineData("Mod+J ")]
    [InlineData("Mod+Ä")]
    public void Parse_Malformed_IsNull(string? stored) => Assert.Null(KeyBinding.Parse(stored));

    [Fact]
    public void Text_IsCmdOnAMacAndCtrlElsewhere()
    {
        Assert.Equal("Cmd+Shift+F", new KeyBinding(true, 'F').Text(mac: true));
        Assert.Equal("Ctrl+Shift+F", new KeyBinding(true, 'f').Text(mac: false));
        Assert.Equal("Ctrl+K", new KeyBinding(false, 'K').Text(mac: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KeyBinding(false, '1'));
        Assert.Equal(nameof(KeyBinding), new KeyBinding(false, 'K').ToString());
    }

    // The reserved list is exactly the spec's, and holds none of the defaults.
    [Fact]
    public void Reserved_IsTheFixedList()
    {
        Assert.Equal(
            "A B C E F G H I J L M N Q R T U V W X Y Z",
            string.Join(' ', KeyBindings.Reserved.Where(b => !b.Shift).Select(b => b.Letter)));
        Assert.Equal(
            "C I J N Q T V W X Z",
            string.Join(' ', KeyBindings.Reserved.Where(b => b.Shift).Select(b => b.Letter)));
        Assert.All(KeyBindings.Actions, a => Assert.False(KeyBindings.IsReserved(KeyBindings.Default(a))));
        Assert.True(KeyBindings.IsReserved(new KeyBinding(true, 'C')));
        Assert.False(KeyBindings.IsReserved(new KeyBinding(true, 'G')));
        Assert.False(KeyBindings.IsReserved(new KeyBinding(false, 'D')));
    }

    // Matching: Ctrl or Meta, no Alt, the exact Shift state, the letter in either case.
    [Theory]
    [InlineData(true, false, true, false, "f", true)]
    [InlineData(false, true, true, false, "F", true)]
    [InlineData(true, true, true, false, "F", true)]
    [InlineData(false, false, true, false, "F", false)]
    [InlineData(true, false, false, false, "f", false)]
    [InlineData(true, false, true, true, "F", false)]
    [InlineData(true, false, true, false, "G", false)]
    [InlineData(true, false, true, false, "Ff", false)]
    [InlineData(true, false, true, false, "", false)]
    [InlineData(true, false, true, false, null, false)]
    public void Matches_IsExact(bool ctrl, bool meta, bool shift, bool alt, string? key, bool expected) =>
        Assert.Equal(expected, KeyBindingMap.Default.Matches(KeyAction.FocusMode, ctrl, meta, shift, alt, key));

    // Exact matching: Ctrl+Shift+K and Ctrl+Alt+K no longer open the palette.
    [Fact]
    public void Matches_PaletteNeedsNoShiftAndNoAlt()
    {
        Assert.True(KeyBindingMap.Default.Matches(KeyAction.CommandPalette, true, false, false, false, "k"));
        Assert.False(KeyBindingMap.Default.Matches(KeyAction.CommandPalette, true, false, true, false, "K"));
        Assert.False(KeyBindingMap.Default.Matches(KeyAction.CommandPalette, true, false, false, true, "k"));
    }

    [Fact]
    public void With_SetsAndResets_ChecksNothing()
    {
        KeyBindingMap moved = KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(true, 'G'));
        Assert.False(moved.IsAllDefault);
        Assert.False(moved.IsDefault(KeyAction.FocusMode));
        Assert.True(moved.IsValid);
        Assert.Equal([(KeyAction.FocusMode, new KeyBinding(true, 'G'))], moved.Overrides);
        Assert.True(moved.Matches(KeyAction.FocusMode, true, false, true, false, "g"));
        Assert.False(moved.Matches(KeyAction.FocusMode, true, false, true, false, "f"));

        KeyBindingMap back = moved.With(KeyAction.FocusMode, KeyBindings.Default(KeyAction.FocusMode));
        Assert.True(back.IsAllDefault);

        KeyBindingMap clash = KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(false, 'K'));
        Assert.False(clash.IsValid);
        Assert.Equal(KeyAction.CommandPalette, clash.UsedBy(new KeyBinding(false, 'K'), KeyAction.FocusMode));
        Assert.Equal(KeyAction.FocusMode, clash.UsedBy(new KeyBinding(false, 'K'), KeyAction.CommandPalette));
        Assert.False(KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(false, 'A')).IsValid);
    }

    // AC-3: a reserved override is dropped; an override on another action's default key is dropped, the default kept.
    [Fact]
    public void Resolve_DropsReservedAndClashingOverrides()
    {
        KeyBindingMap map = KeyBindingMap.Resolve(new Dictionary<KeyAction, KeyBinding>
        {
            [KeyAction.FocusMode] = new KeyBinding(false, 'A'),
            [KeyAction.Search] = new KeyBinding(false, 'K'),
            [KeyAction.SaveNote] = new KeyBinding(true, 'S'),
        });

        Assert.Equal(KeyBindings.Default(KeyAction.FocusMode), map.Of(KeyAction.FocusMode));
        Assert.Equal(KeyBindings.Default(KeyAction.Search), map.Of(KeyAction.Search));
        Assert.Equal(new KeyBinding(true, 'S'), map.Of(KeyAction.SaveNote));
        Assert.True(map.IsValid);
    }

    // AC-3: two overrides on one key are both dropped; a saved swap is kept.
    [Fact]
    public void Resolve_TwoOverridesOnOneKey_BothDropped_SwapKept()
    {
        KeyBindingMap both = KeyBindingMap.Resolve(new Dictionary<KeyAction, KeyBinding>
        {
            [KeyAction.FocusMode] = new KeyBinding(true, 'G'),
            [KeyAction.Search] = new KeyBinding(true, 'G'),
        });
        Assert.True(both.IsAllDefault);

        KeyBindingMap swap = KeyBindingMap.Resolve(new Dictionary<KeyAction, KeyBinding>
        {
            [KeyAction.FocusMode] = new KeyBinding(true, 'U'),
            [KeyAction.Search] = new KeyBinding(true, 'F'),
        });
        Assert.Equal(new KeyBinding(true, 'U'), swap.Of(KeyAction.FocusMode));
        Assert.Equal(new KeyBinding(true, 'F'), swap.Of(KeyAction.Search));
        Assert.True(swap.IsValid);
    }

    // AC-3: dropping one clash can cause the next (a chain), which is dropped again until none is left.
    [Fact]
    public void Resolve_Chain_DropsUntilNoClash()
    {
        // focusMode takes search's default U, search takes K (the palette's default): search is dropped first, so it
        // is back on U, which focusMode holds, so focusMode is dropped too.
        KeyBindingMap map = KeyBindingMap.Resolve(new Dictionary<KeyAction, KeyBinding>
        {
            [KeyAction.FocusMode] = new KeyBinding(true, 'U'),
            [KeyAction.Search] = new KeyBinding(false, 'K'),
        });

        Assert.True(map.IsAllDefault);
        Assert.True(map.IsValid);
    }
}
