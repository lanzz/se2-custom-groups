using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.Game2.Client.UI.TerminalScreen.GScreen.RightPanel;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: dragging one of the selected slot's members onto another in the right pane swaps the two,
/// like toolbar slots do. A vanilla block group becomes a custom one. Near an end of the visible part the list scrolls.
/// All of this runs on the UI thread.
/// </summary>
internal static class GroupReorder
{
    /// <summary>How close to an end of the list the pointer has to be for it to scroll, inside or outside of it.</summary>
    private const double EdgeWidth = 30;
    /// <summary>At the very end, per second: about nine blocks.</summary>
    private const double EdgeSpeed = 600;
    private static Swap? _swap;

    // No hooks of its own: DragDetails reports the drags.
    public static void Declare(Feature f) { }

    /// <summary>One drag of a member within the pane's list.</summary>
    private sealed class Swap
    {
        public required ListBox List;
        /// <summary>The cells of the members that the dragged one can be swapped with.</summary>
        public required List<Control> Targets;
        public required Control? Source;
        public required TopLevel Window;
        public required EventHandler<PointerEventArgs> Moved;
        public required EventHandler<DragEventArgs> Drop;
        public required DispatcherTimer Timer;
        /// <summary>The pointer, seen from the list. Null until it moves.</summary>
        public Point? Pointer;
        public Control? Hovered;
        public long LastTick;
    }

    public static void DragBegan(GScreen view, GScreenViewModel screen, TileModel dragged, Task drag)
    {
        End();
        if (drag.IsCompleted || !SlotDetails.IsSlotItem(screen, dragged) ||
            GroupDrop.MemberList(view, screen.LastSelectedTileDetail!) is not { ItemCount: > 1 } list ||
            TopLevel.GetTopLevel(list) is not { } window)
            return;

        var cells = list.GetRealizedContainers().ToList();
        Swap swap = null!;
        swap = new Swap
        {
            List = list,
            Source = cells.Find(c => c.DataContext == dragged),
            // The pane for blocks always lists locked ones last, so swapping with one would look wrong.
            Targets = cells.Where(c => c.DataContext is TileModel target && target != dragged &&
                (target.IsInteractable || screen.LastSelectedTileDetail is SingleTileDetailViewModel)).ToList(),
            Window = window,
            Moved = (_, e) => Hooks.Reorder.Run(() =>
            {
                swap.Pointer = e.GetPosition(list);
                Hover(swap);
                UpdateTimer(swap);
            }),
            Drop = (_, e) =>
            {
                // All of the list takes the drop, as the cell that the game means may have scrolled away meanwhile.
                e.Handled = true;
                swap.Timer.Stop();
                var target = TargetAt(swap, e.GetPosition(list))?.DataContext as TileModel;
                if (target != null)
                    Hooks.Reorder.Run(() => Dropped(screen, dragged, target));
            },
            Timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render,
                (_, _) => Hooks.Reorder.Run(() => ScrollAtEdge(swap))) { IsEnabled = false },
        };
        _swap = swap;
        // First, so everything below is undone even if some of it fails.
        _ = EndWithDragAsync(drag, swap);
        if (swap.Source != null)
            swap.Source.Opacity = 0.6;
        foreach (var layer in Layers(list))
            DragDrop.SetAllowDrop(layer, true);
        list.AddHandler(DragDrop.DropEvent, swap.Drop);
        window.AddHandler(InputElement.PointerMovedEvent, swap.Moved, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>The member to swap with at this place in the list.</summary>
    private static Control? TargetAt(Swap swap, Point pointer) =>
        !new Rect(swap.List.Bounds.Size).Contains(pointer) ? null : swap.Targets.Find(cell =>
            swap.List.TranslatePoint(pointer, cell) is { } inCell && new Rect(cell.Bounds.Size).Contains(inCell));

    private static void Hover(Swap swap)
    {
        var cell = swap.Pointer is { } pointer ? TargetAt(swap, pointer) : null;
        if (cell == swap.Hovered)
            return;
        swap.Hovered?.ClearValue(Visual.OpacityProperty);
        if (cell != null)
            cell.Opacity = 0.6;
        swap.Hovered = cell;
    }

    /// <summary>-1 to 1: where to, and how fast.</summary>
    private static double EdgePull(Swap swap)
    {
        var size = swap.List.Bounds.Size;
        if (swap.Pointer is not { } p || p.Y < 0 || p.Y > size.Height || p.X < -EdgeWidth || p.X > size.Width + EdgeWidth)
            return 0;
        return p.X < EdgeWidth ? -Math.Min(1, (EdgeWidth - p.X) / EdgeWidth)
            : p.X > size.Width - EdgeWidth ? Math.Min(1, (p.X - size.Width + EdgeWidth) / EdgeWidth)
            : 0;
    }

    private static void UpdateTimer(Swap swap)
    {
        bool scroll = _swap == swap && EdgePull(swap) != 0;
        if (scroll == swap.Timer.IsEnabled)
            return;
        swap.LastTick = Environment.TickCount64;
        swap.Timer.IsEnabled = scroll;
    }

    private static void ScrollAtEdge(Swap swap)
    {
        if (_swap != swap)
        {
            swap.Timer.Stop();
            return;
        }
        long now = Environment.TickCount64;
        // Not one big jump after a hiccup.
        double seconds = Math.Min(now - swap.LastTick, 50) / 1000.0;
        swap.LastTick = now;
        PaneList.ScrollBy(swap.List, EdgePull(swap) * EdgeSpeed * seconds);
        // The pointer may be still, but what is under it has moved.
        Hover(swap);
    }

    private static void Dropped(GScreenViewModel screen, TileModel dragged, TileModel target)
    {
        if (dragged == target || !SlotDetails.IsSlotItem(screen, dragged) || !SlotDetails.IsSlotItem(screen, target))
            return;
        var slot = screen.Toolbar.Selection.SelectedItem?.Tile;
        if (slot is BlockToolbarTile blocks && !SlotGroups.IsKept(screen.Toolbar.CurrentToolbarSelection, blocks) &&
            dragged is BlockKindTileModel from && target is BlockKindTileModel to)
            SwapBlocks(screen, blocks, from, to);
        else if (Hooks.Mixed.On && ToolbarSlots.Data(screen.Session) is { } data &&
                 SlotGroups.Of(screen.Session, data, screen.Toolbar.CurrentToolbarSelection, slot) is { Kept: true } group)
            SwapMembers(screen, group, dragged, target);
    }

    private static void SwapMembers(GScreenViewModel screen, SlotGroup group, TileModel dragged, TileModel target)
    {
        var members = group.Members;
        int from = IndexOf(dragged), to = IndexOf(target);
        if (from < 0 || to < 0)
            return;
        (members[from], members[to]) = (members[to], members[from]);
        Log.Write($"Group reorder: members {from + 1} and {to + 1} swapped in slot {screen.Toolbar.CurrentToolbarSelection.TileIndex + 1}.");
        SlotGroups.Set(screen.Session, screen.Toolbar.CurrentToolbarSelection, members, group.Current, group.LastBlock);

        int IndexOf(TileModel tile) =>
            SlotGroups.MembersOf(tile.TryCreateToolbarTile()) is [var member] ? members.FindIndex(member.IsSameAs) : -1;
    }

    private static void SwapBlocks(GScreenViewModel screen, BlockToolbarTile tile, BlockKindTileModel dragged, BlockKindTileModel target)
    {
        if (ToolbarSlots.Data(screen.Session) is not { } data)
            return;
        // The group's own order: the pane moves locked blocks to the end.
        var kinds = dragged.BlockGroupTile.BlockKinds.ToList();
        int from = kinds.IndexOf(dragged), to = kinds.IndexOf(target);
        if (from < 0 || to < 0)
            return;
        (kinds[from], kinds[to]) = (kinds[to], kinds[from]);
        var blocks = kinds.SelectMany(k => GroupDrop.BlocksOf(k) ?? []).ToList();
        // Only ever a new order, never other blocks.
        if (!blocks.ToHashSet().SetEquals(tile.GetAllBlocks()))
        {
            Log.Write("Group reorder: the pane and the slot hold different blocks, so nothing was swapped.");
            return;
        }
        Log.Write($"Group reorder: blocks {from + 1} and {to + 1} swapped in slot {screen.Toolbar.CurrentToolbarSelection.TileIndex + 1}.");
        ToolbarSlots.SetBlocks(screen.Session, screen.Toolbar.CurrentToolbarSelection, blocks,
            ToolbarSlots.CurrentBlock(screen.Session, data, tile));
    }

    /// <summary>A drop only counts on the exact element under the pointer, so every layer must allow it.</summary>
    private static IEnumerable<Interactive> Layers(Control list) => list.GetSelfAndVisualDescendants().OfType<Interactive>();

    private static async Task EndWithDragAsync(Task drag, Swap swap)
    {
        try { await drag.ConfigureAwait(false); }
        catch { /* a failed drag still has to be cleaned up */ }
        Dispatcher.UIThread.Post(() => Hooks.Reorder.Run(() =>
        {
            if (_swap == swap)
                End();
        }), DispatcherPriority.Loaded);
    }

    /// <summary>The cells may stay on screen, so they get everything back.</summary>
    private static void End()
    {
        if (_swap is not { } swap)
            return;
        _swap = null;
        swap.Timer.Stop();
        swap.Window.RemoveHandler(InputElement.PointerMovedEvent, swap.Moved);
        swap.List.RemoveHandler(DragDrop.DropEvent, swap.Drop);
        swap.Source?.ClearValue(Visual.OpacityProperty);
        swap.Hovered?.ClearValue(Visual.OpacityProperty);
        foreach (var layer in Layers(swap.List))
            layer.ClearValue(DragDrop.AllowDropProperty);
    }
}
