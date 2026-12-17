using Avalonia;
using Avalonia.Input;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: right-clicking a block (in all its sizes), tool or consumable in the right pane takes it out of the selected
/// slot's group. A vanilla block group becomes a custom one; removing the last member clears the slot. UI thread.
/// </summary>
internal static class GroupRemove
{
    private static WeakReference<ToolbarTile>? _replaced;

    // No hooks of its own: DragDetails reports the presses.
    public static void Declare(Feature f) { }

    /// <summary>Marks the press as handled when it was on one of the slot's members, so the game doesn't also select it.</summary>
    public static void RightClicked(GScreenViewModel screen, PointerPressedEventArgs e)
    {
        if ((e.Source as StyledElement)?.DataContext is not TileModel clicked || !SlotDetails.IsSlotItem(screen, clicked))
            return;
        e.Handled = true;

        var slot = screen.Toolbar.Selection.SelectedItem;
        // Still the tile of the last removal: the game hasn't replaced it yet, and starting from it again would undo that removal.
        if (slot == null || _replaced != null && _replaced.TryGetTarget(out var last) && last == slot.Tile)
            return;
        bool empty;
        if (slot.Tile is BlockToolbarTile blocks && clicked is BlockKindTileModel kind &&
            !SlotGroups.IsKept(screen.Toolbar.CurrentToolbarSelection, blocks))
            empty = RemoveBlock(screen, blocks, kind);
        else if (Hooks.Mixed.On && ToolbarSlots.Data(screen.Session) is { } data &&
                 SlotGroups.Of(screen.Session, data, screen.Toolbar.CurrentToolbarSelection, slot.Tile) is { } group)
            empty = RemoveMember(screen, group, clicked);
        else
            return;

        _replaced = new(slot.Tile);
        if (empty)
            screen.RemoveFromToolbar(slot);
    }

    /// <summary>True if nothing is left.</summary>
    private static bool RemoveBlock(GScreenViewModel screen, BlockToolbarTile target, BlockKindTileModel clicked)
    {
        if (ToolbarSlots.Data(screen.Session) is not { } data)
            return false;
        var removed = GroupDrop.BlocksOf(clicked)?.ToHashSet() ?? [];
        var left = target.GetAllBlocks().Where(b => !removed.Contains(b)).ToList();
        Log.Write($"Group remove: block removed from slot {screen.Toolbar.CurrentToolbarSelection.TileIndex + 1}, {left.Count} left (all sizes).");
        if (left.Count == 0)
            return true;
        var current = ToolbarSlots.CurrentBlock(screen.Session, data, target);
        if (!left.Contains(current))
            current = left.Find(b => ToolbarSlots.BlockSize(b) == ToolbarSlots.BlockSize(current)) ?? left[0];
        ToolbarSlots.SetBlocks(screen.Session, screen.Toolbar.CurrentToolbarSelection, left, current);
        return false;
    }

    /// <summary>True if nothing is left.</summary>
    private static bool RemoveMember(GScreenViewModel screen, SlotGroup group, TileModel clicked)
    {
        if (SlotGroups.MembersOf(clicked.TryCreateToolbarTile()) is not [var removed])
            return false;
        var left = group.Members.Where(m => !m.IsSameAs(removed)).ToList();
        Log.Write($"Group remove: removed from slot {screen.Toolbar.CurrentToolbarSelection.TileIndex + 1}, {left.Count} member(s) left.");
        if (left.Count == 0)
            return true;
        SlotGroups.Set(screen.Session, screen.Toolbar.CurrentToolbarSelection, left,
            left.Contains(group.Current) ? group.Current : left[0], group.LastBlock);
        return false;
    }
}
