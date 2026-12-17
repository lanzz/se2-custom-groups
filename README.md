# SE2CustomGroups

Space Engineers 2 prototype plugin: create and manage your own groups of blocks, tools and consumables inside the Build > Blocks view.

**Status: working prototype**, tested in single player. Groups can mix blocks, tools and consumables.

## Before you run it

This is a prototype plugin, not part of the game. A plugin is code that runs inside Space
Engineers 2 with the same access to your PC as any program you start, and it is not signed or
checked by anyone. Only run it if you trust the person who gave you this zip, and back up any
save you care about first.

## Try it

1. Unzip anywhere.
2. Double-click `launch.cmd`. It finds Space Engineers 2 through Steam and starts it with the plugin.
   If it can't find Steam, run `.\find-game.ps1 -SteamDir "<folder containing steam.exe>"` once in PowerShell.
3. Load a world. Open Build > Blocks, put a block in a toolbar slot, click the slot, then drag another
   block onto the "+" cell in the right pane. Close the menu and scroll through the group.

Prefer starting from Steam? Add this to the game's Launch Options instead:
`-plugins:"C:\full\path\to\SE2CustomGroups.dll"`

## What it does

- In Build > Blocks, clicking a toolbar slot shows its block, group or tool in the right pane,
  under a small "Toolbar slot 1" heading.
- Dragging a tile keeps the right pane on the selected toolbar slot.
- While a block or group is dragged, an empty cell with the small group "+" appears after the slot's blocks. Drop there to add the dragged
  blocks, in all their sizes. A single block or vanilla group in the slot becomes a custom group.
- Right-click a block in the right pane to remove it, in all its sizes, from the slot's group. A vanilla group becomes
  a custom one. Removing the last block clears the slot.
- Drag a block in the right pane onto another one of the same slot to swap them. This also makes a vanilla group custom.
  Near the left or right end of a long list it scrolls while you drag.
- Custom block groups are saved with the world's toolbar and keep working without the plugin.
- Tools and consumables can be grouped the same way, also together with blocks. A vanilla tool group counts as one tool.
  In the world, the key or wheel that cycles block variants ("adjacent variant" in the controls) goes through such a
  group in the order shown in the right pane: all tools, and the blocks that exist in the size in use. Change the size as
  in any block group.
- The dots under the selected toolbar slot count the tools and consumables of a mixed group too.
- The list of blocks in the right pane is a single row. A long one scrolls sideways, also with the normal mouse wheel,
  instead of covering the details below it.

## Keys

None.

## Known limits

- Prototype: single player only unless stated otherwise.
- The game can't store groups with a tool or consumable in them. The plugin
  keeps the list in `custom-groups.json` in the save's own folder. It is written when the game saves, and copies,
  backups and autosaves of a save get their own copy of it. Without the plugin the slot is just the tool in hand, or all
  the group's blocks if a block was in hand.
- The plain wheel goes through the blocks of such a group and then on to the next slot, as in the game; it skips the tools.
- Earlier versions kept the tool groups of all worlds in `%APPDATA%\SpaceEngineers2\CustomGroups\tool-groups.json`.
  Saves that don't have their own file yet still take their groups from there; the file itself is no longer changed.
- Built against Space Engineers 2 4.1.1.97 (Steam). A game update can break it.

## Logs

- Plugin: `%APPDATA%\SpaceEngineers2\CustomGroups\`
- Game: `%APPDATA%\SpaceEngineers2\Temp\Logs\` (search for "Plugin NOT loaded" if nothing happens)

## Third-party

Uses [Harmony](https://github.com/pardeike/Harmony) (`0Harmony.dll`), MIT licence - see
`0Harmony-LICENSE.txt`.

## Build from source

`run-game.ps1` builds, deploys a copy to `bin\Deploy` and launches the game.
`package.ps1` makes the shareable zip in `dist\`.
