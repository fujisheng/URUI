using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Scripting;
using URUI.Hosting;

[assembly: AlwaysLinkAssembly]
[assembly: InternalsVisibleTo("URUI.InputSystem.Tests.PlayMode")]

namespace URUI.InputSystem
{
    /// <summary>
    /// 在启用 Unity 新 Input System 的项目中自动向 <see cref="SurfaceInput"/> 注册零配置默认输入源。
    /// </summary>
    [Preserve]
    internal static class InputSystemBootstrap
    {
        [Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Register()
        {
            SurfaceInput.RegisterInputSystemFactory(() => new InputSystemSurfaceInputSource());
        }
    }
}
