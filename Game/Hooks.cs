using Avalonia.Threading;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// The plugin's features and every game hook/member each one needs. SE2Core runs Declare() once
/// the engine is up, checks EVERYTHING exists before patching anything, then patches only the
/// features that are complete. A game update that removes something switches off just the feature
/// that needed it, with a log line naming what's gone, and scripts\compat-check.ps1 finds it
/// before anyone launches the new build.
///
/// Rules (they're what make this survive updates):
/// - Write targets as literals: typeof(T) or "Full.Type.Name", a "Method" string (use "New|Old"
///   for a renamed method), the patch via nameof.
/// - Patch methods take only the parameters they use. Harmony matches them BY NAME.
/// - Prefer a postfix; a prefix that returns bool can skip the game's code (and other plugins').
/// - Private members: f.NeedField / NeedMethod / NeedProperty (tolerant, checked up front).
///   Public API: plain C# is fine - a break there is a compile error in compat-check.
/// - Feature code outside hooks (ticks, UI): wrap in feature.Run(() => ...) so it stops cleanly
///   if the feature is off and can't crash the game.
/// </summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature Details = null!, Drag = null!, Drop = null!, Remove = null!, Reorder = null!, Heading = null!, Mixed = null!, List = null!, Presets = null!;

    public static void Declare()
    {
        Details = Feature.Define("Slot details", SlotDetails.Declare);
        Drag = Feature.Define("Drag keeps slot details", DragDetails.Declare, Details);
        Drop = Feature.Define("Drop blocks into groups", GroupDrop.Declare, Drag);
        Remove = Feature.Define("Remove blocks from groups", GroupRemove.Declare, Drag);
        Reorder = Feature.Define("Reorder blocks in groups", GroupReorder.Declare, Drop);
        Heading = Feature.Define("Slot heading", SlotHeading.Declare, Details);
        Mixed = Feature.Define("Groups with tools and consumables", SlotGroups.Declare, Details);
        List = Feature.Define("Scrollable block list", PaneList.Declare);
        Presets = Feature.Define("Toolbar presets", PresetMenu.Declare, Mixed);
    }

    /// <summary>Engine thread, 1 Hz (called by the plugin's pump).</summary>
    public static void Tick()
    {
        Details.Run(SlotDetails.Tick);
        if (Sessions.Client != null)
            Dispatcher.UIThread.Post(() => Mixed.Run(SlotGroups.Check));
    }
}
