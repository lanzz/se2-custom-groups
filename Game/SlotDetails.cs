using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.HUD.Toolbar;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.Game2.Client.UI.TerminalScreen.GScreen.CentralPanel;
using Keen.Game2.Client.UI.TerminalScreen.GScreen.RightPanel;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: clicking a toolbar slot shows its block, group or tool in the right pane, the way
/// clicking a tile in the centre pane does. All of this runs on the UI thread.
/// </summary>
internal static class SlotDetails
{
    private static readonly WeakReference<GScreenViewModel?> Screen = new(null);
    private static readonly WeakReference<GScreen?> View = new(null);
    private static TileDetailViewModel? _detail;
    private static BlockGroupTileModel? _group;
    /// <summary>The slot's group if that has both blocks and tools; _group then has tiles for all of it.</summary>
    private static SlotGroup? _mixed;
    private static ToolbarSelection _slot;
    private static bool _logged;

    public static void Declare(Feature f)
    {
        SlotTiles.Declare(f);
        f.Postfix(typeof(GScreen), "OnToolbarTilePointerPressed", typeof(SlotDetails), nameof(SlotPressed));
        f.Postfix(typeof(ToolbarScreenViewModel), "SelectTile", typeof(SlotDetails), nameof(SlotSelected));
    }

    /// <summary>Lets go of the closed world's view models. Engine thread, 1 Hz.</summary>
    public static void Tick()
    {
        if (Sessions.Client != null || _detail == null && _group == null)
            return;
        Screen.SetTarget(null);
        _detail = null;
        _group = null;
        _mixed = null;
    }

    /// <summary>True while the right pane's own content (not a hover preview) is the selected slot.</summary>
    private static bool ShowsSlot(GScreenViewModel screen)
    {
        var shown = screen.LastSelectedTileDetail;
        // Picking another size or member in the pane makes a new detail for the same group.
        return shown == _detail || _group != null && _group == shown switch
        {
            BlockTileDetailViewModel block => block.TileGroup[0].BlockGroupTile,
            SingleTileDetailViewModel tool => (tool.Tile as BlockKindTileModel)?.BlockGroupTile,
            _ => null,
        };
    }

    /// <summary>True if the tile is one of those the pane lists for the selected slot.</summary>
    public static bool IsSlotItem(GScreenViewModel screen, TileModel tile) =>
        ShowsSlot(screen) && (screen.LastSelectedTileDetail is SingleTileDetailViewModel single
            ? single.Tiles.Contains(tile)
            : tile is BlockKindTileModel kind && _group != null && kind.BlockGroupTile == _group);

    /// <summary>The pane drags its selected block as one size, but the slot's blocks stand for all of theirs.</summary>
    public static TileModel Whole(TileModel dragged) =>
        dragged is BlockTileModel block && _group != null && block.BlockKindTile.BlockGroupTile == _group ? block.BlockKindTile : dragged;

    /// <summary>Index of the selected slot if this content of the pane is that slot's details, otherwise null.</summary>
    public static int? ShownSlot(object? content) =>
        content != null && Screen.TryGetTarget(out var screen) && screen != null &&
        screen.LastSelectedTileDetail == content && ShowsSlot(screen)
            ? screen.Toolbar.Selection.SelectedIndex
            : null;

    private static void SlotPressed(GScreen __instance, ToolbarTileEventArgs e)
    {
        if (__instance.DataContext is not GScreenViewModel screen || e.PointerArgs is not PointerPressedEventArgs)
            return;
        SetScreen(__instance);
        // A right click clears the slot; SlotSelected refreshes the pane once that has happened.
        if (e.PointerArgs.GetCurrentPoint(__instance).Properties.IsRightButtonPressed)
            return;

        Show(screen);
    }

    /// <summary>The slot's content changed, or another toolbar page was picked: follow it if it is on show.</summary>
    private static void SlotSelected(ToolbarScreenViewModel __instance)
    {
        // The game keeps the closed menu and its toolbar alive; it starts with an empty pane when opened again.
        if (Screen.TryGetTarget(out var screen) && screen?.Toolbar == __instance && ShowsSlot(screen) &&
            View.TryGetTarget(out var view) && view != null && TopLevel.GetTopLevel(view) != null && view.IsEffectivelyVisible)
            Show(screen);
    }

    public static void SetScreen(GScreen view) => View.SetTarget(view);

    /// <summary>A tile is being dragged: switch the pane to the selected slot, whatever it was showing.</summary>
    public static void DragBegan(TileModel dragged, Task drag)
    {
        if (!View.TryGetTarget(out var view) || view?.DataContext is not GScreenViewModel screen)
            return;
        using var slow = Slow.Watch("preparing the pane for a drag");
        ClearCentreSelection();
        // Already there: don't rebuild it, the drag may have started on one of its tiles.
        if (_detail != null && ShowsSlot(screen))
            screen.LastHoveredTileDetail = null;
        else
            Show(screen);
        Hooks.Drop.Run(() => GroupDrop.DragBegan(view, screen, dragged, drag));
        Hooks.Reorder.Run(() => GroupReorder.DragBegan(view, screen, dragged, drag));
    }

    private static void Show(GScreenViewModel screen)
    {
        using var slow = Slow.Watch("showing the slot's details");
        ClearCentreSelection();
        var data = ToolbarSlots.Data(screen.Session);
        var tile = screen.Toolbar.Selection.SelectedItem?.Tile;
        var slot = screen.Toolbar.CurrentToolbarSelection;
        if (_detail != null && slot == _slot && ShowsSlot(screen))
            KeepScroll();
        _slot = slot;
        slow.Mark("clear");
        var group = data == null || !Hooks.Mixed.On ? null
            : SlotGroups.Of(screen.Session, data, slot, tile);
        bool kept = group is { Kept: true };
        var model = data == null || kept ? null : SlotTiles.For(screen.Session, data, tile);
        slow.Mark("model");

        screen.LastHoveredTileDetail = null;
        _group = (model as BlockTileModel)?.BlockKindTile.BlockGroupTile;
        _mixed = null;
        if (kept && group!.HasBlocks)
        {
            _mixed = group;
            _group = SlotTiles.MixedGroup(screen.Session, group);
            ShowMember(screen, _group.BlockKinds[group.Members.IndexOf(group.Current)]);
        }
        else if (kept)
        {
            var tiles = group!.Members.Select(m => m.Tile!.ToTileModel(screen.Session)).ToImmutableArray();
            screen.LastSelectedTileDetail = SlotTiles.Tool(screen, tiles, tiles[group.Members.IndexOf(group.Current)]);
        }
        else if (model == null)
            screen.LastSelectedTileDetail = null;
        else
            screen.OnPressed(model);

        // The list may have cleared the current one while it was being filled.
        if (screen.LastSelectedTileDetail is SingleTileDetailViewModel { CurrentTile: null } single)
            single.CurrentTile = single.Tile;
        slow.Mark("pane");
        Screen.SetTarget(screen);
        _detail = screen.LastSelectedTileDetail;
        if (View.TryGetTarget(out var view) && view?.DataContext == screen)
            Hooks.Heading.Run(() => SlotHeading.Update(view, screen));
        if (!_logged)
        {
            _logged = true;
            Log.Write($"Slot details: first shown for {tile?.GetType().Name ?? "no tile"} -> {_detail?.GetType().Name ?? "empty pane"}.");
        }
    }

    /// <summary>
    /// One of the pane's members was clicked. The game then only changes the title. For a group with blocks and tools that
    /// isn't enough, as the two have different details.
    /// </summary>
    public static void MemberClicked(GScreenViewModel screen, TileModel clicked)
    {
        if (_mixed == null || clicked is not BlockKindTileModel kind || !IsSlotItem(screen, clicked) ||
            clicked is SlotTiles.ToolKindTile && screen.LastSelectedTileDetail is SingleTileDetailViewModel)
            return;
        using var slow = Slow.Watch("showing another member");
        KeepScroll();
        ShowMember(screen, kind);
    }

    /// <summary>The pane's list is about to be filled again, for the same slot.</summary>
    private static void KeepScroll()
    {
        if (View.TryGetTarget(out var view) && view != null)
            Hooks.List.Run(() => PaneList.KeepScroll(view));
    }

    private static void ShowMember(GScreenViewModel screen, BlockKindTileModel kind)
    {
        if (kind is not SlotTiles.ToolKindTile && SlotTiles.BlockTile(kind, _mixed!.LastBlock) is { } block)
            screen.OnPressed(block);
        else
            screen.LastSelectedTileDetail = SlotTiles.Tool(screen, _group!.BlockKinds.CastArray<TileModel>(), kind);
    }

    /// <summary>Without this, clicking the still-selected centre tile again would do nothing.</summary>
    private static void ClearCentreSelection()
    {
        if (View.TryGetTarget(out var view))
            view?.GetVisualDescendants().OfType<TilesPanel>().FirstOrDefault()?
                .GetVisualDescendants().OfType<ListBox>().FirstOrDefault()?
                .SetCurrentValue(SelectingItemsControl.SelectedItemProperty, null);
    }
}
