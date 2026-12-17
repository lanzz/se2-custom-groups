using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.Game2.Client.UI.TerminalScreen.GScreen.RightPanel;
using Keen.VRage.UI.Shared;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: dragging a tile keeps the right pane on the selected toolbar slot, so the slot's
/// group can become a drop target. The game shows a centre tile as soon as the button goes down; here
/// that waits for the release, and a drag in between cancels it. All of this runs on the UI thread.
/// </summary>
internal static class DragDetails
{
    private static bool _pressing, _hasPicked, _logged;
    private static TileDetailViewModel? _shownBefore, _hoverBefore, _picked;
    private static Task? _drag;

    public static void Declare(Feature f)
    {
        f.Postfix(typeof(GScreen), "OnLoaded", typeof(DragDetails), nameof(ScreenLoaded));
        f.Postfix(typeof(GScreen), "TileSelected", typeof(DragDetails), nameof(TileSelected));
        f.Prefix(typeof(GScreen), "TilePointerEntered", typeof(DragDetails), nameof(TileHovering));
        f.Postfix(typeof(DragDrop), nameof(DragDrop.DoDragDrop), typeof(DragDetails), nameof(DragStarted));
    }

    private static void ScreenLoaded(GScreen __instance)
    {
        SlotDetails.SetScreen(__instance);
        Hooks.List.Run(PaneList.Watch);
        // Tunnel: before the tile list selects the tile, which happens inside the same press.
        __instance.RemoveHandler(InputElement.PointerPressedEvent, Pressed);
        __instance.RemoveHandler(InputElement.PointerReleasedEvent, Released);
        __instance.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        __instance.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private static void Pressed(object? sender, PointerPressedEventArgs e) => Hooks.Drag.Run(() =>
    {
        Forget();
        if ((sender as GScreen)?.DataContext is not GScreenViewModel screen)
            return;
        if (e.GetCurrentPoint(null).Properties.IsRightButtonPressed && _drag is not { IsCompleted: false })
        {
            Hooks.Remove.Run(() => GroupRemove.RightClicked(screen, e));
            if (e.Handled)
                return;
        }
        // Picking a size makes a new pane.
        if ((e.Source as StyledElement)?.DataContext is BlockSizeModel && sender is GScreen view)
            Hooks.List.Run(() => PaneList.KeepScroll(view));
        _pressing = true;
        _shownBefore = screen.LastSelectedTileDetail;
        _hoverBefore = screen.LastHoveredTileDetail;
    });

    /// <summary>The game has just put the pressed centre tile in the pane: hold it back until the release.</summary>
    private static void TileSelected(GScreen __instance)
    {
        if (!_pressing || __instance.DataContext is not GScreenViewModel screen)
            return;
        _picked = screen.LastSelectedTileDetail;
        _hasPicked = true;
        screen.LastSelectedTileDetail = _shownBefore;
        screen.LastHoveredTileDetail = _hoverBefore;
    }

    private static void Released(object? sender, PointerReleasedEventArgs e) => Hooks.Drag.Run(() =>
    {
        if ((sender as GScreen)?.DataContext is GScreenViewModel screen)
        {
            if (_hasPicked)
            {
                screen.LastHoveredTileDetail = null;
                screen.LastSelectedTileDetail = _picked;
            }
            else if (_pressing && e.InitialPressMouseButton == MouseButton.Left &&
                     (e.Source as StyledElement)?.DataContext is TileModel clicked)
                // After this event: the tile itself has yet to see the release, or the game goes on as if the button was held.
                Dispatcher.UIThread.Post(() => Hooks.Drag.Run(() => SlotDetails.MemberClicked(screen, clicked)));
        }
        Forget();
    });

    private static void DragStarted(IDataObject data, Task<DragDropEffects> __result)
    {
        if (data is not VRageDataObject dragged || __result == null)
            return;
        var tile = dragged.Contains("TileModel") ? dragged.GetInternal("TileModel") as TileModel : null;
        if (tile == null && !dragged.Contains("ToolbarTileViewModel"))
            return;

        if (tile != null)
        {
            tile = SlotDetails.Whole(tile);
            dragged.SetInternal("TileModel", tile);
        }
        Forget();
        _drag = __result;
        if (!_logged)
        {
            _logged = true;
            Log.Write("Drag details: first drag seen.");
        }
        // After the current pointer event: the dragged tile may sit in the pane that is about to change.
        if (tile != null)
            Dispatcher.UIThread.Post(() => Hooks.Drag.Run(() => SlotDetails.DragBegan(tile, __result)));
    }

    /// <summary>
    /// The game shows no preview for an information tile, so during a drag every hovered tile poses as one.
    /// Undoing the preview afterwards is too late: the pane has been rebuilt by then, without its "+".
    /// </summary>
    private static void TileHovering(ref object? sender)
    {
        if (_drag is { IsCompleted: false })
            sender = new Border { DataContext = new TooltipTileModel("", "", default) };
    }

    /// <summary>Drops the state of the last press.</summary>
    private static void Forget()
    {
        _pressing = _hasPicked = false;
        _shownBefore = _hoverBefore = _picked = null;
    }
}
