using System.Collections.Immutable;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.VRage.DCS.Definitions;

namespace SE2CustomGroups.Game;

/// <summary>
/// One thing in a group: a tool, vanilla tool group or consumable (Tile), or one named block in its sizes (Blocks).
/// Never changed once made, as lists of them are shared between threads.
/// </summary>
internal sealed class Member
{
    public TileDefinition? Tile { get; private init; }
    public ImmutableArray<EntityCompositeDefinition> Blocks { get; private init; } = [];

    public bool IsBlock => Tile == null;

    public static Member Of(TileDefinition tile) => new() { Tile = tile };

    public static Member Of(ImmutableArray<EntityCompositeDefinition> sizes) => new() { Blocks = sizes };

    /// <summary>The members a plain list of blocks stands for: one per named block.</summary>
    public static IEnumerable<Member> Split(IEnumerable<EntityCompositeDefinition> blocks) =>
        blocks.Distinct().GroupBy(ToolbarSlots.Kind).Select(sizes => Of(sizes.ToImmutableArray()));

    public bool IsSameAs(Member other) => IsBlock ? other.Blocks.Any(Blocks.Contains) : Tile == other.Tile;
}

/// <summary>What a toolbar slot holds.</summary>
/// <param name="Members">In the player's order.</param>
/// <param name="Current">The one in hand.</param>
/// <param name="LastBlock">The block in hand, or the last one that was. It sets the size the blocks are used in.</param>
/// <param name="Kept">The slot itself can't hold all of it, and the plugin keeps the list.</param>
internal sealed record SlotGroup(List<Member> Members, Member Current, EntityCompositeDefinition? LastBlock, bool Kept)
{
    public bool HasBlocks => Members.Exists(m => m.IsBlock);
}
