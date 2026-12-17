using System.Collections.Immutable;
using System.Reflection;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.Game2.Client.UI.TerminalScreen.GScreen.RightPanel;
using Keen.Game2.Simulation.GameSystems.Progression;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.Shared.ViewModels;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Builds the tile models the details pane needs to show a toolbar slot. Always new models, never
/// the centre pane's, so "is the pane showing the slot?" can be answered by comparing references.
///
/// The pane only understands groups of block kinds (a kind = one named block in all its sizes), so a
/// custom group gets temporary definitions here. They are for display only: they aren't registered
/// with the game, and one that reached a toolbar tile would break the save. That is why both models
/// below create their toolbar tiles from plain block lists.
/// </summary>
internal static class SlotTiles
{
    private static MethodBase _setKinds = null!, _setBlocks = null!;
    private static PropertyInfo _groupName = null!, _kindName = null!, _kindDescription = null!;
    private static FieldInfo _modelKinds = null!, _detailFactory = null!, _detailTiles = null!;

    public static void Declare(Feature f)
    {
        _setKinds = f.NeedMethod(typeof(BlockGroupDefinition), "SetBlockKinds")!;
        _setBlocks = f.NeedMethod(typeof(BlockKindDefinition), "SetBlocks")!;
        _groupName = f.NeedProperty(typeof(TileDefinition), "Name")!;
        _kindName = f.NeedProperty(typeof(BlockKindDefinition), "Name")!;
        _kindDescription = f.NeedProperty(typeof(BlockKindDefinition), "Description")!;
        _modelKinds = f.NeedField(typeof(BlockGroupTileModel), "<BlockKinds>k__BackingField")!;
        _detailFactory = f.NeedField(typeof(GScreenViewModel), "_viewModelFactory")!;
        _detailTiles = f.NeedField(typeof(SingleTileDetailViewModel), "<Tiles>k__BackingField")!;
    }

    /// <summary>The tile to show for a slot, or null when the slot has nothing to show.</summary>
    public static TileModel? For(Session client, ToolbarPerPlayerData data, ToolbarTile? tile)
    {
        if (tile is BlockToolbarTile blocks)
            return ForBlocks(client, data, blocks);
        return SlotGroups.DefinitionOf(tile)?.ToTileModel(client);
    }

    /// <summary>
    /// The tiles of a group with both blocks and tools. The details of a block can only list block kinds, so the tools
    /// pose as those; that way the pane works as for any block group, sizes and materials included.
    /// </summary>
    public static BlockGroupTileModel MixedGroup(Session client, SlotGroup group)
    {
        var all = group.Members.SelectMany(m => m.Blocks).ToImmutableArray();
        return new CustomGroupTile(TemporaryGroup(all), all, client, group.Members);
    }

    /// <summary>The details of a tool in a group: the game's details for a tool are a list too, of just that one, and it takes any tile.</summary>
    public static TileDetailViewModel Tool(GScreenViewModel screen, ImmutableArray<TileModel> tiles, TileModel shown)
    {
        var detail = new SingleTileDetailViewModel(shown, (IViewModelFactory)_detailFactory.GetValue(screen)!, false);
        _detailTiles.SetValue(detail, tiles);
        // Clicking another member updates the title; the game never needed to update the description with it.
        detail.PropertyChanged += (_, e) =>
        {
            // The list clears it for a moment whenever its items change. An exception here is swallowed by the UI, but
            // takes about 190 ms.
            if (e.PropertyName == nameof(TileDetailViewModel.CurrentTile) && detail.CurrentTile is { } tile)
                detail.TileInfo = tile.Description.ToString();
        };
        return detail;
    }

    /// <summary>The tile of one block, in the size in use or else another unlocked one. Null if there is none.</summary>
    public static BlockTileModel? BlockTile(BlockKindTileModel kind, EntityCompositeDefinition? inUse)
    {
        if (inUse != null && (kind as CustomKindTile)?.TileLike(inUse) is { } sameSize)
            return sameSize;
        return kind.Blocks.FirstOrDefault(b => b.Unlocked);
    }

    /// <summary>The "+" cell's tile for the list of such a group.</summary>
    public static TileModel PlusAny() => new PlusAnyTile();

    /// <summary>The tile behind the "+" cell. The pane's list only takes block kinds, so it poses as one; GroupDrop gives it its look.</summary>
    public static TileModel Plus(Session client, BlockGroupTileModel group, EntityCompositeDefinition anyBlock) =>
        new PlusTile(Singleton<DefinitionManager>.Instance.GetConfiguration<GScreenConfiguration>(),
            client.Get<ProgressionSessionComponent>(), client.Get<ClientPlayersSessionComponent>(),
            TemporaryKind(null, [anyBlock]), group);

    private static BlockTileModel? ForBlocks(Session client, ToolbarPerPlayerData data, BlockToolbarTile tile)
    {
        var all = tile.GetAllBlocks();
        if (all.Length == 0)
            return null;

        BlockGroupDefinition definition;
        BlockGroupTileModel model;
        if (tile is BlockGroupToolbarTile vanilla)
        {
            definition = vanilla.BlockGroup;
            model = new BlockGroupTileModel(definition, client);
        }
        else
        {
            definition = TemporaryGroup(all);
            model = new CustomGroupTile(definition, all, client);
        }

        // The models list kinds and blocks in definition order, leaving out kinds without blocks.
        var kinds = definition.BlockKinds.Where(k => k.Blocks.Length > 0).ToList();
        var current = ToolbarSlots.CurrentBlock(client, data, tile);
        BlockTileModel? firstUnlocked = null;
        for (int k = 0; k < kinds.Count; k++)
            for (int b = 0; b < kinds[k].Blocks.Length; b++)
            {
                var block = model.BlockKinds[k].Blocks[b];
                if (!block.Unlocked)
                    continue;
                if (kinds[k].Blocks[b] == current)
                    return block;
                firstUnlocked ??= block;
            }
        return firstUnlocked;
    }

    private static BlockGroupDefinition TemporaryGroup(ImmutableArray<EntityCompositeDefinition> blocks)
    {
        var kinds = ImmutableArray.CreateBuilder<BlockKindDefinition>();
        foreach (var group in blocks.GroupBy(ToolbarSlots.Kind))
        {
            var members = group.ToImmutableArray();
            // Only some of the sizes: a copy of the kind that holds just those.
            kinds.Add(group.Key is { } kind && kind.Blocks.All(members.Contains) ? kind : TemporaryKind(group.Key, members));
        }

        var result = new BlockGroupDefinition();
        _groupName.SetValue(result, kinds[0].Name);
        _setKinds.Invoke(result, [kinds.ToImmutable()]);
        return result;
    }

    private static BlockKindDefinition TemporaryKind(BlockKindDefinition? real, ImmutableArray<EntityCompositeDefinition> blocks)
    {
        var result = new BlockKindDefinition();
        _kindName.SetValue(result, real?.Name ?? ToolbarSlots.Name(blocks[0]));
        _kindDescription.SetValue(result, real?.Description ?? ToolbarSlots.Name(blocks[0]));
        _setBlocks.Invoke(result, [blocks]);
        return result;
    }

    private sealed class CustomGroupTile : BlockGroupTileModel
    {
        private readonly ImmutableArray<EntityCompositeDefinition> _blocks;

        /// <param name="members">For a group with tools too: everything in it. Otherwise it's just the blocks.</param>
        public CustomGroupTile(BlockGroupDefinition definition, ImmutableArray<EntityCompositeDefinition> blocks, Session client,
            List<Member>? members = null) : base(definition, client)
        {
            _blocks = blocks;
            var config = Singleton<DefinitionManager>.Instance.GetConfiguration<GScreenConfiguration>();
            var progression = client.Get<ProgressionSessionComponent>();
            var players = client.Get<ClientPlayersSessionComponent>();
            if (members == null)
            {
                _modelKinds.SetValue(this, definition.BlockKinds
                    .Select(k => (BlockKindTileModel)new CustomKindTile(config, progression, players, k, this)).ToImmutableArray());
                return;
            }
            // The pane moves kinds without an unlocked block to the end, so the tools borrow one that is unlocked.
            var borrowed = TemporaryKind(null, [blocks.FirstOrDefault(b => progression.IsBlockUnlocked(b, players.LocalPlayerIdentity)) ?? blocks[0]]);
            _modelKinds.SetValue(this, members.Select(m => m.Tile is { } tool
                ? (BlockKindTileModel)new ToolKindTile(config, progression, players, borrowed, this, tool.ToTileModel(client))
                : new CustomKindTile(config, progression, players, TemporaryGroup(m.Blocks).BlockKinds[0], this)).ToImmutableArray());
        }

        public override ToolbarTile? TryCreateToolbarTile() => ToolbarSlots.TileOf([.. _blocks], _blocks[0]);
    }

    private sealed class CustomKindTile(GScreenConfiguration config, ProgressionSessionComponent progression,
        ClientPlayersSessionComponent players, BlockKindDefinition definition, BlockGroupTileModel group)
        : BlockKindTileModel(config, progression, players, definition, group)
    {
        private readonly ImmutableArray<EntityCompositeDefinition> _blocks = definition.Blocks;

        /// <summary>The unlocked tile of this block, or else of one of its size.</summary>
        public BlockTileModel? TileLike(EntityCompositeDefinition block)
        {
            if (_blocks.IndexOf(block) is >= 0 and var exact && Blocks[exact].Unlocked)
                return Blocks[exact];
            for (int i = 0; i < _blocks.Length; i++)
                if (Blocks[i].Unlocked && ToolbarSlots.SizeGroup(_blocks[i]) == ToolbarSlots.SizeGroup(block))
                    return Blocks[i];
            return null;
        }

        public override ToolbarTile? TryCreateToolbarTile() => ToolbarSlots.TileOf([.. _blocks], _blocks[0]);
    }

    /// <summary>A tool or consumable posing as a block kind.</summary>
    public sealed class ToolKindTile : BlockKindTileModel
    {
        private readonly TileModel _tool;

        public ToolKindTile(GScreenConfiguration config, ProgressionSessionComponent progression,
            ClientPlayersSessionComponent players, BlockKindDefinition borrowed, BlockGroupTileModel group, TileModel tool)
            : base(config, progression, players, borrowed, group)
        {
            _tool = tool;
            Name = tool.Name;
            Description = tool.Description;
            Icon = tool.Icon;
            // Showing another block makes the game give all kinds their block's icon again.
            PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Icon) && !Icon.Equals(tool.Icon))
                    Icon = tool.Icon;
            };
        }

        public override bool IsInteractable => _tool.IsInteractable;
        public override bool HasNewContent => false;
        public override bool MarkTileRead() => false;
        public override void RefreshUnlockState() { }
        public override ToolbarTile? TryCreateToolbarTile() => _tool.TryCreateToolbarTile();
    }

    private sealed class PlusAnyTile : TileModel
    {
        public PlusAnyTile() => Name = "Add to group";
        public override ToolbarTile? TryCreateToolbarTile() => null;
    }

    private sealed class PlusTile : BlockKindTileModel
    {
        public PlusTile(GScreenConfiguration config, ProgressionSessionComponent progression,
            ClientPlayersSessionComponent players, BlockKindDefinition definition, BlockGroupTileModel group)
            : base(config, progression, players, definition, group)
        {
            Name = "Add to group";
        }

        public override bool IsInteractable => true;
        public override bool HasNewContent => false;
        public override ToolbarTile? TryCreateToolbarTile() => null;
    }
}
