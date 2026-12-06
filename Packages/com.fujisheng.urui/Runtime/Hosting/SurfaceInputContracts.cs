using System;
using UnityEngine;

namespace URUI.Hosting
{
    /// <summary>
    /// URUI 托管层自动轮询使用的 Unity 输入后端模式。
    /// </summary>
    public enum UnityInputBackend
    {
        /// <summary>优先使用自定义 InputSource，其次在启用新 Input System 时使用 InputSystem，否则回退 Legacy Input。</summary>
        Auto,
        /// <summary>强制使用 Unity 新 Input System 适配器。</summary>
        InputSystem,
        /// <summary>强制使用 Legacy Input Manager 适配器。</summary>
        Legacy,
        /// <summary>仅使用通过 <see cref="SurfaceInput.InputSource"/> 注入的自定义输入源。</summary>
        Custom
    }

    /// <summary>
    /// 手柄与键盘 UI 焦点导航方向。
    /// </summary>
    public enum NavigationDirection
    {
        Left,
        Right,
        Up,
        Down,
        Next,
        Previous
    }

    /// <summary>
    /// Surface 外部输入源适配器契约，由 <see cref="SurfaceInput"/> 在主线程统一驱动。
    /// </summary>
    public interface ISurfaceInputSource : IDisposable
    {
        /// <summary>每帧采集外部输入并通过 <see cref="SurfaceInput"/> 分发至当前 Surface。</summary>
        void Poll(SurfaceInput input);

        /// <summary>当 Surface 失焦、禁用或重置输入状态时清空内部挂起状态。</summary>
        void OnReset();
    }

    internal readonly struct VirtualKeyboardRequest
    {
        public readonly string Text;
        public readonly TouchScreenKeyboardType KeyboardType;
        public readonly bool Multiline;
        public readonly bool Secure;
        public readonly int CharacterLimit;
        public readonly string Placeholder;

        public VirtualKeyboardRequest(
            string text,
            TouchScreenKeyboardType keyboardType,
            bool multiline,
            bool secure,
            int characterLimit,
            string placeholder)
        {
            Text = text ?? "";
            KeyboardType = keyboardType;
            Multiline = multiline;
            Secure = secure;
            CharacterLimit = characterLimit;
            Placeholder = placeholder ?? "";
        }
    }

    internal interface IVirtualKeyboardSession : IDisposable
    {
        string Text { get; }
        TouchScreenKeyboard.Status Status { get; }
        bool Active { get; }
        void Close();
    }

    internal interface IVirtualKeyboardHost
    {
        bool IsSupported { get; }
        IVirtualKeyboardSession Open(in VirtualKeyboardRequest request);
    }
}
