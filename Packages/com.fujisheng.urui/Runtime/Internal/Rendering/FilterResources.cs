using System;
using System.Collections.Generic;
using UnityEngine;
namespace URUI.Internal.Rendering
{
    internal sealed class FilterResources : IDisposable
    {
        static readonly Dictionary<string, Material> sharedMaterials = new(StringComparer.Ordinal);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetSharedMaterials()
        {
            sharedMaterials.Clear();
        }

        internal Material Material
        {
            get;
            private set;
        }
        internal FilterResources(string key)
        {
            if (sharedMaterials.TryGetValue(key, out var cached) && cached)
            {
                Material = cached;
                return;
            }
            var shader = UnityEngine.Resources.Load<Shader>("URUI/" + key);
            if (!shader || !shader.isSupported)
            {
                throw new NotSupportedException("滤镜 Shader 缺失或不受支持：" + key);
            }
            // 无状态滤镜着色器共享同一静态材质实例，参数通过 MaterialPropertyBlock 传递，降低页面冷启动分配。
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            sharedMaterials[key] = material;
            Material = material;
        }
        public void Dispose()
        {
            Material = null;
        }
    }
}
