using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>The picture as video: the switch with Cisco's notice, the licence text, and "Ultra sparsam" among the qualities.</summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void The_video_switch_stands_in_the_sessions_settings_with_Ciscos_notice()
    {
        using var data = new TestData();
        var window = Open(1100);
        window.ShowSettings(SettingsPage.SessionsTab);
        Settle(window);
        var page = window.SettingsPage;
        Assert.Equal(H264Codec.IsSupported, page.VideoRow.IsVisible);
        if (!H264Codec.IsSupported)
        {
            window.Close(); // Linux: Cisco has no decoder
            return;
        }

        Assert.True(page.VideoSwitch.IsChecked);
        Assert.Contains(H264Codec.Notice, page.VideoRow.Description, StringComparison.Ordinal);
        page.VideoRow.BringIntoView();
        Settle(window);
        Save(window, "settings-video");

        page.VideoSwitch.IsChecked = false;
        Settle(window);
        Assert.False(SettingsService.Get().SessionVideo);
        Assert.StartsWith("Aus", page.VideoStateText.Text, StringComparison.Ordinal);
        window.ShowAbout();
        Settle(window);
        Save(window, "about-video");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == H264Codec.Notice);
        window.Close();
    }

    [AvaloniaFact]
    public void Ultra_low_is_offered_for_a_session_on_Matgate_only_and_stays_on_this_computer()
    {
        using var data = new TestData();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        SessionView.BackendForTests = (_, host) => new FakeScreen { Host = host };
        var direct = LibraryService.SaveConnection(new RemoteConnection { Name = "Direkt", Host = "127.0.0.1", Port = 1 });
        var account = MatgateService.Save(new MatgateAccount { Name = "Matgate", ServerUrl = "https://matgate.test" });
        var onMatgate = LibraryService.SaveConnection(new RemoteConnection
        {
            Name = "ERP", Host = "erp", Via = ConnectVia.Matgate, MatgateAccountId = account.Id, MatgateConnectionId = Guid.NewGuid(), SessionOnMatgate = true, Quality = SessionQuality.Medium,
        });
        var window = Open(1360);
        try
        {
            Assert.False(Card(SessionHub.Open(direct)).IsVisible);
            var view = SessionHub.Open(onMatgate);
            var card = Card(view);
            Assert.Equal(H264Codec.IsSupported, card.IsVisible);
            if (!H264Codec.IsSupported)
            {
                return; // Linux: Cisco has no decoder, and only the video is made smaller
            }

            Save(window, "session-quality");
            card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Equal("ultra", view.QualityName);
            Assert.True(UltraLow.IsChosen(onMatgate));
            Assert.Equal(SessionQuality.Medium, LibraryService.FindConnection(onMatgate.Id)!.Quality); // the shared library does not know it
        }
        finally
        {
            SessionHub.CloseAll();
            SessionView.BackendForTests = null;
            window.Close();
        }

        Button Card(SessionView view)
        {
            Settle(window);
            var button = (Button)view.BarParts.Display;
            button.Flyout!.ShowAt(button);
            Settle(window);
            return ((Control)((Flyout)button.Flyout).Content!).GetLogicalDescendants().OfType<Button>().Single(one => AutomationProperties.GetName(one) == "Ultra sparsam");
        }
    }
}
