namespace Context;

/// <summary>
/// An in-window desktop shortcut whose key the user can change (job 688), in registry order. Each has a stored id
/// (<see cref="KeyBindings.Id"/>) in <c>"keyBindings"</c> of <c>settings.json</c>.
/// </summary>
internal enum KeyAction
{
    /// <summary>Opens the command palette (<c>commandPalette</c>, default Mod+K).</summary>
    CommandPalette,

    /// <summary>Opens the quick switcher (<c>quickSwitcher</c>, default Mod+P).</summary>
    QuickSwitcher,

    /// <summary>Toggles focus mode (<c>focusMode</c>, default Mod+Shift+F).</summary>
    FocusMode,

    /// <summary>Opens the top bar's search (<c>search</c>, default Mod+Shift+U).</summary>
    Search,

    /// <summary>Opens the open note's first source (<c>openSource</c>, default Mod+Shift+O).</summary>
    OpenSource,

    /// <summary>Saves the open note (<c>saveNote</c>, default Mod+S).</summary>
    SaveNote,
}

/// <summary>
/// One key binding (job 688): Ctrl or Cmd (either), an optional Shift and one letter A–Z, never Alt. Stored as
/// <c>Mod+F</c> or <c>Mod+Shift+F</c> (<see cref="Stored"/>, <see cref="Parse"/>).
/// </summary>
internal sealed record KeyBinding
{
    private const string ModPrefix = "Mod+";
    private const string ShiftPrefix = "Mod+Shift+";

    /// <summary>
    /// A binding of <paramref name="letter"/> (A–Z, either case; kept upper-case), with Shift or not.
    /// </summary>
    public KeyBinding(bool shift, char letter)
    {
        char upper = char.ToUpperInvariant(letter);
        if (upper is < 'A' or > 'Z')
        {
            throw new ArgumentOutOfRangeException(nameof(letter), "A binding needs a letter A-Z.");
        }

        Shift = shift;
        Letter = upper;
    }

    /// <summary>Whether Shift is held too.</summary>
    public bool Shift { get; }

    /// <summary>The letter, A–Z upper-case.</summary>
    public char Letter { get; }

    /// <summary>The stored form: <c>Mod+F</c> or <c>Mod+Shift+F</c>.</summary>
    public string Stored => (Shift ? ShiftPrefix : ModPrefix) + Letter;

    /// <summary>The shown form: <c>Cmd+Shift+F</c> on a Mac, <c>Ctrl+Shift+F</c> elsewhere.</summary>
    public string Text(bool mac) => (mac ? "Cmd+" : "Ctrl+") + (Shift ? "Shift+" : string.Empty) + Letter;

    /// <summary>
    /// The binding <paramref name="stored"/> names, or null for anything but exactly <c>Mod+X</c> or
    /// <c>Mod+Shift+X</c> with X an upper-case letter A–Z.
    /// </summary>
    public static KeyBinding? Parse(string? stored)
    {
        if (stored is null)
        {
            return null;
        }

        string rest;
        bool shift;
        if (stored.StartsWith(ShiftPrefix, StringComparison.Ordinal))
        {
            rest = stored[ShiftPrefix.Length..];
            shift = true;
        }
        else if (stored.StartsWith(ModPrefix, StringComparison.Ordinal))
        {
            rest = stored[ModPrefix.Length..];
            shift = false;
        }
        else
        {
            return null;
        }

        return rest.Length == 1 && rest[0] is >= 'A' and <= 'Z' ? new KeyBinding(shift, rest[0]) : null;
    }

    /// <summary>
    /// True when a key press is this binding: Ctrl or Meta held, no Alt, exactly this Shift state, and
    /// <paramref name="key"/> this letter in either case.
    /// </summary>
    public bool Matches(bool ctrl, bool meta, bool shift, bool alt, string? key) =>
        (ctrl || meta) && !alt && shift == Shift && key is { Length: 1 } && char.ToUpperInvariant(key[0]) == Letter;

    /// <summary>Only the type name, as for the other records.</summary>
    public override string ToString() => nameof(KeyBinding);
}

/// <summary>
/// The key-binding registry (job 688): the actions, their stored ids, the defaults and the reserved keys.
/// </summary>
internal static class KeyBindings
{
    /// <summary>Every action, in registry order.</summary>
    public static IReadOnlyList<KeyAction> Actions { get; } =
    [
        KeyAction.CommandPalette,
        KeyAction.QuickSwitcher,
        KeyAction.FocusMode,
        KeyAction.Search,
        KeyAction.OpenSource,
        KeyAction.SaveNote,
    ];

    /// <summary>
    /// The keys no action may take: the web view's, the system's and the editor's own Ctrl/Cmd keys (A B C E F G H I J
    /// L M N Q R T U V W X Y Z, and with Shift C I J N Q T V W X Z).
    /// </summary>
    public static IReadOnlyList<KeyBinding> Reserved { get; } =
        [.. "ABCEFGHIJLMNQRTUVWXYZ".Select(c => new KeyBinding(false, c)), .. "CIJNQTVWXZ".Select(c => new KeyBinding(true, c))];

    /// <summary>The stored id of <paramref name="action"/>.</summary>
    public static string Id(KeyAction action) => action switch
    {
        KeyAction.CommandPalette => "commandPalette",
        KeyAction.QuickSwitcher => "quickSwitcher",
        KeyAction.FocusMode => "focusMode",
        KeyAction.Search => "search",
        KeyAction.OpenSource => "openSource",
        KeyAction.SaveNote => "saveNote",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>The action whose stored id is exactly <paramref name="id"/>, or null.</summary>
    public static KeyAction? ActionOf(string id)
    {
        foreach (KeyAction action in Actions)
        {
            if (string.Equals(Id(action), id, StringComparison.Ordinal))
            {
                return action;
            }
        }

        return null;
    }

    /// <summary>The default binding of <paramref name="action"/>.</summary>
    public static KeyBinding Default(KeyAction action) => action switch
    {
        KeyAction.CommandPalette => new KeyBinding(false, 'K'),
        KeyAction.QuickSwitcher => new KeyBinding(false, 'P'),
        KeyAction.FocusMode => new KeyBinding(true, 'F'),
        KeyAction.Search => new KeyBinding(true, 'U'),
        KeyAction.OpenSource => new KeyBinding(true, 'O'),
        KeyAction.SaveNote => new KeyBinding(false, 'S'),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>Every action with its default binding, in registry order.</summary>
    public static IReadOnlyDictionary<KeyAction, KeyBinding> Defaults { get; } =
        Actions.ToDictionary(a => a, Default);

    /// <summary>True when <paramref name="binding"/> is in <see cref="Reserved"/>.</summary>
    public static bool IsReserved(KeyBinding binding) => Reserved.Contains(binding);
}

/// <summary>
/// The bindings in use (job 688): the defaults plus the overrides. Built by <see cref="Resolve"/> from stored
/// overrides (reserved keys and clashes dropped) or by <see cref="With"/>, which checks nothing (see
/// <see cref="IsValid"/>).
/// </summary>
internal sealed class KeyBindingMap
{
    private readonly Dictionary<KeyAction, KeyBinding> overrides;

    private KeyBindingMap(Dictionary<KeyAction, KeyBinding> overrides)
    {
        this.overrides = overrides;
    }

    /// <summary>Every action at its default.</summary>
    public static KeyBindingMap Default { get; } = new(new Dictionary<KeyAction, KeyBinding>());

    /// <summary>The non-default bindings, in registry order.</summary>
    public IReadOnlyList<(KeyAction Action, KeyBinding Binding)> Overrides =>
        [.. KeyBindings.Actions.Where(overrides.ContainsKey).Select(a => (a, overrides[a]))];

    /// <summary>True when every action has its default.</summary>
    public bool IsAllDefault => overrides.Count == 0;

    /// <summary>True when no binding is reserved and no two actions share a key.</summary>
    public bool IsValid =>
        !KeyBindings.Actions.Any(a => KeyBindings.IsReserved(Of(a)))
        && KeyBindings.Actions.Select(Of).Distinct().Count() == KeyBindings.Actions.Count;

    /// <summary>The binding of <paramref name="action"/>.</summary>
    public KeyBinding Of(KeyAction action) =>
        overrides.TryGetValue(action, out KeyBinding? binding) ? binding : KeyBindings.Default(action);

    /// <summary>True when <paramref name="action"/> has its default.</summary>
    public bool IsDefault(KeyAction action) => !overrides.ContainsKey(action);

    /// <summary>The action other than <paramref name="except"/> that has <paramref name="binding"/>, or null.</summary>
    public KeyAction? UsedBy(KeyBinding binding, KeyAction except)
    {
        foreach (KeyAction action in KeyBindings.Actions)
        {
            if (action != except && Of(action) == binding)
            {
                return action;
            }
        }

        return null;
    }

    /// <summary>
    /// This map with <paramref name="action"/> bound to <paramref name="binding"/>; nothing is checked.
    /// </summary>
    public KeyBindingMap With(KeyAction action, KeyBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        Dictionary<KeyAction, KeyBinding> next = new(overrides);
        if (binding == KeyBindings.Default(action))
        {
            next.Remove(action);
        }
        else
        {
            next[action] = binding;
        }

        return new KeyBindingMap(next);
    }

    /// <summary>
    /// True when the key press is the binding of <paramref name="action"/> (<see cref="KeyBinding.Matches"/>).
    /// </summary>
    public bool Matches(KeyAction action, bool ctrl, bool meta, bool shift, bool alt, string? key) =>
        Of(action).Matches(ctrl, meta, shift, alt, key);

    /// <summary>
    /// The map of <paramref name="stored"/> overrides: a reserved binding is dropped, then every override of an
    /// action that shares its key with another action is dropped, again until no two actions share a key.
    /// </summary>
    public static KeyBindingMap Resolve(IReadOnlyDictionary<KeyAction, KeyBinding> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        Dictionary<KeyAction, KeyBinding> kept = new();
        foreach (KeyAction action in KeyBindings.Actions)
        {
            if (stored.TryGetValue(action, out KeyBinding? binding)
                && !KeyBindings.IsReserved(binding)
                && binding != KeyBindings.Default(action))
            {
                kept[action] = binding;
            }
        }

        while (true)
        {
            KeyBindingMap map = new(kept);
            List<KeyAction> clashing = KeyBindings.Actions
                .Where(a => map.overrides.ContainsKey(a) && map.UsedBy(map.Of(a), a) is not null)
                .ToList();
            if (clashing.Count == 0)
            {
                return map;
            }

            kept = new Dictionary<KeyAction, KeyBinding>(kept);
            foreach (KeyAction action in clashing)
            {
                kept.Remove(action);
            }
        }
    }
}
