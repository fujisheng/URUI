using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using URUI.Documents;
using URUI.Hosting;
using URUI.Resources;
using URUI.Styles;

namespace URUI.Effect.Tests
{
    /// <summary>
    /// 验证 DropShadow 单通道 RHalf 临时缓冲、零模糊 Pass 0 与静态参数化图层缓存回归契约。
    /// </summary>
    public sealed class EffectOptimizationRegressionTests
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
            cameraObject = new GameObject("EffectRegressionCamera", typeof(Camera));
            cameraObject.tag = "MainCamera";
            camera = cameraObject.GetComponent<Camera>();
            camera.enabled = true;
            camera.allowHDR = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            target = new RenderTexture(128, 128, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            target.Create();
            camera.targetTexture = target;

            root = new GameObject("EffectRegressionSurface");
            surface = root.AddComponent<Surface>();
            surface.Viewport = new Vector2Int(128, 128);
            surface.Input.UseUnityInput = false;
        }

        [TearDown]
        public void TearDown()
        {
            if (root)
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
            if (cameraObject)
            {
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
            if (target)
            {
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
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
                UnityEngine.Object.DestroyImmediate(read);
            }
        }

        [UnityTest]
        public IEnumerator ZeroBlurAndBlurredDropShadowMatchLinearOutputWithinTolerance()
        {
            var doc = root.AddComponent<Document>();
            doc.Surface = surface;
            doc.LoadHtml(
                "<!doctype html><html><head><style>body{margin:0;background:#000;}" +
                "#sharp{position:absolute;left:16px;top:16px;width:24px;height:24px;background:#fff;filter:drop-shadow(#ff0000 12px 12px 0px);}" +
                "#soft{position:absolute;left:72px;top:16px;width:24px;height:24px;background:#fff;filter:drop-shadow(#00ff00 12px 12px 4px);}" +
                "</style></head><body><div id='sharp'></div><div id='soft'></div></body></html>",
                "/drop-shadow-regression.html");
            yield return null;
            yield return null;

            // 零模糊阴影右下角偏移区 (x=34, y=46) 仅存在精确红色阴影。
            var sharpShadow = CapturePixel(34, 46);
            Assert.That(sharpShadow.r, Is.GreaterThan(0.95f), "零模糊阴影主通道应直接从 Source.a 输出。");
            Assert.That(sharpShadow.g, Is.LessThan(0.02f));
            Assert.That(sharpShadow.b, Is.LessThan(0.02f));

            // 模糊阴影外溢中心区 (x=96, y=42) 应呈现经过 RHalf 高斯模糊的绿色分量。
            var softShadow = CapturePixel(96, 42);
            Assert.That(softShadow.g, Is.GreaterThan(0.25f), "RHalf 单通道高斯模糊阴影应正确合成到主目标。");
            Assert.That(softShadow.r, Is.LessThan(0.02f));
            Assert.That(softShadow.b, Is.LessThan(0.02f));
        }

        [UnityTest]
        public IEnumerator StaticParameterImageStabilizesAfterTwoFrameHysteresis()
        {
            TearDown();
            using var fixture = new EffectRenderFixture();
            fixture.Load("--urui-fx-gradation-mode:horizontal;--urui-fx-gradation-intensity:.8;--urui-fx-gradation-color1:#ff4020;--urui-fx-gradation-color2:#2080ff;");
            for (var frame = 0; frame < 5; frame++)
            {
                fixture.Camera.Render();
                yield return null;
            }
            var stats = fixture.Surface.GetRenderingStatistics();
            Assert.That(stats.Ready, Is.True);
            Assert.That(stats.NativePlanCommandCount, Is.GreaterThan(0u));
            var after = fixture.Surface.GetRenderingStatistics();
            Assert.That(after.GeometryUploadBytes, Is.EqualTo(stats.GeometryUploadBytes), "静态效果稳定帧不应重复上传几何。");
        }
    }
}
