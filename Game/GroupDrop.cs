using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.Game2.Client.UI.TerminalScreen.GScreen.RightPanel;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.VRage.DCS.Definitions;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: while a block or group is dragged, the selected slot's block list in the right pane
/// gets a "+" cell at the end. Dropping there adds the dragged blocks to the slot's group; a single
/// block or a vanilla group in the slot becomes a custom group first. Tools and consumables work the same and mix
/// with blocks, except that a vanilla tool group counts as one tool. All of this runs on the UI thread.
/// </summary>
internal static class GroupDrop
{
    private static Offer? _offer;

    // No hooks of its own: DragDetails reports the drags.
    public static void Declare(Feature f) { }

    /// <summary>One drag's "+" cell.</summary>
    private sealed class Offer
    {
        public required TileDetailViewModel Detail;
        public required IEnumerable<TileModel> Tiles;
        public required TileModel Plus;
        public required TileModel? Selected;
        public required Action Accept;
        public ListBox? List;
        public IEnumerable? Original;
        public IEnumerable? WithPlus;
        /// <summary>How far the list was scrolled before it went to the "+".</summary>
        public double Scrolled;
    }

    /// <summary>The pane shows the selected slot and a drag is under way: offer the "+" if there is something to add.</summary>
    public static void DragBegan(GScreen view, GScreenViewModel screen, TileModel dragged, Task drag)
    {
        Withdraw();
        if (drag.IsCompleted || (OfferBlocks(screen, dragged) ?? OfferAny(screen, dragged)) is not { } offer)
            return;
        _offer = offer;
        _ = EndWithDragAsync(drag, offer);
        // The pane may have just switched to the slot; its list exists after the next layout.
        Later(() => ShowPlus(view, offer, triesLeft: 5));
    }

    /// <summary>
    /// Blocks for a slot with only blocks: the game's own tile holds those, so this works without the other groups' hooks.
    /// </summary>
    private static Offer? OfferBlocks(GScreenViewModel screen, TileModel dragged)
    {
        if (screen.LastSelectedTileDetail is not BlockTileDetailViewModel detail ||
            screen.Toolbar.Selection.SelectedItem?.Tile is not BlockToolbarTile target ||
            SlotGroups.IsKept(screen.Toolbar.CurrentToolbarSelection, target) ||
            ToolbarSlots.Data(screen.Session) is not { } data || BlocksOf(dragged) is not { } blocks)
            return null;
        var own = target.GetAllBlocks();
        var added = blocks.Where(b => !own.Contains(b)).Distinct().ToList();
        if (own.Length == 0 || added.Count == 0)
            return null;

        var slot = screen.Toolbar.CurrentToolbarSelection;
        var current = ToolbarSlots.CurrentBlock(screen.Session, data, target);
        return new Offer
        {
            Detail = detail,
            Tiles = detail.TileGroup,
            Plus = SlotTiles.Plus(screen.Session, detail.TileGroup[0].BlockGroupTile, own[0]),
            Selected = detail.SelectedSubTile,
            Accept = () =>
            {
                Log.Write($"Group drop: {added.Count} blocks added to slot {slot.TileIndex + 1}, now {own.Length + added.Count}.");
                ToolbarSlots.SetBlocks(screen.Session, slot, [.. own, .. added], current);
            },
        };
    }

    /// <summary>Anything else: the dragged tile, the slot, or both have tools or consumables.</summary>
    private static Offer? OfferAny(GScreenViewModel screen, TileModel dragged)
    {
        var slot = screen.Toolbar.CurrentToolbarSelection;
        if (!Hooks.Mixed.On || ToolbarSlots.Data(screen.Session) is not { } data ||
            SlotGroups.Of(screen.Session, data, slot, screen.Toolbar.Selection.SelectedItem?.Tile) is not { } group ||
            SlotGroups.Add(group.Members, SlotGroups.MembersOf(ToolbarTileOf(dragged))) is not { } members)
            return null;

        Action accept = () =>
        {
            Log.Write($"Group drop: added to slot {slot.TileIndex + 1}, now {members.Count} member(s).");
            SlotGroups.Set(screen.Session, slot, members, members.Find(group.Current.IsSameAs)!, group.LastBlock);
        };
        return screen.LastSelectedTileDetail switch
        {
            SingleTileDetailViewModel detail => new Offer
            {
                Detail = detail,
                Tiles = detail.Tiles,
                Plus = SlotTiles.PlusAny(),
                Selected = detail.SelectedTile,
                Accept = accept,
            },
            BlockTileDetailViewModel detail when group.LastBlock != null => new Offer
            {
                Detail = detail,
                Tiles = detail.TileGroup,
                Plus = SlotTiles.Plus(screen.Session, detail.TileGroup[0].BlockGroupTile, group.LastBlock),
                Selected = detail.SelectedSubTile,
                Accept = accept,
            },
            _ => null,
        };
    }

    /// <summary>The toolbar tile for a tile of the build menu.</summary>
    private static ToolbarTile? ToolbarTileOf(TileModel tile) =>
        // The pane drags its selected block as a single size, but a block joins a group in all its sizes.
        (tile is BlockTileModel block ? block.BlockKindTile : tile).TryCreateToolbarTile();

    /// <summary>The blocks a dragged tile stands for, or null for tools and the like.</summary>
    public static IEnumerable<EntityCompositeDefinition>? BlocksOf(TileModel dragged) =>
        (ToolbarTileOf(dragged) as BlockToolbarTile)?.GetAllBlocks();

    /// <summary>The pane's list of the group's members. (For blocks it has another one, the sizes.)</summary>
    public static ListBox? MemberList(GScreen view, TileDetailViewModel detail) =>
        view.GetVisualDescendants().OfType<UserControl>()
            .FirstOrDefault(d => d is BlockTileDetail or SingleTileDetail && d.DataContext == detail)?
            .GetVisualDescendants().OfType<ListBox>()
            .FirstOrDefault(l => l.ItemsSource?.OfType<TileModel>().Any() == true);

    private static void ShowPlus(GScreen view, Offer offer, int triesLeft)
    {
        if (_offer != offer)
            return;
        if (MemberList(view, offer.Detail) is not { } list)
        {
            if (triesLeft > 0)
                Later(() => ShowPlus(view, offer, triesLeft - 1));
            else
                Log.Write("Group drop: the slot's block list was not found, so no + cell.");
            return;
        }

        using var slow = Slow.Watch("showing the + cell");
        offer.List = list;
        offer.Original = list.ItemsSource;
        offer.Scrolled = PaneList.Offset(list);
        offer.WithPlus = new List<TileModel>([.. offer.Tiles, offer.Plus]);
        SetItems(offer, offer.WithPlus);
        slow.Mark("items");
        // Create the cell right away, so it is never drawn with a block's picture.
        list.UpdateLayout();
        slow.Mark("layout");
        MakeDropTarget(offer, triesLeft: 5);
    }

    private static void MakeDropTarget(Offer offer, int triesLeft)
    {
        if (_offer != offer || offer.List == null)
            return;
        if (offer.List.ContainerFromItem(offer.Plus) is not { } cell || !cell.GetVisualDescendants().Any())
        {
            if (triesLeft > 0)
                Later(() => MakeDropTarget(offer, triesLeft - 1));
            else
                Log.Write("Group drop: the + cell was not created.");
            return;
        }

        ShowAsEmptyGroup(cell);
        Hooks.List.Run(() => PaneList.ScrollTo(() => _offer == offer ? offer.List : null, double.MaxValue));
        // A drop only counts on the exact element under the pointer, so every layer must allow it.
        foreach (var layer in cell.GetSelfAndVisualDescendants().OfType<Interactive>())
            DragDrop.SetAllowDrop(layer, true);
        cell.Opacity = 0.6;
        cell.AddHandler(DragDrop.DragEnterEvent, (_, _) => cell.Opacity = 1);
        cell.AddHandler(DragDrop.DragLeaveEvent, (_, _) => cell.Opacity = 0.6);
        cell.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            e.Handled = true;
            Hooks.Drop.Run(() => Dropped(offer));
        });
    }

    /// <summary>No picture, just the small corner "+" that every tile has and the game shows on groups.</summary>
    private static void ShowAsEmptyGroup(Control cell)
    {
        foreach (var picture in cell.GetVisualDescendants().OfType<Image>())
            picture.IsVisible = false;
        var marker = cell.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "+");
        if (marker == null)
        {
            Log.Write("Group drop: the tile has no group marker, so the + cell is empty.");
            return;
        }
        marker.IsVisible = true;
        // Its size is meant for the centre pane's larger tiles; this is the toolbar's, where tiles are about this size.
        marker.FontSize = cell.TryFindResource("Text-Size-Medium", out var size) && size is double points ? points : 24;
        marker.Margin = new Thickness(0, -4, 4, -8);
        // Without a picture only the marker would catch the pointer; a transparent background catches it everywhere.
        if (marker.GetVisualParent() is Panel panel)
            panel.Background = Brushes.Transparent;
    }

    private static void Dropped(Offer offer)
    {
        if (_offer != offer)
            return;
        using var slow = Slow.Watch("adding the dropped tile");
        // Replacing the tile reselects the slot, which refreshes the pane. The "+" goes when the drag ends:
        // removing it here would rebuild the list in the middle of its own drop event.
        offer.Accept();
    }

    private static async Task EndWithDragAsync(Task drag, Offer offer)
    {
        try { await drag.ConfigureAwait(false); }
        catch { /* a failed drag still has to lose its + cell */ }
        Later(() =>
        {
            if (_offer == offer)
                Withdraw();
        });
    }

    /// <summary>Removes the "+" cell.</summary>
    private static void Withdraw()
    {
        var offer = _offer;
        _offer = null;
        // If the pane has moved on, the list already shows something else.
        if (offer?.List != null && ReferenceEquals(offer.List.ItemsSource, offer.WithPlus))
        {
            SetItems(offer, offer.Original);
            Hooks.List.Run(() => PaneList.ScrollTo(() => offer.List, offer.Scrolled));
        }
    }

    private static void SetItems(Offer offer, IEnumerable? items)
    {
        offer.List!.SetCurrentValue(ItemsControl.ItemsSourceProperty, items);
        // New items drop the selection.
        offer.List.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, offer.Selected);
    }

    private static void Later(Action action) =>
        Dispatcher.UIThread.Post(() => Hooks.Drop.Run(action), DispatcherPriority.Loaded);
}
