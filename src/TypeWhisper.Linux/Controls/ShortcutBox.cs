using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Hotkey;
using TypeWhisper.Linux.Services.Localization;

namespace TypeWhisper.Linux.Controls;

/// <summary>
///     A shortcut field. The button inside it records the keys the user presses; typing a shortcut
///     and pressing Enter works too. An empty field means no shortcut.
/// </summary>
public sealed class ShortcutBox : TextBox
{
    public static readonly StyledProperty<HotkeyService?> HotkeysProperty =
        AvaloniaProperty.Register<ShortcutBox, HotkeyService?>(nameof(Hotkeys));

    /// <summary>Saves the shortcut. Leave unset inside an editor that has its own Save button.</summary>
    public static readonly StyledProperty<ICommand?> ApplyCommandProperty =
        AvaloniaProperty.Register<ShortcutBox, ICommand?>(nameof(ApplyCommand));

    private readonly Button _record;
    private HotkeyChordRecorder _recorder = new();
    private string? _applied;
    private bool _capturing;
    private Window? _window;

    public ShortcutBox()
    {
        _record = new Button
        {
            Content = new SymbolIcon { Symbol = Symbol.Keyboard, FontSize = 16 },
            Focusable = false,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(6, 3),
        };
        _record.Classes.Add("quiet");
        _record.Click += (_, _) => StartCapture();
        InnerRightContent = _record;
        AddHandler(KeyDownEvent, (_, e) => OnCaptureKey(e, true), RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => OnCaptureKey(e, false), RoutingStrategies.Tunnel);
    }

    public HotkeyService? Hotkeys
    {
        get => GetValue(HotkeysProperty);
        set => SetValue(HotkeysProperty, value);
    }

    public ICommand? ApplyCommand
    {
        get => GetValue(ApplyCommandProperty);
        set => SetValue(ApplyCommandProperty, value);
    }

    public bool IsCapturing => _capturing;

    protected override Type StyleKeyOverride => typeof(TextBox);

    public void StartCapture()
    {
        if (_capturing) return;
        Focus();
        _applied = Text;
        _recorder = new HotkeyChordRecorder();
        SetCapturing(true);
        Text = "";
        PlaceholderText = Loc.Instance["Shortcuts.PressKeys"];
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
        Loc.Instance.LanguageChanged += OnLanguageChanged;
        RefreshLabels();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelCapture();
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        Loc.Instance.LanguageChanged -= OnLanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (!_capturing) _applied = Text;
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        CancelCapture();
        if ((Text ?? "") != (_applied ?? "")) Apply();
        base.OnLostFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ApplyCommand is not null)
        {
            Apply();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (_capturing) e.Handled = true;
        else base.OnTextInput(e);
    }

    private void OnCaptureKey(KeyEventArgs e, bool pressed)
    {
        if (!_capturing) return;
        e.Handled = true;
        if (pressed && e is { Key: Key.Back or Key.Delete, KeyModifiers: KeyModifiers.None })
        {
            Finish("");
            return;
        }

        var result = _recorder.Handle(e.Key, e.KeyModifiers, pressed);
        if (result.Cancelled) CancelCapture();
        else if (result.Unsupported) PlaceholderText = Loc.Instance["Shortcuts.PressKeysUnsupported"];
        else if (result.NeedsModifier) PlaceholderText = Loc.Instance["Shortcuts.PressKeysAddModifier"];
        else if (result.Chord is { } chord) Finish(chord);
    }

    private void Finish(string chord)
    {
        SetCapturing(false);
        Text = chord;
        Apply();
    }

    private void CancelCapture()
    {
        if (!_capturing) return;
        SetCapturing(false);
        Text = _applied;
    }

    private void Apply()
    {
        // The command may reject the shortcut or write it back in its canonical form.
        if (ApplyCommand?.CanExecute(null) == true) ApplyCommand.Execute(null);
        _applied = Text;
        CaretIndex = Text?.Length ?? 0;
    }

    private void SetCapturing(bool value)
    {
        _capturing = value;
        if (Hotkeys is { } hotkeys) hotkeys.IsSuspended = value;
        if (!value) RefreshLabels();
    }

    private void RefreshLabels()
    {
        PlaceholderText = Loc.Instance["Shortcuts.NotSet"];
        var record = Loc.Instance["Shortcuts.RecordShortcut"];
        ToolTip.SetTip(_record, record);
        AutomationProperties.SetName(_record, record);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => CancelCapture();

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!_capturing) RefreshLabels();
    }
}
