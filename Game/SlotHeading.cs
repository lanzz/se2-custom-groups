using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: a small "Toolbar slot 1" above the right pane's details while they are a toolbar slot's.
/// Hover previews and clicked centre tiles don't get it. All of this runs on the UI thread.
/// </summary>
internal static class SlotHeading
{
    private const string HeadingName = "SE2CustomGroupsSlotHeading";
    private const double Height = 26;

    // No hooks of its own: SlotDetails reports when the pane shows a slot.
    public static void Declare(Feature f) { }

    /// <summary>The pane has just been set to the selected slot.</summary>
    public static void Update(GScreen view, GScreenViewModel screen)
    {
        if (screen.LastSelectedTileDetail is not { } detail)
            return; // Nothing shown; an existing heading hid itself when the pane emptied.

        // The control that shows either kind of details, directly in the right panel's grid.
        var pane = view.GetVisualDescendants().OfType<ContentControl>()
            .FirstOrDefault(c => c.Parent is Grid && ReferenceEquals(c.Content, detail));
        if (pane?.Parent is not Grid grid)
        {
            Log.Write("Slot heading: the details pane was not found, so no heading.");
            return;
        }
        var heading = grid.Children.OfType<TextBlock>().FirstOrDefault(t => t.Name == HeadingName) ?? Add(grid, pane);
        Refresh(pane, heading);
    }

    private static TextBlock Add(Grid grid, ContentControl pane)
    {
        var heading = new TextBlock
        {
            Name = HeadingName,
            FontSize = 18,
            Opacity = 0.7,
            // In line with the title below it.
            Margin = new Thickness(12, 10, 12, 0),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            IsVisible = false,
        };
        Grid.SetRow(heading, Grid.GetRow(pane));
        grid.Children.Add(heading);
        pane.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty)
                Hooks.Heading.Run(() => Refresh(pane, heading));
        };
        return heading;
    }

    private static void Refresh(ContentControl pane, TextBlock heading)
    {
        int? slot = SlotDetails.ShownSlot(pane.Content);
        if (slot != null)
            heading.Text = $"Toolbar slot {slot + 1}";
        heading.IsVisible = slot != null;
        pane.Margin = new Thickness(0, slot != null ? Height : 0, 0, 0);
    }
}
