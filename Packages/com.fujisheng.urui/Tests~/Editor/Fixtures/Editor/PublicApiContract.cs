#if UNITY_EDITOR
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace URUI.Tests.Editor
{
    /// <summary>
    /// 检查已编译运行时的公开边界、原生结构布局和默认诊断隔离。
    /// </summary>
    public static class PublicApiContract
    {
        /// <summary>
        /// 验证当前导入包的运行时契约，失败时抛出异常交给批处理入口。
        /// </summary>
        public static void Check()
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            var runtime = assemblies.Single(value => value.GetName().Name == "URUI.Runtime");
            var actual = runtime.GetExportedTypes().Select(value => value.FullName).OrderBy(value => value).ToArray();
            var required = new[] {
                "URUI.Documents.Document", "URUI.Hosting.Surface", "URUI.Hosting.SurfaceInput",
                "URUI.Elements.Element", "URUI.Elements.ElementContext", "URUI.Elements.ElementStyle",
                "URUI.Events.EventBase", "URUI.Events.ClickEvent", "URUI.Resources.ImageAsset",
                "URUI.Controls.Button", "URUI.Controls.TextField", "URUI.Controls.Toggle", "URUI.Controls.ListView"
            };
            string[] allowed = { "URUI.Documents", "URUI.Elements", "URUI.Events", "URUI.Resources", "URUI.Controls", "URUI.Hosting", "URUI.Styles", "URUI.Animation", "URUI.Media", "URUI.Rendering", "URUI.Rendering.Effects" };
            if (required.Except(actual).Any() || runtime.GetExportedTypes().Any(type => !allowed.Contains(type.Namespace)))
            {
                throw new Exception("URUI public boundary differs: " + string.Join(",", actual));
            }
            if (runtime.GetType("URUI.Elements.Element").IsSealed)
            {
                throw new Exception("Custom controls require an extensible Element");
            }
            var packet = runtime.GetType("URUI.Internal.Interop.ElementEventNative", true);
            if (System.Runtime.InteropServices.Marshal.SizeOf(packet) != 80
                || System.Runtime.InteropServices.Marshal.OffsetOf(packet, "text").ToInt32() != 72)
            {
                throw new Exception("Element event ABI layout differs");
            }

            CheckDebugIsolation(runtime);
            ProductionSafetyContract.Check(runtime);
            Debug.Log("URUI_SINGLE_API_PASS " + string.Join(",", actual));
        }

        static void CheckDebugIsolation(Assembly runtime)
        {
#if !URUI_DEBUG
            // 用实际程序集确认默认关闭的诊断类型没有混入正式运行时，避免只检查源码条件。
            var diagnosticNames = new[]
            {
                "PhaseFrame",
                "ApiFrame"
            };
            var hostType = runtime.GetType("URUI.Internal.Hosting.RenderHost");
            var included = hostType == null
                ? Array.Empty<string>()
                : hostType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(type => diagnosticNames.Contains(type.Name))
                    .Select(type => type.FullName)
                    .ToArray();
            if (included.Length > 0)
            {
                throw new Exception("URUI_DEBUG types included by default: " + string.Join(",", included));
            }

            Debug.Log("URUI_DEBUG_DEFAULT_OFF_PASS");
#endif
        }
    }
}
#endif
