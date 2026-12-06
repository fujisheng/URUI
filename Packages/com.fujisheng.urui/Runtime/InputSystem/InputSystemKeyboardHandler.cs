using System;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using URUI.Controls;
using URUI.Events;
using URUI.Hosting;
using UnityInputSystem = UnityEngine.InputSystem.InputSystem;

namespace URUI.InputSystem
{
    [Flags]
    internal enum KeyboardForwardMask
    {
        All = 0,
        SuppressSubmit = 1,
        SuppressCancel = 2,
        SuppressArrows = 4,
        SuppressSpace = 8
    }

    /// <summary>
    /// 共用新 Input System 物理键盘、热插拔、字符缓冲与 IME 组合控制器，保持零 GC 稳态轮询。
    /// </summary>
    internal sealed class InputSystemKeyboardHandler : IDisposable
    {
        readonly bool[] heldKeys = new bool[InputSystemKeyMap.Mappings.Length];
        readonly bool[] suppressedHeldKeys = new bool[InputSystemKeyMap.Mappings.Length];
        readonly float[] nextRepeatTimes = new float[InputSystemKeyMap.Mappings.Length];
        readonly StringBuilder textBuffer = new StringBuilder(32);
        readonly Action<char> onTextInputHandler;
        readonly Action<IMECompositionString> onImeCompositionHandler;
        readonly Action<InputDevice, InputDeviceChange> onDeviceChangeHandler;

        int heldKeyCount;
        Keyboard boundKeyboard;
        bool deviceChangeSubscribed;
        bool hasImeUpdate;
        string pendingComposition = "";
        bool lastImeEnabled;
        bool hasLastImeCursorPos;
        Vector2 lastImeCursorPos;

        public InputSystemKeyboardHandler()
        {
            onTextInputHandler = OnTextInput;
            onImeCompositionHandler = OnImeCompositionChange;
            onDeviceChangeHandler = OnDeviceChange;
        }

        public InputModifiers ReadCurrentModifiers()
        {
            return InputSystemKeyMap.ReadModifiers(boundKeyboard ?? Keyboard.current);
        }

        public void Poll(SurfaceInput input, InputModifiers modifiers, KeyboardForwardMask mask = KeyboardForwardMask.All)
        {
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            EnsureDeviceChangeSubscription();
            EnsureKeyboardBinding(input);

            var keyboard = boundKeyboard;
            var isTextInput = input.IsTextInputFocused;
            if (isTextInput || input.HasClipboardFocus)
            {
                input.SyncUnityClipboardFocus();
            }

            if (keyboard != null && input.HasLoadedDocuments)
            {
                var mappings = InputSystemKeyMap.Mappings;
                var anyKey = keyboard.anyKey;
                var hasKeyActivity = anyKey.isPressed || anyKey.wasPressedThisFrame || anyKey.wasReleasedThisFrame;

                if (hasKeyActivity)
                {
                    var now = Time.unscaledTime;
                    for (var i = 0; i < mappings.Length; i++)
                    {
                        var mapping = mappings[i];
                        var control = keyboard[mapping.InputKey];
                        if (control == null)
                        {
                            continue;
                        }

                        var pressed = control.wasPressedThisFrame;
                        var released = control.wasReleasedThisFrame;
                        var held = control.isPressed;

                        if (!pressed && !released && !heldKeys[i])
                        {
                            continue;
                        }

                        var suppressed = IsSuppressed(mapping.UnityKeyCode, mask, input);
                        if (pressed && released)
                        {
                            if (heldKeys[i])
                            {
                                heldKeys[i] = false;
                                suppressedHeldKeys[i] = false;
                                heldKeyCount--;
                            }

                            if (!suppressed)
                            {
                                input.SendUnityKey(mapping.UnityKeyCode, true, modifiers);
                                if (!input.HasLoadedDocuments)
                                {
                                    return;
                                }

                                input.SendUnityKey(mapping.UnityKeyCode, false, modifiers);
                                if (!input.HasLoadedDocuments)
                                {
                                    return;
                                }
                            }

                            continue;
                        }

                        if (pressed)
                        {
                            if (!heldKeys[i])
                            {
                                heldKeys[i] = true;
                                heldKeyCount++;
                            }

                            suppressedHeldKeys[i] = suppressed;
                            if (!suppressed)
                            {
                                input.SendUnityKey(mapping.UnityKeyCode, true, modifiers);
                                if (!input.HasLoadedDocuments)
                                {
                                    return;
                                }
                            }

                            nextRepeatTimes[i] = now + 0.4f;
                        }
                        else if (released)
                        {
                            var releaseSuppressed = suppressed || suppressedHeldKeys[i];
                            if (heldKeys[i])
                            {
                                heldKeys[i] = false;
                                suppressedHeldKeys[i] = false;
                                heldKeyCount--;
                            }

                            if (!releaseSuppressed)
                            {
                                input.SendUnityKey(mapping.UnityKeyCode, false, modifiers);
                                if (!input.HasLoadedDocuments)
                                {
                                    return;
                                }
                            }
                        }
                        else if (heldKeys[i])
                        {
                            if (!held)
                            {
                                var releaseSuppressed = suppressed || suppressedHeldKeys[i];
                                heldKeys[i] = false;
                                suppressedHeldKeys[i] = false;
                                heldKeyCount--;
                                if (!releaseSuppressed)
                                {
                                    input.SendUnityKey(mapping.UnityKeyCode, false, modifiers);
                                    if (!input.HasLoadedDocuments)
                                    {
                                        return;
                                    }
                                }
                            }
                            else if (now >= nextRepeatTimes[i] && !suppressed && !suppressedHeldKeys[i])
                            {
                                input.SendUnityKey(mapping.UnityKeyCode, true, modifiers);
                                if (!input.HasLoadedDocuments)
                                {
                                    return;
                                }

                                nextRepeatTimes[i] = now + 0.05f;
                            }
                        }
                    }
                }
                else if (heldKeyCount > 0)
                {
                    for (var i = 0; i < mappings.Length; i++)
                    {
                        if (!heldKeys[i])
                        {
                            continue;
                        }

                        var mapping = mappings[i];
                        var control = keyboard[mapping.InputKey];
                        if (control == null || control.wasReleasedThisFrame || !control.isPressed)
                        {
                            var releaseSuppressed = suppressedHeldKeys[i] || IsSuppressed(mapping.UnityKeyCode, mask, input);
                            heldKeys[i] = false;
                            suppressedHeldKeys[i] = false;
                            heldKeyCount--;
                            if (!releaseSuppressed)
                            {
                                input.SendUnityKey(mapping.UnityKeyCode, false, modifiers);
                                if (!input.HasLoadedDocuments)
                                {
                                    return;
                                }
                            }
                        }
                    }
                }
            }

            if (!input.HasLoadedDocuments)
            {
                return;
            }

            if (isTextInput || input.HasClipboardFocus)
            {
                input.FlushUnityClipboard();
            }

            if (hasImeUpdate || textBuffer.Length > 0)
            {
                var committed = textBuffer.Length > 0 ? textBuffer.ToString() : "";
                textBuffer.Clear();
                string nextComposition;
                if (hasImeUpdate)
                {
                    nextComposition = pendingComposition;
                }
                else if (committed.Length > 0 && input.HasActiveComposition)
                {
                    // InputSystem 可能在上一帧先到达 TextEvent，再在下一帧到达空 IMECompositionEvent；先提交避免吞字。
                    nextComposition = "";
                }
                else
                {
                    nextComposition = input.HasActiveComposition ? input.CurrentComposition : "";
                }
                hasImeUpdate = false;
                pendingComposition = nextComposition;
                input.UpdateCompositionState(nextComposition, committed);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }
            }

            var isTextInputNow = input.IsEditableTextInputFocused;
            if (boundKeyboard != null)
            {
                if (isTextInputNow != lastImeEnabled)
                {
                    boundKeyboard.SetIMEEnabled(isTextInputNow);
                    lastImeEnabled = isTextInputNow;
                    if (!isTextInputNow)
                    {
                        hasLastImeCursorPos = false;
                    }
                }

                if (isTextInputNow)
                {
                    var field = input.FocusedElement;
                    if (field != null && field.HasLayout && input.SurfaceWidth > 0 && input.SurfaceHeight > 0)
                    {
                        var bounds = field.WorldBound;
                        var scaleX = (float)Screen.width / input.SurfaceWidth;
                        var scaleY = (float)Screen.height / input.SurfaceHeight;
                        // Keyboard.SetIMECursorPosition 使用左上角为原点的像素坐标（Y 向下为正），与 URUI 文档坐标方向一致。
                        var cursorPos = new Vector2(bounds.x * scaleX, bounds.yMax * scaleY);
                        if (!hasLastImeCursorPos || cursorPos != lastImeCursorPos)
                        {
                            boundKeyboard.SetIMECursorPosition(cursorPos);
                            lastImeCursorPos = cursorPos;
                            hasLastImeCursorPos = true;
                        }
                    }
                }
            }
        }

        public void Reset()
        {
            if (boundKeyboard != null && lastImeEnabled)
            {
                boundKeyboard.SetIMEEnabled(false);
            }

            lastImeEnabled = false;
            hasLastImeCursorPos = false;
            hasImeUpdate = false;
            pendingComposition = "";
            textBuffer.Clear();
            Array.Clear(heldKeys, 0, heldKeys.Length);
            Array.Clear(suppressedHeldKeys, 0, suppressedHeldKeys.Length);
            Array.Clear(nextRepeatTimes, 0, nextRepeatTimes.Length);
            heldKeyCount = 0;
            UnbindKeyboard();
            UnsubscribeDeviceChange();
        }

        public void Dispose()
        {
            Reset();
        }

        static bool IsSuppressed(KeyCode key, KeyboardForwardMask mask, SurfaceInput input)
        {
            if (mask == KeyboardForwardMask.All)
            {
                return false;
            }

            if ((mask & KeyboardForwardMask.SuppressSubmit) != 0 &&
                (key == KeyCode.Return || key == KeyCode.KeypadEnter))
            {
                return true;
            }

            if ((mask & KeyboardForwardMask.SuppressSpace) != 0 && key == KeyCode.Space)
            {
                return true;
            }

            if ((mask & KeyboardForwardMask.SuppressCancel) != 0 && key == KeyCode.Escape)
            {
                return true;
            }

            if ((mask & KeyboardForwardMask.SuppressArrows) != 0 &&
                (key == KeyCode.LeftArrow || key == KeyCode.RightArrow ||
                 key == KeyCode.UpArrow || key == KeyCode.DownArrow))
            {
                return !(input.FocusedElement is ITextInputControl);
            }

            return false;
        }

        void EnsureDeviceChangeSubscription()
        {
            if (!deviceChangeSubscribed)
            {
                UnityInputSystem.onDeviceChange += onDeviceChangeHandler;
                deviceChangeSubscribed = true;
            }
        }

        void UnsubscribeDeviceChange()
        {
            if (deviceChangeSubscribed)
            {
                UnityInputSystem.onDeviceChange -= onDeviceChangeHandler;
                deviceChangeSubscribed = false;
            }
        }

        void EnsureKeyboardBinding(SurfaceInput input)
        {
            if (boundKeyboard == null && heldKeyCount > 0)
            {
                ReleaseHeldKeys(input);
                if (input != null && !input.HasLoadedDocuments)
                {
                    return;
                }
            }

            var current = Keyboard.current;
            if (ReferenceEquals(boundKeyboard, current))
            {
                return;
            }

            if (boundKeyboard != null && heldKeyCount > 0)
            {
                ReleaseHeldKeys(input);
                if (input != null && !input.HasLoadedDocuments)
                {
                    return;
                }
            }

            UnbindKeyboard();
            if (current != null && current.added)
            {
                boundKeyboard = current;
                boundKeyboard.onTextInput += onTextInputHandler;
                boundKeyboard.onIMECompositionChange += onImeCompositionHandler;
                lastImeEnabled = false;
                hasLastImeCursorPos = false;
            }
        }

        void ReleaseHeldKeys(SurfaceInput input)
        {
            var mappings = InputSystemKeyMap.Mappings;
            for (var i = 0; i < mappings.Length; i++)
            {
                if (!heldKeys[i])
                {
                    continue;
                }

                var releaseSuppressed = suppressedHeldKeys[i];
                heldKeys[i] = false;
                suppressedHeldKeys[i] = false;
                heldKeyCount--;
                if (!releaseSuppressed && input != null && input.HasLoadedDocuments)
                {
                    input.SendUnityKey(mappings[i].UnityKeyCode, false, InputModifiers.None);
                }
            }
        }

        void UnbindKeyboard()
        {
            if (boundKeyboard == null)
            {
                return;
            }

            if (lastImeEnabled)
            {
                try
                {
                    boundKeyboard.SetIMEEnabled(false);
                }
                catch
                {
                    // 设备已断开或销毁时忽略关闭命令异常。
                }
            }

            boundKeyboard.onTextInput -= onTextInputHandler;
            boundKeyboard.onIMECompositionChange -= onImeCompositionHandler;
            boundKeyboard = null;
            lastImeEnabled = false;
            hasLastImeCursorPos = false;
        }

        void OnTextInput(char character)
        {
            if (character == '\0' || character == '\b' || character == '\r' || character == '\n' || character < 0x20)
            {
                return;
            }

            textBuffer.Append(character);
        }

        void OnImeCompositionChange(IMECompositionString composition)
        {
            pendingComposition = composition.Count == 0 ? "" : composition.ToString();
            hasImeUpdate = true;
        }

        void OnDeviceChange(InputDevice device, InputDeviceChange change)
        {
            if (boundKeyboard != null && ReferenceEquals(device, boundKeyboard) &&
                (change == InputDeviceChange.Removed ||
                 change == InputDeviceChange.Disconnected ||
                 change == InputDeviceChange.Disabled))
            {
                UnbindKeyboard();
            }
        }
    }
}
