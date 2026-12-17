using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.Library.Controls;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.Game2.Client.UI.TerminalScreen.GScreen.RightPanel;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: the right pane's list of blocks takes as many rows as it needs, and a long one is drawn over the
/// rest of the details. Here it gets a single row that scrolls sideways, also with the normal wheel. It stays where it
/// was scrolled to when it is filled again for the same slot. UI thread.
/// </summary>
internal static class PaneList
{
    /// <summary>How far one notch of the wheel goes: about one block.</summary>
    private const double WheelStep = 70;
    /// <summary>The same as around the game's own rows.</summary>
    private const double RowMargin = 16;
    private static readonly FuncTemplate<Panel?> Row = new(NewRow);
    private static bool _watching, _logged;
    private static double? _kept;

    // No hooks of its own: the others report what happens to the pane.
    public static void Declare(Feature f) { }

    /// <summary>Sets up every details pane from now on. Its size changes right after it is made, before it is drawn.</summary>
    public static void Watch()
    {
        if (_watching)
            return;
        _watching = true;
        Control.SizeChangedEvent.AddClassHandler<BlockTileDetail>((pane, _) => Hooks.List.Run(() => SetUp(pane)));
        Control.SizeChangedEvent.AddClassHandler<SingleTileDetail>((pane, _) => Hooks.List.Run(() => SetUp(pane)));
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<ScrollableBar>((bar, e) => Hooks.List.Run(() => HidePageButtons(bar, e)));
    }

    private static void SetUp(UserControl pane)
    {
        // Title and list are stacked in the first row of a grid, with the description and sizes in the rows below. That
        // grid is the first row of another, with the materials below.
        var list = ListIn(pane);
        if (list?.Parent is not StackPanel { Parent: Grid { Parent: Grid { RowDefinitions.Count: 3 } all } })
        {
            if (!_logged)
                Log.Write("Pane list: the pane looks different than expected, so its list stays as it is.");
            _logged = true;
            return;
        }
        // The game cuts off the upper part at 40% even if it needs a little more.
        var upper = all.RowDefinitions[0];
        upper.Height = GridLength.Auto;
        upper.MinHeight = Math.Max(0, (all.Bounds.Height - all.RowDefinitions[1].Height.Value) * 0.4);
        // The game indents tools further than blocks.
        if (pane is SingleTileDetail)
            all.Margin = new Thickness(all.Margin.Right, all.Margin.Top, all.Margin.Right, all.Margin.Bottom);

        if (list.ItemsPanel == Row)
            return; // The rest is done once per list.
        list.ItemsPanel = Row;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.AddHandler(InputElement.PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel);
        list.PropertyChanged += (_, e) =>
        {
            // Another slot's or tile's list: start at its selected block. (KeepScroll comes first if it is still the same.)
            if (e.Property == ItemsControl.ItemsSourceProperty && _kept == null)
                Dispatcher.UIThread.Post(() => Hooks.List.Run(() => ShowSelected(list)), DispatcherPriority.Loaded);
        };
        if (_kept == null)
            Dispatcher.UIThread.Post(() => Hooks.List.Run(() => ShowSelected(list)), DispatcherPriority.Loaded);
        if (!_logged)
            Log.Write("Pane list: set up as a single row.");
        _logged = true;
    }

    /// <summary>
    /// The areas next to a scrollbar's handle are buttons, invisible because of this class. The game's horizontal
    /// scrollbars lack it, so they show one as a second, gray handle.
    /// </summary>
    private static void HidePageButtons(ScrollableBar bar, TemplateAppliedEventArgs e)
    {
        if (bar.Orientation != Orientation.Horizontal || bar.FindAncestorOfType<ListBox>()?.Classes.Contains("TileDetail") != true)
            return;
        foreach (var name in new[] { "PART_PageUpButton", "PART_PageDownButton" })
            if (e.NameScope.Find<RepeatButton>(name) is { } button && !button.Classes.Contains("largeIncrease"))
                button.Classes.Add("largeIncrease");
    }

    private static Panel NewRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(RowMargin) };
        // Whatever asks for an item to be scrolled into view, such as a changed selection or focus, doesn't get it:
        // that made the list jump whenever its group was changed.
        row.AddHandler(Control.RequestBringIntoViewEvent, (_, e) => e.Handled = true);
        return row;
    }

    private static void Wheel(object? sender, PointerWheelEventArgs e) => Hooks.List.Run(() =>
    {
        if (sender is not ListBox list || ViewerOf(list) is not { } viewer || viewer.Extent.Width <= viewer.Viewport.Width)
            return;
        double notches = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        SetOffset(viewer, viewer.Offset.X - notches * WheelStep);
        e.Handled = true;
    });

    public static void ScrollBy(ListBox list, double distance) => Hooks.List.Run(() =>
    {
        if (ViewerOf(list) is { } viewer)
            SetOffset(viewer, viewer.Offset.X + distance);
    });

    public static double Offset(ListBox list) => ViewerOf(list)?.Offset.X ?? 0;

    /// <summary>The list is about to be filled again, or replaced: scroll it back to where it is now.</summary>
    public static void KeepScroll(GScreen view)
    {
        // Several changes may come in a row; only the first one still finds the player's own position.
        if (_kept != null || ListIn(view) is not { } list)
            return;
        double offset = Offset(list);
        _kept = offset;
        Dispatcher.UIThread.Post(() =>
        {
            _kept = null;
            Hooks.List.Run(() => ScrollTo(() => ListIn(view), offset));
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Scrolls now, and once more a moment later, in case the list wasn't complete yet.</summary>
    /// <param name="find">The list, or null if it is too late.</param>
    public static void ScrollTo(Func<ListBox?> find, double offset)
    {
        Scroll();
        Dispatcher.UIThread.Post(() => Hooks.List.Run(Scroll), DispatcherPriority.Loaded);

        void Scroll()
        {
            if (find() is not { } list)
                return;
            list.UpdateLayout();
            if (ViewerOf(list) is { } viewer)
                SetOffset(viewer, offset);
        }
    }

    private static void ShowSelected(ListBox list)
    {
        if (ViewerOf(list) is not { } viewer)
            return;
        list.UpdateLayout();
        var cell = list.SelectedIndex < 0 ? null : list.ContainerFromIndex(list.SelectedIndex);
        // In the middle if possible.
        SetOffset(viewer, cell == null ? 0 : cell.Bounds.Center.X + RowMargin - viewer.Viewport.Width / 2);
    }

    private static void SetOffset(ScrollViewer viewer, double x) =>
        viewer.Offset = new Vector(Math.Clamp(x, 0, Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width)), 0);

    private static ListBox? ListIn(Control parent) =>
        parent.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(l => l.Classes.Contains("TileDetail"));

    private static ScrollViewer? ViewerOf(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
}
