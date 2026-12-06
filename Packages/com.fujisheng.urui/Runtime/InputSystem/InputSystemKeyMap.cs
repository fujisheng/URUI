using UnityEngine;
using UnityEngine.InputSystem;
using URUI.Events;
using UnityInputSystem = UnityEngine.InputSystem.InputSystem;

namespace URUI.InputSystem
{
    /// <summary>
    /// 静态只读物理键映射、修饰键读取与跨平台滚轮归一化辅助，确保运行时零 GC 分配。
    /// </summary>
    internal static class InputSystemKeyMap
    {
        internal readonly struct KeyMapping
        {
            public readonly Key InputKey;
            public readonly KeyCode UnityKeyCode;

            public KeyMapping(Key inputKey, KeyCode unityKeyCode)
            {
                InputKey = inputKey;
                UnityKeyCode = unityKeyCode;
            }
        }

        // 与 Native~/bridge_events.cpp::MapKey 支持的物理键完整一一对应。
        internal static readonly KeyMapping[] Mappings =
        {
            new KeyMapping(Key.A, KeyCode.A),
            new KeyMapping(Key.B, KeyCode.B),
            new KeyMapping(Key.C, KeyCode.C),
            new KeyMapping(Key.D, KeyCode.D),
            new KeyMapping(Key.E, KeyCode.E),
            new KeyMapping(Key.F, KeyCode.F),
            new KeyMapping(Key.G, KeyCode.G),
            new KeyMapping(Key.H, KeyCode.H),
            new KeyMapping(Key.I, KeyCode.I),
            new KeyMapping(Key.J, KeyCode.J),
            new KeyMapping(Key.K, KeyCode.K),
            new KeyMapping(Key.L, KeyCode.L),
            new KeyMapping(Key.M, KeyCode.M),
            new KeyMapping(Key.N, KeyCode.N),
            new KeyMapping(Key.O, KeyCode.O),
            new KeyMapping(Key.P, KeyCode.P),
            new KeyMapping(Key.Q, KeyCode.Q),
            new KeyMapping(Key.R, KeyCode.R),
            new KeyMapping(Key.S, KeyCode.S),
            new KeyMapping(Key.T, KeyCode.T),
            new KeyMapping(Key.U, KeyCode.U),
            new KeyMapping(Key.V, KeyCode.V),
            new KeyMapping(Key.W, KeyCode.W),
            new KeyMapping(Key.X, KeyCode.X),
            new KeyMapping(Key.Y, KeyCode.Y),
            new KeyMapping(Key.Z, KeyCode.Z),

            new KeyMapping(Key.Digit0, KeyCode.Alpha0),
            new KeyMapping(Key.Digit1, KeyCode.Alpha1),
            new KeyMapping(Key.Digit2, KeyCode.Alpha2),
            new KeyMapping(Key.Digit3, KeyCode.Alpha3),
            new KeyMapping(Key.Digit4, KeyCode.Alpha4),
            new KeyMapping(Key.Digit5, KeyCode.Alpha5),
            new KeyMapping(Key.Digit6, KeyCode.Alpha6),
            new KeyMapping(Key.Digit7, KeyCode.Alpha7),
            new KeyMapping(Key.Digit8, KeyCode.Alpha8),
            new KeyMapping(Key.Digit9, KeyCode.Alpha9),

            new KeyMapping(Key.Numpad0, KeyCode.Keypad0),
            new KeyMapping(Key.Numpad1, KeyCode.Keypad1),
            new KeyMapping(Key.Numpad2, KeyCode.Keypad2),
            new KeyMapping(Key.Numpad3, KeyCode.Keypad3),
            new KeyMapping(Key.Numpad4, KeyCode.Keypad4),
            new KeyMapping(Key.Numpad5, KeyCode.Keypad5),
            new KeyMapping(Key.Numpad6, KeyCode.Keypad6),
            new KeyMapping(Key.Numpad7, KeyCode.Keypad7),
            new KeyMapping(Key.Numpad8, KeyCode.Keypad8),
            new KeyMapping(Key.Numpad9, KeyCode.Keypad9),
            new KeyMapping(Key.NumpadPeriod, KeyCode.KeypadPeriod),
            new KeyMapping(Key.NumpadDivide, KeyCode.KeypadDivide),
            new KeyMapping(Key.NumpadMultiply, KeyCode.KeypadMultiply),
            new KeyMapping(Key.NumpadMinus, KeyCode.KeypadMinus),
            new KeyMapping(Key.NumpadPlus, KeyCode.KeypadPlus),
            new KeyMapping(Key.NumpadEnter, KeyCode.KeypadEnter),
            new KeyMapping(Key.NumpadEquals, KeyCode.KeypadEquals),

            new KeyMapping(Key.F1, KeyCode.F1),
            new KeyMapping(Key.F2, KeyCode.F2),
            new KeyMapping(Key.F3, KeyCode.F3),
            new KeyMapping(Key.F4, KeyCode.F4),
            new KeyMapping(Key.F5, KeyCode.F5),
            new KeyMapping(Key.F6, KeyCode.F6),
            new KeyMapping(Key.F7, KeyCode.F7),
            new KeyMapping(Key.F8, KeyCode.F8),
            new KeyMapping(Key.F9, KeyCode.F9),
            new KeyMapping(Key.F10, KeyCode.F10),
            new KeyMapping(Key.F11, KeyCode.F11),
            new KeyMapping(Key.F12, KeyCode.F12),
            new KeyMapping(Key.F13, KeyCode.F13),
            new KeyMapping(Key.F14, KeyCode.F14),
            new KeyMapping(Key.F15, KeyCode.F15),

            new KeyMapping(Key.Backspace, KeyCode.Backspace),
            new KeyMapping(Key.Tab, KeyCode.Tab),
            new KeyMapping(Key.Enter, KeyCode.Return),
            new KeyMapping(Key.Escape, KeyCode.Escape),
            new KeyMapping(Key.Space, KeyCode.Space),
            new KeyMapping(Key.Delete, KeyCode.Delete),
            new KeyMapping(Key.UpArrow, KeyCode.UpArrow),
            new KeyMapping(Key.DownArrow, KeyCode.DownArrow),
            new KeyMapping(Key.RightArrow, KeyCode.RightArrow),
            new KeyMapping(Key.LeftArrow, KeyCode.LeftArrow),
            new KeyMapping(Key.Insert, KeyCode.Insert),
            new KeyMapping(Key.Home, KeyCode.Home),
            new KeyMapping(Key.End, KeyCode.End),
            new KeyMapping(Key.PageUp, KeyCode.PageUp),
            new KeyMapping(Key.PageDown, KeyCode.PageDown),

            new KeyMapping(Key.NumLock, KeyCode.Numlock),
            new KeyMapping(Key.CapsLock, KeyCode.CapsLock),
            new KeyMapping(Key.ScrollLock, KeyCode.ScrollLock),
            new KeyMapping(Key.RightShift, KeyCode.RightShift),
            new KeyMapping(Key.LeftShift, KeyCode.LeftShift),
            new KeyMapping(Key.RightCtrl, KeyCode.RightControl),
            new KeyMapping(Key.LeftCtrl, KeyCode.LeftControl),
            new KeyMapping(Key.RightAlt, KeyCode.RightAlt),
            new KeyMapping(Key.LeftAlt, KeyCode.LeftAlt),
            new KeyMapping(Key.LeftMeta, KeyCode.LeftCommand),
            new KeyMapping(Key.RightMeta, KeyCode.RightCommand),
            new KeyMapping(Key.PrintScreen, KeyCode.Print),
            new KeyMapping(Key.Pause, KeyCode.Pause),
            new KeyMapping(Key.ContextMenu, KeyCode.Menu),

            new KeyMapping(Key.Semicolon, KeyCode.Semicolon),
            new KeyMapping(Key.Equals, KeyCode.Equals),
            new KeyMapping(Key.Comma, KeyCode.Comma),
            new KeyMapping(Key.Minus, KeyCode.Minus),
            new KeyMapping(Key.Period, KeyCode.Period),
            new KeyMapping(Key.Slash, KeyCode.Slash),
            new KeyMapping(Key.Backquote, KeyCode.BackQuote),
            new KeyMapping(Key.LeftBracket, KeyCode.LeftBracket),
            new KeyMapping(Key.Backslash, KeyCode.Backslash),
            new KeyMapping(Key.RightBracket, KeyCode.RightBracket),
            new KeyMapping(Key.Quote, KeyCode.Quote),
        };

        internal static InputModifiers ReadModifiers(Keyboard keyboard)
        {
            if (keyboard == null)
            {
                return InputModifiers.None;
            }

            var value = InputModifiers.None;
            if (keyboard.shiftKey.isPressed)
            {
                value |= InputModifiers.Shift;
            }

            if (keyboard.ctrlKey.isPressed)
            {
                value |= InputModifiers.Control;
            }

            if (keyboard.altKey.isPressed)
            {
                value |= InputModifiers.Alt;
            }

            if (keyboard.leftMetaKey.isPressed || keyboard.rightMetaKey.isPressed)
            {
                value |= InputModifiers.Command;
            }

            return value;
        }

        internal static Vector2 NormalizeScrollDelta(Vector2 rawScroll)
        {
            var behavior = UnityInputSystem.settings != null
                ? UnityInputSystem.settings.scrollDeltaBehavior
                : InputSettings.ScrollDeltaBehavior.UniformAcrossAllPlatforms;
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            const bool platformUses120Tick = true;
#else
            const bool platformUses120Tick = false;
#endif
            return NormalizeScrollDelta(rawScroll, behavior, platformUses120Tick);
        }

        internal static Vector2 NormalizeScrollDelta(
            Vector2 rawScroll,
            InputSettings.ScrollDeltaBehavior behavior,
            bool platformUses120Tick)
        {
            // UniformAcrossAllPlatforms 下 InputSystem 已跨平台归一到 [-1, 1]；
            // KeepPlatformSpecificInputRange 下 Windows 原生滚轮每格为 120，需归一到 tick 单位。
            if (behavior == InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange && platformUses120Tick)
            {
                return rawScroll / 120f;
            }

            return rawScroll;
        }

        internal static void DispatchPointerButton(
            Hosting.SurfaceInput input,
            bool pressed,
            bool released,
            int buttonIndex,
            Vector2 point,
            int currentButtons,
            InputModifiers modifiers)
        {
            if (!pressed && !released)
            {
                return;
            }

            if (pressed && released)
            {
                input.SendPointer(PointerPhase.Down, point, button: buttonIndex, pressedButtons: currentButtons | (1 << buttonIndex), modifiers: modifiers);
                if (input.HasLoadedDocuments)
                {
                    input.SendPointer(PointerPhase.Up, point, button: buttonIndex, pressedButtons: currentButtons, modifiers: modifiers);
                }
                return;
            }

            if (pressed)
            {
                input.SendPointer(PointerPhase.Down, point, button: buttonIndex, pressedButtons: currentButtons, modifiers: modifiers);
            }
            else
            {
                input.SendPointer(PointerPhase.Up, point, button: buttonIndex, pressedButtons: currentButtons, modifiers: modifiers);
            }
        }
    }
}
