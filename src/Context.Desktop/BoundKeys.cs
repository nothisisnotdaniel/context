namespace Context;

/// <summary>
/// The key bindings Settings saved (job 688), handed to <c>Main</c> through <c>SettingsPanel.OnKeyBindingsChanged</c>.
/// Public only because a component's event callback carries it; nothing outside this assembly can create or read one.
/// </summary>
public sealed class BoundKeys
{
    internal BoundKeys(KeyBindingMap map)
    {
        Map = map;
    }

    internal KeyBindingMap Map { get; }

    public override string ToString() => nameof(BoundKeys);
}

/// <summary>
/// One key binding (job 688), the note editor's <c>SaveKey</c> parameter. Public only because a component parameter
/// carries it; nothing outside this assembly can create or read one.
/// </summary>
public sealed class BoundKey
{
    internal BoundKey(KeyBinding binding)
    {
        Binding = binding;
    }

    internal KeyBinding Binding { get; }

    public override string ToString() => nameof(BoundKey);
}
