using System.IO;
using UnityEditor;
using URUI.Editor.LiveReload;

namespace URUI.Effect.Editor
{
    internal static class EffectLiveReloadMount
    {
        [InitializeOnLoadMethod]
        static void RegisterEffectMount()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(EffectLiveReloadMount).Assembly);
            var diskRoot = package != null
                ? Path.Combine(package.resolvedPath, "Runtime", "Resources", "URUI.Effect")
                : Path.Combine("Packages", "com.fujisheng.urui.effect", "Runtime", "Resources", "URUI.Effect");
            LiveReloadMounts.Register("/urui-effect/", diskRoot);
        }
    }
}
