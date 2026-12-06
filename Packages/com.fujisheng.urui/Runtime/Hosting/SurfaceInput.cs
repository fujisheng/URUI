using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using URUI.Controls;
using URUI.Documents;
using URUI.Elements;
using URUI.Events;
using URUI.Internal.Interop;

namespace URUI.Hosting
{
    /// <summary>
    /// 主线程同步输入适配器。自动适配 Unity 新 Input System、Legacy Input 与自定义输入源，并协调焦点导航与软键盘。
    /// </summary>
    public sealed class SurfaceInput : IDisposable
    {
        readonly struct FocusCandidate
        {
            public readonly Element Element;
            public readonly long Order;
            public readonly int Position;

            public FocusCandidate(Element element, long order, int position)
            {
                Element = element;
                Order = order;
                Position = position;
            }
        }

        static Func<ISurfaceInputSource> inputSystemFactory;
        static readonly Comparison<FocusCandidate> focusCandidateComparison = CompareFocusCandidate;

        readonly Surface surface;
        readonly List<(int Pointer, int Button, Document Owner)> pointerPresses = new();
        readonly List<Element> queriedElements = new(64);
        readonly List<FocusCandidate> focusCandidates = new(32);
        readonly KeyDownEvent reusableKeyDownEvent = new();
        readonly VirtualKeyboardController virtualKeyboard = new();
        readonly StringBuilder stripScratch = new(32);

        Document document => surface.FocusedDocument ?? surface.TopDocument;
        string composition = "";
        bool hadFocus = true;
        bool useUnityInput = true;
        UnityInputBackend inputBackend = UnityInputBackend.Auto;
        ISurfaceInputSource customInputSource;
        ISurfaceInputSource ownedInputSystemSource;
        LegacyUnityInputSource legacySource;
        ISurfaceInputSource activeSource;
        Element clipboardFocus;
        ulong clipboardVersion;
        ulong[] queryTokenScratch;
        bool enableVirtualKeyboard = true;
        bool disposed;

        // Shared chrome must also observe presses on empty Surface space or another document.
        internal event Action<Vector2> PointerPressed;
        internal bool IgnoreApplicationFocusForTests;

        internal SurfaceInput(Surface surface)
        {
            this.surface = surface;
        }

        internal static void RegisterInputSystemFactory(Func<ISurfaceInputSource> factory)
        {
            inputSystemFactory = factory;
        }

        /// <summary>
        /// 是否启用内置轮询输入。关闭后仍可显式调用 SendPointer / SendKey 等方法注入输入。
        /// </summary>
        public bool UseUnityInput
        {
            get => useUnityInput;
            set
            {
                if (useUnityInput == value)
                {
                    return;
                }

                useUnityInput = value;
                if (!value)
                {
                    ResetActiveSource();
                    virtualKeyboard.OnReset();
                }
            }
        }

        /// <summary>
        /// 选择 Unity 轮询所使用的输入后端；Both 模式下 Auto 优先使用新 Input System。
        /// </summary>
        public UnityInputBackend InputBackend
        {
            get => inputBackend;
            set
            {
                if (value < UnityInputBackend.Auto || value > UnityInputBackend.Custom)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                if (inputBackend == value)
                {
                    return;
                }

                inputBackend = value;
                ResetActiveSource();
            }
        }

        /// <summary>
        /// 注入自定义外部输入源；非 null 且后端为 Auto 或 Custom 时优先运行，所有权归调用方。
        /// </summary>
        public ISurfaceInputSource InputSource
        {
            get => customInputSource;
            set
            {
                if (ReferenceEquals(customInputSource, value))
                {
                    return;
                }

                ResetActiveSource();
                customInputSource = value;
            }
        }

        /// <summary>
        /// 是否在支持平台聚焦文本输入控件时自动弹出与同步 TouchScreenKeyboard。
        /// </summary>
        public bool EnableVirtualKeyboard
        {
            get => enableVirtualKeyboard;
            set
            {
                if (enableVirtualKeyboard == value)
                {
                    return;
                }

                enableVirtualKeyboard = value;
                if (!value)
                {
                    virtualKeyboard.OnReset();
                }
            }
        }

        /// <summary>
        /// 当前通过注册工厂可创建的 Input System 适配器是否就绪。
        /// </summary>
        public static bool IsInputSystemAvailable => inputSystemFactory != null;

        /// <summary>
        /// 使用 Unity 屏幕坐标判断场景输入是否应让给此 Surface。
        /// 命中作者节点或存在可见模态文档时由 UI 接管。文档根与 body 的空白区域允许场景输入。
        /// </summary>
        public bool BlocksPointer(Vector2 screenPosition)
        {
            surface.CheckThread();
            var host = surface.Host;
            if (!surface.isActiveAndEnabled || !host || !host.Ready ||
                Screen.width <= 0 || Screen.height <= 0 ||
                !new Rect(0, 0, Screen.width, Screen.height).Contains(screenPosition))
            {
                return false;
            }

            foreach (var owner in surface.DocumentsSnapshot())
            {
                if (owner && owner.IsLoaded && owner.Presented && owner.IsModal)
                {
                    return true;
                }
            }

            var surfaceHandle = surface.SurfaceHandle;
            var point = Position(screenPosition);
            var token = NativeMethods.urui_surface_pick(surfaceHandle, point.x, point.y, out var handle);
            var ownerDocument = Surface.FindDocument(surfaceHandle, handle);
            return token != 0 && ownerDocument && ReferenceEquals(ownerDocument.Surface, surface) &&
                token != NativeMethods.urui_document_root(surfaceHandle, handle) &&
                token != NativeMethods.urui_document_body(surfaceHandle, handle);
        }

        void RequireReady(bool allowCancellation = false)
        {
            surface.CheckThread();
            if (surface.IsEffectCallback || surface.IsBusy && !allowCancellation)
            {
                throw new InvalidOperationException("不能在 Surface 同步回调或加载事务中重新分发输入。");
            }
            if (!surface.HasLoadedDocuments)
            {
                throw new InvalidOperationException("请先加载文档。");
            }
        }

        void Complete(int status)
        {
            surface.FinishNativeCall();
            if (status < 0)
            {
                throw new InvalidOperationException("URUI 输入被拒绝：" + status);
            }
        }

        /// <summary>
        /// 发送文档坐标指针输入；触摸编号必须非负，且在接触期间保持稳定。
        /// </summary>
        public void SendPointer(PointerPhase phase, Vector2 position, int pointerId = 0, bool isTouch = false,
            int button = 0, int pressedButtons = 0, Vector2 delta = default, InputModifiers modifiers = InputModifiers.None)
        {
            RequireReady();
            if (pointerId < 0 || (int)phase < 0 || (int)phase > 4 || button < 0 || button > 2)
            {
                throw new ArgumentOutOfRangeException(nameof(pointerId));
            }

            if (phase == PointerPhase.Down)
            {
                ForgetPointerPress(pointerId, button);
            }
            int status;
            try
            {
                status = NativeMethods.urui_pointer_event(surface.SurfaceHandle, pointerId, isTouch ? 1 : 0, (int)phase,
                    position.x, position.y, button, pressedButtons, delta.x, delta.y, (int)modifiers);
            }
            finally
            {
                if (phase == PointerPhase.Up)
                {
                    ForgetPointerPress(pointerId, button);
                }
                else if (phase == PointerPhase.Cancel)
                {
                    ForgetPointerPress(pointerId);
                }
            }
            Complete(status);
            if (phase == PointerPhase.Down)
            {
                PointerPressed?.Invoke(position);
                virtualKeyboard.NotifyPointerDown(this, position);
            }
        }

        internal void SetPointerPress(int pointer, int button, Document owner)
        {
            ForgetPointerPress(pointer, button);
            pointerPresses.Add((pointer, button, owner));
        }

        internal bool OwnsPointerPress(int pointer, int button, Document owner)
        {
            foreach (var press in pointerPresses)
            {
                if (press.Pointer == pointer && press.Button == button && ReferenceEquals(press.Owner, owner))
                {
                    return true;
                }
            }
            return false;
        }

        internal void ForgetPointerPress(int pointer, int? button = null, Document owner = null)
        {
            for (var index = pointerPresses.Count - 1; index >= 0; index--)
            {
                var press = pointerPresses[index];
                if (press.Pointer == pointer && (!button.HasValue || button.Value == press.Button)
                    && (owner == null || ReferenceEquals(press.Owner, owner)))
                {
                    pointerPresses.RemoveAt(index);
                }
            }
        }

        internal void ForgetPointerPresses(Document owner)
        {
            for (var index = pointerPresses.Count - 1; index >= 0; index--)
            {
                if (ReferenceEquals(pointerPresses[index].Owner, owner))
                {
                    pointerPresses.RemoveAt(index);
                }
            }
        }

        /// <summary>
        /// 发送键盘事件；文本字符使用 SendText，修饰键随本次事件提供。
        /// </summary>
        public void SendKey(KeyCode key, bool pressed, InputModifiers modifiers = InputModifiers.None)
        {
            RequireReady();
            if (key == KeyCode.Tab && pressed)
            {
                var activeDocument = document;
                if (!activeDocument)
                {
                    return;
                }

                var root = activeDocument.DocumentElement;
                var evt = AcquireNavKeyDownEvent(key, modifiers);
                try
                {
                    activeDocument.DispatchEvent(activeDocument.FocusedElement ?? root, evt);
                    surface.FinishNativeCall();
                    if (root.IsValid && !evt.IsDefaultPrevented)
                    {
                        MoveFocus((modifiers & InputModifiers.Shift) != 0);
                    }

                    surface.FinishNativeCall();
                }
                finally
                {
                    ReleaseNavKeyDownEvent(evt);
                }
                return;
            }
            Complete(NativeMethods.urui_key_event(surface.SurfaceHandle, (int)key, pressed ? 1 : 0, (int)modifiers));
        }

        /// <summary>
        /// 按方向、Tab 序执行零 GC 焦点导航；方向键会先询问当前聚焦控件，仅未被消费时切换焦点。
        /// </summary>
        public bool Navigate(NavigationDirection direction)
        {
            RequireReady();
            var activeDocument = document;
            if (!activeDocument || !activeDocument.IsLoaded)
            {
                return false;
            }

            if (direction == NavigationDirection.Next || direction == NavigationDirection.Previous)
            {
                return MoveFocus(direction == NavigationDirection.Previous);
            }

            var root = activeDocument.DocumentElement;
            var focused = activeDocument.FocusedElement;
            if (focused != null && focused.IsValid && !ReferenceEquals(focused, root))
            {
                var evt = AcquireNavKeyDownEvent(DirectionToKeyCode(direction), InputModifiers.None);
                bool consumed;
                try
                {
                    activeDocument.DispatchEvent(focused, evt);
                    surface.FinishNativeCall();
                    consumed = evt.IsDefaultPrevented;
                }
                finally
                {
                    ReleaseNavKeyDownEvent(evt);
                }

                if (consumed)
                {
                    return true;
                }

                if (!activeDocument || !activeDocument.IsLoaded)
                {
                    return false;
                }
            }

            return MoveFocusSpatial(activeDocument, direction);
        }

        /// <summary>
        /// 触发当前焦点控件的提交激活；无聚焦控件时自动聚焦首个可交互控件。
        /// </summary>
        public void Submit()
        {
            RequireReady();
            var activeDocument = document;
            if (!activeDocument || !activeDocument.IsLoaded)
            {
                return;
            }

            var focused = activeDocument.FocusedElement;
            if (focused == null || !focused.IsValid || ReferenceEquals(focused, activeDocument.DocumentElement))
            {
                MoveFocus(reverse: false);
                return;
            }

            SendUnityKey(KeyCode.Return, true, InputModifiers.None);
            if (surface.HasLoadedDocuments)
            {
                SendUnityKey(KeyCode.Return, false, InputModifiers.None);
            }
        }

        /// <summary>
        /// 触发取消操作；若处于输入法组合中则优先取消组合串，否则发送 Escape 键。
        /// </summary>
        public void Cancel()
        {
            RequireReady();
            if (composition.Length > 0 && document?.FocusedElement is ITextInputControl)
            {
                composition = "";
                CancelComposition();
                return;
            }

            SendUnityKey(KeyCode.Escape, true, InputModifiers.None);
            if (surface.HasLoadedDocuments)
            {
                SendUnityKey(KeyCode.Escape, false, InputModifiers.None);
            }
        }

        bool MoveFocus(bool reverse)
        {
            var activeDocument = document;
            if (!activeDocument || !activeDocument.IsLoaded)
            {
                return false;
            }

            activeDocument.DocumentElement.QueryTreeInto(queriedElements, ref queryTokenScratch);
            focusCandidates.Clear();
            for (var position = 0; position < queriedElements.Count; position++)
            {
                var element = queriedElements[position];
                if (IsFocusableEligible(element))
                {
                    focusCandidates.Add(new FocusCandidate(
                        element,
                        element.TabIndex == 0 ? long.MaxValue : element.TabIndex,
                        position));
                }
            }
            queriedElements.Clear();

            if (focusCandidates.Count == 0)
            {
                return false;
            }

            focusCandidates.Sort(focusCandidateComparison);
            var focused = activeDocument.FocusedElement;
            var current = -1;
            if (focused != null)
            {
                for (var i = 0; i < focusCandidates.Count; i++)
                {
                    if (ReferenceEquals(focusCandidates[i].Element, focused))
                    {
                        current = i;
                        break;
                    }
                }
            }

            for (var step = 1; step <= focusCandidates.Count; step++)
            {
                var index = reverse ? (current < 0 ? focusCandidates.Count : current) - step : current + step;
                index = (index % focusCandidates.Count + focusCandidates.Count) % focusCandidates.Count;
                var element = focusCandidates[index].Element;
                if (element.IsValid && element.Focus())
                {
                    focusCandidates.Clear();
                    return true;
                }
            }

            focusCandidates.Clear();
            return false;
        }

        bool MoveFocusSpatial(Document activeDocument, NavigationDirection direction)
        {
            var root = activeDocument.DocumentElement;
            var focused = activeDocument.FocusedElement;
            if (focused == null || !focused.IsValid || ReferenceEquals(focused, root) || !focused.HasLayout)
            {
                return MoveFocus(reverse: false);
            }

            DirectionVector(direction, out var dirX, out var dirY);
            var originRect = focused.WorldBound;
            var origin = originRect.center;

            root.QueryTreeInto(queriedElements, ref queryTokenScratch);
            Element bestCandidate = null;
            var bestScore = float.PositiveInfinity;

            for (var i = 0; i < queriedElements.Count; i++)
            {
                var candidate = queriedElements[i];
                if (ReferenceEquals(candidate, focused) || !IsFocusableEligible(candidate))
                {
                    continue;
                }

                var candRect = candidate.WorldBound;
                var dx = candRect.center.x - origin.x;
                var dy = candRect.center.y - origin.y;
                var mainDist = dx * dirX + dy * dirY;
                if (mainDist <= 0.5f)
                {
                    continue;
                }

                var crossCenter = Math.Abs(dx * (-dirY) + dy * dirX);
                float perpEdge;
                if (dirX != 0f)
                {
                    if (candRect.yMax >= originRect.yMin && originRect.yMax >= candRect.yMin)
                    {
                        perpEdge = 0f;
                    }
                    else
                    {
                        perpEdge = Math.Min(
                            Math.Abs(candRect.yMin - originRect.yMax),
                            Math.Abs(originRect.yMin - candRect.yMax));
                    }
                }
                else
                {
                    if (candRect.xMax >= originRect.xMin && originRect.xMax >= candRect.xMin)
                    {
                        perpEdge = 0f;
                    }
                    else
                    {
                        perpEdge = Math.Min(
                            Math.Abs(candRect.xMin - originRect.xMax),
                            Math.Abs(originRect.xMin - candRect.xMax));
                    }
                }

                var score = mainDist + perpEdge * 4f + crossCenter * 0.01f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestCandidate = candidate;
                }
            }

            queriedElements.Clear();
            return bestCandidate != null && bestCandidate.IsValid && bestCandidate.Focus();
        }

        static bool IsFocusableEligible(Element element)
        {
            if (element == null || !element.Focusable || element.TabIndex < 0)
            {
                return false;
            }

            var state = element.StateFlags;
            return (state & ElementState.Valid) != 0
                && (state & ElementState.VisibleInHierarchy) != 0
                && (state & ElementState.DisabledInHierarchy) == 0
                && element.HasLayout;
        }

        static int CompareFocusCandidate(FocusCandidate a, FocusCandidate b)
        {
            return a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Position.CompareTo(b.Position);
        }

        static KeyCode DirectionToKeyCode(NavigationDirection direction)
        {
            return direction switch
            {
                NavigationDirection.Left => KeyCode.LeftArrow,
                NavigationDirection.Right => KeyCode.RightArrow,
                NavigationDirection.Up => KeyCode.UpArrow,
                NavigationDirection.Down => KeyCode.DownArrow,
                _ => KeyCode.None
            };
        }

        static void DirectionVector(NavigationDirection direction, out float x, out float y)
        {
            // URUI 文档坐标以左上角为原点，X 向右递增，Y 向下递增。
            switch (direction)
            {
                case NavigationDirection.Left:
                    x = -1f;
                    y = 0f;
                    break;
                case NavigationDirection.Right:
                    x = 1f;
                    y = 0f;
                    break;
                case NavigationDirection.Up:
                    x = 0f;
                    y = -1f;
                    break;
                default:
                    x = 0f;
                    y = 1f;
                    break;
            }
        }

        KeyDownEvent AcquireNavKeyDownEvent(KeyCode key, InputModifiers modifiers)
        {
            var evt = reusableKeyDownEvent.Dispatching ? new KeyDownEvent() : reusableKeyDownEvent;
            evt.ResetForDispatch();
            evt.KeyCode = key;
            evt.Modifiers = modifiers;
            return evt;
        }

        void ReleaseNavKeyDownEvent(KeyDownEvent evt)
        {
            if (ReferenceEquals(evt, reusableKeyDownEvent) && !evt.Dispatching)
            {
                evt.ResetForDispatch();
            }
        }

        /// <summary>
        /// 插入已经提交的文本，原生层按 Unicode 字符更新选区和光标。
        /// </summary>
        public void SendText(string text)
        {
            RequireReady();
            Element.RequireText(text, nameof(text));
            if (document?.FocusedElement is ITextInputControl field && field.IsReadOnly)
            {
                return;
            }

            Complete(NativeMethods.urui_text_input(surface.SurfaceHandle, text));
        }

        /// <summary>
        /// 更新输入法组合串，预览不产生控件值变化通知。
        /// </summary>
        public void SendComposition(string text)
        {
            RequireReady();
            Element.RequireText(text, nameof(text));
            if (document?.FocusedElement is ITextInputControl field && field.IsReadOnly)
            {
                return;
            }

            Complete(NativeMethods.urui_text_composition(surface.SurfaceHandle, text, 0));
            composition = text;
        }

        /// <summary>
        /// 提交输入法组合串并产生一次值变化通知。
        /// </summary>
        public void CommitComposition(string text)
        {
            RequireReady();
            Element.RequireText(text, nameof(text));
            if (document?.FocusedElement is ITextInputControl field && field.IsReadOnly)
            {
                return;
            }

            Complete(NativeMethods.urui_text_composition(surface.SurfaceHandle, text, 1));
            composition = "";
        }

        /// <summary>
        /// 取消组合串，恢复原先的已提交内容和选区。
        /// </summary>
        public void CancelComposition()
        {
            RequireReady(true);
            Complete(NativeMethods.urui_text_composition(surface.SurfaceHandle, "", 2));
            composition = "";
        }

        /// <summary>
        /// 取消全部按下/捕获状态并释放焦点；应用失焦时自动调用。
        /// </summary>
        public void Reset()
        {
            RequireReady();
            if (composition.Length > 0 && document?.FocusedElement is ITextInputControl)
            {
                CancelComposition();
            }

            composition = "";
            pointerPresses.Clear();
            activeSource?.OnReset();
            virtualKeyboard.OnReset();
            Complete(NativeMethods.urui_input_reset(surface.SurfaceHandle));
        }

        /// <summary>
        /// 取消指定子树持有的指针交互；隐藏或移除交互区域前可调用。
        /// </summary>
        public void CancelPointers(Element owner)
        {
            if (owner == null)
            {
                throw new ArgumentNullException(nameof(owner));
            }
            surface.CheckThread();
            if (!ReferenceEquals(owner.Document.Surface, surface))
            {
                throw new ArgumentException("Pointer owner belongs to another document.", nameof(owner));
            }
            if (owner.Document.Defer(owner.DeferredPointerCancellation, Document.DeferInvalidation.None))
            {
                return;
            }

            if (owner.IsValid && owner.Document.IsLoaded)
            {
                Complete(NativeMethods.urui_cancel_pointers(surface.SurfaceHandle, owner.NativeHandle, owner.Token));
            }
        }

        internal void OnUnload()
        {
            clipboardFocus = null;
            clipboardVersion = 0;
            composition = "";
            activeSource?.OnReset();
            virtualKeyboard.OnReset();
        }

        internal void OnSurfaceDisabled()
        {
            clipboardFocus = null;
            clipboardVersion = 0;
            composition = "";
            pointerPresses.Clear();
            ResetActiveSource();
            virtualKeyboard.OnReset();
        }

        /// <summary>
        /// 释放托管输入适配器内部资源。
        /// </summary>
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            OnSurfaceDisabled();
            ownedInputSystemSource?.Dispose();
            ownedInputSystemSource = null;
            legacySource?.Dispose();
            legacySource = null;
            virtualKeyboard.Dispose();
        }

        internal void SetVirtualKeyboardHostForTests(IVirtualKeyboardHost testHost)
        {
            virtualKeyboard.SetHostForTests(testHost);
        }

        internal bool HasVirtualKeyboardSession => virtualKeyboard.HasActiveSession;
        internal bool HasLoadedDocuments => surface.HasLoadedDocuments;
        internal int SurfaceWidth => surface.Width;
        internal int SurfaceHeight => surface.Height;
        internal ulong LayoutVersion => NativeMethods.urui_surface_layout_version(surface.SurfaceHandle);
        internal Element FocusedElement => document?.FocusedElement;
        internal bool IsTextInputFocused => FocusedElement is ITextInputControl;
        internal bool IsEditableTextInputFocused => FocusedElement is ITextInputControl control && !control.IsReadOnly && FocusedElement.EnabledInHierarchy;
        internal bool HasClipboardFocus => clipboardFocus != null;
        internal bool HasActiveComposition => composition.Length > 0;
        internal string CurrentComposition => composition;

        ulong UnityClipboardVersion()
        {
            var version = NativeMethods.urui_clipboard_version(surface.SurfaceHandle);
            if (version == 0)
            {
                throw new InvalidOperationException("剪贴板所属上下文已失效。");
            }
            return version;
        }

        void ImportUnityClipboard()
        {
            var result = NativeMethods.urui_clipboard_write(surface.SurfaceHandle, GUIUtility.systemCopyBuffer ?? "");
            if (result != NativeStatus.Ok)
            {
                throw new InvalidOperationException("系统剪贴板同步失败。");
            }
        }

        internal void SyncUnityClipboardFocus()
        {
            surface.CheckThread();
            var focus = document?.FocusedElement;
            if (ReferenceEquals(focus, clipboardFocus))
            {
                return;
            }
            if (clipboardVersion == 0)
            {
                clipboardVersion = UnityClipboardVersion();
            }
            FlushUnityClipboard();
            clipboardFocus = focus;
            if (focus is ITextInputControl)
            {
                ImportUnityClipboard();
            }
        }

        internal void FlushUnityClipboard()
        {
            surface.CheckThread();
            var version = UnityClipboardVersion();
            if (clipboardVersion == 0)
            {
                clipboardVersion = version;
                return;
            }
            if (version == clipboardVersion)
            {
                return;
            }
            GUIUtility.systemCopyBuffer = NativeMethods.ReadClipboard(surface.SurfaceHandle) ?? "";
            clipboardVersion = version;
        }

        internal void SendUnityKey(KeyCode key, bool pressed, InputModifiers modifiers)
        {
            SyncUnityClipboardFocus();
            if (pressed && key == KeyCode.V && (modifiers & (InputModifiers.Control | InputModifiers.Command)) != 0)
            {
                ImportUnityClipboard();
            }
            SendKey(key, pressed, modifiers);
            if (surface.HasLoadedDocuments)
            {
                FlushUnityClipboard();
            }
        }

        internal void PollUnityPointer(Vector2 position, int pointer, bool touch, int buttons, InputModifiers modifiers)
        {
            RequireReady();
            Complete(NativeMethods.urui_pointer_poll(surface.SurfaceHandle, pointer, touch ? 1 : 0, position.x, position.y, buttons, (int)modifiers));
        }

        internal void UpdateCompositionState(string nextComposition, string committed)
        {
            nextComposition ??= "";
            committed ??= "";
            if (committed.Length > 0 &&
                (committed.IndexOf('\b') >= 0 || committed.IndexOf('\r') >= 0 ||
                 committed.IndexOf('\n') >= 0 || committed.IndexOf('\0') >= 0))
            {
                committed = StripControlChars(committed);
            }

            if (composition.Length > 0)
            {
                if (committed.Length > 0)
                {
                    CommitComposition(committed);
                    committed = "";
                    if (nextComposition.Length > 0 && surface.HasLoadedDocuments)
                    {
                        SendComposition(nextComposition);
                    }
                }
                else if (nextComposition.Length == 0)
                {
                    CancelComposition();
                }
                else if (nextComposition != composition)
                {
                    SendComposition(nextComposition);
                }
            }
            else if (nextComposition.Length > 0)
            {
                if (committed.Length > 0)
                {
                    SendText(committed);
                    committed = "";
                }

                if (surface.HasLoadedDocuments)
                {
                    SendComposition(nextComposition);
                }
            }
            else if (committed.Length > 0)
            {
                SendText(committed);
            }

            if (!surface.HasLoadedDocuments)
            {
                composition = "";
            }
        }

        string StripControlChars(string value)
        {
            stripScratch.Clear();
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (c != '\b' && c != '\r' && c != '\n' && c != '\0')
                {
                    stripScratch.Append(c);
                }
            }

            return stripScratch.Length == 0 ? "" : stripScratch.ToString();
        }

        internal void PollUnity()
        {
            if (disposed || !useUnityInput)
            {
                return;
            }

            var focused = IgnoreApplicationFocusForTests || Application.isFocused;
            if (hadFocus && !focused && surface.HasLoadedDocuments)
            {
                Reset();
            }

            hadFocus = focused;
            if (!focused || !surface.HasLoadedDocuments)
            {
                return;
            }

            var source = ResolveActiveSource();
            if (source != null)
            {
                source.Poll(this);
            }

            if (surface.HasLoadedDocuments)
            {
                virtualKeyboard.Poll(this);
            }
        }

        ISurfaceInputSource ResolveActiveSource()
        {
            ISurfaceInputSource target = inputBackend switch
            {
                UnityInputBackend.Auto => customInputSource ?? GetOrCreateInputSystemSource() ?? GetOrCreateLegacySource(),
                UnityInputBackend.InputSystem => GetOrCreateInputSystemSource(),
                UnityInputBackend.Legacy => GetOrCreateLegacySource(),
                UnityInputBackend.Custom => customInputSource,
                _ => null
            };

            if (!ReferenceEquals(activeSource, target))
            {
                ResetActiveSource();
                activeSource = target;
            }

            return activeSource;
        }

        void ResetActiveSource()
        {
            if (activeSource != null)
            {
                activeSource.OnReset();
                activeSource = null;
            }
        }

        ISurfaceInputSource GetOrCreateInputSystemSource()
        {
            if (ownedInputSystemSource != null)
            {
                return ownedInputSystemSource;
            }

            var factory = inputSystemFactory;
            if (factory == null)
            {
                return null;
            }

            ownedInputSystemSource = factory();
            return ownedInputSystemSource;
        }

        LegacyUnityInputSource GetOrCreateLegacySource()
        {
            return legacySource ??= new LegacyUnityInputSource();
        }

        internal Vector2 Position(Vector2 point)
        {
            if (Screen.width <= 0 || Screen.height <= 0)
            {
                return Vector2.zero;
            }
            return new Vector2(point.x * surface.Width / Screen.width, surface.Height - 1 - point.y * surface.Height / Screen.height);
        }

        internal static KeyCode FromNativeKey(int key) => (KeyCode)key;
    }
}
