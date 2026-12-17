using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using URUI.Documents;
using URUI.Elements;
using URUI.Events;
using URUI.Hosting;

namespace URUI.Tests
{
    /// <summary>
    /// 验证单叶节点 opacity 折叠像素精度、5 域原生堆内存统计与多文档空闲 O(1) 刷新隔离。
    /// </summary>
    public sealed class SingleLeafOpacityAndIdleTests
    {
        GameObject root;
        GameObject cameraObject;
        Camera camera;
        RenderTexture target;
        Surface surface;

        [SetUp]
        public void SetUp()
        {
            Assert.AreNotEqual(UnityEngine.Rendering.GraphicsDeviceType.Null, SystemInfo.graphicsDeviceType,
                "GPU 渲染测试需在非 nographics 模式下运行。");
            cameraObject = new GameObject("OpacityIdleCamera", typeof(Camera));
            cameraObject.tag = "MainCamera";
            camera = cameraObject.GetComponent<Camera>();
            camera.enabled = true;
            camera.allowHDR = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            target = new RenderTexture(128, 128, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            camera.targetTexture = target;

            root = new GameObject("OpacityIdleSurface");
            surface = root.AddComponent<Surface>();
            surface.Viewport = new Vector2Int(128, 128);
            surface.Input.UseUnityInput = false;
        }

        [TearDown]
        public void TearDown()
        {
            if (root)
            {
                Object.DestroyImmediate(root);
            }
            if (cameraObject)
            {
                Object.DestroyImmediate(cameraObject);
            }
            if (target)
            {
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        Color CapturePixel(int x, int y)
        {
            camera.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            var read = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            try
            {
                read.ReadPixels(new Rect(x, 127 - y, 1, 1), 0, 0);
                read.Apply();
                return read.GetPixel(0, 0);
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(read);
            }
        }

        [UnityTest]
        public IEnumerator SingleLeafOpacityFoldMatchesExactLinearBlendAndExposesHeapStats()
        {
            var doc = root.AddComponent<Document>();
            doc.Surface = surface;
            doc.LoadHtml(
                "<!doctype html><html><head><style>body{margin:0;background:#000;}#leaf{width:64px;height:64px;background-color:#ff8040;opacity:0.5;}</style></head>" +
                "<body><div id='leaf'></div></body></html>",
                "/single-leaf-opacity.html");
            yield return null;
            yield return null;

            var stats = surface.GetRenderingStatistics();
            Assert.That(stats.Ready, Is.True);
            Assert.That(stats.NativeHeapDomBytes, Is.GreaterThan(0L));
            Assert.That(stats.NativeHeapStyleBytes, Is.GreaterThanOrEqualTo(0L));
            Assert.That(stats.NativeHeapTotalBytes, Is.GreaterThanOrEqualTo(
                stats.NativeHeapDomBytes + stats.NativeHeapStyleBytes + stats.NativeHeapGeometryBytes + stats.NativeHeapAtlasBytes + stats.NativeHeapPlanBytes));

            var actual = CapturePixel(16, 16);
            Color srgb = new Color32(0xff, 0x80, 0x40, 0xff);
            var expected = srgb.linear * 0.5f;
            Assert.That(Mathf.Abs(actual.r - expected.r), Is.LessThanOrEqualTo(1.5f / 255f));
            Assert.That(Mathf.Abs(actual.g - expected.g), Is.LessThanOrEqualTo(1.5f / 255f));
            Assert.That(Mathf.Abs(actual.b - expected.b), Is.LessThanOrEqualTo(1.5f / 255f));
        }

        [Test]
        public void IdleDocumentSkipsScanWhenSiblingDocumentMutates()
        {
            var idleObj = new GameObject("IdleDoc");
            idleObj.transform.SetParent(root.transform, false);
            var idleDoc = idleObj.AddComponent<Document>();
            idleDoc.Surface = surface;

            var activeObj = new GameObject("ActiveDoc");
            activeObj.transform.SetParent(root.transform, false);
            var activeDoc = activeObj.AddComponent<Document>();
            activeDoc.Surface = surface;

            var sb = new System.Text.StringBuilder("<!doctype html><html><head><style>body{margin:0;}.n{width:10px;height:4px;}</style></head><body>");
            for (var i = 0; i < 60; i++)
            {
                sb.Append("<div class='n' id='n").Append(i).Append("'></div>");
            }
            sb.Append("</body></html>");
            idleDoc.LoadHtml(sb.ToString(), "/idle-doc.html");
            activeDoc.LoadHtml("<!doctype html><html><head><style>body{margin:0;}#anim{width:32px;height:32px;background:#fff;}</style></head><body><div id='anim'></div></body></html>", "/active-doc.html");

            // 包装并完成首轮基准观察，发布原生版本证明。
            for (var i = 0; i < 60; i++)
            {
                _ = idleDoc.Q("n" + i);
            }
            idleDoc.SynchronizeLayout();
            idleDoc.NotifyLayoutUpdated();

            var idleLayoutCallbacks = 0;
            idleDoc.Q("n0").RegisterCallback<GeometryChangedEvent>(_ => idleLayoutCallbacks++);

            // 仅活跃文档持续发生变更；空闲文档不得因共享 Surface 的 stamp 推进而误触发布局变化。
            for (var frame = 0; frame < 5; frame++)
            {
                activeDoc.Q("anim").Style.Set("width", (32 + frame) + "px");
                activeDoc.SynchronizeLayout();
                idleDoc.NotifyLayoutUpdated();
            }
            Assert.That(idleLayoutCallbacks, Is.Zero);
        }
    }
}
