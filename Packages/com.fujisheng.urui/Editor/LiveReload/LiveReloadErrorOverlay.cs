using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace URUI.Editor.LiveReload
{
    /// <summary>
    /// On-demand Game View IMGUI error banner for live-reload validation/binding failures.
    /// Zero GameObjects or MonoBehaviours exist when healthy.
    /// </summary>
    internal static class LiveReloadErrorOverlay
    {
        sealed class OverlayBehaviour : MonoBehaviour
        {
            GUIStyle boxStyle;
            GUIStyle textStyle;

            void OnGUI()
            {
                if (errors.Count == 0)
                {
                    return;
                }
                EnsureStyles();
                var text = BuildDisplayText();
                const float margin = 12f;
                var maxWidth = Mathf.Min(Screen.width - margin * 2f, 760f);
                if (maxWidth <= 80f)
                {
                    return;
                }
                var content = new GUIContent(text);
                var textHeight = textStyle.CalcHeight(content, maxWidth - 24f);
                var height = Mathf.Min(Screen.height * 0.45f, textHeight + 44f);
                var rect = new Rect(margin, margin, maxWidth, height);

                GUI.Box(rect, GUIContent.none, boxStyle);
                GUI.Label(new Rect(rect.x + 10f, rect.y + 8f, rect.width - 20f, height - 36f), text, textStyle);
                if (GUI.Button(new Rect(rect.xMax - 82f, rect.yMax - 28f, 74f, 22f), "Dismiss"))
                {
                    ClearAll();
                }
            }

            void EnsureStyles()
            {
                if (boxStyle != null)
                {
                    return;
                }
                var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                };
                tex.SetPixel(0, 0, new Color(0.55f, 0.08f, 0.08f, 0.92f));
                tex.Apply();
                boxStyle = new GUIStyle(GUI.skin.box);
                boxStyle.normal.background = tex;

                textStyle = new GUIStyle(GUI.skin.label)
                {
                    wordWrap = true,
                    richText = false,
                    fontSize = 12,
                };
                textStyle.normal.textColor = new Color(1f, 0.93f, 0.93f, 1f);
            }

            void OnDestroy()
            {
                if (boxStyle?.normal.background)
                {
                    DestroyImmediate(boxStyle.normal.background);
                    boxStyle.normal.background = null;
                }
            }
        }

        static readonly Dictionary<string, string> errors = new(StringComparer.Ordinal);
        static OverlayBehaviour instance;

        internal static bool IsVisible => instance != null && errors.Count > 0;

        public static void Show(string documentKey, string message)
        {
            if (string.IsNullOrEmpty(documentKey))
            {
                documentKey = "<unknown>";
            }
            errors[documentKey] = string.IsNullOrWhiteSpace(message) ? "Live reload failed." : message.Trim();
            EnsureInstance();
        }

        public static void Clear(string documentKey)
        {
            if (string.IsNullOrEmpty(documentKey))
            {
                return;
            }
            if (errors.Remove(documentKey) && errors.Count == 0)
            {
                DestroyInstance();
            }
        }

        public static void ClearAll()
        {
            errors.Clear();
            DestroyInstance();
        }

        static string BuildDisplayText()
        {
            var sb = new StringBuilder();
            sb.Append("URUI Live Reload Error");
            if (errors.Count > 1)
            {
                sb.Append(" (").Append(errors.Count).Append(')');
            }
            foreach (var kv in errors)
            {
                sb.Append('\n').Append(kv.Key).Append(": ").Append(kv.Value);
            }
            return sb.ToString();
        }

        static void EnsureInstance()
        {
            if (instance)
            {
                return;
            }
            var go = new GameObject("[URUI LiveReload Error Overlay]")
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
            if (EditorApplication.isPlaying)
            {
                UnityEngine.Object.DontDestroyOnLoad(go);
            }
            instance = go.AddComponent<OverlayBehaviour>();
            instance.hideFlags = HideFlags.HideAndDontSave;
        }

        static void DestroyInstance()
        {
            if (instance)
            {
                var go = instance.gameObject;
                instance = null;
                if (go)
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
        }
    }
}
