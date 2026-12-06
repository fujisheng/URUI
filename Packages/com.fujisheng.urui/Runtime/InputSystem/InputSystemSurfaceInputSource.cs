using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using URUI.Events;
using URUI.Hosting;
using InputTouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace URUI.InputSystem
{
    /// <summary>
    /// 基于 Unity 新 Input System（Touchscreen / Pen / Mouse / Keyboard / IME）的零 GC 默认输入源。
    /// 遵循 Touch -> Pen -> Mouse 分层仲裁并处理同帧点击与滚轮跨平台归一化。
    /// </summary>
    public sealed class InputSystemSurfaceInputSource : ISurfaceInputSource
    {
        struct TrackedTouch
        {
            public int TouchId;
            public int PointerId;
            public Vector2 LastPosition;
            public bool SeenThisFrame;
        }

        readonly List<TrackedTouch> trackedTouches = new List<TrackedTouch>(8);
        readonly InputSystemKeyboardHandler keyboardHandler = new InputSystemKeyboardHandler();

        int nextTouchPointerId = 1;
        bool hasLastMouseState;
        Vector2 lastMousePosition;
        int lastMouseButtons;
        InputModifiers lastMouseModifiers;
        ulong lastPollLayoutVersion;
        bool penActive;
        bool penWasInRange;
        int lastPenButtons;
        Vector2 lastPenPosition;
        ulong lastPenLayoutVersion;

        /// <inheritdoc />
        public void Poll(SurfaceInput input)
        {
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            var modifiers = keyboardHandler.ReadCurrentModifiers();
            var touchHandled = PollTouchscreen(input, modifiers);
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            var penHandled = false;
            if (!touchHandled)
            {
                penHandled = PollPen(input, modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }
            }
            else if (penActive)
            {
                CancelActivePen(input, modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }
            }

            if (touchHandled || penHandled)
            {
                hasLastMouseState = false;
            }
            else
            {
                PollMouse(input, modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }
            }

            keyboardHandler.Poll(input, modifiers, KeyboardForwardMask.All);
        }

        /// <inheritdoc />
        public void OnReset()
        {
            trackedTouches.Clear();
            nextTouchPointerId = 1;
            hasLastMouseState = false;
            penActive = false;
            penWasInRange = false;
            lastPenButtons = 0;
            keyboardHandler.Reset();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            trackedTouches.Clear();
            nextTouchPointerId = 1;
            hasLastMouseState = false;
            penActive = false;
            penWasInRange = false;
            keyboardHandler.Dispose();
        }

        bool PollTouchscreen(SurfaceInput input, InputModifiers modifiers)
        {
            var touchscreen = Touchscreen.current;
            if (touchscreen == null)
            {
                if (trackedTouches.Count > 0)
                {
                    CancelMissingTouches(input, modifiers);
                    return true;
                }
                return false;
            }

            for (var i = 0; i < trackedTouches.Count; i++)
            {
                var entry = trackedTouches[i];
                entry.SeenThisFrame = false;
                trackedTouches[i] = entry;
            }

            var handled = false;
            var touches = touchscreen.touches;
            var count = touches.Count;
            for (var i = 0; i < count; i++)
            {
                var touch = touches[i];
                var phase = touch.phase.ReadValue();
                var wasPressed = touch.press.wasPressedThisFrame;
                var wasReleased = touch.press.wasReleasedThisFrame;
                var touchId = touch.touchId.ReadValue();
                var trackedIdx = FindTrackedTouch(touchId);

                if (phase == InputTouchPhase.None && !wasPressed)
                {
                    continue;
                }

                if (trackedIdx < 0 && !wasPressed &&
                    (phase == InputTouchPhase.Ended || phase == InputTouchPhase.Canceled))
                {
                    continue;
                }

                handled = true;
                var pos = input.Position(touch.position.ReadValue());

                if (wasPressed && wasReleased)
                {
                    var pointerId = trackedIdx >= 0 ? trackedTouches[trackedIdx].PointerId : AllocateTouchPointerId();
                    if (trackedIdx >= 0)
                    {
                        trackedTouches.RemoveAt(trackedIdx);
                    }

                    input.SendPointer(PointerPhase.Down, pos, pointerId, isTouch: true, pressedButtons: 1, modifiers: modifiers);
                    if (!input.HasLoadedDocuments)
                    {
                        return true;
                    }

                    input.SendPointer(PointerPhase.Up, pos, pointerId, isTouch: true, pressedButtons: 0, modifiers: modifiers);
                    if (!input.HasLoadedDocuments)
                    {
                        return true;
                    }
                    continue;
                }

                if ((trackedIdx < 0 && (phase == InputTouchPhase.Began || wasPressed)) ||
                    (trackedIdx >= 0 && wasPressed))
                {
                    int pointerId;
                    if (trackedIdx >= 0)
                    {
                        pointerId = trackedTouches[trackedIdx].PointerId;
                        trackedTouches[trackedIdx] = new TrackedTouch
                        {
                            TouchId = touchId,
                            PointerId = pointerId,
                            LastPosition = pos,
                            SeenThisFrame = true
                        };
                    }
                    else
                    {
                        pointerId = AllocateTouchPointerId();
                        trackedTouches.Add(new TrackedTouch
                        {
                            TouchId = touchId,
                            PointerId = pointerId,
                            LastPosition = pos,
                            SeenThisFrame = true
                        });
                    }

                    input.SendPointer(PointerPhase.Down, pos, pointerId, isTouch: true, pressedButtons: 1, modifiers: modifiers);
                }
                else if (phase == InputTouchPhase.Ended || phase == InputTouchPhase.Canceled || wasReleased)
                {
                    if (trackedIdx >= 0)
                    {
                        var pointerId = trackedTouches[trackedIdx].PointerId;
                        trackedTouches.RemoveAt(trackedIdx);
                        var sendPhase = phase == InputTouchPhase.Canceled ? PointerPhase.Cancel : PointerPhase.Up;
                        input.SendPointer(sendPhase, pos, pointerId, isTouch: true, pressedButtons: 0, modifiers: modifiers);
                    }
                }
                else if (phase == InputTouchPhase.Moved || phase == InputTouchPhase.Stationary ||
                         (phase == InputTouchPhase.Began && trackedIdx >= 0))
                {
                    int pointerId;
                    if (trackedIdx >= 0)
                    {
                        pointerId = trackedTouches[trackedIdx].PointerId;
                        var entry = trackedTouches[trackedIdx];
                        entry.LastPosition = pos;
                        entry.SeenThisFrame = true;
                        trackedTouches[trackedIdx] = entry;
                    }
                    else
                    {
                        pointerId = AllocateTouchPointerId();
                        trackedTouches.Add(new TrackedTouch
                        {
                            TouchId = touchId,
                            PointerId = pointerId,
                            LastPosition = pos,
                            SeenThisFrame = true
                        });
                    }

                    input.PollUnityPointer(pos, pointerId, touch: true, buttons: 1, modifiers: modifiers);
                }

                if (!input.HasLoadedDocuments)
                {
                    return true;
                }
            }

            if (CancelMissingTouches(input, modifiers))
            {
                handled = true;
            }

            if (trackedTouches.Count == 0)
            {
                nextTouchPointerId = 1;
            }

            return handled;
        }

        bool CancelMissingTouches(SurfaceInput input, InputModifiers modifiers)
        {
            var cancelledAny = false;
            for (var i = trackedTouches.Count - 1; i >= 0; i--)
            {
                if (trackedTouches[i].SeenThisFrame)
                {
                    continue;
                }

                var missing = trackedTouches[i];
                trackedTouches.RemoveAt(i);
                cancelledAny = true;
                input.SendPointer(PointerPhase.Cancel, missing.LastPosition, missing.PointerId, isTouch: true, modifiers: modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return true;
                }
            }

            if (trackedTouches.Count == 0)
            {
                nextTouchPointerId = 1;
            }

            return cancelledAny;
        }

        int FindTrackedTouch(int touchId)
        {
            for (var i = 0; i < trackedTouches.Count; i++)
            {
                if (trackedTouches[i].TouchId == touchId)
                {
                    return i;
                }
            }

            return -1;
        }

        int AllocateTouchPointerId()
        {
            var id = nextTouchPointerId;
            nextTouchPointerId = nextTouchPointerId == int.MaxValue ? 1 : nextTouchPointerId + 1;
            return id;
        }

        bool PollPen(SurfaceInput input, InputModifiers modifiers)
        {
            var pen = Pen.current;
            if (pen == null || Screen.width <= 0 || Screen.height <= 0)
            {
                if (penActive)
                {
                    CancelActivePen(input, modifiers);
                    return true;
                }
                return false;
            }

            var tip = pen.tip;
            var barrel = pen.firstBarrelButton;
            var tipPressed = tip != null && tip.isPressed;
            var barrelPressed = barrel != null && barrel.isPressed;
            var hasButtonActivity =
                (tip != null && (tip.wasPressedThisFrame || tip.wasReleasedThisFrame)) ||
                (barrel != null && (barrel.wasPressedThisFrame || barrel.wasReleasedThisFrame));
            var inRange = pen.inRange != null && pen.inRange.isPressed;

            if (penActive && penWasInRange && !inRange)
            {
                CancelActivePen(input, modifiers);
                return true;
            }

            if (!inRange && !tipPressed && !barrelPressed && !hasButtonActivity)
            {
                if (penActive)
                {
                    CancelActivePen(input, modifiers);
                    return true;
                }
                return false;
            }

            var point = input.Position(pen.position.ReadValue());
            var buttons = (tipPressed ? 1 : 0) | (barrelPressed ? 2 : 0);
            var layoutVersion = input.LayoutVersion;

            if (!penActive || point != lastPenPosition || buttons != lastPenButtons || layoutVersion != lastPenLayoutVersion)
            {
                input.PollUnityPointer(point, 0, false, buttons, modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return true;
                }

                lastPenPosition = point;
                lastPenButtons = buttons;
                lastPenLayoutVersion = layoutVersion;
            }

            penActive = true;
            penWasInRange = inRange;

            DispatchPenButton(input, tip, 0, point, buttons, modifiers);
            if (!input.HasLoadedDocuments)
            {
                return true;
            }

            DispatchPenButton(input, barrel, 1, point, buttons, modifiers);
            if (!inRange && !tipPressed && !barrelPressed)
            {
                penActive = false;
                penWasInRange = false;
            }
            return true;
        }

        void CancelActivePen(SurfaceInput input, InputModifiers modifiers)
        {
            penActive = false;
            penWasInRange = false;
            lastPenButtons = 0;
            input.SendPointer(PointerPhase.Cancel, lastPenPosition, 0, false, modifiers: modifiers);
        }

        static void DispatchPenButton(
            SurfaceInput input,
            UnityEngine.InputSystem.Controls.ButtonControl control,
            int buttonIndex,
            Vector2 point,
            int currentButtons,
            InputModifiers modifiers)
        {
            if (control != null)
            {
                InputSystemKeyMap.DispatchPointerButton(
                    input,
                    control.wasPressedThisFrame,
                    control.wasReleasedThisFrame,
                    buttonIndex,
                    point,
                    currentButtons,
                    modifiers);
            }
        }

        void PollMouse(SurfaceInput input, InputModifiers modifiers)
        {
            var mouse = Mouse.current;
            if (mouse == null || Screen.width <= 0 || Screen.height <= 0)
            {
                return;
            }

            var point = input.Position(mouse.position.ReadValue());
            var left = mouse.leftButton;
            var right = mouse.rightButton;
            var middle = mouse.middleButton;
            var buttons = (left.isPressed ? 1 : 0)
                | (right.isPressed ? 2 : 0)
                | (middle.isPressed ? 4 : 0);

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

            DispatchButton(input, left, 0, point, buttons, modifiers);
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            DispatchButton(input, right, 1, point, buttons, modifiers);
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            DispatchButton(input, middle, 2, point, buttons, modifiers);
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            var rawScroll = mouse.scroll.ReadValue();
            if (rawScroll.sqrMagnitude > 0f)
            {
                var scrollTicks = InputSystemKeyMap.NormalizeScrollDelta(rawScroll);
                if (scrollTicks.sqrMagnitude > 0f)
                {
                    input.SendPointer(PointerPhase.Wheel, point, delta: -scrollTicks, modifiers: modifiers);
                }
            }
        }

        static void DispatchButton(
            SurfaceInput input,
            UnityEngine.InputSystem.Controls.ButtonControl buttonControl,
            int buttonIndex,
            Vector2 point,
            int currentButtons,
            InputModifiers modifiers)
        {
            InputSystemKeyMap.DispatchPointerButton(
                input,
                buttonControl.wasPressedThisFrame,
                buttonControl.wasReleasedThisFrame,
                buttonIndex,
                point,
                currentButtons,
                modifiers);
        }
    }
}
