using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>Home and "Liste | Kacheln".</summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void Home_is_the_first_page_and_one_click_opens_a_connection()
    {
        using var data = new TestData();
        SampleData.Create();
        var opened = new List<Guid>();
        SessionLauncher.OpenForTests = connection => opened.Add(connection.Id);
        try
        {
            var window = Open();
            var home = Assert.IsType<HomePage>(window.CurrentPage);
            Assert.True(window.Menu.HomeItem.IsCurrent);
            var favorites = LibraryService.Connections().Count(connection => connection.IsFavorite);
            Assert.Equal(favorites, home.Sections.Single(section => section.Title == "Favoriten").Cards.Count);

            home.Sections[0].Cards[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Single(opened);

            // The search looks through all of them; Enter opens the first one found.
            home.SearchBox.Text = "raspberry";
            Settle(window);
            Assert.Equal("Treffer", Assert.Single(home.Sections).Title);
            home.SearchBox.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(SampleData.RaspberryId, opened[^1]);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Settle(window);
            Assert.Equal("", home.SearchBox.Text);

            // The menu leads away and back, folded as well.
            window.Menu.ConnectionsItem.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.ToggleSidebar();
            Settle(window);
            Assert.IsType<ConnectionsPage>(window.CurrentPage);
            window.Menu.HomeItem.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Same(home, window.CurrentPage);
            window.Close();
        }
        finally
        {
            SessionLauncher.OpenForTests = null;
        }
    }

    [AvaloniaFact]
    public void Home_without_a_connection_offers_the_first_one()
    {
        using var data = new TestData();
        var window = Open();
        var home = Assert.IsType<HomePage>(window.CurrentPage);
        Assert.Empty(home.Sections);
        Assert.False(home.SearchBox.IsVisible);
        var empty = Assert.Single(home.GetVisualDescendants().OfType<EmptyState>());
        Assert.Single(empty.Children.OfType<Button>()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Same(window.ConnectionForm, window.CurrentPage);
        window.Close();
    }

    [AvaloniaFact]
    public void Connections_show_as_a_list_or_as_tiles_and_each_page_remembers_it()
    {
        using var data = new TestData();
        SampleData.Create();
        var window = Open();
        window.ShowConnections();
        Settle(window);
        var page = window.ConnectionsPage;
        Assert.Equal((false, true), (page.View.AsTiles, window.HomePage.View.AsTiles));
        Assert.True(page.List.ContainerFromIndex(0)!.Bounds.Height < 60, "a line is compact");

        page.View.TilesChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        var first = page.List.ContainerFromIndex(0)!.Bounds;
        var second = page.List.ContainerFromIndex(1)!.Bounds;
        Assert.Equal(first.Top, second.Top);
        Assert.True(second.Left > first.Left, "tiles stand side by side");
        Assert.Equal(6, page.List.ItemCount);
        Assert.True(SettingsService.Get().ConnectionsAsTiles);
        Assert.True(SettingsService.Get().HomeAsTiles);

        // A narrow window: fewer tiles in a line, none wider than the page.
        window.Width = 900;
        Settle(window);
        Assert.True(page.List.GetVisualDescendants().OfType<ListBoxItem>().Max(item => item.Bounds.Right) <= page.List.Bounds.Width);

        window.ShowHome();
        window.HomePage.View.ListChoice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.False(SettingsService.Get().HomeAsTiles);
        Assert.True(SettingsService.Get().ConnectionsAsTiles);
        Assert.Equal(true, window.HomePage.View.ListChoice.IsChecked);
        window.Close();
    }
}
