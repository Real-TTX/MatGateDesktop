using Avalonia.Input;

namespace MatGate.Sessions;

/// <summary>
/// The Command key of a Mac in a Windows session (Remote Desktop), as Microsoft's Windows App has it: Cmd+C, V, X, A, Z and Y are
/// Ctrl+… there, so copying, pasting and undoing go the Mac's way (Shift stays: Cmd+Shift+Z is Ctrl+Shift+Z). Cmd with any other key, and
/// Cmd alone, stay the Windows key (Win+E, the Start menu). So that nothing waits for nothing, the Windows key goes down only once it is
/// clear that it is meant: before the next other key, or as a tap when Cmd is let go alone. One per session; keys go in as they come.
/// </summary>
public sealed class CommandKeys
{
    private static readonly HashSet<PhysicalKey> Shortcuts = [PhysicalKey.C, PhysicalKey.V, PhysicalKey.X, PhysicalKey.A, PhysicalKey.Z, PhysicalKey.Y];

    private readonly HashSet<PhysicalKey> _mapped = [];
    private PhysicalKey? _command;
    private bool _commandSent;
    private bool _used;

    /// <summary>Whether this key now makes a shortcut of the Mac's (Cmd held, not yet sent as the Windows key, without Ctrl and Alt).</summary>
    public bool IsShortcut(PhysicalKey key, KeyModifiers modifiers) =>
        _command is not null && !_commandSent && Shortcuts.Contains(key)
        && !modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Alt);

    /// <summary>
    /// The keys the session gets for one key of this keyboard, in order. Cmd itself waits; a shortcut of the Mac's is Ctrl down + the
    /// letter, and its release the letter + Ctrl up.
    /// </summary>
    public IReadOnlyList<(PhysicalKey Key, bool Down)> Translate(PhysicalKey key, bool down, KeyModifiers modifiers)
    {
        if (key is PhysicalKey.MetaLeft or PhysicalKey.MetaRight)
        {
            return Command(key, down);
        }

        if (down && _command is { } command && !_commandSent && key is not (PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight))
        {
            if (IsShortcut(key, modifiers))
            {
                _used = true;
                return _mapped.Add(key) ? [(PhysicalKey.ControlLeft, true), (key, true)] : [(key, true)];
            }

            // Cmd+E, Cmd+Ctrl …: the Windows key after all, before this key.
            _commandSent = true;
            return [(command, true), (key, true)];
        }

        if (!down && _mapped.Remove(key))
        {
            return [(key, false), (PhysicalKey.ControlLeft, false)];
        }

        return [(key, down)];
    }

    /// <summary>The Mac's shortcut was handled without a key (Cmd+V: the engine pasted): letting Cmd go then is no tap of the Windows key.</summary>
    public void Consume()
    {
        if (_command is not null)
        {
            _used = true;
        }
    }

    /// <summary>The session lost the keyboard: the engine lets every key go there, so nothing is held here either.</summary>
    public void Reset()
    {
        _mapped.Clear();
        _command = null;
        _commandSent = false;
        _used = false;
    }

    private IReadOnlyList<(PhysicalKey Key, bool Down)> Command(PhysicalKey key, bool down)
    {
        if (down)
        {
            // Held down, the key repeats: only the first counts. The other Cmd key while one is held goes as it is.
            if (_command is null)
            {
                _command = key;
                _commandSent = false;
                _used = false;
                return [];
            }

            return _command == key ? [] : [(key, true)];
        }

        if (_command != key)
        {
            return [(key, false)];
        }

        var (sent, used) = (_commandSent, _used);
        _command = null;
        _commandSent = false;
        _used = false;
        if (sent)
        {
            return [(key, false)];
        }

        // Alone: a tap of the Windows key (the Start menu); after a shortcut of the Mac's: nothing.
        return used ? [] : [(key, true), (key, false)];
    }
}
