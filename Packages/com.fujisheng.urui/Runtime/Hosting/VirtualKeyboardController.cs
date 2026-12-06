using System;
using UnityEngine;
using URUI.Controls;
using URUI.Elements;

namespace URUI.Hosting
{
    /// <summary>
    /// 面向移动端 TouchScreenKeyboard 的零空闲开销软键盘控制器，跟随文档文本框焦点开合与同步编辑。
    /// </summary>
    internal sealed class VirtualKeyboardController : IDisposable
    {
        sealed class UnityTouchScreenKeyboardHost : IVirtualKeyboardHost
        {
            public static readonly UnityTouchScreenKeyboardHost Instance = new();

            public bool IsSupported => TouchScreenKeyboard.isSupported;

            public IVirtualKeyboardSession Open(in VirtualKeyboardRequest request)
            {
                var keyboard = TouchScreenKeyboard.Open(
                    request.Text,
                    request.KeyboardType,
                    autocorrection: false,
                    multiline: request.Multiline,
                    secure: request.Secure,
                    alert: false,
                    textPlaceholder: request.Placeholder,
                    characterLimit: request.CharacterLimit);
                return keyboard != null ? new UnityTouchScreenKeyboardSession(keyboard) : null;
            }
        }

        sealed class UnityTouchScreenKeyboardSession : IVirtualKeyboardSession
        {
            TouchScreenKeyboard keyboard;

            public UnityTouchScreenKeyboardSession(TouchScreenKeyboard keyboard)
            {
                this.keyboard = keyboard;
            }

            public string Text => keyboard?.text ?? "";

            public TouchScreenKeyboard.Status Status => keyboard != null ? keyboard.status : TouchScreenKeyboard.Status.LostFocus;

            public bool Active => keyboard != null && keyboard.active;

            public void Close()
            {
                if (keyboard != null)
                {
                    keyboard.active = false;
                    keyboard = null;
                }
            }

            public void Dispose()
            {
                Close();
            }
        }

        IVirtualKeyboardHost host;
        IVirtualKeyboardSession activeSession;
        Element activeElement;
        ITextInputControl activeControl;
        Element closedForElement;
        string initialText = "";
        string lastSyncedText = "";

        public VirtualKeyboardController()
        {
            host = UnityTouchScreenKeyboardHost.Instance;
        }

        internal void SetHostForTests(IVirtualKeyboardHost testHost)
        {
            CloseSession();
            closedForElement = null;
            host = testHost ?? UnityTouchScreenKeyboardHost.Instance;
        }

        internal bool HasActiveSession => activeSession != null;

        public void Poll(SurfaceInput input)
        {
            if (!input.EnableVirtualKeyboard || !host.IsSupported || !input.HasLoadedDocuments)
            {
                CloseSession();
                closedForElement = null;
                return;
            }

            var focused = input.FocusedElement;
            if (focused == null || !focused.IsValid || !focused.EnabledInHierarchy ||
                focused is not ITextInputControl control || control.IsReadOnly)
            {
                CloseSession();
                closedForElement = null;
                return;
            }

            if (activeSession != null && !ReferenceEquals(activeElement, focused))
            {
                CloseSession();
            }

            if (activeSession == null)
            {
                if (ReferenceEquals(closedForElement, focused))
                {
                    return;
                }

                initialText = control.EditingText ?? "";
                lastSyncedText = initialText;
                var request = new VirtualKeyboardRequest(
                    initialText,
                    SelectKeyboardType(control),
                    control.IsMultiline,
                    control.IsPassword,
                    control.MaxLength,
                    control.Placeholder);
                activeSession = host.Open(request);
                if (activeSession != null)
                {
                    activeElement = focused;
                    activeControl = control;
                }
                return;
            }

            var status = activeSession.Status;
            SyncSessionText(activeControl);

            if (status == TouchScreenKeyboard.Status.Visible && activeSession.Active)
            {
                return;
            }

            var finishedElement = activeElement;
            var finishedControl = activeControl;
            var snapshotInitial = initialText;
            var dirty = !string.Equals(lastSyncedText, snapshotInitial, StringComparison.Ordinal);

            CloseSession();
            closedForElement = finishedElement;

            if (status == TouchScreenKeyboard.Status.Done)
            {
                finishedControl?.SubmitFromVirtualKeyboard();
            }
            else if (status == TouchScreenKeyboard.Status.Canceled)
            {
                if (dirty)
                {
                    finishedControl?.RestoreEditingText(snapshotInitial);
                }
            }
            else if (status == TouchScreenKeyboard.Status.LostFocus)
            {
                finishedControl?.CommitEditingValue();
            }
        }

        public void NotifyPointerDown(SurfaceInput input, Vector2 documentPosition)
        {
            if (closedForElement == null || !host.IsSupported || !input.EnableVirtualKeyboard)
            {
                return;
            }

            if (!closedForElement.IsValid)
            {
                closedForElement = null;
                return;
            }

            var picked = closedForElement.Document?.Pick(documentPosition);
            if (picked != null && (ReferenceEquals(picked, closedForElement) || closedForElement.Contains(picked)))
            {
                closedForElement = null;
            }
        }

        public void OnReset()
        {
            CloseSession();
            closedForElement = null;
        }

        public void Dispose()
        {
            OnReset();
        }

        void SyncSessionText(ITextInputControl control)
        {
            if (activeSession == null || control == null)
            {
                return;
            }

            var kbText = activeSession.Text ?? "";
            if (!string.Equals(kbText, lastSyncedText, StringComparison.Ordinal))
            {
                lastSyncedText = kbText;
                control.ApplyExternalEditingText(kbText);
            }
        }

        void CloseSession()
        {
            if (activeSession != null)
            {
                try
                {
                    activeSession.Close();
                    activeSession.Dispose();
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                }
                activeSession = null;
            }

            activeElement = null;
            activeControl = null;
            initialText = "";
            lastSyncedText = "";
        }

        static TouchScreenKeyboardType SelectKeyboardType(ITextInputControl control)
        {
            if (control.IsInteger)
            {
                return TouchScreenKeyboardType.NumberPad;
            }

            if (control.IsNumeric)
            {
                return TouchScreenKeyboardType.NumbersAndPunctuation;
            }

            var type = control.InputTypeAttribute;
            if (string.Equals(type, "email", StringComparison.OrdinalIgnoreCase))
            {
                return TouchScreenKeyboardType.EmailAddress;
            }

            if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase))
            {
                return TouchScreenKeyboardType.URL;
            }

            if (string.Equals(type, "tel", StringComparison.OrdinalIgnoreCase))
            {
                return TouchScreenKeyboardType.PhonePad;
            }

            return TouchScreenKeyboardType.Default;
        }
    }
}
