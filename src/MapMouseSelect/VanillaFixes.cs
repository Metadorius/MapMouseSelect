using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using NuclearOption.MissionEditorScripts;
using Rewired;
using UnityEngine;

namespace MapMouseSelect
{
    /// <summary>
    /// Helpers the map and camera patches below carry, so a transpiler only has to swap a call.
    /// </summary>
    internal static class VanillaFixes
    {
        /// <summary>Zeroes the wheel while the cursor is up, the gate two of the four camera states
        /// apply themselves.</summary>
        internal static float WheelWhileCursorUp(float value)
        {
            return Cursor.visible ? 0f : value;
        }

        /// <summary>
        /// The press point the game recorded for the current map drag, the anchor the stick push is measured from.
        /// </summary>
        private static readonly FieldInfo PressStartPos = AccessTools.Field(typeof(DynamicMap), "pressStartPos");

        private static float _stickBase = -1f;
        private static int _stickFrame = -1;

        /// <summary>
        /// The cursor step one frame of the map drag asks for. Since 0.35.4 the game reads the pointer itself and
        /// divides the step by the image's drawn scale, so the old frame-time patch has nothing left to fix; the
        /// step is only swapped for the stick push while Behavior.MapStick is on.
        /// </summary>
        internal static Vector2 PanDragDelta(Vector2 position, Vector2 lastPosition)
        {
            if (!Plugin.MapPanFix.Value || !Plugin.MapStick.Value)
            {
                return position - lastPosition;
            }

            return StickDelta();
        }

        /// <summary>
        /// The map offset one frame of the drag moves by. The game's own step already keeps the map under the
        /// cursor, one for one, so it is scaled by Behavior.MapPanSpeed alone; the stick brings its own speed.
        /// </summary>
        internal static Vector2 PanDrag(Vector2 cursorStep, float drawn)
        {
            if (drawn <= 0f)
            {
                return cursorStep;
            }

            if (!Plugin.MapPanFix.Value || Plugin.MapStick.Value)
            {
                return cursorStep / drawn;
            }

            return cursorStep / drawn * Plugin.MapPanSpeed.Value;
        }

        /// <summary>
        /// What the stick asks the map to do this frame: the cursor's push away from the press point, taken as a speed
        /// and scaled by the frame, so the map keeps moving while the mouse is still. MapStickGain is what each pixel
        /// of push buys, with no ceiling. Nothing moves until the push passes UnitSelection's drag threshold, the same
        /// one the marquee starts on, and the speed counts from that push so it starts at zero rather than stepping.
        /// The map travels opposite the push, because the stick scrolls the view. The result is in screen pixels,
        /// which is the unit the game's drag step is in, scaled by Behavior.MapPanSpeed.
        /// </summary>
        private static Vector2 StickDelta()
        {
            var map = SceneSingleton<DynamicMap>.i;
            var cursor = (Vector2)Input.mousePosition;
            var press = PressStartPos != null && map != null ? (Vector2)PressStartPos.GetValue(map) : cursor;

            // A frame that does not follow the last one is a new press, so the speed counts from that push.
            if (_stickFrame != Time.frameCount - 1)
            {
                _stickBase = -1f;
            }

            _stickFrame = Time.frameCount;

            var push = cursor - press;
            var distance = push.magnitude;
            if (!UnitSelection.DragThresholdPassed(press) || distance <= 0f)
            {
                return Vector2.zero;
            }

            if (_stickBase < 0f)
            {
                _stickBase = distance;
            }

            var speed = (distance - _stickBase) * Plugin.MapStickGain.Value;
            return -push / distance * (speed * Time.unscaledDeltaTime) * Plugin.MapPanSpeed.Value;
        }
    }

    /// <summary>
    /// Fires the onAllDeselected event DynamicMap.DeselectAllIcons forgets. That method clears selectedIcons without
    /// firing either deselect event, and TargetListSelector builds its rows from those two events alone, so every row
    /// survives. CombatHUD.DeselectAll, the unselect-all gesture, goes through the same method. Vanilla reaches it in
    /// normal play: Aircraft.OnStartClient on every respawn, AircraftSelectionMenu.OnEnable for the spawn screen, and
    /// AirbaseMapIcon.ClickIcon. The icon count comes from a prefix, because the body has emptied the list by the time
    /// a postfix runs.
    /// </summary>
    [HarmonyPatch(typeof(DynamicMap), nameof(DynamicMap.DeselectAllIcons))]
    internal static class DynamicMapDeselectAllIconsPatch
    {
        private static readonly System.Reflection.FieldInfo AllDeselected =
            AccessTools.Field(typeof(DynamicMap), "onAllDeselected");

        private static int _icons;

        [HarmonyPrefix]
        private static void Prefix(DynamicMap __instance)
        {
            var selected = __instance.selectedIcons;
            _icons = selected != null ? selected.Count : 0;
        }

        [HarmonyPostfix]
        private static void Postfix(DynamicMap __instance)
        {
            if (_icons == 0)
            {
                return;
            }

            Plugin.Verbose(
                "Dropped the Target List rows with the selection: DeselectAllIcons cleared " + _icons
                + " selected icon(s) without firing onAllDeselected.");

            var cleared = AllDeselected != null ? AllDeselected.GetValue(__instance) as Action : null;
            if (cleared != null)
            {
                cleared();
            }
        }
    }

    /// <summary>
    /// Keeps the wheel out of the camera states that never ask whether they should have it. "Zoom View" is the wheel
    /// they share with the map zoom. CameraChaseState and CameraOrbitState gate theirs on Cursor.visible, up for
    /// every menu, dialog and the map, while CameraCockpitState asks only about the maximized map and CameraTVState
    /// asks nothing. The mask goes in after the axis read, so the stack and the evaluation order stay as they were.
    /// </summary>
    internal static class CameraWheelMask
    {
        internal static IEnumerable<CodeInstruction> Apply(
            IEnumerable<CodeInstruction> instructions, string method, out int masked)
        {
            var getAxis = AccessTools.Method(typeof(Player), nameof(Player.GetAxis), new[] { typeof(string) });
            var mask = AccessTools.Method(typeof(VanillaFixes), nameof(VanillaFixes.WheelWhileCursorUp));

            var patched = 0;
            var result = new List<CodeInstruction>();
            string axis = null;

            foreach (var instruction in instructions)
            {
                result.Add(instruction);

                if (instruction.opcode == OpCodes.Ldstr)
                {
                    axis = instruction.operand as string;
                    continue;
                }

                if (getAxis != null && mask != null && instruction.Calls(getAxis) && axis == "Zoom View")
                {
                    result.Add(new CodeInstruction(OpCodes.Call, mask));
                    patched++;
                }

                axis = null;
            }

            masked = patched;

            if (patched != 1)
            {
                Plugin.Log.LogWarning(
                    "Expected exactly one Zoom View read in " + method + " but found " + patched
                    + ". Scrolling with a menu open, or with the map open in the flyby view, will go on moving the camera.");
            }

            return result;
        }
    }

    /// <summary>The cockpit camera, whose gate asks only whether the map is maximized – a dialog shows the cursor
    /// and leaves the map minimized.</summary>
    [HarmonyPatch(typeof(CameraCockpitState), "UpdateState")]
    internal static class CameraCockpitStateWheelMaskPatch
    {
        /// <summary>Call sites masked, or -1 when the transpiler never ran.</summary>
        internal static int Masked { get; private set; } = -1;

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var result = CameraWheelMask.Apply(instructions, "CameraCockpitState.UpdateState", out var masked);
            Masked = masked;
            return result;
        }
    }

    /// <summary>The flyby camera, which reads the wheel with no gate at all – with the map open, a scroll moved its
    /// field of view as well as zooming the map (confirmed in play 2026-09-21).</summary>
    [HarmonyPatch(typeof(CameraTVState), "UpdateState")]
    internal static class CameraTVStateWheelMaskPatch
    {
        /// <summary>Call sites masked, or -1 when the transpiler never ran.</summary>
        internal static int Masked { get; private set; } = -1;

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var result = CameraWheelMask.Apply(instructions, "CameraTVState.UpdateState", out var masked);
            Masked = masked;
            return result;
        }
    }

    /// <summary>
    /// Hooks the map drag of 0.35.4, which reads the Input System's pointer instead of the Rewired pan axes. The
    /// game's step now subtracts the cursor's own movement divided by the drawn scale, which is the one-for-one pan
    /// this mod used to put back, so the two sites the drag passes through are only kept for MapPanSpeed and
    /// MapStick: the cursor step (the subtraction of the last drag position) and the scale divide.
    /// </summary>
    [HarmonyPatch(typeof(DynamicMap), "MapControls")]
    internal static class MapPanDragPatch
    {
        /// <summary>Scale divide call sites replaced, or -1 when the transpiler never ran.</summary>
        internal static int DivideSites { get; private set; } = -1;

        /// <summary>Cursor step call sites replaced, or -1 when the transpiler never ran.</summary>
        internal static int StepSites { get; private set; } = -1;

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var subtract = AccessTools.Method(
                typeof(Vector2), "op_Subtraction", new[] { typeof(Vector2), typeof(Vector2) });
            var divide = AccessTools.Method(
                typeof(Vector2), "op_Division", new[] { typeof(Vector2), typeof(float) });
            var drag = AccessTools.Method(typeof(VanillaFixes), nameof(VanillaFixes.PanDrag));
            var step = AccessTools.Method(typeof(VanillaFixes), nameof(VanillaFixes.PanDragDelta));

            var list = new List<CodeInstruction>(instructions);
            var divides = 0;
            var steps = 0;

            for (var i = 0; i < list.Count; i++)
            {
                // ldarg.0; ldfld lastDragPos; call op_Subtraction, the cursor step of the drag
                if (step != null
                    && subtract != null
                    && i >= 1
                    && list[i - 1].opcode == OpCodes.Ldfld
                    && list[i - 1].operand is FieldInfo last
                    && last.Name == "lastDragPos"
                    && list[i].Calls(subtract))
                {
                    list[i].operand = step;
                    steps++;
                    continue;
                }

                // the cursor step divided by the image's drawn scale
                if (drag != null && divide != null && list[i].Calls(divide))
                {
                    list[i].operand = drag;
                    divides++;
                }
            }

            DivideSites = divides;
            StepSites = steps;

            if (divides != 1)
            {
                Plugin.Log.LogWarning(
                    "Expected exactly one drag scale divide in DynamicMap.MapControls but found " + divides
                    + ". MapPanSpeed will have no effect.");
            }

            if (steps != 1)
            {
                Plugin.Log.LogWarning(
                    "Expected exactly one drag cursor step in DynamicMap.MapControls but found " + steps
                    + ". MapStick will have no effect.");
            }

            return list;
        }
    }

    /// <summary>
    /// Releases a unit the weapon target list has nothing to say about. CombatHUD.DeSelectUnit returns early when the
    /// target list is empty, skipping the rest of the method, the map icon included. That is this mod's case: a unit
    /// selected in commander view keeps its selection into the cockpit with no list entry, and a wreck can never be a
    /// weapon target. TargetListSelector.ForceDeselect, the pane's exclusion pass and
    /// TargetListSelector_UnitItem.ToggleSelect all route through here and then do nothing. The patch does the map
    /// half instead, through DynamicMap.DeselectIcon.
    /// </summary>
    [HarmonyPatch(typeof(CombatHUD), nameof(CombatHUD.DeSelectUnit))]
    internal static class CombatHudDeSelectUnitPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(CombatHUD __instance, Unit unit)
        {
            if (unit == null)
            {
                return true;
            }

            var targets = __instance.GetTargetList();
            if (targets == null || targets.Count > 0)
            {
                return true;
            }

            var map = SceneSingleton<DynamicMap>.i;
            if (map == null || !DynamicMap.TryGetMapIcon(unit, out _))
            {
                return false;
            }

            Plugin.Verbose("Released " + unit.name + " from the map selection: the weapon list has nothing to drop.");
            map.DeselectIcon(unit);
            return false;
        }
    }

    /// <summary>
    /// Sends every colour rebuild through the unit icon's own update, the only one that knows about the Target List
    /// filters and about wrecks. MapIcon.UpdateColor sets the theme colour and stops, and the filter dimming and wreck
    /// tint live one level down in UnitMapIcon.UpdateColor – so MapIcon.SelectIcon, MapIcon.DeselectIcon,
    /// DynamicMap.UnselectAll, DynamicMap.UpdateUnitFaction and DynamicMap_OnFactionChanged all draw a filtered-out
    /// unit, or a wreck, as if it were alive. The counter stops the update running into itself, and a finalizer rather
    /// than a postfix means an exception cannot leave it raised.
    /// </summary>
    [HarmonyPatch(typeof(UnitMapIcon), "UpdateColor")]
    internal static class UnitMapIconDepthPatch
    {
        internal static int Depth;

        [HarmonyPrefix]
        private static void Prefix()
        {
            Depth++;
        }

        [HarmonyFinalizer]
        private static void Finalizer()
        {
            Depth--;
        }
    }

    /// <summary>
    /// Sends a colour rebuild that bypassed the unit icon's update back through it.
    /// </summary>
    [HarmonyPatch(typeof(MapIcon), nameof(MapIcon.UpdateColor))]
    internal static class MapIconUpdateColorPatch
    {
        [HarmonyPostfix]
        private static void Postfix(MapIcon __instance)
        {
            if (UnitMapIconDepthPatch.Depth == 0 && __instance is UnitMapIcon icon)
            {
                icon.UpdateColor();
            }
        }
    }
}
