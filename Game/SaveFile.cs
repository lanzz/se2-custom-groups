using System.Text.Json;
using System.Text.Json.Serialization;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Worlds;
using Keen.VRage.Library.Filesystem.StorageManagers;
using SE2Core;
using GameTask = Keen.VRage.Library.Threading.Task;
using GameTasks = Keen.VRage.Library.Threading.TaskExtensions;

namespace SE2CustomGroups.Game;

/// <summary>
/// Our file inside each save's folder. It is read and written together with the game's own files, so the groups
/// always match the toolbar in the save, and the game takes it along when it copies a save, makes a backup or
/// fills an autosave slot: all of those copy every file that isn't hidden. The game itself only opens files it knows.
/// The hooks are on the asset journal, the game's own example of a file that is saved alongside the world.
/// </summary>
internal static class SaveFile
{
    private const string FileName = "custom-groups.json"; // No leading dot: hidden files are left out of copies.
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>"toolbar:slot" -> group. ToolGroups is what the first version of the file had instead; it is only read.</summary>
    private sealed record Content(Dictionary<string, Group>? Groups = null, Dictionary<string, List<Guid>>? ToolGroups = null);

    /// <summary>Either Tile (a tool or consumable) or Blocks (one block in its sizes). All are ids of the game's definitions.</summary>
    public sealed record Member(Guid? Tile = null, List<Guid>? Blocks = null);

    /// <summary>LastBlock: the block that was in hand last.</summary>
    public sealed record Group(List<Member>? Members, Guid? LastBlock = null);

    public static Dictionary<string, Group> FromToolGroups(Dictionary<string, List<Guid>> groups) =>
        groups.ToDictionary(g => g.Key, g => new Group(g.Value.Select(id => new Member(Tile: id)).ToList()));

    /// <summary>
    /// What a save held. Groups is null if there was no file of ours, or if it couldn't be opened (Failed): then it
    /// may still be fine, and must not be replaced by an empty one. IsTemplate: not a save folder of the player's own.
    /// </summary>
    public sealed record Loaded(
        WeakReference<WorldSessionComponent> World, Dictionary<string, Group>? Groups, bool Failed, bool IsTemplate)
    {
        /// <summary>The world's session is created only after our file is read, so this is looked up when asked.</summary>
        public bool IsFor(Session server) => World.TryGetTarget(out var world) && ReferenceEquals(world.OwnedSession, server);
    }

    /// <summary>The save read last.</summary>
    public static volatile Loaded? Last;

    public static void Declare(Feature f)
    {
        const string listener = "Keen.Game2.Simulation.RuntimeSystems.Saves.IWorldSessionSaveGameListener.";
        f.Postfix(typeof(AssetJournalSaveComponent), listener + "OnGameLoading", typeof(SaveFile), nameof(Loading));
        f.Postfix(typeof(AssetJournalSaveComponent), listener + "OnGameSaving", typeof(SaveFile), nameof(Saving));
    }

    /// <summary>Read at once, as it is tiny: making the world load wait for a task could change its timing.</summary>
    private static void Loading(AssetJournalSaveComponent __instance, EntityContainerDeserializer<WorldSessionSaveGameMetaData> deserializer)
    {
        Last = null;
        if (__instance.Entity.TryGet<WorldSessionComponent>() is not { } world || ContainerOf(deserializer.Container) is not { } save)
        {
            Log.Write("Save file: this world isn't loaded from a save folder, so it has no groups.");
            return;
        }
        var groups = Read(save, out bool failed);
        Last = new Loaded(new(world), groups, failed, save.IsExternal);
    }

    private static Dictionary<string, Group>? Read(Container<WorldSessionSaveGameMetaData> save, out bool failed)
    {
        failed = false;
        try
        {
            // Only takes time while the game is still finishing a save or backup. The game has just waited the same way.
            var opening = save.GetFileHandleAsync(FileName);
#pragma warning disable CS0618 // "Blocking waits should be used sparingly": this one is meant.
            if (!opening.GetAwaiter().IsCompleted && !GameTasks.WaitBlocking(GameTasks.StripResult(opening), TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The game was still busy with the save's files.");
#pragma warning restore CS0618
            var file = opening.GetAwaiter().GetResult();
            if (!file.Exists())
                return null;
            using var stream = file.OpenRead();
            var content = JsonSerializer.Deserialize<Content>(stream);
            var groups = content?.Groups ?? FromToolGroups(content?.ToolGroups ?? new());
            Log.Write($"Save file: read {groups.Count} group(s) from '{save.Id}'.");
            return groups;
        }
        catch (JsonException e)
        {
            Log.Write($"Save file: the groups in '{save.Id}' are damaged, so it starts without them. {e.Message}");
            return new(); // Not null: it did have a file, so the old shared one must not fill in.
        }
        catch (Exception e)
        {
            failed = true;
            Log.Write($"Save file: the groups in '{save.Id}' couldn't be opened, so it starts without them. {e}");
            return null;
        }
    }

    /// <summary>The game calls this right after it captured the toolbar, and waits for the result before it completes the save.</summary>
    private static void Saving(AssetJournalSaveComponent __instance, EntityContainerSerializer<WorldSessionSaveGameMetaData> serializer,
        ref GameTask __result)
    {
        if (__instance.Entity.TryGet<WorldSessionComponent>()?.OwnedSession is not { } world ||
            ContainerOf(serializer.Container) is not { } save || SlotGroups.ToSave(world) is not { } groups)
            return;
        __result = GameTask.AwaitAll(__result, Write(save, groups));
    }

    /// <summary>Never throws: a problem with our file must not fail the player's save.</summary>
    private static async Task Write(Container<WorldSessionSaveGameMetaData> save, Dictionary<string, Group> groups)
    {
        try
        {
            var file = await save.GetWritableFileHandleAsync(FileName);
            using (var stream = file.Open(FileMode.Create, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, new Content(groups), Format);
            Log.Write($"Save file: wrote {groups.Count} group(s) to '{save.Id}'.");
        }
        catch (Exception e)
        {
            Log.Write($"Save file: groups were not saved to '{save.Id}'. {e}");
        }
    }

    private static Container<WorldSessionSaveGameMetaData>? ContainerOf(IEntityContainerAdapter<WorldSessionSaveGameMetaData> adapter) =>
        adapter is FileContainerAdapter<WorldSessionSaveGameMetaData> file ? file.Container : null;
}
