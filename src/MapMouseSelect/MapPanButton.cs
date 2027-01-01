using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace MapMouseSelect
{
    /// <summary>Which mouse button pans the tactical map – Unity's button index for
    /// <see cref="Input.GetMouseButton"/>.</summary>
    public enum MapPanButton
    {
        Left = 0,
        Right = 1,
        Middle = 2
    }

    internal static class PanButtonCompat
    {
        /// <summary>Whether the configured pan button is held.</summary>
        internal static bool GetMouseButton(int vanillaButtonIndex)
        {
            return Held(Configured(vanillaButtonIndex));
        }

        /// <summary>Stands in for the Input System press gate of the map drag, so PanButton picks the button that
        /// drags the map. A pointer that is not a mouse, a touch or a pen, keeps its own press.</summary>
        internal static bool PointerPressed(ButtonControl vanilla)
        {
            if (vanilla == null || !(vanilla.device is Mouse))
            {
                return vanilla != null && vanilla.isPressed;
            }

            return Held(Configured(0));
        }

        /// <summary>The frame the configured pan button went down, standing in for the same gate.</summary>
        internal static bool PointerPressedThisFrame(ButtonControl vanilla)
        {
            if (vanilla == null || !(vanilla.device is Mouse))
            {
                return vanilla != null && vanilla.wasPressedThisFrame;
            }

            var button = Configured(0);
            var mouse = Mouse.current;
            if (mouse == null)
            {
                return Input.GetMouseButtonDown((int)button);
            }

            switch (button)
            {
                case MapPanButton.Left:
                    return mouse.leftButton.wasPressedThisFrame;
                case MapPanButton.Right:
                    return mouse.rightButton.wasPressedThisFrame;
                default:
                    return mouse.middleButton.wasPressedThisFrame;
            }
        }

        private static MapPanButton Configured(int vanillaButtonIndex)
        {
            return Plugin.PanButton != null ? Plugin.PanButton.Value : (MapPanButton)vanillaButtonIndex;
        }

        private static bool Held(MapPanButton button)
        {
            var mouse = Mouse.current;
            if (mouse == null)
            {
                return Input.GetMouseButton((int)button);
            }

            switch (button)
            {
                case MapPanButton.Left:
                    return mouse.leftButton.isPressed;
                case MapPanButton.Right:
                    return mouse.rightButton.isPressed;
                default:
                    return mouse.middleButton.isPressed;
            }
        }
    }
}
