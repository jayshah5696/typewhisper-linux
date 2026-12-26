using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace TypeWhisper.Linux.Controls;

/// <summary>
///     An <see cref="ItemsControl" /> that builds only the rows near the visible ones, for lists that can grow to
///     thousands of rows with buttons in them. Give it a <see cref="ScrollViewer" /> with a limited height.
///     The virtualizing panel alone breaks the Tab key inside such rows, so this control repairs that.
/// </summary>
public sealed class LongList : ItemsControl
{
    static LongList()
    {
        ItemsPanelProperty.OverrideDefaultValue<LongList>(new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()));
        KeyboardNavigation.TabNavigationProperty.OverrideDefaultValue<LongList>(KeyboardNavigationMode.Local);
    }

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override void ContainerForItemPreparedOverride(Control container, object? item, int index)
    {
        base.ContainerForItemPreparedOverride(container, item, index);
        SetTabOrder(container, index);
    }

    protected override void ContainerIndexChangedOverride(Control container, int oldIndex, int newIndex)
    {
        base.ContainerIndexChangedOverride(container, oldIndex, newIndex);
        SetTabOrder(container, newIndex);
    }

    // Tab would otherwise follow the order in which the panel created its rows, and the panel reuses rows as it scrolls.
    private static void SetTabOrder(Control row, int index)
    {
        KeyboardNavigation.SetTabNavigation(row, KeyboardNavigationMode.Local);
        KeyboardNavigation.SetTabIndex(row, index);
    }

    /// <summary>Builds the row that Tab goes to next, which can still be out of view.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Tab && RowOf(e.Source) is { } row)
        {
            var next = IndexFromContainer(row) + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            if (next >= 0 && next < ItemCount && ContainerFromIndex(next) is null)
            {
                ScrollIntoView(next);
            }
        }

        base.OnKeyDown(e);
    }

    // The panel keeps the list's active row when it scrolls out of view; any other row would take the focus with it.
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        KeyboardNavigation.SetTabOnceActiveElement(this, RowOf(e.Source));
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (RowOf(e.NewFocusedElement) is null)
        {
            KeyboardNavigation.SetTabOnceActiveElement(this, null);
        }
    }

    private Control? RowOf(object? element) =>
        (element as Visual)?.GetSelfAndVisualAncestors().OfType<Control>()
        .FirstOrDefault(candidate => ItemsPanelRoot is { } panel && candidate.GetVisualParent() == panel);
}
