using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.GameSystems.Progression;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Sessions;

namespace SE2CustomGroups.Game;

/// <summary>Reads the local player's toolbar and replaces slots through the game's own server request.</summary>
internal static class ToolbarSlots
{
    /// <summary>Null while a world is still loading: the client has no player data yet and the game's getter throws.</summary>
    public static ToolbarPerPlayerData? Data(Session client)
    {
        var all = client.Get<IPerPlayerData>();
        var player = client.Get<ClientPlayersSessionComponent>().LocalPlayerIdentity;
        return all is IPerPlayerDataClient { IsReplicated: false } || !all.GetIdentityIds().Contains(player)
            ? null
            : all.GetPerPlayerData<ToolbarPerPlayerData>(player);
    }

    public static ToolbarTile? TileAt(ToolbarPerPlayerData data, ToolbarSelection slot)
    {
        if (slot.ToolbarIndexIndex < 0 || slot.ToolbarIndexIndex >= data.ToolbarTiles.Count)
            return null;
        var bar = data.ToolbarTiles[slot.ToolbarIndexIndex];
        return slot.TileIndex >= 0 && slot.TileIndex < bar.Count ? bar[slot.TileIndex] : null;
    }

    /// <summary>
    /// Puts blocks in the slot, as a custom group if there is more than one. Always a new tile: the game caches a tile's blocks by size
    /// the first time they are read, so editing a list in place would not show up.
    /// </summary>
    public static void SetBlocks(Session client, ToolbarSelection slot, List<EntityCompositeDefinition> blocks,
        EntityCompositeDefinition selected)
    {
        SetTile(client, slot, TileOf(blocks, selected));
    }

    public static void SetTile(Session client, ToolbarSelection slot, ToolbarTile tile)
    {
        var released = client.Get<IObservableReplication>().Release(tile);
        PlayerToolbarServerSessionComponent.RequestSetTile(client, slot, released).SkipWait();
    }

    /// <summary>Empties a slot through the same request the game's right click uses.</summary>
    public static void Clear(Session client, ToolbarSelection slot)
    {
        var none = client.Get<IObservableReplication>().Release<ToolbarTile>(null);
        PlayerToolbarServerSessionComponent.RequestSetTile(client, slot, none).SkipWait();
    }

    /// <summary>
    /// A toolbar tile holding these blocks. One block in all its sizes is no group: that gets the game's own
    /// tile, which has no group marker.
    /// </summary>
    public static ToolbarTile TileOf(List<EntityCompositeDefinition> blocks, EntityCompositeDefinition selected) =>
        Kind(blocks[0]) is { } kind && blocks.ToHashSet().SetEquals(kind.Blocks)
            ? new BlockKindToolbarTile { BlockKind = kind, Icon = Definition(selected).UIData.Icon, LastSelectedBlock = selected }
            : ListTile(blocks, selected);

    private static BlockListToolbarTile ListTile(List<EntityCompositeDefinition> blocks, EntityCompositeDefinition selected) => new()
    {
        Blocks = blocks,
        Icon = Definition(selected).UIData.Icon,
        LastSelectedBlock = selected,
    };

    /// <summary>
    /// A tile of one of the game's block groups, made the way the build menu makes it (the group's definition makes none
    /// itself): with the icon of its first block. Null if the group has no blocks.
    /// </summary>
    public static BlockGroupToolbarTile? GroupTile(BlockGroupDefinition? group) =>
        group?.BlockKinds.FirstOrDefault(k => k.Blocks.Length > 0) is { } kind
            ? new BlockGroupToolbarTile { BlockGroup = group, Icon = Definition(kind.Blocks[0]).UIData.Icon }
            : null;

    /// <summary>The named block this one is a size of.</summary>
    public static BlockKindDefinition? Kind(EntityCompositeDefinition block) => Definition(block).BlockKind;

    public static LocKey Name(EntityCompositeDefinition block) => Definition(block).UIData.Name;

    /// <summary>
    /// The block the player is using in the selected slot. A new group must remember it: without a
    /// remembered block the game equips its default size (medium, 1 m up to 2.5 m), which can be a
    /// different block than the one the slot shows.
    /// </summary>
    public static EntityCompositeDefinition CurrentBlock(Session client, ToolbarPerPlayerData data, BlockToolbarTile tile)
    {
        var own = tile.GetAllBlocks();
        if (tile.LastSelectedBlock is { } remembered && own.Contains(remembered))
            return remembered;
        return PickedBlock(data, tile) ?? own[0];
    }

    /// <summary>
    /// The block the player's size and variant point to, for the selected slot. While those change they are ahead of what
    /// the tile remembers.
    /// </summary>
    public static EntityCompositeDefinition? PickedBlock(ToolbarPerPlayerData data, BlockToolbarTile tile)
    {
        var sizes = Singleton<DefinitionManager>.Instance.GetPostProcessor<SizeGroupDefinitionPostProcessor>();
        return tile.TryResolveCurrent(sizes, data.Selection, out _, out var sameSize, out int variant) &&
               variant >= 0 && variant < sameSize.Count
            ? sameSize[variant]
            : null;
    }

    /// <summary>Tells which blocks the local player may use: unlocked, and in survival not the creative-only ones.</summary>
    public static Func<EntityCompositeDefinition, bool> CanEquip(Session client)
    {
        var progression = client.Get<ProgressionSessionComponent>();
        var players = client.Get<ClientPlayersSessionComponent>();
        bool isCreative = client.Get<IGameMode>().IsCreative(players.LocalPlayerIdentity);
        return block => BlockEquipHelper.CanEquip(block, progression, players, isCreative);
    }

    /// <summary>
    /// The block to put in hand: the last used one, otherwise one of its size, otherwise about the size the game starts
    /// with (up to 2.5 m).
    /// </summary>
    public static EntityCompositeDefinition PickBlock(Session client, List<EntityCompositeDefinition> blocks, EntityCompositeDefinition? last)
    {
        var usable = blocks.Where(CanEquip(client)).DefaultIfEmpty(blocks[0]).ToList();
        if (last != null && (usable.Contains(last) ? last : usable.Find(b => SizeGroup(b) == SizeGroup(last))) is { } pick)
            return pick;
        return usable.Where(b => BlockSize(b) <= 2.5f).MaxBy(BlockSize) ?? usable.MinBy(BlockSize)!;
    }

    /// <summary>The game's key for blocks it treats as the same size.</summary>
    public static int SizeGroup(EntityCompositeDefinition block) =>
        Singleton<DefinitionManager>.Instance.GetPostProcessor<SizeGroupDefinitionPostProcessor>().GetSizeGroup(block);

    /// <summary>Block size in metres.</summary>
    public static float BlockSize(EntityCompositeDefinition block) => Definition(block).DisplaySize;

    private static CubeBlockDefinition Definition(EntityCompositeDefinition block) =>
        block.Definition<CubeBlockComponent, CubeBlockDefinition>();
}
