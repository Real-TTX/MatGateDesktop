using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using MatGate.Core.Business;
using MatGate.Pages;

namespace MatGate.UiTests;

/// <summary>
/// MatGate in English (MatDesign docs/LANGUAGES.md, section 6): every page, tab and form of the main window, opened with the sample library, shows no German text:
/// no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>. The texts read are what a person reads or hears: the text of a text block, the content and header of a
/// control, a watermark, a tooltip, the name for a screen reader, the title, description, label and hint of MatDesktop's rows and fields. The samples themselves (folders,
/// connections, credentials, hosts, notes, the Matgate's library, the desk server) are data of the library and stay as they are: <see cref="IsData"/>.
/// The tests run one after another in this assembly (DisableTestParallelization), so switching the language of the process here touches no other test.
/// </summary>
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Alle|Verbindung|Verbindungen|Zugangsdaten|Ordner|Datei|Dateien|Sitzung|Sitzungen|Anmeldung|Anzeige|Notizen|Kennwort|Passwort|Benutzername|Einstellungen|Speichern|Zurück|Abbrechen|Löschen|Neu|Suchen|Verbinden|Trennen|Anmelden|Abmelden|Datenbank|Bibliothek|Favoriten|Zuletzt|Strg|Uhr|Seite|Erweitert|Allgemein|Direkt|Über)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_page_and_form_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        SampleData.Create();
        SampleData.CreateFilesWebDatabase();
        SampleData.CreateDesk();
        SampleData.CreateAgent();
        var data = DataTexts();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = new MainWindow { Width = 1360, Height = 860 }.HiddenOnExit();
        window.ShowFromTray();

        void Look(string where)
        {
            Settle(window);
            foreach (var text in TextsOf(window))
            {
                if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
                {
                    found.Add($"{where}: {text}");
                }
            }
        }

        try
        {
            window.ShowConnections();
            Look("Connections");
            foreach (var folder in LibraryService.Folders())
            {
                window.ShowConnections(folder.Id);
                Look($"Connections, folder {folder.Name}");
            }

            // a connection of every kind, every tab of its form, and a new one
            foreach (var connection in LibraryService.Connections())
            {
                window.ShowConnections();
                window.ShowConnectionForm(connection.Id);
                for (var tab = 0; tab < window.ConnectionForm.Layout.Tabs.ItemCount; tab++)
                {
                    window.ConnectionForm.Layout.Tabs.SelectedIndex = tab;
                    Look($"Connection form {connection.Protocol}, tab {tab}");
                }
            }

            window.ShowConnections();
            window.ShowConnectionForm(null);
            Look("New connection");

            window.ShowFolders();
            Look("Folders");
            window.ShowFolderForm(SampleData.MuellerFolderId);
            Look("Folder form");
            window.ShowFolderForm(null);
            Look("New folder");

            window.ShowCredentials();
            Look("Credentials");
            window.ShowCredentialForm(SampleData.AdminCredentialId);
            Look("Credential form");
            window.ShowCredentialForm(null);
            Look("New credential");

            window.ShowServers();
            Look("Servers");
            window.ShowServerForm(SampleData.MatgateAccountId);
            for (var tab = 0; tab < window.ServerForm.Layout.Tabs.ItemCount; tab++)
            {
                window.ServerForm.Layout.Tabs.SelectedIndex = tab;
                Look($"Server form, tab {tab}");
            }

            window.ServerForm.Layout.Tabs.SelectedIndex = 0;
            window.ShowServerConnections(SampleData.MatgateAccountId);
            Look("Connections of a server");
            foreach (var id in new Guid?[] { SampleData.MatgateSqlId, SampleData.MatgateErpId, SampleData.MatgateGitId, SampleData.MatgateWatchId, SampleData.MatgateAgentId, null })
            {
                window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, id);
                for (var tab = 0; tab < window.MatgateConnectionForm.Layout.Tabs.ItemCount; tab++)
                {
                    window.MatgateConnectionForm.Layout.Tabs.SelectedIndex = tab;
                    Look($"Matgate connection form {id}, tab {tab}");
                }

                window.GoBack();
            }

            window.DuplicateOnServer(SampleData.MatgateAccountId, MatgateService.FindConnection(SampleData.MatgateAccountId, SampleData.MatgateSqlId)!);
            Look("Copy on a server");
            window.GoBack();
            window.ShowServerForm(SampleData.DeskAccountId);
            Look("Server form of a MatDesk");
            window.ShowServerForm(null);
            Look("New server");

            // the pages of both desk servers, with what the sample servers answer
            foreach (var source in new[] { SampleData.DeskAccountId, SampleData.MatgateAccountId })
            {
                foreach (var view in Enum.GetValues<MatGate.Core.Models.DeskView>())
                {
                    window.ShowDeskView(source, view);
                    Settle(window);
                    Look($"Desk page {view} of {source}");
                }
            }

            foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.SessionsTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                Look($"Settings, {tab}");
            }

            window.ShowAbout();
            Look("About");
        }
        finally
        {
            window.Hide();
        }

        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    /// <summary>
    /// The words of the sample library (folders, connections, credentials, hosts, user names, notes, tags), of the Matgate and its library copy, of the desk server: data,
    /// not texts of the program.
    /// </summary>
    private static HashSet<string> DataTexts()
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? part)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return;
            }

            words.Add(part);
            foreach (var piece in part.Split('/', '\\', ' ', '.', '-', '_', ',', '›', '\n', '\r', ':', '(', ')'))
            {
                if (piece.Length > 2)
                {
                    words.Add(piece);
                }
            }
        }

        foreach (var folder in LibraryService.Folders())
        {
            Add(folder.Name);
            Add(LibraryService.FolderPath(folder.Id));
        }

        foreach (var connection in LibraryService.Connections())
        {
            Add(connection.Name);
            Add(connection.Host);
            Add(connection.UserName);
            Add(connection.Domain);
            Add(connection.Notes);
            Add(connection.Tags);
            Add(connection.Url);
            Add(connection.RootPath);
            Add(connection.Database);
            Add(connection.KeyFile);
        }

        foreach (var credential in CredentialService.List())
        {
            Add(credential.Name);
            Add(credential.UserName);
            Add(credential.Domain);
            Add(credential.Notes);
        }

        foreach (var account in MatgateService.Accounts())
        {
            Add(account.Name);
            Add(account.UserName);
            if (MatgateService.Library(account.Id) is not { } library)
            {
                continue;
            }

            Add(library.User.DisplayName);
            foreach (var folder in library.Folders)
            {
                Add(folder.Path);
                Add(folder.Name);
            }

            foreach (var connection in library.Connections)
            {
                Add(connection.Name);
                Add(connection.Host);
                Add(connection.Folder);
                Add(connection.Notes);
                Add(connection.UserName);
                Add(connection.CredentialName);
            }
        }

        foreach (var account in DeskServers.Accounts())
        {
            Add(account.Name);
            Add(account.UserName);
        }

        // what the sample desk servers answer (computers waiting, devices, invitations)
        foreach (var text in new[] { "Empfang-PC", "MacBook Lena", "Lager", "Tom Berger", "Kasse Hamburg", "Server Keller", "Technik", "Praxis Dr. Weber", "Empfang", "Frau Müller, Drucker", "Buchhaltung 2" })
        {
            Add(text);
        }

        return words;
    }

    private static bool IsData(string text, HashSet<string> data) =>
        data.Contains(text) || GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal) && text.Contains(word, StringComparison.Ordinal)));

    private static void Settle(Window window)
    {
        for (var round = 0; round < 8; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
