using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MapMouseSelect
{
    /// <summary>
    /// Wrappers over the private vanilla members the mod needs verbatim, so their rules are not copied here and kept
    /// in step by hand. DynamicMap.SelectFromMap is the map half of the Select action's handler: the icon with the
    /// smallest squared distance to the cursor among those its filters allow. DynamicMap.JumpCameraTo is the
    /// commander's camera jump. Select is the keyboard and gamepad action - a mouse click reaches a map icon through
    /// its EventSystem handler. AccessTools returns null rather than throwing, so a rename costs a logged warning.
    /// </summary>
    internal static class VanillaCalls
    {
        private static MethodInfo _selectFromMap;
        private static MethodInfo _jumpCameraTo;
        private static MethodInfo _trySpawnIcon;
        private static FieldInfo _iconLookup;
        private static FieldInfo _selectSound;
        private static FieldInfo _deselectSound;
        private static FieldInfo _markers;
        private static bool _selectFromMapResolved;
        private static bool _jumpCameraToResolved;
        private static bool _trySpawnIconResolved;
        private static bool _selectSoundResolved;
        private static bool _deselectSoundResolved;
        private static bool _markersResolved;

        /// <summary>Vanilla's own "shift is held" test, both keys, as UnitMapIcon.ClickIcon writes it.</summary>
        internal static bool ShiftHeld()
        {
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        }

        /// <summary>Vanilla's map selection for the Select action, including the click it issues.</summary>
        internal static void SelectFromMap(DynamicMap map)
        {
            if (!_selectFromMapResolved)
            {
                _selectFromMapResolved = true;
                _selectFromMap = Resolve(typeof(DynamicMap), "SelectFromMap", null);
            }

            Invoke(_selectFromMap, map);
        }

        /// <summary>Every HUD marker on screen. CombatHUD keeps them in a field rather than an accessor, so this
        /// reads state instead of calling vanilla.</summary>
        internal static List<HUDUnitMarker> Markers(CombatHUD hud)
        {
            if (hud == null)
            {
                return null;
            }

            if (!_markersResolved)
            {
                _markersResolved = true;
                _markers = AccessTools.Field(typeof(CombatHUD), "markers");
                if (_markers == null)
                {
                    Plugin.Log.LogWarning(
                        "Could not find CombatHUD.markers, so the select-only key will not see the target "
                        + "designator. The game may have changed.");
                }
            }

            return _markers != null ? _markers.GetValue(hud) as List<HUDUnitMarker> : null;
        }

        /// <summary>
        /// Vanilla's icon creation for a single unit. Since 0.35 it is TrySpawnIcon, which politely returns false for
        /// a unit it will not give an icon, a disabled one included. That last refusal is wrong for a wreck this mod
        /// keeps on the map, so that case repeats the method's body without the test, through the same members.
        /// </summary>
        internal static bool SpawnIconForUnit(DynamicMap map, Unit unit)
        {
            if (map == null || unit == null || map.unitMapIconPrefab == null || map.iconLayer == null)
            {
                return false;
            }

            if (!_trySpawnIconResolved)
            {
                _trySpawnIconResolved = true;
                _trySpawnIcon = AccessTools.Method(typeof(DynamicMap), "TrySpawnIcon");
                if (_trySpawnIcon == null)
                {
                    Plugin.Log.LogWarning(
                        "Could not find DynamicMap.TrySpawnIcon. A wreck the game never gave a map icon will stay "
                        + "without one. The game may have changed.");
                }
            }

            if (_trySpawnIcon != null)
            {
                var args = new object[] { unit, null };
                if ((bool)_trySpawnIcon.Invoke(map, args))
                {
                    return true;
                }
            }

            if (!unit.disabled || unit.definition == null || unit.definition.mapIconSize <= 0f)
            {
                return false;
            }

            if (_iconLookup == null)
            {
                _iconLookup = AccessTools.Field(typeof(DynamicMap), "iconLookup");
            }

            var lookup = _iconLookup != null ? _iconLookup.GetValue(map) as Dictionary<Unit, UnitMapIcon> : null;
            if (lookup == null || lookup.ContainsKey(unit))
            {
                return false;
            }

            var icon = UnityEngine.Object.Instantiate(map.unitMapIconPrefab, map.iconLayer.transform);
            icon.transform.localScale = Vector3.one;
            icon.SetIcon(unit);
            map.mapIcons.Add(icon);
            lookup.Add(unit, icon);

            var hud = SceneSingleton<CombatHUD>.i;
            if (hud != null)
            {
                hud.CreateMarker(unit.persistentID);
            }

            return true;
        }

        /// <summary>Vanilla's commander camera jump, the call its own Jump Map branch makes.</summary>
        internal static bool JumpCameraTo(DynamicMap map, GlobalPosition position)
        {
            if (!_jumpCameraToResolved)
            {
                _jumpCameraToResolved = true;
                _jumpCameraTo = Resolve(typeof(DynamicMap), "JumpCameraTo", new[] { typeof(GlobalPosition) });
            }

            if (_jumpCameraTo == null)
            {
                return false;
            }

            Invoke(_jumpCameraTo, map, position);
            return true;
        }

        /// <summary>Plays the clip CombatHUD uses for a selection, once for a whole gesture.</summary>
        internal static void PlaySelectSound(CombatHUD hud)
        {
            PlaySound(hud, ref _selectSound, ref _selectSoundResolved, "selectSound");
        }

        /// <summary>The same for a removal. CombatHUD.DeSelectUnit plays it for a single unit.</summary>
        internal static void PlayDeselectSound(CombatHUD hud)
        {
            PlaySound(hud, ref _deselectSound, ref _deselectSoundResolved, "deselectSound");
        }

        /// <summary>Both clips are private serialized fields on CombatHUD, each looked up once.</summary>
        private static void PlaySound(CombatHUD hud, ref FieldInfo field, ref bool resolved, string name)
        {
            if (hud == null || SoundManager.i == null)
            {
                return;
            }

            if (!resolved)
            {
                resolved = true;
                field = AccessTools.Field(typeof(CombatHUD), name);
                if (field == null)
                {
                    Plugin.Log.LogWarning(
                        "Could not find CombatHUD." + name + ", so a marquee will be silent for it. "
                        + "The game may have changed.");
                }
            }

            var clip = field != null ? field.GetValue(hud) as AudioClip : null;
            if (clip != null)
            {
                SoundManager.PlayInterfaceOneShot(clip);
            }
        }

        private static MethodInfo Resolve(Type type, string name, Type[] parameters)
        {
            var method = AccessTools.Method(type, name, parameters);
            if (method == null)
            {
                Plugin.Log.LogWarning(
                    "Could not find " + type.Name + "." + name + ", so the action that uses it is "
                    + "disabled. The game may have changed.");
            }
            return method;
        }

        private static void Invoke(MethodInfo method, object instance, params object[] arguments)
        {
            if (method != null)
            {
                method.Invoke(instance, arguments);
            }
        }
    }
}
