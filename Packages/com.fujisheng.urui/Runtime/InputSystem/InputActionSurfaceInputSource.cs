using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using URUI.Controls;
using URUI.Events;
using URUI.Hosting;

namespace URUI.InputSystem
{
    /// <summary>
    /// 基于 InputActionMap / InputActionAsset 的 URUI 输入源，支持自定义按键绑定、手柄方向导航与文本编辑并存。
    /// </summary>
    public sealed class InputActionSurfaceInputSource : ISurfaceInputSource
    {
        readonly InputActionMap ownedActionMap;
        readonly InputAction pointAction;
        readonly InputAction clickAction;
        readonly InputAction rightClickAction;
        readonly InputAction middleClickAction;
        readonly InputAction scrollWheelAction;
        readonly InputAction navigateAction;
        readonly InputAction submitAction;
        readonly InputAction cancelAction;
        readonly bool enableKeyboardTextAndIme;
        readonly InputSystemKeyboardHandler keyboardHandler;

        bool hasLastPointerState;
        Vector2 lastPointerPosition;
        int lastPointerButtons;
        InputModifiers lastModifiers;
        ulong lastPollLayoutVersion;
        NavigationDirection? lastNavDirection;
        float nextNavRepeatTime;
        bool disposed;

        /// <summary>手柄/摇杆触发焦点导航的最小死区阈值。</summary>
        public float NavigateDeadzone { get; set; } = 0.5f;

        /// <summary>持续推杆时的首次重复导航延迟（秒）。</summary>
        public float NavigateRepeatDelay { get; set; } = 0.45f;

        /// <summary>持续推杆进入连续滚动/跳转后的重复间隔（秒）。</summary>
        public float NavigateRepeatInterval { get; set; } = 0.15f;

        /// <summary>
        /// 从指定 <see cref="InputActionMap"/> 读取标准 UI 动作（Point/Click/RightClick/MiddleClick/ScrollWheel/Navigate/Submit/Cancel）。
        /// </summary>
        public InputActionSurfaceInputSource(
            InputActionMap uiActionMap,
            bool ownsActionMapEnable = false,
            bool enableKeyboardTextAndIme = true)
            : this(
                FindOptional(uiActionMap, "Point"),
                FindOptional(uiActionMap, "Click"),
                FindOptional(uiActionMap, "RightClick"),
                FindOptional(uiActionMap, "MiddleClick"),
                FindOptional(uiActionMap, "ScrollWheel"),
                FindOptional(uiActionMap, "Navigate"),
                FindOptional(uiActionMap, "Submit"),
                FindOptional(uiActionMap, "Cancel"),
                enableKeyboardTextAndIme)
        {
            if (uiActionMap == null)
            {
                throw new ArgumentNullException(nameof(uiActionMap));
            }

            if (ownsActionMapEnable)
            {
                ownedActionMap = uiActionMap;
                ownedActionMap.Enable();
            }
        }

        /// <summary>
        /// 从 <see cref="InputActionAsset"/> 按名称查找 UI ActionMap 并装配输入源。
        /// </summary>
        public InputActionSurfaceInputSource(
            InputActionAsset asset,
            string actionMapName = "UI",
            bool ownsActionMapEnable = false,
            bool enableKeyboardTextAndIme = true)
            : this(
                ResolveActionMap(asset, actionMapName),
                ownsActionMapEnable,
                enableKeyboardTextAndIme)
        {
        }

        /// <summary>
        /// 使用显式指定的各个可选 <see cref="InputAction"/> 构造输入源（未绑定的动作传 null 即自动跳过）。
        /// </summary>
        public InputActionSurfaceInputSource(
            InputAction point = null,
            InputAction click = null,
            InputAction rightClick = null,
            InputAction middleClick = null,
            InputAction scrollWheel = null,
            InputAction navigate = null,
            InputAction submit = null,
            InputAction cancel = null,
            bool enableKeyboardTextAndIme = true)
        {
            pointAction = point;
            clickAction = click;
            rightClickAction = rightClick;
            middleClickAction = middleClick;
            scrollWheelAction = scrollWheel;
            navigateAction = navigate;
            submitAction = submit;
            cancelAction = cancel;
            this.enableKeyboardTextAndIme = enableKeyboardTextAndIme;
            keyboardHandler = enableKeyboardTextAndIme ? new InputSystemKeyboardHandler() : null;
        }

        /// <inheritdoc />
        public void Poll(SurfaceInput input)
        {
            if (disposed || !input.HasLoadedDocuments)
            {
                return;
            }

            var modifiers = keyboardHandler != null ? keyboardHandler.ReadCurrentModifiers() : InputModifiers.None;

            if (pointAction != null && pointAction.enabled && Screen.width > 0 && Screen.height > 0)
            {
                var point = input.Position(pointAction.ReadValue<Vector2>());
                var buttons = (IsActionPressed(clickAction) ? 1 : 0)
                    | (IsActionPressed(rightClickAction) ? 2 : 0)
                    | (IsActionPressed(middleClickAction) ? 4 : 0);

                var layoutVersion = input.LayoutVersion;
                if (!hasLastPointerState || point != lastPointerPosition || buttons != lastPointerButtons ||
                    modifiers != lastModifiers || layoutVersion != lastPollLayoutVersion)
                {
                    input.PollUnityPointer(point, 0, false, buttons, modifiers);
                    if (!input.HasLoadedDocuments)
                    {
                        return;
                    }

                    lastPointerPosition = point;
                    lastPointerButtons = buttons;
                    lastModifiers = modifiers;
                    lastPollLayoutVersion = layoutVersion;
                    hasLastPointerState = true;
                }

                DispatchActionButton(input, clickAction, 0, point, buttons, modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }

                DispatchActionButton(input, rightClickAction, 1, point, buttons, modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }

                DispatchActionButton(input, middleClickAction, 2, point, buttons, modifiers);
                if (!input.HasLoadedDocuments)
                {
                    return;
                }

                if (scrollWheelAction != null && scrollWheelAction.enabled)
                {
                    var rawScroll = scrollWheelAction.ReadValue<Vector2>();
                    if (rawScroll.sqrMagnitude > 0f)
                    {
                        var scrollTicks = InputSystemKeyMap.NormalizeScrollDelta(rawScroll);
                        if (scrollTicks.sqrMagnitude > 0f)
                        {
                            input.SendPointer(PointerPhase.Wheel, point, delta: -scrollTicks, modifiers: modifiers);
                            if (!input.HasLoadedDocuments)
                            {
                                return;
                            }
                        }
                    }
                }
            }
            else if (scrollWheelAction != null && scrollWheelAction.enabled && Screen.width > 0 && Screen.height > 0)
            {
                var rawScroll = scrollWheelAction.ReadValue<Vector2>();
                if (rawScroll.sqrMagnitude > 0f)
                {
                    var scrollTicks = InputSystemKeyMap.NormalizeScrollDelta(rawScroll);
                    if (scrollTicks.sqrMagnitude > 0f)
                    {
                        input.SendPointer(PointerPhase.Wheel, lastPointerPosition, delta: -scrollTicks, modifiers: modifiers);
                        if (!input.HasLoadedDocuments)
                        {
                            return;
                        }
                    }
                }
            }

            PollNavigate(input);
            if (!input.HasLoadedDocuments)
            {
                return;
            }

            var suppressSpaceThisFrame = false;
            if (submitAction != null && submitAction.enabled && submitAction.WasPressedThisFrame())
            {
                var fromKeyboard = submitAction.activeControl?.device is Keyboard;
                var allowSubmit = !(input.IsTextInputFocused && enableKeyboardTextAndIme && fromKeyboard)
                    && !(input.FocusedElement is ITextInputControl control && control.IsMultiline);
                if (allowSubmit)
                {
                    if (fromKeyboard && submitAction.activeControl is KeyControl keyControl && keyControl.keyCode == Key.Space)
                    {
                        suppressSpaceThisFrame = true;
                    }

                    input.Submit();
                    if (!input.HasLoadedDocuments)
                    {
                        return;
                    }
                }
            }

            if (cancelAction != null && cancelAction.enabled && cancelAction.WasPressedThisFrame())
            {
                input.Cancel();
                if (!input.HasLoadedDocuments)
                {
                    return;
                }
            }

            if (keyboardHandler != null)
            {
                var mask = KeyboardForwardMask.All;
                if (submitAction != null && submitAction.enabled && !input.IsTextInputFocused)
                {
                    mask |= KeyboardForwardMask.SuppressSubmit;
                }

                if (suppressSpaceThisFrame)
                {
                    mask |= KeyboardForwardMask.SuppressSpace;
                }

                if (cancelAction != null && cancelAction.enabled)
                {
                    mask |= KeyboardForwardMask.SuppressCancel;
                }

                if (navigateAction != null && navigateAction.enabled)
                {
                    mask |= KeyboardForwardMask.SuppressArrows;
                }

                keyboardHandler.Poll(input, modifiers, mask);
            }
        }

        /// <inheritdoc />
        public void OnReset()
        {
            hasLastPointerState = false;
            lastNavDirection = null;
            nextNavRepeatTime = 0f;
            keyboardHandler?.Reset();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            OnReset();
            keyboardHandler?.Dispose();
            ownedActionMap?.Disable();
        }

        void PollNavigate(SurfaceInput input)
        {
            if (navigateAction == null || !navigateAction.enabled)
            {
                lastNavDirection = null;
                nextNavRepeatTime = 0f;
                return;
            }

            if (input.IsTextInputFocused && enableKeyboardTextAndIme &&
                navigateAction.activeControl?.device is Keyboard)
            {
                lastNavDirection = null;
                nextNavRepeatTime = 0f;
                return;
            }

            var move = navigateAction.ReadValue<Vector2>();
            var deadzone = NavigateDeadzone;
            if (move.sqrMagnitude < deadzone * deadzone)
            {
                lastNavDirection = null;
                nextNavRepeatTime = 0f;
                return;
            }

            var direction = Mathf.Abs(move.x) >= Mathf.Abs(move.y)
                ? (move.x >= 0f ? NavigationDirection.Right : NavigationDirection.Left)
                : (move.y >= 0f ? NavigationDirection.Up : NavigationDirection.Down);

            var now = Time.unscaledTime;
            var isFresh = lastNavDirection != direction || navigateAction.WasPressedThisFrame();
            if (isFresh)
            {
                lastNavDirection = direction;
                nextNavRepeatTime = now + NavigateRepeatDelay;
                input.Navigate(direction);
                return;
            }

            if (now >= nextNavRepeatTime)
            {
                nextNavRepeatTime = now + NavigateRepeatInterval;
                input.Navigate(direction);
            }
        }

        static bool IsActionPressed(InputAction action) => action != null && action.enabled && action.IsPressed();

        static void DispatchActionButton(
            SurfaceInput input,
            InputAction action,
            int buttonIndex,
            Vector2 point,
            int currentButtons,
            InputModifiers modifiers)
        {
            if (action == null || !action.enabled)
            {
                return;
            }

            InputSystemKeyMap.DispatchPointerButton(
                input,
                action.WasPressedThisFrame(),
                action.WasReleasedThisFrame(),
                buttonIndex,
                point,
                currentButtons,
                modifiers);
        }

        static InputActionMap ResolveActionMap(InputActionAsset asset, string actionMapName)
        {
            if (asset == null)
            {
                throw new ArgumentNullException(nameof(asset));
            }

            if (string.IsNullOrEmpty(actionMapName))
            {
                throw new ArgumentException("ActionMap name is required.", nameof(actionMapName));
            }

            return asset.FindActionMap(actionMapName, throwIfNotFound: true);
        }

        static InputAction FindOptional(InputActionMap map, string actionName)
        {
            return map?.FindAction(actionName, throwIfNotFound: false);
        }
    }
}
