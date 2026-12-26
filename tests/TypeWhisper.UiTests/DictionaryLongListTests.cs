using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Core.Interfaces;
using TypeWhisper.Core.Models;
using TypeWhisper.Linux;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels;
using TypeWhisper.Linux.ViewModels.Sections;
using TypeWhisper.Linux.Views.Sections;
using Xunit;

namespace TypeWhisper.UiTests;

/// <summary>Uses a Dictionary page with many entries of mixed heights in the real window: it builds only the rows near the visible part.</summary>
[Collection("ui")]
public sealed class DictionaryLongListTests(UiSession ui)
{
    // The list shows about five rows at a time.
    private const int MostRowsBuilt = 40;

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    public Task RowsAreBuiltOnlyNearTheVisiblePart(int count) => Run(count, page =>
    {
        Assert.InRange(page.Cards().Count, 1, MostRowsBuilt);

        page.ViewModel.SearchText = "entry";
        MainWindowRenderTests.Settle();
        Assert.Equal(count, page.ViewModel.FilteredEntries.Count);
        Assert.InRange(page.Cards().Count, 1, MostRowsBuilt);

        page.Scroll.ScrollToEnd();
        MainWindowRenderTests.Settle();
        Assert.InRange(page.Cards().Count, 1, MostRowsBuilt);
    });

    [Fact]
    public Task TurningTheWheel_ShowsEveryEntryInOrderAndThenScrollsThePage() => Run(120, page =>
    {
        page.Scroll.BringIntoView();
        MainWindowRenderTests.Settle();
        var outer = page.Scroll.FindAncestorOfType<ScrollViewer>()!;
        outer.Offset = new Vector(0, 40);
        MainWindowRenderTests.Settle();
        var pageOffset = outer.Offset.Y;
        var seen = new List<string>();
        for (var turn = 0; turn < 1000; turn++)
        {
            var shown = page.VisibleCards();
            for (var i = 1; i < shown.Count; i++)
            {
                Assert.Equal(page.Top(shown[i - 1]) + shown[i - 1].Bounds.Height, page.Top(shown[i]), 1d);
            }

            seen.AddRange(shown.Select(page.IdOf).Except(seen).ToList());
            Assert.Equal(pageOffset, outer.Offset.Y);
            var before = page.Scroll.Offset.Y;
            page.Wheel(-1);
            if (page.Scroll.Offset.Y <= before)
            {
                break;
            }
        }

        Assert.Equal(page.ViewModel.FilteredEntries.Select(entry => entry.Id), seen);
        page.Wheel(-1);
        Assert.True(outer.Offset.Y > pageOffset, "The page did not scroll on once the list was at its end.");
    });

    [Theory]
    [InlineData(false, 1200)]
    [InlineData(true, 1200)]
    [InlineData(false, 800)]
    [InlineData(true, 800)]
    public Task TabKey_ReachesEveryEntryInOrder(bool backwards, double width) => Run(40, page =>
    {
        page.Window.Width = width;
        MainWindowRenderTests.Settle();
        var entries = page.ViewModel.FilteredEntries.Select(entry => entry.Id).ToList();
        // Scrolling away and back, and changing entries, makes the list reuse its rows.
        page.Scroll.Offset = new Vector(0, page.Scroll.Extent.Height / 2);
        MainWindowRenderTests.Settle();
        page.Dictionary.AddEntry(Entry(0) with { Id = "temporary", Original = "entry 0020 b" });
        MainWindowRenderTests.Settle();
        page.Dictionary.DeleteEntry("temporary");
        MainWindowRenderTests.Settle();
        page.Scroll.ScrollToHome();
        if (backwards)
        {
            entries.Reverse();
            page.Scroll.ScrollToEnd();
        }

        MainWindowRenderTests.Settle();
        page.Delete(entries[0]).Focus(NavigationMethod.Tab);
        var visited = new List<string>();
        for (var press = 0; press < 1000; press++)
        {
            MainWindowRenderTests.Settle();
            if (page.Window.FocusManager!.GetFocusedElement() is not Control { DataContext: DictionaryEntry entry } focused)
            {
                break;
            }

            Assert.True(page.IsInView(focused), $"The focus is out of sight on {entry.Id}.");
            if (visited.LastOrDefault() != entry.Id)
            {
                visited.Add(entry.Id);
            }

            page.Press(PhysicalKey.Tab, backwards ? RawInputModifiers.Shift : RawInputModifiers.None);
        }

        Assert.Equal(entries, visited);
        var after = Assert.IsAssignableFrom<Control>(page.Window.FocusManager!.GetFocusedElement());
        Assert.False(page.List.IsVisualAncestorOf(after));
        Assert.True(page.Section.IsVisualAncestorOf(after), $"Tab left the page after the list, to {after}.");
    });

    [Fact]
    public Task FocusStaysOnItsEntry_WhenTheListScrollsOrOtherEntriesChange() => Run(200, page =>
    {
        page.Delete("long-0002").Focus(NavigationMethod.Tab);
        page.Scroll.Offset = new Vector(0, page.Scroll.Extent.Height / 2);
        MainWindowRenderTests.Settle();
        AssertFocused("long-0002");

        page.Dictionary.AddEntry(Entry(1) with { Id = "learned", Original = "a learned word" });
        page.Dictionary.UpdateEntry(page.Dictionary.Entries.Single(entry => entry.Id == "long-0150") with { UsageCount = 5 });
        MainWindowRenderTests.Settle();
        AssertFocused("long-0002");

        page.Press(PhysicalKey.Tab, RawInputModifiers.None);
        MainWindowRenderTests.Settle();
        AssertFocused("long-0003");
        Assert.True(page.IsInView((Control)page.Window.FocusManager!.GetFocusedElement()!));
        return;

        void AssertFocused(string id) => Assert.Equal(
            id, ((page.Window.FocusManager!.GetFocusedElement() as Control)?.DataContext as DictionaryEntry)?.Id);
    });

    [Fact]
    public Task ReusedRows_ShowTheirOwnEntry() => Run(120, page =>
    {
        // A click changes the switch itself before the entry behind it, so a reused row could keep the clicked state.
        for (var round = 0; round < 6; round++)
        {
            foreach (var id in page.VisibleCards().Where(card => page.IsInView(page.Switch(card))).Take(3).Select(page.IdOf).ToList())
            {
                page.Click(page.Switch(page.Card(id)));
                AssertRowsMatchEntries(page);
            }

            page.Wheel(-3);
            AssertRowsMatchEntries(page);
        }

        page.ViewModel.SearchText = "entry 1";
        MainWindowRenderTests.Settle();
        AssertRowsMatchEntries(page);
        page.ViewModel.SearchText = "";
        page.Scroll.ScrollToHome();
        MainWindowRenderTests.Settle();
        AssertRowsMatchEntries(page);
        Assert.Contains(page.Dictionary.Entries, entry => !entry.IsEnabled);
    });

    [Fact]
    public Task ChangingAnEntry_KeepsTheScrollPosition() => Run(200, page =>
    {
        page.Scroll.Offset = new Vector(0, page.Scroll.Extent.Height / 2);
        MainWindowRenderTests.Settle();
        var card = page.VisibleCards().First(candidate => page.IsInView(page.Switch(candidate)));
        var id = page.IdOf(card);
        var top = page.Top(card);
        var shown = page.VisibleCards().Select(page.IdOf).ToList();

        page.Click(page.Switch(card));

        Assert.False(page.Dictionary.Entries.Single(entry => entry.Id == id).IsEnabled);
        Assert.Equal(shown, page.VisibleCards().Select(page.IdOf));
        Assert.Equal(top, page.Top(page.Card(id)), 1d);
    });

    [Fact]
    public Task DeletingAndUndoing_PutsTheEntryBackWhereItWas() => Run(200, page =>
    {
        page.Scroll.Offset = new Vector(0, page.Scroll.Extent.Height / 2);
        MainWindowRenderTests.Settle();
        var id = page.IdOf(page.VisibleCards()[2]);
        var shown = page.VisibleCards().Select(page.IdOf).ToList();
        var top = page.Top(page.Card(shown[0]));

        page.Click(page.Delete(id));

        Assert.DoesNotContain(id, page.VisibleCards().Select(page.IdOf));
        Assert.Contains(shown[^1], page.VisibleCards().Select(page.IdOf));

        ui.Services.GetRequiredService<UndoBarViewModel>().UndoCommand.Execute(null);
        MainWindowRenderTests.Settle();

        Assert.Contains(id, page.VisibleCards().Select(page.IdOf));
        Assert.Equal(top, page.Top(page.Card(shown[0])), 100d);
    });

    [Fact]
    public Task AddingAnEntryAboveTheVisibleOnes_BarelyMovesThem() => Run(200, page =>
    {
        page.Scroll.Offset = new Vector(0, page.Scroll.Extent.Height / 2);
        MainWindowRenderTests.Settle();
        var card = page.VisibleCards()[2];
        var id = page.IdOf(card);
        var top = page.Top(card);

        // A correction learned while the page is open.
        page.Dictionary.AddEntry(Entry(1) with { Id = "learned", Original = "a learned word" });
        MainWindowRenderTests.Settle();

        Assert.Equal("learned", page.ViewModel.FilteredEntries[0].Id);
        Assert.Equal(top, page.Top(page.Card(id)), 100d);
    });

    [Fact]
    public Task ScreenReaders_FindTheVisibleRows() => Run(200, page =>
    {
        foreach (var offset in new[] { 0, page.Scroll.Extent.Height / 2 })
        {
            page.Scroll.Offset = new Vector(0, offset);
            MainWindowRenderTests.Settle();
            var peers = Descendants(ControlAutomationPeer.CreatePeerForElement(page.List)).ToList();
            foreach (var card in page.VisibleCards())
            {
                var entry = (DictionaryEntry)card.DataContext!;
                Assert.Contains(peers, peer => peer.GetName() == entry.Original);
                Assert.Contains(peers, peer => peer is ControlAutomationPeer { Owner: ToggleSwitch owner }
                    && ReferenceEquals(owner, page.Switch(card)) && peer.GetName() == Loc.Instance["Common.Enabled"]);
            }
        }

        return;

        static IEnumerable<AutomationPeer> Descendants(AutomationPeer peer) =>
            peer.GetChildren().SelectMany(child => Descendants(child).Prepend(child));
    });

    [Fact]
    public Task ChoosingASettingBelowTheList_GoesToIt() => Run(200, page =>
    {
        // Search lists no Dictionary setting yet, so ask the window directly, as search does.
        var label = Loc.Instance["Dictionary.EnableAcousticBoosting"];
        typeof(MainWindow).GetMethod("OnRevealSetting", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(page.Window, [label]);
        MainWindowRenderTests.Settle();

        var focused = Assert.IsType<ToggleSwitch>(page.Window.FocusManager!.GetFocusedElement());
        Assert.Equal(label, AutomationProperties.GetName(focused));
        Assert.True(focused.GetTransformedBounds() is { Clip.Height: > 0 });
    });

    private static void AssertRowsMatchEntries(Page page)
    {
        foreach (var card in page.VisibleCards())
        {
            var entry = page.Dictionary.Entries.Single(candidate => candidate.Id == page.IdOf(card));
            Assert.True(page.Switch(card).IsChecked == entry.IsEnabled, $"{entry.Id} shows {page.Switch(card).IsChecked}.");
            Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == entry.Original);
        }
    }

    private Task Run(int count, Action<Page> act) => ui.Session.Dispatch(() =>
    {
        var dictionary = ui.Services.GetRequiredService<IDictionaryService>();
        var original = dictionary.Entries.ToList();
        dictionary.DeleteEntries(original.Select(entry => entry.Id).ToList());
        dictionary.AddEntries(Enumerable.Range(0, count).Select(Entry).ToList());
        var main = ui.Services.GetRequiredService<MainWindowViewModel>();
        var viewModel = ui.Services.GetRequiredService<DictionarySectionViewModel>();
        var window = new MainWindow(main) { Width = 1200, Height = 780 };
        window.Show();
        try
        {
            main.Navigate<DictionarySectionViewModel>();
            MainWindowRenderTests.Settle();
            act(new Page(window, main, viewModel, dictionary));
        }
        finally
        {
            window.Close();
            viewModel.SearchText = "";
            dictionary.DeleteEntries(dictionary.Entries.Select(entry => entry.Id).ToList());
            dictionary.AddEntries(original);
            main.Navigate<DashboardSectionViewModel>();
            MainWindowRenderTests.Settle();
        }
    }, CancellationToken.None);

    /// <summary>Every seventh entry wraps over several lines, and terms have no second line, so heights differ.</summary>
    private static DictionaryEntry Entry(int index) => new()
    {
        Id = $"long-{index:0000}",
        Original = $"entry {index:0000}",
        EntryType = index % 2 == 0 ? DictionaryEntryType.Term : DictionaryEntryType.Correction,
        Replacement = index % 7 == 0 ? string.Concat(Enumerable.Repeat("a replacement that wraps ", 6))
            : index % 2 == 0 ? null : $"fixed {index}",
    };

    private sealed record Page(MainWindow Window, MainWindowViewModel Main, DictionarySectionViewModel ViewModel, IDictionaryService Dictionary)
    {
        internal ItemsControl List => Window.GetVisualDescendants().OfType<ItemsControl>()
            .Single(list => ReferenceEquals(list.ItemsSource, ViewModel.FilteredEntries));

        internal DictionarySection Section => Window.GetVisualDescendants().OfType<DictionarySection>().Single();

        internal ScrollViewer Scroll => List.FindAncestorOfType<ScrollViewer>()!;

        internal List<Border> Cards() => List.GetVisualDescendants().OfType<Border>()
            .Where(border => border.Classes.Contains("entry-card") && border.IsEffectivelyVisible).ToList();

        internal List<Border> VisibleCards() => Cards()
            .Where(card => Top(card) < Scroll.Viewport.Height - 0.5 && Top(card) + card.Bounds.Height > 0.5)
            .OrderBy(Top).ToList();

        internal Border Card(string id) => Cards().Single(card => IdOf(card) == id);

        internal string IdOf(Border card) => ((DictionaryEntry)card.DataContext!).Id;

        internal double Top(Visual visual) => visual.TranslatePoint(default, Scroll)!.Value.Y;

        internal bool IsInView(Control control) =>
            Top(control) >= -0.5 && Top(control) + control.Bounds.Height <= Scroll.Viewport.Height + 0.5;

        internal ToggleSwitch Switch(Border card) => card.GetVisualDescendants().OfType<ToggleSwitch>().Single();

        internal Button Delete(string id) => Card(id).GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, ViewModel.DeleteCommand));

        internal void Press(PhysicalKey key, RawInputModifiers modifiers)
        {
            Window.KeyPressQwerty(key, modifiers);
            Window.KeyReleaseQwerty(key, modifiers);
        }

        internal void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseUp(point, MouseButton.Left);
            MainWindowRenderTests.Settle();
        }

        internal void Wheel(double notches)
        {
            Window.MouseWheel(Scroll.TranslatePoint(new Point(200, 60), Window)!.Value, new Vector(0, notches));
            MainWindowRenderTests.Settle();
        }
    }
}
