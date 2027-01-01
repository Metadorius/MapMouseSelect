# Technical notes

What the mod hooks, why, and what it changes about vanilla behaviour. Written for anyone reading the code or wondering why something behaves the way it does.

## Build and launch

```powershell
dotnet build src\MapMouseSelect\MapMouseSelect.csproj
```

The build needs your game path. It resolves `-p:NuclearOptionRoot=...` first, then `Directory.Build.user.props`, then the `NUCLEAR_OPTION_ROOT` environment variable, and stops with an explanation rather than guessing. Copy `Directory.Build.user.props.example` to get started. By default the build copies the DLL into `BepInEx\plugins\MapMouseSelect\`, and `-p:DeployToPlugins=false` skips that.

BepInEx loads plugins once per process, so a rebuild needs a game restart. The log line `Loaded build: ... (mtime HH:MM:SS)` names the DLL it actually loaded, which is the quickest way to tell whether the build you just made is the one running.

`tools\Find-GameTypes.ps1` indexes the game's types through Mono.Cecil from BepInEx, handy for finding things without opening a decompiler:

```powershell
.\tools\Find-GameTypes.ps1 -Pattern 'Map|Select' -Methods
```

`.vscode\launch.json` builds, deploys and starts the game with `-autoHost`, the game's own shortcut into a hosted Free Flight mission. It waits for the main menu, hosts without a menu being touched, and names the mission "Free Flight". The game is a release Mono build, so there are no managed breakpoints.

The install path is the `nuclearOption.root` setting in `.vscode\settings.json`, which the build task uses too, so one edit covers a moved game. The file is gitignored because it is a machine path, and without the key the build and launch stop on an unresolved variable. `NUCLEAR_OPTION_ROOT` cannot stand in, since VS Code resolves `${env:...}` against the environment it started with, so a later variable never reaches tasks or launches.

## How it works

`DynamicMap.MapControls` runs every frame while the map is maximized, and a Harmony prefix gives the box select first refusal on that frame. Returning false skips vanilla controls entirely, which holds off both the click-select and the left-drag pan during a drag. The pan button moves via a transpiler that swaps the two press reads of the Input System pointer inside `MapControls` (held, and went down this frame) for ones that read `PanButton`; a pointer that is not a mouse keeps its own press.

Unit picking mirrors `DynamicMap.SelectFromMap`: the nearest icon within 10000 squared pixels for clicks, and a screen-space rectangle over `UnitMapIcon.transform.position` for the box. Both work in raw `Input.mousePosition` pixels, since the game's canvases are `ScreenSpaceOverlay` with a null camera, which is also why the mod's rectangle draws on its own overlay canvas with a scale factor of 1. Both modes filter through `TargetListSelector.CheckExclusions`, the Target List panel filters, and an icon switched off in Map Options is left out too, since a click needs a raycast hit and the range select needs the HUD marker's image enabled.

While flying, the mod batches both directions. Adding writes the target list, each unit's HUD marker and the map icon, then calls `WeaponManager.TargetListChanged()` once, and removing applies `CombatHUD.DeSelectUnit`'s per-unit effects the same way. The game networks that list through `SetStationTargets`, so a 20 unit box costs one message instead of twenty. Sounds play once for the gesture, the way `CombatHUD.TargetSelect` plays once for its whole batch, each key that changes targets sounds like what it did, and an empty box drops the list in one `CombatHUD.DeselectAll` call.

## Controls

Behaviour worth knowing, and what vanilla does instead.

- Shift while dragging adds to the current selection instead of replacing it, and Ctrl while dragging takes the boxed units back out. Control wins over Shift when you hold both, and the border colour shows which of the three is in force.
- The box ignores factions on purpose, so use the map's own filters well: it boxes whatever they let through. In flight a committed box plays the HUD's selection sound once, not once per boxed unit, and a box in commander mode is silent.
- A drag that ends up empty, a release over clear map, clears what was selected, in either mode. That is a mod choice, not vanilla behaviour. In flight it plays vanilla's deselect-all sound, the one its Cancel-hold uses, and in commander view it is silent. A click on empty map space still does nothing, since the map's controls only ever act on an icon under the cursor, and Shift and Ctrl drags leave an empty box alone.
- The keys are Rewired actions, so they show up in the game's own Controls menu and can be rebound, gamepad included. The mod writes each default key once per game version and only where nothing is bound, then records the action by name in `Hotkeys.DefaultBindings`, stamped with the game version, and never writes it again, so a key you clear stays cleared. The Controls menu's Restore Defaults clears the record for the mod's actions, so it restores their defaults too. A game update resets Rewired's saved maps (they are reloaded from the game's own defaults, which hold no elements for actions the mod adds at runtime), so a record stamped with another version, or with none, is dropped and the missing defaults are written again while anything still bound is left alone.
- `Ctrl+E` is the safe exit, the one key that is not about targets. It acts only when the aircraft is parked on the ground inside a friendly airbase's radius, the game's own `Aircraft.IsLanded` test (`radarAlt < 5`, `speed < 2.5`) plus the base. Anywhere else it does nothing, and vanilla's own eject stays on `Control+Shift+E`.
- Shift+click on a selected unit deselects it. Vanilla routes that to the wrong call in both modes, and the mod follows the two vanilla paths that route the other way round, `TargetListSelector.ForceDeselect` and `TargetListSelector_UnitItem.ToggleSelect`.
- A plain click in flight replaces the target list instead of adding to it, so it means the same thing as a plain drag and Shift stays additive. Vanilla only ever adds, because its `UnselectAll` sits behind a test for a live aircraft. The `Select` key keeps vanilla's behaviour.
- A click also works on an already selected unit, which it did not before. `MapIcon.SelectIcon` clears the icon's raycast target and vanilla only puts it back on deselect, so the mod puts it back while the icon is selected. The tooltip returns too, and vanilla's shift-click deselect branch becomes reachable. Airbase and own-aircraft icons stay as vanilla clears them.
- `\` prunes the target list to the unit being pointed at, using `DynamicMap.SelectFromMap`'s 100 pixel pick on the map and `CombatHUD.TargetSelect`'s pick with it closed. It prunes directly, because both vanilla picks skip an already selected unit, which is what the key must keep, so a press on empty sky changes nothing. The 3D HUD of 0.35 turns `CombatHUD.drawUnitMarkers` off, which stops the marker images from being placed or enabled, so in that mode the key projects the unit behind each marker onto the screen itself, the way vanilla's own pick does there, over the same 100 pixel radius around the reticle.
- `-` is the same pick with one removal instead of a prune. Flying, it removes the marker, the map icon, one refresh and one deselect sound. With no aircraft it removes the unit from the map selection. The filters gate the pick, so a unit they hide cannot be dropped this way.
- `[` and `]` rotate the weapon target list, forward sending the newest target to the back and backward bringing the oldest to the front, then push the new order through `TargetListChanged` so the station assignment follows. `CombatHUD.targetList` is the manager's list itself (`SetAircraft` assigns it from `GetTargetList`), so the target text and arrow track the reorder on the next frame. Flight only; on the map there is no primary target to move. One caveat: the weapon round-robin in `WeaponStation.SetStationTargets` assigns from the front of the list, so the target just rotated to the back keeps its old weapon assignment until the list changes again. General experience from reading the IL, not confirmed in game.
- No mod action deselects a target that is meant to stay, so kept markers, map icons and HUD entries never blink out and back and the server is never sent an empty list and then a refill. Vanilla's own `CombatHUD.DeselectAll` and `DynamicMap.UnselectAll` are left to an empty replace box and to commander view, where `UnselectAll` also cancels a half-built waypoint.
- A click stays a click only if the release lands within the drag threshold of the press. Nothing on the map absorbs a drag, so vanilla lets a press, a drag and a release back on the same icon select it. A left press that never passes the threshold goes entirely to vanilla, and the mod applies the threshold the mission editor's box select uses, `EventSystem.pixelDragThreshold`.
- While the map is maximized, a keyboard binding sitting directly on a key in `ModifierKeys` is disabled, whatever action it belongs to. By default that is Shift and Control, the keys the game hangs its throttle on, and Shift is also the map's additive modifier. Vanilla freezes the axes, camera and trigger while the map is open, and this is the same idea.
- The suppression is per binding, not per key, so `Control+Shift+E` and other keys on the same action keep working, as does a lever. Only a binding it turned off is turned back on, and nothing is written to Rewired's saved user data. Set `ModifierKeys` to your layout, or turn off `SuppressModifierBindings`.
- Left drag is hardcoded for panning, so `PanButton` exists. Setting it to `Left` keeps vanilla panning and suppresses it only during a box drag. The camera jump moves to a double left click, counted as a second press within 0.3s of the previous one, close enough for the drag threshold. `Jump Map` loses only its `PanButton` binding, and only while the map is open.

## Destroyed buildings

A destroyed building keeps its map icon, drawn darker, instead of vanishing from the map. Vanilla drops it in `UnitMapIcon.UnitMapIcon_OnUnitDisabled`, but `Building.UnitDisabled` only spawns the wreckage model and leaves the unit in place, disabled and repairable, so blocking that removal is the whole change. The wreck keeps its position, its scaling and its theme colour, the mod multiplies the colour by a tint that defaults to 45%, and repairing the building puts the normal colour back.

The map shows a wreck whether or not the game ever put it there. `DynamicMap.SpawnQueuedIcons` is the only thing that creates unit icons, and it refuses a disabled unit, so a building that dies before its first icon is made, or that is already a wreck when a client generates its map, would have no icon to keep. The mod undoes that refusal in `DynamicMap.AddIcon`, where every path that puts a unit on the map asks for its icon, and only for wrecks whose definition asks for an icon (`mapIconSize > 0`, vanilla's own "not worth an icon" case).

The `DED` filter decides whether you can select a wreck, not the icon. Vanilla's clicks, the `Select` action and the box select all pass through `TargetListSelector.CheckExclusions`, so an unlit filter is what makes a wreck unselectable. The mod leaves the icon's raycast target alone, because it still hovers for its tooltip.

Two extra groups join the filter pane of the game's Target List, because neither fits what vanilla models there. The faction buttons carry a same-faction flag, not a faction, so neutral units can never be filtered, and nothing knows about destroyed buildings. The new groups are half-width copies of the pane's own faction buttons, added to the row when the pane starts:

| Button | Lit means | Unlit means | Starts |
|---|---|---|---|
| `NTL` | Units that are neither friendly nor hostile are shown | Neutral units are filtered out | Lit, as vanilla behaves |
| `DED` | Wrecks can be selected again | Wrecks are filtered out, so they cannot be selected | Unlit, so wrecks are inert by default. Added only when `Destroyed.Enabled` is on |

The mod places both copies from the measured right edge of the faction buttons, in world space after forcing a canvas layout, so the placement holds whatever the row and the canvas scale themselves to. Each copy is half a normal button less the row's gap, and together they take one button's worth of the row, with `NTL` first.

They behave like the pane's own filters. Clicking toggles them, `Reset` turns them back on, and changing one re-checks the icons the way a vanilla filter does. Filtering a wreck out also deselects it. The mod keeps both out of vanilla's filter lists, because those lists are indexed by code that expects each entry to carry unit definitions or unit types.

## Vanilla fixes

Three game paths assume every unit they are handed has a map icon or a HUD marker, and they throw when it does not. Vanilla's own radar and missile warnings hit the same assumption, and the wreck feature makes a unit with an icon but no marker an everyday thing, so the mod fixes all three.

- `DynamicMap.GetOrAddIcon` queues an icon and then returns `iconLookup[unit]`, which throws `KeyNotFoundException` for a unit that gets no icon, such as a disabled one or one whose definition asks for none. It returns no icon now.
- `DynamicMap.FlagIncomingMissile` calls that and dereferences the result, so it skips a unit with no icon.
- `CombatHUD.HighlightMarker` indexes `markerLookup` directly, which a radar warning reaches. `CombatHUD.CreateMarker` refuses a marker to a unit that is disabled, is `Scenery`, or turns up with no aircraft, and a radar contact already wrecked when detected is the everyday case. The mod skips the highlight when there is no marker.
- Filter dimming: `MapIcon.UpdateColor` sets the theme colour and stops there, so anything that calls it directly, `SelectIcon`, `DeselectIcon` and `DynamicMap.UnselectAll` included, draws a filtered out unit as if it were live. The dimming lives one level down in `UnitMapIcon.UpdateColor`, so the base method now ends in that update, through a postfix with a depth counter that stops the tint being applied twice.
- Target List rows: `DynamicMap.DeselectAllIcons` empties `selectedIcons` without firing `onUnitDeselected` or `onAllDeselected`, the only two events the panel builds its rows from, so the row outlives the selection it stands for. It is reached by `CombatHUD.DeselectAll`, by `Aircraft.OnStartClient` (every respawn) and by `AircraftSelectionMenu.OnEnable` (the spawn screen), and it hits any unit selected in commander view, not just wrecks. The mod fires the skipped event, once per clear that actually dropped something.
- Wheel in menus and in the flyby view: `Zoom View` is the wheel, and `DynamicMap.MapControls` reads it to zoom the map, as do other camera states. `CameraChaseState` and `CameraOrbitState` only do their wheel work inside `if (!Cursor.visible)`, and `CameraCockpitState` only asks whether the map is maximized, so a scroll inside a dialog moved the cockpit's field of view behind it. `CameraTVState`, the flyby camera, asks nothing, so a scroll that zoomed the map moved its field of view too. The mod masks both reads while the cursor is up and leaves the two states that already ask that alone.
- Map drag: up to 0.35.3 `DynamicMap.MapControls` panned by `axis * 150 * min(Time.unscaledDeltaTime, 0.03) / zoom`, which treated a mouse axis as a rate, so the same drag moved the map further the slower the game ran and further than the cursor at every frame rate; the mod replaced the axis and the frame time. 0.35.4 rewrote the drag on the Input System pointer and it now subtracts the cursor's own movement divided by the image's drawn scale, which is the one-for-one pan the mod had put back, so the old patch is gone. The two sites the new drag passes through only carry `MapPanSpeed` and `MapStick`, and `MapPanFix` off leaves the game's own step alone.
- Cursor: the game never changes the cursor's shape, since `CursorManager` decides only whether it is visible and whether it is locked. While the pan button is held over the map, the mod reads the cursor theme's move cursor out of Windows at the size the display uses and hands it to Unity, so it matches the player's scheme. `Visual.PanCursor` turns that off.
- Target list cleanup: a unit that dies while your own aircraft is disabled is left in the weapon target list by vanilla's cleanup, which only runs while you are alive. The mod removes it in `Unit.UnitDisabled`.

## Limitations

- The box select is off in the mission editor by default, which has its own drag box select on `UnitSelection`.
- The box is drawn over everything, including the map tooltip.
- A box that starts and ends on the same icon can also fire the game's own EventSystem click, which the dedup guards make harmless but is still a double-handled click.
- Panning is not a bindable game action, so `PanButton` is mod-only and the in-game controls menu will not show it.
- With `FrameLimitAllowWorldSlowdown` on, or a cap below 11, the world runs slow while the game is unfocused. That is the price of the smaller GPU load.

## Status

Version 0.3.5, played against game 0.35.4. The box select, the target keys, the wreck icons and the fixes above are in use in play. The one rough edge left is the double-handled click a drag can produce when it ends on the icon it started from.

0.3.5 follows the map drag rewrite of game 0.35.4: `DynamicMap.MapControls` reads the Input System pointer instead of the Rewired pan axes, so the pan button gate moved to that pointer and the frame-time pan fix was retired. It has not been flown yet.

0.3.4 fixes the select-only and deselect-looked-at keys in the 3D flight HUD, the default HUD in 0.35: the game stops placing and enabling the legacy marker images there, so the key now projects the units onto the screen itself.

0.3.3 writes the mod's default keys again after a game update: the game reloads Rewired's saved maps from its own defaults, which hold no elements for the actions the mod adds at runtime, and the record of written defaults now carries the game version so a stale one is dropped.

0.3.2 is a compatibility release for game 0.35 (Unity 6). Vanilla now returns an icon or nothing from `DynamicMap.TryGetOrAddIcon` and checks every HUD marker lookup, so the three patches that guarded those throws are gone. `DynamicMap.SpawnIconForUnit` became the private `TrySpawnIcon`, which still refuses a disabled unit, so the wreck icon path repeats vanilla's body through the same members. The in-game patch report confirms every target still resolves and every transpiler still finds its call sites.
