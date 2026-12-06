using System;
using System.Collections.Generic;
using UnityEngine;
using URUI.Events;
#if ENABLE_LEGACY_INPUT_MANAGER
using UnityInput = UnityEngine.Input;
#endif

namespace URUI.Hosting
{
    /// <summary>
    /// 基于旧 UnityEngine.Input 的零 GC 轮询输入源；仅在 ENABLE_LEGACY_INPUT_MANAGER 下编译具体轮询逻辑。
    /// </summary>
    internal sealed class LegacyUnityInputSource : ISurfaceInputSource
    {
#if ENABLE_LEGACY_INPUT_MANAGER
        static readonly KeyCode[] keys = PhysicalKeys();
        readonly bool[] heldFlags = new bool[keys.Length];
        readonly float[] nextRepeatTime = new float[keys.Length];
        int heldCount;
        bool hasLastMouseState;
        Vector2 lastMousePosition;
        int lastMouseButtons;
        InputModifiers lastMouseModifiers;
        ulong lastPollLayoutVersion;
        bool hasLastImeCursorPos;
        Vector2 lastImeCursorPos;

        public void Poll(SurfaceInput input)
        {
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            var modifiers = CurrentModifiers();
            if (UnityInput.touchCount > 0)
            {
                hasLastMouseState = false;
                for (var i = 0; i < UnityInput.touchCount; i++)
                {
                    var touch = UnityInput.GetTouch(i);
                    var phase = touch.phase == TouchPhase.Began ? PointerPhase.Down
                        : touch.phase == TouchPhase.Ended ? PointerPhase.Up
                        : touch.phase == TouchPhase.Canceled ? PointerPhase.Cancel : PointerPhase.Move;
                    if (phase == PointerPhase.Move)
                    {
                        input.PollUnityPointer(input.Position(touch.position), checked(touch.fingerId + 1), true, 0, modifiers);
                    }
                    else
                    {
                        input.SendPointer(phase, input.Position(touch.position), checked(touch.fingerId + 1), true, modifiers: modifiers);
                    }

                    if (!input.HasLoadedDocuments)
                    {
                        return;
                    }
                }
            }
            else if (Screen.width > 0 && Screen.height > 0)
            {
                var point = input.Position(UnityInput.mousePosition);
                var buttons = 0;
                for (var b = 0; b < 3; b++)
                {
                    if (UnityInput.GetMouseButton(b))
                    {
                        buttons |= 1 << b;
                    }
                }

                var layoutVersion = input.LayoutVersion;
                if (!hasLastMouseState || point != lastMousePosition || buttons != lastMouseButtons ||
                    modifiers != lastMouseModifiers || layoutVersion != lastPollLayoutVersion)
                {
                    input.PollUnityPointer(point, 0, false, buttons, modifiers);
                    if (!input.HasLoadedDocuments)
                    {
                        return;
                    }

                    lastMousePosition = point;
                    lastMouseButtons = buttons;
                    lastMouseModifiers = modifiers;
                    lastPollLayoutVersion = layoutVersion;
                    hasLastMouseState = true;
                }

                for (var b = 0; b < 3; b++)
                {
                    if (UnityInput.GetMouseButtonDown(b))
                    {
                        input.SendPointer(PointerPhase.Down, point, button: b, pressedButtons: buttons, modifiers: modifiers);
                        if (!input.HasLoadedDocuments)
                        {
                            return;
                        }
                    }

                    if (UnityInput.GetMouseButtonUp(b))
                    {
                        input.SendPointer(PointerPhase.Up, point, button: b, pressedButtons: buttons, modifiers: modifiers);
                        if (!input.HasLoadedDocuments)
                        {
                            return;
                        }
                    }
                }

                if (UnityInput.mouseScrollDelta.sqrMagnitude > 0)
                {
                    input.SendPointer(PointerPhase.Wheel, point, delta: -UnityInput.mouseScrollDelta, modifiers: modifiers);
                }
            }

            if (!input.HasLoadedDocuments)
            {
                return;
            }

            var isTextInput = input.IsTextInputFocused;
            if (isTextInput || input.HasClipboardFocus)
            {
                input.SyncUnityClipboardFocus();
            }

            var hasKeyActivity = UnityInput.anyKey || UnityInput.anyKeyDown;
            if (hasKeyActivity)
            {
                var now = Time.unscaledTime;
                for (var i = 0; i < keys.Length; i++)
                {
                    var key = keys[i];
                    if (UnityInput.GetKeyDown(key))
                    {
                        if (!heldFlags[i])
                        {
                            heldFlags[i] = true;
                            heldCount++;
                        }
                        input.SendUnityKey(key, true, modifiers);
                        if (!input.HasLoadedDocuments)
                        {
                            return;
                        }
                        nextRepeatTime[i] = now + 0.4f;
                    }
                    else if (UnityInput.GetKeyUp(key))
                    {
                        if (heldFlags[i])
                        {
                            heldFlags[i] = false;
                            heldCount--;
                        }
                        input.SendUnityKey(key, false, modifiers);
                    }
                    else if (heldFlags[i] && UnityInput.GetKey(key) && now >= nextRepeatTime[i])
                    {
                        input.SendUnityKey(key, true, modifiers);
                        if (!input.HasLoadedDocuments)
                        {
                            return;
                        }
                        nextRepeatTime[i] = now + 0.05f;
                    }

                    if (!input.HasLoadedDocuments)
                    {
                        return;
                    }
                }
            }
            else if (heldCount > 0)
            {
                for (var i = 0; i < keys.Length; i++)
                {
                    if (!heldFlags[i])
                    {
                        continue;
                    }

                    var key = keys[i];
                    if (UnityInput.GetKeyUp(key) || !UnityInput.GetKey(key))
                    {
                        heldFlags[i] = false;
                        heldCount--;
                        input.SendUnityKey(key, false, modifiers);
                        if (!input.HasLoadedDocuments)
                        {
                            return;
                        }
                    }
                }
            }

            if (isTextInput || input.HasClipboardFocus)
            {
                input.FlushUnityClipboard();
            }

            if (hasKeyActivity || isTextInput || input.HasActiveComposition)
            {
                var nextComposition = UnityInput.compositionString ?? "";
                var committed = UnityInput.inputString ?? "";
                input.UpdateCompositionState(nextComposition, committed);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }
            }

            if (hasKeyActivity || isTextInput)
            {
                var field = input.FocusedElement;
                if (field != null && field.HasLayout && input.SurfaceWidth > 0 && input.SurfaceHeight > 0)
                {
                    var bounds = field.WorldBound;
                    var scaleX = (float)Screen.width / input.SurfaceWidth;
                    var scaleY = (float)Screen.height / input.SurfaceHeight;
                    var cursorPos = new Vector2(bounds.x * scaleX, Screen.height - bounds.yMax * scaleY);
                    if (!hasLastImeCursorPos || cursorPos != lastImeCursorPos)
                    {
                        UnityInput.compositionCursorPos = cursorPos;
                        lastImeCursorPos = cursorPos;
                        hasLastImeCursorPos = true;
                    }
                }
            }
        }

        public void OnReset()
        {
            Array.Clear(heldFlags, 0, heldFlags.Length);
            Array.Clear(nextRepeatTime, 0, nextRepeatTime.Length);
            heldCount = 0;
            hasLastMouseState = false;
            hasLastImeCursorPos = false;
        }

        public void Dispose()
        {
            OnReset();
        }

        static KeyCode[] PhysicalKeys()
        {
            var result = new List<KeyCode>();
            var seen = new HashSet<int>();
            foreach (KeyCode key in Enum.GetValues(typeof(KeyCode)))
            {
                if ((int)key > 0 && (int)key < 324 && seen.Add((int)key))
                {
                    result.Add(key);
                }
            }

            return result.ToArray();
        }

        static InputModifiers CurrentModifiers()
        {
            InputModifiers value = 0;
            if (UnityInput.GetKey(KeyCode.LeftShift) || UnityInput.GetKey(KeyCode.RightShift))
            {
                value |= InputModifiers.Shift;
            }

            if (UnityInput.GetKey(KeyCode.LeftControl) || UnityInput.GetKey(KeyCode.RightControl))
            {
                value |= InputModifiers.Control;
            }

            if (UnityInput.GetKey(KeyCode.LeftAlt) || UnityInput.GetKey(KeyCode.RightAlt))
            {
                value |= InputModifiers.Alt;
            }

            if (UnityInput.GetKey(KeyCode.LeftCommand) || UnityInput.GetKey(KeyCode.RightCommand))
            {
                value |= InputModifiers.Command;
            }

            return value;
        }
#else
        public void Poll(SurfaceInput input) { }
        public void OnReset() { }
        public void Dispose() { }
#endif
    }
}
