using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using URUI.Documents;
using URUI.Hosting;
using URUI.Internal.Rendering;
using URUI.Resources;

namespace URUI.Tests
{
    /// <summary>
    /// 验证 R8 单通道增量字形图集、版本原位更新、Pass 4 均色顶点预线性化以及无状态滤镜材质复用。
    /// </summary>
    public sealed class R8GlyphAndLinearFastPathTests
    {
        GameObject root;
        GameObject cameraObject;
        Camera camera;
        RenderTexture target;
        Surface surface;
        Document document;

        [SetUp]
        public void SetUp()
        {
            Assert.AreNotEqual(UnityEngine.Rendering.GraphicsDeviceType.Null, SystemInfo.graphicsDeviceType,
                "GPU 渲染测试需在非 nographics 模式下运行。");
            cameraObject = new GameObject("R8FastPathCamera", typeof(Camera));
            cameraObject.tag = "MainCamera";
            camera = cameraObject.GetComponent<Camera>();
            camera.enabled = true;
            camera.allowHDR = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            target = new RenderTexture(128, 128, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            camera.targetTexture = target;

            root = new GameObject("R8FastPathSurface");
            surface = root.AddComponent<Surface>();
            surface.Viewport = new Vector2Int(128, 128);
            surface.Input.UseUnityInput = false;

            document = root.AddComponent<Document>();
            document.Surface = surface;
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

        Color[] CaptureRegion(int x, int y, int width, int height)
        {
            camera.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            var read = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            try
            {
                read.ReadPixels(new Rect(x, 128 - y - height, width, height), 0, 0);
                read.Apply();
                return read.GetPixels();
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(read);
            }
        }

        [UnityTest]
        public IEnumerator R8GlyphAtlasGrowsIncrementallyAndPreservesExistingGlyphs()
        {
            document.LoadHtml(
                "<!doctype html><html><head>" +
                "<style>body{margin:0;background:#000;}#line1,#line2{color:#fff;font-size:28px;line-height:36px;}</style></head>" +
                "<body><div id='line1'>AAAA</div><div id='line2'></div></body></html>",
                "/r8-incremental.html");
            yield return null;
            yield return null;

            var stats1 = surface.GetRenderingStatistics();
            Assert.That(stats1.Ready, Is.True);
            Assert.That(stats1.NativeHeapAtlasBytes, Is.GreaterThan(0L), "初始字形加载后图集堆统计应大于 0。");

            var beforeLine1 = CaptureRegion(0, 0, 128, 36);
            var litBefore = 0;
            for (var i = 0; i < beforeLine1.Length; i++)
            {
                if (beforeLine1[i].r > 0.5f)
                {
                    litBefore++;
                }
            }
            Assert.That(litBefore, Is.GreaterThan(20), "初始 ASCII 文本应正确渲染。");

            // 追加新字形以触发 R8 字形页增量扩展及 revision 原位更新。
            document.Q("line2").Text = "WXYZ1234";
            yield return null;
            yield return null;

            var afterLine1 = CaptureRegion(0, 0, 128, 36);
            var diffCount = 0;
            for (var i = 0; i < beforeLine1.Length; i++)
            {
                if (Mathf.Abs(beforeLine1[i].r - afterLine1[i].r) > (2f / 255f))
                {
                    diffCount++;
                }
            }
            Assert.That(diffCount, Is.Zero, "R8 字形增量上传不得破坏已渲染字形的像素精度。");

            var afterLine2 = CaptureRegion(0, 36, 128, 40);
            var litLine2 = 0;
            for (var i = 0; i < afterLine2.Length; i++)
            {
                if (afterLine2[i].r > 0.5f)
                {
                    litLine2++;
                }
            }
            Assert.That(litLine2, Is.GreaterThan(20), "增量新增字形也应正确栅格化上传。");
        }

        [UnityTest]
        public IEnumerator UniformColorLinearFastPathMatchesExpectedLinearColorWithinOneLsb()
        {
            document.LoadHtml(
                "<!doctype html><html><head><style>body{margin:0;background:#000;}#solid{width:64px;height:64px;background-color:#8040c0;}</style></head>" +
                "<body><div id='solid'></div></body></html>",
                "/pass4-uniform.html");
            yield return null;
            yield return null;

            var pixels = CaptureRegion(16, 16, 1, 1);
            var actual = pixels[0];
            var expected = new Color32(0x80, 0x40, 0xc0, 0xff);
            Color srgb = expected;
            var expectedLinear = srgb.linear;

            Assert.That(Mathf.Abs(actual.r - expectedLinear.r), Is.LessThanOrEqualTo(1.5f / 255f));
            Assert.That(Mathf.Abs(actual.g - expectedLinear.g), Is.LessThanOrEqualTo(1.5f / 255f));
            Assert.That(Mathf.Abs(actual.b - expectedLinear.b), Is.LessThanOrEqualTo(1.5f / 255f));
            Assert.That(Mathf.Abs(actual.a - 1f), Is.LessThanOrEqualTo(1.5f / 255f));
        }

        [Test]
        public void FilterResourcesSharesStatelessMaterialsAcrossInstances()
        {
            using var first = new FilterResources("Blur");
            using var second = new FilterResources("Blur");
            Assert.IsNotNull(first.Material);
            Assert.AreSame(first.Material, second.Material);
            first.Dispose();
            Assert.IsNull(first.Material);
            Assert.IsTrue((bool)second.Material, "释放单个 FilterResources 持有者不得销毁共享材质。");
        }
    }
}
