using System.Text.Json;
using System.Text.Json.Serialization;
using Keen.Game2.Simulation.GameSystems.Toolbars;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using Keen.VRage.Core.Game.Systems;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Saved toolbars: every page of the local player's toolbar, slot by slot, in one file shared by all worlds. A slot holds
/// ids of the game's definitions, the same way the groups in a save do, so a preset made in one world loads in any other
/// that has the same blocks and tools. UI thread.
/// </summary>
internal static class Presets
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "CustomGroups", "toolbar-presets.json");

    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    /// <summary>
    /// One slot that isn't empty (an empty one is null). BlockGroup: one of the game's own block groups, kept as such.
    /// Other: something a preset can't hold, such as a block group of a grid; loading leaves such a slot as it is.
    /// What was in hand isn't kept: a loaded slot is as if its things had just been put there.
    /// </summary>
    public sealed record Slot(List<SaveFile.Member>? Members = null, bool Other = false, Guid? BlockGroup = null);

    public sealed record Preset(string Name, List<List<Slot?>> Pages);

    private sealed record Content(List<Preset>? Presets);

    /// <summary>What loading a preset did.</summary>
    /// <param name="Changed">Slots that got something else.</param>
    /// <param name="Missing">Slots that lost some or all of their content: this world doesn't have it.</param>
    public sealed record Result(int Changed, int Missing);

    /// <summary>All presets, read from the file each time, so one saved in another world shows up. Null if the file can't be read.</summary>
    public static List<Preset>? All()
    {
        try
        {
            if (!File.Exists(FilePath))
                return [];
            var content = JsonSerializer.Deserialize<Content>(File.ReadAllText(FilePath));
            return (content?.Presets ?? []).Where(p => !string.IsNullOrWhiteSpace(p.Name) && p.Pages != null).ToList();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"Presets: '{FilePath}' can't be read, so presets can't be used or changed until it is fixed or removed. {e.Message}");
            return null;
        }
    }

    /// <summary>Replaces the file. Written next to it first, so a failed write can't damage the old one.</summary>
    public static bool Write(List<Preset> presets)
    {
        string temp = FilePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(new Content(presets), Format));
            File.Move(temp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Presets: '{FilePath}' couldn't be written. {e.Message}");
            return false;
        }
    }

    public static bool IsNamed(Preset preset, string name) => string.Equals(preset.Name.Trim(), name.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>The player's whole toolbar, all pages.</summary>
    public static List<List<Slot?>> Capture(Session client, ToolbarPerPlayerData data)
    {
        var pages = new List<List<Slot?>>();
        for (int page = 0; page < data.ToolbarTiles.Count; page++)
        {
            var tiles = data.ToolbarTiles[page];
            var slots = new List<Slot?>();
            // Each page ends with the game's empty-hands tile (the 0 key), which the toolbar doesn't show: not part of a preset.
            int count = tiles.Count;
            while (count > 0 && tiles[count - 1] is DeselectTile)
                count--;
            for (int slot = 0; slot < count; slot++)
                slots.Add(SlotOf(client, data, new ToolbarSelection(page, slot), tiles[slot]));
            pages.Add(slots);
        }
        return pages;
    }

    private static Slot? SlotOf(Session client, ToolbarPerPlayerData data, ToolbarSelection slot, ToolbarTile? tile)
    {
        if (tile is null or EmptyToolbarTile)
            return null;
        if (tile is BlockGroupToolbarTile { BlockGroup: { } vanilla })
            return new Slot(BlockGroup: vanilla.Guid);
        if (SlotGroups.Of(client, data, slot, tile) is not { } group)
            return new Slot(Other: true);
        return new Slot(group.Members.Select(SlotGroups.ToSaved).ToList());
    }

    /// <summary>
    /// Puts the preset in the player's toolbar, through the game's own requests. Only slots that differ are sent. Pages or
    /// slots the toolbar doesn't have are left out.
    /// </summary>
    public static Result Apply(Session client, ToolbarPerPlayerData data, Preset preset)
    {
        int changed = 0, missing = 0;
        for (int page = 0; page < Math.Min(preset.Pages.Count, data.ToolbarTiles.Count); page++)
        {
            var tiles = data.ToolbarTiles[page];
            var wanted = preset.Pages[page] ?? [];
            for (int index = 0; index < Math.Min(wanted.Count, tiles.Count); index++)
            {
                var want = wanted[index];
                // Presets made before the empty-hands tile was left out hold it as Other; it's never replaced.
                if (want is { Other: true } || tiles[index] is DeselectTile)
                    continue;
                var slot = new ToolbarSelection(page, index);
                var have = SlotOf(client, data, slot, tiles[index]);
                if (JsonSerializer.Serialize(have, Format) == JsonSerializer.Serialize(want, Format))
                    continue;

                if (want == null)
                {
                    SlotGroups.Clear(client, slot);
                    changed++;
                    continue;
                }
                if (want.BlockGroup is { } groupId)
                {
                    if (Definitions.TryGetDefinition(groupId, out var definition) && ToolbarSlots.GroupTile(definition as BlockGroupDefinition) is { } groupTile)
                    {
                        SlotGroups.SetPlain(client, slot, groupTile);
                        changed++;
                    }
                    else
                        missing++;
                    continue;
                }
                var members = (want.Members ?? []).Select(SlotGroups.Load).ToList();
                var found = members.OfType<Member>().ToList();
                if (found.Count < members.Count)
                    missing++;
                // Nothing of it in this world: what the slot has now stays.
                if (found.Count == 0)
                    continue;
                // The first one in hand, and blocks in the size the game starts with, as when they are just put there.
                SlotGroups.Set(client, slot, found, found[0], null);
                changed++;
            }
        }
        return new Result(changed, missing);
    }

    private static DefinitionManager Definitions => Singleton<DefinitionManager>.Instance;
}
