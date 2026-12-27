using Avalonia.Automation;
using Avalonia.Controls;
using MatGate.Core.Models;

namespace MatGate.Controls;

/// <summary>
/// "Speicherort" of a new connection: this computer or a MatGate server the person may create connections on. The first field of both forms
/// (own and server); choosing another place changes the form and takes along what was typed (<see cref="ConnectionEntry"/>). Nothing to choose: hidden.
/// </summary>
public sealed class StorageChoice
{
    private readonly ComboBox _choice = new() { MinWidth = 320 };
    private IReadOnlyList<Guid?> _places = [];
    private bool _loading;

    public StorageChoice()
    {
        var name = T("Speicherort", "Stored on");
        AutomationProperties.SetName(_choice, name);
        Field = new MatDesktop.MatFormField { Label = name, Content = _choice, IsVisible = false };
        _choice.SelectionChanged += (_, _) =>
        {
            if (!_loading && _choice.SelectedIndex >= 0 && _choice.SelectedIndex < _places.Count)
            {
                Chosen?.Invoke(_places[_choice.SelectedIndex]);
            }
        };
    }

    /// <summary>The person chose a place: the account of a server, null for this computer.</summary>
    public Action<Guid?>? Chosen { get; set; }

    public MatDesktop.MatFormField Field { get; }

    public ComboBox Choice => _choice;

    /// <summary>There is more than one place to choose from.</summary>
    public bool HasChoice => _places.Count > 1;

    /// <summary>Offers this computer and <paramref name="accounts"/>, with <paramref name="current"/> chosen.</summary>
    public void Show(IReadOnlyList<MatgateAccount> accounts, Guid? current)
    {
        _loading = true;
        _places = [null, .. accounts.Select(account => (Guid?)account.Id)];
        _choice.ItemsSource = new[] { T("Dieser Computer", "This computer") }.Concat(accounts.Select(account => F("MatGate-Server „{0}“", "MatGate server “{0}”", account.Name))).ToList();
        _choice.SelectedIndex = _places.ToList().IndexOf(current);
        _loading = false;
        Field.IsVisible = HasChoice;
    }

    public void Hide()
    {
        _places = [];
        Field.IsVisible = false;
    }
}

/// <summary>
/// What was typed for a new connection, as far as both forms have it: it moves along when another place to keep it is chosen. What only one form has
/// (favourite, tags, password …) stays in that form until the person comes back or leaves.
/// </summary>
public sealed record ConnectionEntry
{
    public string Name { get; init; } = "";

    public ConnectionProtocol Protocol { get; init; }

    public string Host { get; init; } = "";

    /// <summary>As typed.</summary>
    public string Port { get; init; } = "";

    /// <summary>"Kunden/Müller GmbH"; empty: none.</summary>
    public string Folder { get; init; } = "";

    public string UserName { get; init; } = "";

    public string Domain { get; init; } = "";

    /// <summary>A pasted private key.</summary>
    public string PrivateKey { get; init; } = "";

    public string Url { get; init; } = "";

    public string RootPath { get; init; } = "";

    public string Database { get; init; } = "";

    public string Notes { get; init; } = "";

    /// <summary>Windows' layout id.</summary>
    public uint KeyboardLayout { get; init; }

    /// <summary>Null: not chosen, the protocol decides.</summary>
    public bool? IgnoreCertificate { get; init; }

    /// <summary>Not the record's own text: that would spell out the key.</summary>
    public override string ToString() => $"{Name} ({Protocol})";
}
