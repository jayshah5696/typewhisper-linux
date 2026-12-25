using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Linux.Controls;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using Xunit;

namespace TypeWhisper.UiTests;

/// <summary>The press-to-set shortcut field records, clears and cancels without leaving shortcuts suspended.</summary>
[Collection("ui")]
public sealed class ShortcutBoxTests(UiSession ui)
{
    [Fact]
    public Task PressedKeys_AreAppliedOnRelease() => Run((window, box, applied, hotkeys) =>
    {
        box.StartCapture();
        Assert.True(hotkeys.IsSuspended);

        window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
        window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
        window.KeyTextInput("k");
        Assert.Empty(applied);
        window.KeyRelease(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
        window.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);

        Assert.Equal(["Ctrl+K"], applied);
        Assert.False(hotkeys.IsSuspended);
    });

    [Fact]
    public Task Escape_RestoresTheShortcutAndAppliesNothing() => Run((window, box, applied, hotkeys) =>
    {
        box.StartCapture();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

        Assert.Equal("Alt+F9", box.Text);
        Assert.Empty(applied);
        Assert.False(hotkeys.IsSuspended);
    });

    [Fact]
    public Task LeavingWhileRecording_RestoresTheShortcutAndResumes() => Run((window, box, applied, hotkeys) =>
    {
        box.StartCapture();
        ((StackPanel)window.Content!).Children.OfType<Button>().Single().Focus();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Alt+F9", box.Text);
        Assert.Empty(applied);
        Assert.False(hotkeys.IsSuspended);
    });

    [Fact]
    public Task Backspace_ClearsTheShortcut() => Run((window, box, applied, _) =>
    {
        box.StartCapture();
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);

        Assert.Equal([""], applied);
        Assert.False(box.IsCapturing);
    });

    [Fact]
    public Task ALoneLetter_AsksForAModifierAndKeepsRecording() => Run((window, box, applied, _) =>
    {
        box.StartCapture();
        window.KeyPress(Key.K, RawInputModifiers.None, PhysicalKey.K, "k");
        window.KeyRelease(Key.K, RawInputModifiers.None, PhysicalKey.K, "k");

        Assert.True(box.IsCapturing);
        Assert.Equal(Loc.Instance["Shortcuts.PressKeysAddModifier"], box.PlaceholderText);
        Assert.Empty(applied);
    });

    [Fact]
    public Task TypedText_IsAppliedOnceOnEnterOrWhenLeaving() => Run((window, box, applied, _) =>
    {
        box.Focus();
        box.Text = "Ctrl+J";
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var other = ((StackPanel)window.Content!).Children.OfType<Button>().Single();
        other.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Ctrl+J"], applied);

        box.Focus();
        box.Text = "Ctrl+L";
        other.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Ctrl+J", "Ctrl+L"], applied);
    });

    private async Task Run(Action<Window, ShortcutBox, List<string?>, HotkeyService> check) =>
        await ui.Session.Dispatch(() =>
        {
            var hotkeys = ui.Services.GetRequiredService<HotkeyService>();
            var applied = new List<string?>();
            var box = new ShortcutBox { Text = "Alt+F9", Hotkeys = hotkeys };
            box.ApplyCommand = new RelayCommand(() => applied.Add(box.Text));
            var window = new Window { Content = new StackPanel { Children = { box, new Button { Content = "Other" } } } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                check(window, box, applied, hotkeys);
            }
            finally
            {
                window.Close();
            }

            Assert.False(hotkeys.IsSuspended);
        }, CancellationToken.None);
}
