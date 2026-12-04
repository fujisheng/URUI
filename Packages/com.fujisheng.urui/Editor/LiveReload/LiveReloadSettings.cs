using System;
using UnityEditor;
using URUI.Editor.Localization;

namespace URUI.Editor.LiveReload
{
    public static class LiveReloadSettings
    {
        const string PrefKey = "URUI.LiveReload.PlayModeEnabled";
        const string ToggleMenuPath = "Tools/URUI/Live Reload in Play Mode";
        const string ReloadNowMenuPath = "Tools/URUI/Reload Active Documents Now";

        static bool? cachedPlayModeEnabled;
        internal static event Action<bool> Changed;

        public static bool PlayModeEnabled
        {
            get => cachedPlayModeEnabled ??= EditorPrefs.GetBool(PrefKey, true);
            set
            {
                var current = PlayModeEnabled;
                if (current == value)
                {
                    return;
                }
                cachedPlayModeEnabled = value;
                EditorPrefs.SetBool(PrefKey, value);
                Changed?.Invoke(value);
                Menu.SetChecked(EditorMenus.Path(ToggleMenuPath), value);
            }
        }

        [InitializeOnLoadMethod]
        static void RegisterMenus()
        {
            EditorMenus.Register(ToggleMenuPath, 120, ToggleLiveReload, ValidateToggleLiveReload);
            EditorMenus.Register(ReloadNowMenuPath, 121, ReloadActiveNow, ValidateReloadActiveNow);
            Menu.SetChecked(EditorMenus.Path(ToggleMenuPath), PlayModeEnabled);
        }

        [MenuItem(ToggleMenuPath, false, 120)]
        static void ToggleLiveReload()
        {
            PlayModeEnabled = !PlayModeEnabled;
        }

        [MenuItem(ToggleMenuPath, true, 120)]
        static bool ValidateToggleLiveReload()
        {
            Menu.SetChecked(EditorMenus.Path(ToggleMenuPath), PlayModeEnabled);
            return true;
        }

        [MenuItem(ReloadNowMenuPath, false, 121)]
        static void ReloadActiveNow()
        {
            LiveReloadService.ReloadAllActiveDocumentsNow();
        }

        [MenuItem(ReloadNowMenuPath, true, 121)]
        static bool ValidateReloadActiveNow() => EditorApplication.isPlaying;
    }
}
