using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.HUD.Toolbar;
using Keen.Game2.Client.UI.Library;
using Keen.Game2.Client.UI.Library.Dialogs.OneOptionDialog;
using Keen.Game2.Client.UI.Library.Dialogs.TextInputDialog;
using Keen.Game2.Client.UI.Library.Dialogs.TwoOptionsDialog;
using Keen.Game2.Client.UI.TerminalScreen.GScreen;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Build > Blocks: a "Presets..." dropdown under the toolbar, at the right end of the line with its page selector. Picking a preset loads it into the
/// toolbar, "Create new..." saves the toolbar under a name, and the X on a hovered preset deletes it. All of this runs on
/// the UI thread.
/// </summary>
internal static class PresetMenu
{
    private const string MenuName = "SE2CustomGroupsPresets";
    /// <summary>The box is drawn at this share of the game's size for it.</summary>
    private const double Scale = 0.6;
    private const double RowHeight = 26;

    private static readonly IBrush ListBackground = new SolidColorBrush(Color.FromArgb(0xF2, 0x14, 0x18, 0x1C));
    private static readonly IBrush ListBorder = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush RowHover = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

    public static void Declare(Feature f)
    {
        f.Postfix(typeof(GScreen), "OnLoaded", typeof(PresetMenu), nameof(ScreenLoaded));
    }

    /// <summary>
    /// The box is the game's own dropdown, for its looks, but its list never opens: the game's style for it can't show
    /// lines of our own. A popup of ours opens above it instead.
    /// </summary>
    private static void ScreenLoaded(GScreen __instance)
    {
        // The toolbar control: the slots, then the page selector under them.
        if (__instance.FindControl<ToolbarTilesControl>("PART_ToolbarControl")?.Content is not StackPanel toolbar)
        {
            Log.Write("Presets: the toolbar was not found in Build > Blocks, so there is no presets menu.");
            return;
        }
        // The game keeps the view and loads it again each time the menu opens.
        if (toolbar.Children.OfType<Grid>().Any(c => c.Name == MenuName))
            return;
        if (toolbar.Children.OfType<ItemsControl>().FirstOrDefault(c => c is not ListBox && c.Classes.Contains("ToolbarItems")) is not { } pages)
        {
            Log.Write("Presets: the toolbar's page selector was not found, so there is no presets menu.");
            return;
        }

        var box = new ComboBox
        {
            PlaceholderText = "Presets...",
            Width = 320,
            Focusable = false, // No keys or wheel on it.
        };
        box.Classes.Add("Bevelled");
        // Scaled as a whole, so the game's own style for it keeps its proportions.
        var scaled = new LayoutTransformControl
        {
            Child = box,
            LayoutTransform = new ScaleTransform(Scale, Scale),
            HorizontalAlignment = HorizontalAlignment.Right,
            // The selected page button reaches lower than the others, so centred would look low.
            VerticalAlignment = VerticalAlignment.Top,
        };
        var rows = new StackPanel();
        var popup = new Popup
        {
            PlacementTarget = scaled,
            // No room below it at the bottom of the screen.
            Placement = PlacementMode.Top,
            IsLightDismissEnabled = true,
            Child = new Border
            {
                Background = ListBackground,
                BorderBrush = ListBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0, 2),
                Child = rows,
            },
        };
        // One line under the slots, as wide as they are: the page selector at its left end, the box at its right end.
        // This toolbar control is the build menu's own; the one on the HUD is another.
        int at = toolbar.Children.IndexOf(pages);
        toolbar.Children.RemoveAt(at);
        pages.HorizontalAlignment = HorizontalAlignment.Left;
        pages.VerticalAlignment = VerticalAlignment.Top;
        // The selector keeps its gap above as a margin of its own; the box gets the same.
        scaled.Margin = new Thickness(0, pages.Margin.Top, 0, 0);
        pages.PropertyChanged += (_, e) =>
        {
            if (e.Property == Layoutable.MarginProperty)
                scaled.Margin = new Thickness(0, pages.Margin.Top, 0, 0);
        };
        var line = new Grid { Name = MenuName };
        line.Children.Add(pages);
        line.Children.Add(scaled);
        line.Children.Add(popup);
        toolbar.Children.Insert(at, line);

        // A click outside closes the popup as the button goes down; one on the box must then not open it again.
        var closedAt = DateTime.MinValue;
        popup.Closed += (_, _) => closedAt = DateTime.UtcNow;
        // Tunnel and handled: the game's box never sees the click, so its own list stays shut.
        scaled.AddHandler(InputElement.PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);
        scaled.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            e.Handled = true;
            if (e.InitialPressMouseButton != MouseButton.Left || (DateTime.UtcNow - closedAt).TotalMilliseconds < 300)
                return;
            Hooks.Presets.Run(() =>
            {
                Fill(rows, popup);
                rows.Width = scaled.Bounds.Width;
                popup.IsOpen = true;
            });
        }, RoutingStrategies.Tunnel);
        Log.Write("Presets: menu added next to the toolbar's page selector.");
    }

    // ---------------------------------------------------------------- the list

    /// <summary>The presets, read from the file each time so one saved in another world shows up, then "Create new...".</summary>
    private static void Fill(StackPanel rows, Popup popup)
    {
        rows.Children.Clear();
        if (Presets.All() is not { } presets)
            rows.Children.Add(Row(popup, "Presets file can't be read (see the plugin log)", null, null));
        else
            foreach (var preset in presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                string name = preset.Name;
                rows.Children.Add(Row(popup, name, () => Load(name), () => AskDelete(name)));
            }
        if (rows.Children.Count > 0)
            rows.Children.Add(new Border { Height = 1, Background = ListBorder, Margin = new Thickness(6, 3) });
        rows.Children.Add(Row(popup, "Create new...", AskName, null));
    }

    /// <summary>A line of the list. With onDelete it has an X that shows while the pointer is over the line.</summary>
    private static Border Row(Popup popup, string text, Action? onPick, Action? onDelete)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        line.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = onPick == null ? 0.5 : 1,
        });
        var row = new Border
        {
            Height = RowHeight,
            Padding = new Thickness(8, 0, 4, 0),
            Background = Brushes.Transparent, // So the whole line takes the pointer.
            Child = line,
        };
        if (onPick == null)
            return row;
        row.PointerEntered += (_, _) => row.Background = RowHover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerReleased += (_, e) =>
        {
            if (e.Handled || e.InitialPressMouseButton != MouseButton.Left)
                return;
            e.Handled = true;
            Hooks.Presets.Run(() =>
            {
                popup.IsOpen = false;
                onPick();
            });
        };
        if (onDelete == null)
            return row;

        // A square of our own: the game's style for buttons doesn't fit in a line this small.
        const double side = RowHeight - 8;
        var delete = new Border
        {
            Width = side,
            Height = side,
            BorderBrush = ListBorder,
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "X",
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(delete, 1);
        line.Children.Add(delete);
        delete.Bind(Visual.IsVisibleProperty, row.GetObservable(InputElement.IsPointerOverProperty));
        delete.PointerEntered += (_, _) => delete.Background = RowHover;
        delete.PointerExited += (_, _) => delete.Background = Brushes.Transparent;
        // Any click on the X stays with it, so the line isn't picked too.
        delete.PointerPressed += (_, e) => e.Handled = true;
        delete.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            if (e.InitialPressMouseButton != MouseButton.Left)
                return;
            Hooks.Presets.Run(() =>
            {
                popup.IsOpen = false;
                onDelete();
            });
        };
        return row;
    }

    // ---------------------------------------------------------------- actions

    private static void Load(string name)
    {
        if (Sessions.Client is not { } client || ToolbarSlots.Data(client) is not { } data)
            return;
        if (Presets.All()?.Find(p => Presets.IsNamed(p, name)) is not { } preset)
        {
            Log.Write($"Presets: '{name}' is no longer in the file.");
            return;
        }
        var result = Presets.Apply(client, data, preset);
        Log.Write($"Presets: loaded '{name}': {result.Changed} slot(s) changed, {result.Missing} with things this world doesn't have.");
        if (result.Missing > 0)
            Notice(client, "Not all of the preset was loaded",
                $"{result.Missing} slot(s) of the preset \"{name}\" have blocks or tools this world doesn't have. Those were left out; a slot with nothing left kept what it had.");
    }

    private static void AskName()
    {
        if (Sessions.Client is not { } client)
            return;
        IDisposable? shown = null;
        void Close() { var s = shown; shown = null; s?.Dispose(); }
        var dialog = new TextInputDialogViewModel(TwoOptions("New toolbar preset", "Name of the preset. It holds all toolbar pages.", "Save", "Cancel"),
            "", focusText: true)
        {
            InputValidator = text => string.IsNullOrWhiteSpace(text) ? "Enter a name." : null,
            ConfirmAction = text =>
            {
                Close();
                if (!string.IsNullOrWhiteSpace(text))
                    Later(() => SaveAs(client, text.Trim()));
            },
            CancelAction = _ => Close(),
            EscapeAction = _ => Close(),
        };
        shown = client.Get<SharedUIComponent>().ShowDialog(dialog);
    }

    private static void SaveAs(Session client, string name)
    {
        if (Presets.All() is not { } presets)
        {
            Notice(client, "Presets can't be saved", "The presets file can't be read. The plugin log says why.");
            return;
        }
        if (presets.Exists(p => Presets.IsNamed(p, name)))
            Confirm(client, "Replace preset", $"A preset named \"{name}\" already exists. Replace it with the current toolbar?", "Replace",
                () => Store(client, name));
        else
            Store(client, name);
    }

    private static void Store(Session client, string name)
    {
        if (ToolbarSlots.Data(client) is not { } data || Presets.All() is not { } presets)
            return;
        var preset = new Presets.Preset(name, Presets.Capture(client, data));
        int at = presets.FindIndex(p => Presets.IsNamed(p, name));
        if (at >= 0)
            presets[at] = preset;
        else
            presets.Add(preset);
        if (Presets.Write(presets))
            Log.Write($"Presets: saved '{name}' ({preset.Pages.Sum(p => p.Count(s => s != null))} slot(s) in use, " +
                      $"{preset.Pages.Sum(p => p.Count(s => s is { Other: true }))} that presets can't hold).");
        else
            Notice(client, "Preset not saved", "The presets file couldn't be written. The plugin log says why.");
    }

    private static void AskDelete(string name)
    {
        if (Sessions.Client is not { } client)
            return;
        Confirm(client, "Delete preset", $"Delete the preset \"{name}\"? This can't be undone.", "Delete", () =>
        {
            if (Presets.All() is not { } presets)
                return;
            if (presets.RemoveAll(p => Presets.IsNamed(p, name)) == 0)
                return;
            if (Presets.Write(presets))
                Log.Write($"Presets: deleted '{name}'.");
            else
                Notice(client, "Preset not deleted", "The presets file couldn't be written. The plugin log says why.");
        });
    }

    // ---------------------------------------------------------------- dialogs

    private static void Confirm(Session client, string title, string text, string yes, Action onYes)
    {
        IDisposable? shown = null;
        void Close() { var s = shown; shown = null; s?.Dispose(); }
        var dialog = new TwoOptionsDialogViewModel(TwoOptions(title, text, yes, "Cancel"))
        {
            ConfirmAction = () =>
            {
                Close();
                Later(onYes);
            },
            CancelAction = Close,
            EscapeAction = Close,
        };
        shown = client.Get<SharedUIComponent>().ShowDialog(dialog);
    }

    private static void Notice(Session client, string title, string text)
    {
        var definition = new OneOptionDialogDefinition();
        definition.Init(new OneOptionDialogDefinitionObjectBuilder { Title = Text(title), Content = Text(text), ConfirmOption = Text("OK") });
        IDisposable? shown = null;
        void Close() { var s = shown; shown = null; s?.Dispose(); }
        shown = client.Get<SharedUIComponent>().ShowDialog(new OneOptionDialogViewModel(definition) { ConfirmAction = Close, EscapeAction = Close });
    }

    private static TwoOptionsDialogDefinition TwoOptions(string title, string text, string yes, string no)
    {
        var definition = new TwoOptionsDialogDefinition();
        definition.Init(new TwoOptionsDialogDefinitionObjectBuilder
        {
            Title = Text(title),
            Content = Text(text),
            ConfirmOption = Text(yes),
            CancelOption = Text(no),
        });
        return definition;
    }

    /// <summary>After the dialog that asked has closed.</summary>
    private static void Later(Action action) => Dispatcher.UIThread.Post(() => Hooks.Presets.Run(action));

    /// <summary>Plain text as a LocKey: a key missing from the language files shows as itself. Braces would be read as placeholders.</summary>
    private static LocKey Text(string text) => new() { TextId = StringId.Get(text.Replace('{', '(').Replace('}', ')')) };
}
