using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.UI.HUD.Toolbar;
using Keen.Game2.Client.UI.HUD.Toolbar.ToolbarTiles;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.ProceduralGeneration;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Groups with a tool or consumable in them. The game has no toolbar tile for such a list, so the list is kept here and
/// in a file of ours in the save (see SaveFile). The slot holds a normal tile of the tool in hand or, while a block is
/// in hand, the game's own tile for a group of blocks, with all the group's blocks. So the game handles block sizes,
/// and the variant scroll is ours only where it goes to or from a tool.
/// Groups of only blocks don't need any of this: the game's own tile holds them.
/// Groups belong to a slot of the local player's toolbar.
/// Called from the UI thread and, by the hooks on the server's toolbar, from the simulation.
/// </summary>
internal static class SlotGroups
{
    private sealed class Entry
    {
        public required List<Member> Members;
        /// <summary>The block that was in hand last, for when the slot holds a tool.</summary>
        public EntityCompositeDefinition? LastBlock;
        /// <summary>Checks in a row that found something else in the slot.</summary>
        public int Misses;
        /// <summary>True once the slot was seen holding the group. A loaded group may wait a while for its toolbar to load.</summary>
        public bool Seen;
        /// <summary>Our own requests the server has yet to carry out.</summary>
        public int Expected;

        /// <summary>True if this toolbar tile can be the slot's tile for this group.</summary>
        public bool Holds(ToolbarTile? tile) => tile switch
        {
            null or EmptyToolbarTile => false,
            BlockToolbarTile blocks => blocks.GetAllBlocks() is { Length: > 0 } all &&
                                       all.All(b => Members.Exists(m => m.Blocks.Contains(b))),
            _ => Members.Exists(m => m.Tile?.IsRepresentedBy(tile) == true),
        };
    }

    /// <summary>One stop of the variant scroll: a tool, or a block in the size in use.</summary>
    private sealed record Step(Member Member, EntityCompositeDefinition? Block);

    /// <summary>A scroll under way that is ours to carry out, and the game's data that is withheld from it meanwhile.</summary>
    private sealed record Scroll(ToolbarScreenViewModel Toolbar, object? Variants, ToolbarTile From, SlotGroup Group, Step To);

    private static readonly object Lock = new();

    /// <summary>Where earlier versions kept the groups of all worlds. Only read, for saves that have no file of ours yet.</summary>
    private static readonly string OldFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "CustomGroups", "tool-groups.json");

    private static readonly Dictionary<ToolbarSelection, Entry> Slots = new();
    private static WeakReference<Session>? _world;
    private static FieldInfo _shownTiles = null!, _variantData = null!;
    private static WeakReference<ToolbarTile>? _steppedFrom;
    private static Step? _steppedTo;
    private static Scroll? _scroll;
    private static bool _setSeen, _swapSeen;
    private static volatile TileList? _tiles;

    private sealed record TileList(WeakReference<Session> World, TileDefinition[] Tiles);

    public static void Declare(Feature f)
    {
        _shownTiles = f.NeedField(typeof(ToolbarScreenViewModel), "_currentToolbarTiles")!;
        _variantData = f.NeedField(typeof(ToolbarScreenViewModel), "_variantData")!;
        f.Prefix(typeof(ToolbarScreenViewModel), "SelectAdjacentVariant", typeof(SlotGroups), nameof(Scrolling));
        f.Postfix(typeof(ToolbarScreenViewModel), "SelectAdjacentVariant", typeof(SlotGroups), nameof(Scrolled));
        f.Postfix(typeof(ToolbarScreenViewModel), "RefreshVariantSegments", typeof(SlotGroups), nameof(DotsRefreshed));
        f.Postfix(typeof(ToolbarTileViewModel), "get_IsGroup", typeof(SlotGroups), nameof(HasMarker));
        f.Postfix(typeof(PlayerToolbarServerSessionComponent), nameof(PlayerToolbarServerSessionComponent.SetTile), typeof(SlotGroups), nameof(TileSet));
        f.Postfix(typeof(PlayerToolbarServerSessionComponent), nameof(PlayerToolbarServerSessionComponent.SwapTiles), typeof(SlotGroups), nameof(TilesSwapped));
        SaveFile.Declare(f);
    }

    /// <summary>The build menu's tool, vanilla tool group or consumable a toolbar tile stands for. Null for blocks and the like.</summary>
    public static TileDefinition? DefinitionOf(ToolbarTile? tile) =>
        tile is null or EmptyToolbarTile or BlockToolbarTile ? null : Array.Find(AllTiles(), t => t.IsRepresentedBy(tile));

    /// <summary>Everything in the build menu except blocks, looked up once per world: asking the game takes long enough to feel.</summary>
    private static TileDefinition[] AllTiles()
    {
        var client = Sessions.Client;
        var known = _tiles;
        if (known != null && known.World.TryGetTarget(out var world) && world == client)
            return known.Tiles;
        using var slow = Slow.Watch("looking up all tools (once per world)");
        var tiles = Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<TileDefinition>()
            .Where(t => t is not BlockGroupDefinition).ToArray();
        if (client != null)
            _tiles = new TileList(new(client), tiles);
        return tiles;
    }

    /// <summary>What a toolbar tile by itself stands for; several members for a block group. Empty if it can't be in a group.</summary>
    public static List<Member> MembersOf(ToolbarTile? tile) =>
        tile is BlockToolbarTile blocks ? Member.Split(blocks.GetAllBlocks()).ToList()
        : DefinitionOf(tile) is { } definition ? [Member.Of(definition)]
        : [];

    /// <summary>What a slot holding this tile has in it: the group kept here, or else what the tile itself stands for.</summary>
    public static SlotGroup? Of(Session client, ToolbarPerPlayerData data, ToolbarSelection slot, ToolbarTile? tile)
    {
        var (members, lastBlock) = Kept(slot, tile);
        bool kept = members != null;
        members ??= MembersOf(tile);
        if (members.Count == 0)
            return null;
        if (tile is not BlockToolbarTile blocks)
            return new SlotGroup(members, members.Find(m => m.Tile?.IsRepresentedBy(tile!) == true)!, lastBlock, kept);
        var inHand = ToolbarSlots.CurrentBlock(client, data, blocks);
        return new SlotGroup(members, members.Find(m => m.Blocks.Contains(inHand))!, inHand, kept);
    }

    /// <summary>A copy of the list kept for a slot holding this tile, or null if there is none.</summary>
    private static (List<Member>? Members, EntityCompositeDefinition? LastBlock) Kept(ToolbarSelection slot, ToolbarTile? tile)
    {
        if (tile is null or EmptyToolbarTile)
            return default;
        lock (Lock)
            return EnterWorld() && Slots.TryGetValue(slot, out var entry) && entry.Holds(tile)
                ? ([.. entry.Members], entry.LastBlock)
                : default;
    }

    /// <summary>True if this slot's group is one the game can't hold by itself.</summary>
    public static bool IsKept(ToolbarSelection slot, ToolbarTile? tile) => Hooks.Mixed.On && Kept(slot, tile).Members != null;

    /// <summary>The group with more members at the end, or null if it has all of them already. New sizes of a block join that block.</summary>
    public static List<Member>? Add(List<Member> group, List<Member> added)
    {
        var result = group.ToList();
        bool changed = false;
        foreach (var member in added)
        {
            if (!member.IsBlock)
            {
                if (result.Exists(member.IsSameAs))
                    continue;
                result.Add(member);
                changed = true;
                continue;
            }
            var missing = member.Blocks.Where(b => !result.Exists(m => m.Blocks.Contains(b))).ToImmutableArray();
            if (missing.Length == 0)
                continue;
            changed = true;
            int same = result.FindIndex(m => m.IsBlock && ToolbarSlots.Kind(m.Blocks[0]) == ToolbarSlots.Kind(missing[0]));
            if (same < 0)
                result.Add(Member.Of(missing));
            else
                result[same] = Member.Of(result[same].Blocks.AddRange(missing));
        }
        return changed ? result : null;
    }

    /// <summary>Puts a group, or a single member, in the slot, with one of its members in hand.</summary>
    /// <param name="lastBlock">The block to have in hand if the member is a block. If it's not in the group: one of its size.</param>
    public static void Set(Session client, ToolbarSelection slot, List<Member> members, Member current, EntityCompositeDefinition? lastBlock)
    {
        bool keep = members.Count > 1 && !members.TrueForAll(m => m.IsBlock);
        var blocks = members.SelectMany(m => m.Blocks).ToList();
        lastBlock = blocks.Count == 0 ? null : ToolbarSlots.PickBlock(client, blocks, lastBlock);
        var tile = current.IsBlock ? ToolbarSlots.TileOf(blocks, lastBlock!) : current.Tile!.TryCreateToolbarTile();
        if (tile == null)
            return;
        lock (Lock)
        {
            if (EnterWorld())
            {
                Slots.TryGetValue(slot, out var old);
                if (keep)
                    Slots[slot] = new Entry { Members = members, LastBlock = lastBlock, Expected = (old?.Expected ?? 0) + 1, Seen = true };
                else
                    Slots.Remove(slot);
            }
            else if (keep)
            {
                Log.Write("Slot groups: no world of our own (joined someone else's game?), so nothing was changed.");
                return;
            }
        }
        ToolbarSlots.SetTile(client, slot, tile);
    }

    /// <summary>Empties the slot, as the game's own right click does.</summary>
    public static void Clear(Session client, ToolbarSelection slot)
    {
        lock (Lock)
            if (EnterWorld())
                Slots.Remove(slot);
        ToolbarSlots.Clear(client, slot);
    }

    /// <summary>Puts a tile of the game's own in the slot, such as one of its block groups.</summary>
    public static void SetPlain(Session client, ToolbarSelection slot, ToolbarTile tile)
    {
        lock (Lock)
            if (EnterWorld())
                Slots.Remove(slot);
        ToolbarSlots.SetTile(client, slot, tile);
    }

    /// <summary>
    /// Forgets groups whose slot got something else in a way the hooks don't see: a toolbar reset, or a save the
    /// game made without the plugin. UI thread, 1 Hz.
    /// </summary>
    public static void Check()
    {
        if (Sessions.Client is not { } client || ToolbarSlots.Data(client) is not { } data)
            return;
        lock (Lock)
        {
            if (!EnterWorld())
                return;
            // An empty toolbar is more likely one that is still loading than one that was cleared.
            if (!data.ToolbarTiles.Any(page => page.Any(t => t is not (null or EmptyToolbarTile))))
                return;
            foreach (var (slot, entry) in Slots.ToList())
            {
                if (slot.ToolbarIndexIndex >= data.ToolbarTiles.Count)
                    continue;
                var tile = ToolbarSlots.TileAt(data, slot);
                if (entry.Holds(tile))
                {
                    entry.Misses = 0;
                    entry.Seen = true;
                }
                else if (++entry.Misses >= (entry.Seen ? 3 : 30))
                    Forget(slot, $"its slot holds something else ({tile?.GetType().Name ?? "nothing"})");
            }
        }
    }

    // ---------------------------------------------------------------- hooks

    /// <summary>
    /// The wheel in the world, before the game handles it. The game goes through the blocks of one size by itself. Where
    /// the next stop is or was a tool it must not, so it is made to find no variants; Scrolled then does the rest.
    /// </summary>
    private static void Scrolling(ToolbarScreenViewModel __instance, float value)
    {
        EndScroll(); // Left over if something went wrong in between.
        if (Sessions.Client is not { } client || Selected(client, __instance) is not var (tile, group))
            return;

        // A fast wheel gets here before the last swap has arrived: go on from where that one is heading.
        var from = _steppedFrom != null && _steppedFrom.TryGetTarget(out var last) && last == tile ? _steppedTo : null;
        var steps = Steps(client, group);
        if (steps.Count == 0)
            return;
        int current = from == null
            ? IndexInHand(steps, group)
            : steps.FindIndex(s => s.Block == from.Block && s.Member.IsSameAs(from.Member));
        bool back = value > 0; // The same direction as for blocks.
        int next = current < 0 ? (back ? steps.Count - 1 : 0) : (current + (back ? steps.Count - 1 : 1)) % steps.Count;
        if (next == current || from == null && group.Current.IsBlock && steps[next].Block != null)
            return;
        _scroll = new Scroll(__instance, _variantData.GetValue(__instance), tile, group, steps[next]);
        _variantData.SetValue(__instance, null);
    }

    /// <summary>The selected slot's tile and group, if that is one of those kept here.</summary>
    private static (ToolbarTile Tile, SlotGroup Group)? Selected(Session client, ToolbarScreenViewModel toolbar)
    {
        // While a world loads the game refreshes the dots before it has made its selection, and reading it then throws.
        if (toolbar.Selection == null || ToolbarSlots.Data(client) is not { } data)
            return null;
        var slot = toolbar.CurrentToolbarSelection;
        // Only the player's own toolbar, not a cockpit's.
        if (slot.ToolbarIndexIndex < 0 || slot.ToolbarIndexIndex >= data.ToolbarTiles.Count ||
            !ReferenceEquals(_shownTiles.GetValue(toolbar), data.ToolbarTiles[slot.ToolbarIndexIndex]))
            return null;
        return ToolbarSlots.TileAt(data, slot) is { } tile && Of(client, data, slot, tile) is { Kept: true } group
            ? (tile, group)
            : null;
    }

    private static int IndexInHand(List<Step> steps, SlotGroup group) =>
        steps.FindIndex(s => group.Current.IsBlock ? s.Block == group.LastBlock : s.Member == group.Current);

    /// <summary>The dots under the selected slot, one per stop of the scroll. The game has just made them for the blocks only.</summary>
    private static void DotsRefreshed(ToolbarScreenViewModel __instance)
    {
        if (Sessions.Client is not { } client || Selected(client, __instance) is not var (tile, group) ||
            __instance.ToolbarTileViewModels.FirstOrDefault(t => t.IsSelected && t.Tile == tile) is not { } shown)
            return;
        if (tile is BlockToolbarTile blocks && ToolbarSlots.Data(client) is { } data && ToolbarSlots.PickedBlock(data, blocks) is { } picked)
            group = group with { LastBlock = picked };
        var steps = Steps(client, group);
        int count = steps.Count > 1 ? steps.Count : 0, current = IndexInHand(steps, group);
        var dots = shown.VariantSegments;
        while (dots.Count > count)
            dots.RemoveAt(dots.Count - 1);
        while (dots.Count < count)
            dots.Add(new VariantSegmentViewModel());
        for (int i = 0; i < count; i++)
            dots[i].IsSelected = i == current;
    }

    /// <summary>The group in its order, with the blocks of the size in use that the player can use, as in the game's own groups.</summary>
    private static List<Step> Steps(Session client, SlotGroup group)
    {
        var steps = new List<Step>();
        var canEquip = ToolbarSlots.CanEquip(client);
        int? size = group.HasBlocks
            ? ToolbarSlots.SizeGroup(ToolbarSlots.PickBlock(client, group.Members.SelectMany(m => m.Blocks).ToList(), group.LastBlock))
            : null;
        foreach (var member in group.Members)
            if (member.IsBlock)
                steps.AddRange(member.Blocks.Where(b => ToolbarSlots.SizeGroup(b) == size && canEquip(b)).Select(b => new Step(member, b)));
            else
                steps.Add(new Step(member, null));
        return steps;
    }

    private static void Scrolled(ToolbarScreenViewModel __instance)
    {
        if (EndScroll() is not { } scroll || scroll.Toolbar != __instance || Sessions.Client is not { } client)
            return;
        using var slow = Slow.Watch("scrolling to the next member");
        _steppedFrom = new(scroll.From);
        _steppedTo = scroll.To;
        Set(client, __instance.CurrentToolbarSelection, scroll.Group.Members, scroll.To.Member, scroll.To.Block ?? scroll.Group.LastBlock);
    }

    /// <summary>Gives the game its data back.</summary>
    private static Scroll? EndScroll()
    {
        var scroll = _scroll;
        _scroll = null;
        if (scroll != null && _variantData.GetValue(scroll.Toolbar) == null)
            _variantData.SetValue(scroll.Toolbar, scroll.Variants);
        return scroll;
    }

    /// <summary>The small "+" on the toolbar slot.</summary>
    private static void HasMarker(ToolbarTileViewModel __instance, ref bool __result)
    {
        if (__result || __instance.Tile is not { } tile || Sessions.Client is not { } client || ToolbarSlots.Data(client) is not { } data)
            return;
        lock (Lock)
        {
            if (!EnterWorld())
                return;
            foreach (var (slot, entry) in Slots)
                if (ReferenceEquals(ToolbarSlots.TileAt(data, slot), tile))
                {
                    __result = entry.Holds(tile);
                    return;
                }
        }
    }

    /// <summary>Server: a slot was set. If that wasn't us, the player put something else there and the group is gone.</summary>
    private static void TileSet(IdentityId identity, ToolbarSelection selection)
    {
        if (!IsLocal(identity))
            return;
        lock (Lock)
        {
            if (!_setSeen)
            {
                _setSeen = true;
                Log.Write("Slot groups: first slot change seen.");
            }
            if (!EnterWorld() || !Slots.TryGetValue(selection, out var entry))
                return;
            if (entry.Expected > 0)
                entry.Expected--;
            else
                Forget(selection, "something else was put in its slot");
        }
    }

    /// <summary>Server: two slots were swapped; their groups move along.</summary>
    private static void TilesSwapped(IdentityId identity, ToolbarSelection from, ToolbarSelection to)
    {
        if (!IsLocal(identity) || from == to)
            return;
        lock (Lock)
        {
            if (!_swapSeen)
            {
                _swapSeen = true;
                Log.Write("Slot groups: first slot swap seen.");
            }
            if (!EnterWorld())
                return;
            Slots.Remove(from, out var moved);
            Slots.Remove(to, out var other);
            if (moved == null && other == null)
                return;
            if (moved != null)
                Slots[to] = moved;
            if (other != null)
                Slots[from] = other;
        }
    }

    private static bool IsLocal(IdentityId identity) =>
        Sessions.Client?.TryGet<ClientPlayersSessionComponent>() is { } players && players.LocalPlayerIdentity.Equals(identity);

    // ---------------------------------------------------------------- storage (all under Lock)

    private static void Forget(ToolbarSelection slot, string why)
    {
        Log.Write($"Slot groups: forgot the group in toolbar {slot.ToolbarIndexIndex + 1}, slot {slot.TileIndex + 1}: {why}.");
        Slots.Remove(slot);
    }

    /// <summary>Takes over the groups of the running world's save when it is a new one. False without a world of our own.</summary>
    private static bool EnterWorld()
    {
        if (Sessions.Server is not { } server)
            return false;
        if (IsEntered(server))
            return true;

        // Read first: if that fails, this world must not count as entered, or the next save would drop its groups.
        var saved = SaveFile.Last is { } loaded && loaded.IsFor(server)
            ? loaded.Groups ?? (loaded.IsTemplate || loaded.Failed ? null : OldGroups(server))
            : null;
        var tiles = AllTiles();
        _world = new(server);
        Slots.Clear();
        foreach (var (key, group) in saved ?? new())
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], out int page) || !int.TryParse(parts[1], out int slot))
                continue;
            var members = (group.Members ?? []).Select(m => Load(m, tiles)).OfType<Member>().ToList();
            if (members.Count > 1)
                Slots[new ToolbarSelection(page, slot)] = new Entry
                {
                    Members = members,
                    LastBlock = group.LastBlock is { } last ? Block(last) : null,
                };
        }
        Log.Write($"Slot groups: {Slots.Count} in this world.");
        return true;
    }

    /// <summary>Null if the game no longer has it.</summary>
    public static Member? Load(SaveFile.Member saved) => Load(saved, AllTiles());

    private static Member? Load(SaveFile.Member saved, TileDefinition[] tiles)
    {
        if (saved.Tile is { } tile)
            return Array.Find(tiles, t => t.Guid == tile) is { } definition ? Member.Of(definition) : null;
        var blocks = (saved.Blocks ?? []).Select(Block).OfType<EntityCompositeDefinition>().Distinct().ToImmutableArray();
        return blocks.Length == 0 ? null : Member.Of(blocks);
    }

    private static EntityCompositeDefinition? Block(Guid id) =>
        Singleton<DefinitionManager>.Instance.TryGetDefinition(id, out var definition) ? definition as EntityCompositeDefinition : null;

    private static bool IsEntered(Session server) => _world != null && _world.TryGetTarget(out var known) && known == server;

    /// <summary>"toolbar:slot" -> group, for the save being written. Null if this world's groups aren't known.</summary>
    public static Dictionary<string, SaveFile.Group>? ToSave(Session server)
    {
        var loaded = SaveFile.Last is { } last && last.IsFor(server) ? last : null;
        lock (Lock)
        {
            if (IsEntered(server))
                return Slots.Count == 0 && loaded is { Failed: true } ? null : Slots.ToDictionary(
                    s => $"{s.Key.ToolbarIndexIndex}:{s.Key.TileIndex}", 
                    s => new SaveFile.Group(s.Value.Members.Select(ToSaved).ToList(), s.Value.LastBlock?.Guid));
        }
        // Saved before anything asked for the groups, such as the autosave right after loading: pass them on.
        return loaded?.Groups;
    }

    /// <summary>A member as ids of the game's definitions, the way our files hold it.</summary>
    public static SaveFile.Member ToSaved(Member m) => m.IsBlock
        ? new(Blocks: m.Blocks.Select(b => b.Guid).ToList())
        : new(Tile: m.Tile!.Guid);

    /// <summary>This world's groups from the file earlier versions used: world seed -> "toolbar:slot" -> tools.</summary>
    private static Dictionary<string, SaveFile.Group>? OldGroups(Session server)
    {
        if (!File.Exists(OldFilePath) || server.TryGet<WorldSeedProviderSessionComponent>() is not { } seeds)
            return null;
        try
        {
            var all = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, List<Guid>>>>(File.ReadAllText(OldFilePath));
            if (all == null || !all.TryGetValue(seeds.GetWorldSeed().ToString(), out var groups))
                return null;
            Log.Write($"Slot groups: took {groups.Count} from the old shared file; they go into the save when the game is saved.");
            return SaveFile.FromToolGroups(groups);
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Write($"Slot groups: the old shared file can't be read and is ignored. {e.Message}");
            return null;
        }
    }
}
