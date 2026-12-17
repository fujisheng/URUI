using NUnit.Framework;
using UnityEngine;
using URUI.Controls;
using URUI.Documents;
using URUI.Hosting;
using URUI.Resources;

namespace URUI.Tests
{
    /// <summary>
    /// 验证 urui_element_fit_text 驱动 TextFit 在单帧内精确收敛，消除多帧布局震荡与 pending 滞留。
    /// </summary>
    public sealed class TextFitConvergenceTests
    {
        GameObject root;
        GameObject cameraObject;
        Surface surface;
        Document document;

        [SetUp]
        public void SetUp()
        {
            cameraObject = new GameObject("TextFitTestCamera", typeof(Camera));
            cameraObject.tag = "MainCamera";
            root = new GameObject("TextFitTestSurface");
            surface = root.AddComponent<Surface>();
            surface.Input.UseUnityInput = false;
            document = root.AddComponent<Document>();
            document.Surface = surface;

            var resources = new System.Collections.Generic.List<TextResource>
            {
                new TextResource("/urui/base.css", UnityEngine.Resources.Load<TextAsset>("URUI/base"))
            };
            foreach (var family in new[] { "Serif", "Sans", "Mono" })
            {
                foreach (var face in new[] { "Regular", "Italic", "Bold", "BoldItalic" })
                {
                    var name = "Liberation" + family + "-" + face + ".ttf";
                    resources.Add(new TextResource("/urui/Fonts/" + name + ".bytes", UnityEngine.Resources.Load<TextAsset>("URUI/Fonts/" + name)));
                }
            }
            document.TextResources = resources.ToArray();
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
        }

        [Test]
        public void TextFitConvergesImmediatelyInSingleLayoutPass()
        {
            document.LoadHtml(
                "<!doctype html><html><head><link rel='stylesheet' href='/urui/base.css'>" +
                "<style>#host{width:110px;height:32px;--urui-text-fit-min:8px;--urui-text-fit-max:26px;}#content{width:100%;font-size:26px;}</style></head>" +
                "<body><div id='host'><div id='content'>Long text needing immediate single frame binary fit</div></div></body></html>",
                "/text-fit-single-frame.html");
            document.SynchronizeLayout();

            var host = document.Q("host");
            var content = document.Q("content");
            using var fit = new TextFit(host, content);

            // 仅触发一次布局回调即可完成二分求值，不再进入多帧 text-fit-pending 轮询。
            document.NotifyLayoutUpdated();
            Assert.IsFalse(host.ClassListContains("text-fit-pending"), "单次原生求值后不应滞留 text-fit-pending 类。");
            Assert.IsTrue(fit.Fits, "测试区间内的长文本应在 [8px, 26px] 内找到可容纳字号。");

            document.SynchronizeLayout();
            Assert.That(content.Layout.height, Is.LessThanOrEqualTo(32.2f));
            Assert.That(content.ScrollSize.x, Is.LessThanOrEqualTo(110.2f));

            // 更换更短文本后，同样应在单次更新内上调回最大字号且无 pending。
            content.Text = "Ok";
            document.SynchronizeLayout();
            document.NotifyLayoutUpdated();
            Assert.IsFalse(host.ClassListContains("text-fit-pending"));
            Assert.IsTrue(fit.Fits);
            Assert.AreEqual("26px", content.Style.Get("font-size"));
        }
    }
}
