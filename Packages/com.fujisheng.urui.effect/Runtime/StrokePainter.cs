using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using URUI.Elements;
using URUI.Rendering;
using URUI.Styles;

namespace URUI.Effect
{
    /// <summary>
    /// 通过公开绘制接口绘制局部坐标线段；线宽来自外置 --urui-line-width 样式。
    /// </summary>
    public sealed class StrokePainter : IDisposable
    {
        static readonly RenderParameterLayout layout = new(1, new RenderParameterField[]
        {
            new(new StylePropertyDefinition("--urui-line-width", StyleValueType.Pixels), 0, originOffset: 1, optional: true)
        });
        static Material sharedMaterial;
        static ExternalGeometryProgram sharedProgram;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            if (sharedMaterial)
            {
                URUI.Effect.Rendering.EffectObjectLifetime.Destroy(sharedMaterial);
            }
            sharedMaterial = null;
            sharedProgram = null;
        }

        static ExternalGeometryProgram AcquireSharedProgram()
        {
            if (!sharedMaterial)
            {
                var shader = UnityEngine.Resources.Load<Shader>("URUI.Effect/Stroke") ?? throw new InvalidOperationException("缺少线段绘制shader。");
                sharedMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                var descriptor = new RenderProgramDescriptor(RenderTextureEncoding.TextureDeclared, RenderColorSpace.Active, RenderColorSpace.Active,
                    RenderAlpha.Premultiplied, RenderBlendDomain.Active, BlendMode.One, BlendMode.OneMinusSrcAlpha,
                    RenderTargetCapability.Hdr, RenderSampling.LocalAddressing, RenderGeometry.Local);
                sharedProgram = new ExternalGeometryProgram(sharedMaterial, descriptor, positionComponents: 2);
            }
            return sharedProgram;
        }

        readonly Element element;
        Mesh mesh;
        ExternalGeometryProgram program;
        IDisposable registration;
        Vector2[] endpoints = Array.Empty<Vector2>();
        Color32[] colors = Array.Empty<Color32>();
        int endpointCount;
        int segmentCount;
        readonly List<Vector3> meshVertices = new();
        readonly List<Color32> meshColors = new();
        readonly List<int> meshIndices = new();
        ulong geometryVersion = 1;
        bool dirty = true;
        bool disposed;
        float width;

        public StrokePainter(Element element)
        {
            this.element = element ?? throw new ArgumentNullException(nameof(element));
            try
            {
                program = AcquireSharedProgram();
                mesh = new Mesh { name = "URUI strokes", hideFlags = HideFlags.HideAndDontSave };
                mesh.MarkDynamic();
                registration = element.Document.AttachGeometryProvider(element, "strokes", Paint, release: Release, parameters: layout);
            }
            catch
            {
                Release();
                throw;
            }
        }

        /// <summary>
        /// 端点按起点、终点成对提供，每段对应一个颜色；空数组清除线段。
        /// </summary>
        public void SetSegments(IReadOnlyList<Vector2> points, IReadOnlyList<Color> segmentColors)
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(StrokePainter));
            }
            if (points == null || segmentColors == null || points.Count % 2 != 0 || points.Count / 2 != segmentColors.Count)
            {
                throw new ArgumentException("每条线段必须有两个端点和一个颜色。");
            }
            int nextEndpoints = points.Count;
            int nextSegments = segmentColors.Count;
            if (endpoints.Length < nextEndpoints)
            {
                endpoints = new Vector2[nextEndpoints];
            }
            if (colors.Length < nextSegments)
            {
                colors = new Color32[nextSegments];
            }
            for (var i = 0; i < nextEndpoints; i++)
            {
                var point = points[i];
                if (!float.IsFinite(point.x) || !float.IsFinite(point.y))
                {
                    throw new ArgumentOutOfRangeException(nameof(points));
                }
                endpoints[i] = point;
            }
            for (var i = 0; i < nextSegments; i++)
            {
                var color = segmentColors[i];
                if (!float.IsFinite(color.r) || !float.IsFinite(color.g) || !float.IsFinite(color.b) || !float.IsFinite(color.a))
                {
                    throw new ArgumentOutOfRangeException(nameof(segmentColors));
                }
                colors[i] = color;
            }
            endpointCount = nextEndpoints;
            segmentCount = nextSegments;
            dirty = true;
        }

        void Paint(ExternalGeometryContext context)
        {
            if (context.IsClippedOut)
            {
                return;
            }
            var param = context.Parameters[0];
            float requested;
            if (param.y <= 0.5f)
            {
                requested = 1f;
            }
            else
            {
                requested = param.x;
                if (!float.IsFinite(requested) || requested <= 0)
                {
                    throw new InvalidOperationException("--urui-line-width 必须为有限的正px长度。");
                }
            }
            if (dirty || requested != width)
            {
                width = requested;
                BuildMesh();
                dirty = false;
                geometryVersion = geometryVersion == ulong.MaxValue ? 1UL : geometryVersion + 1UL;
            }
            if (mesh.vertexCount > 0)
            {
                context.Draw(new ExternalGeometryInput(mesh, geometryVersion), program, Matrix4x4.identity);
            }
        }

        void BuildMesh()
        {
            meshVertices.Clear();
            meshColors.Clear();
            meshIndices.Clear();
            int expectedVertices = segmentCount * 4;
            int expectedIndices = segmentCount * 6;
            if (meshVertices.Capacity < expectedVertices)
            {
                meshVertices.Capacity = expectedVertices;
            }
            if (meshColors.Capacity < expectedVertices)
            {
                meshColors.Capacity = expectedVertices;
            }
            if (meshIndices.Capacity < expectedIndices)
            {
                meshIndices.Capacity = expectedIndices;
            }
            for (var i = 0; i < segmentCount; i++)
            {
                var from = endpoints[i * 2];
                var to = endpoints[i * 2 + 1];
                var delta = to - from;
                if (delta.sqrMagnitude < .000001f)
                {
                    continue;
                }
                var normal = new Vector2(-delta.y, delta.x).normalized * (width * .5f);
                var start = meshVertices.Count;
                meshVertices.Add(from - normal);
                meshVertices.Add(from + normal);
                meshVertices.Add(to + normal);
                meshVertices.Add(to - normal);
                var color = colors[i];
                meshColors.Add(color);
                meshColors.Add(color);
                meshColors.Add(color);
                meshColors.Add(color);
                meshIndices.Add(start);
                meshIndices.Add(start + 1);
                meshIndices.Add(start + 2);
                meshIndices.Add(start);
                meshIndices.Add(start + 2);
                meshIndices.Add(start + 3);
            }
            mesh.Clear();
            mesh.indexFormat = meshVertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(meshVertices);
            mesh.SetColors(meshColors);
            mesh.SetTriangles(meshIndices, 0);
            mesh.RecalculateBounds();
        }

        void Release()
        {
            if (mesh)
            {
                URUI.Resources.GpuRetirement.DestroyOwnedObject(mesh);
                mesh = null;
            }
            program = null;
        }
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            registration?.Dispose();
            registration = null;
        }
    }
}
