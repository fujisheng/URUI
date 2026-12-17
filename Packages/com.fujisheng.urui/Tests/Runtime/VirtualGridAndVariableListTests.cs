using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using URUI.Controls;
using URUI.Documents;
using URUI.Elements;
using URUI.Hosting;
using URUI.Resources;

namespace URUI.Tests
{
    /// <summary>
    /// 验证 Pure Core VirtualListLayout、升级后的 ListView（横向/网格/变高）以及 VirtualListController 回收复用。
    /// </summary>
    public sealed class VirtualGridAndVariableListTests
    {
        GameObject root;
        GameObject cameraObject;
        Surface surface;
        Document document;

        [SetUp]
        public void SetUp()
        {
            cameraObject = new GameObject("VirtualListTestCamera", typeof(Camera));
            cameraObject.tag = "MainCamera";
            root = new GameObject("VirtualListTestSurface");
            surface = root.AddComponent<Surface>();
            surface.Viewport = new Vector2Int(640, 480);
            surface.Input.UseUnityInput = false;
            document = root.AddComponent<Document>();
            document.Surface = surface;
            document.TextResources = new[]
            {
                new TextResource("/urui/controls.css", UnityEngine.Resources.Load<TextAsset>("URUI/controls"))
            };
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
        }

        [Test]
        public void VirtualListLayoutSupportsFixedGridVariableHeightsAndAlignments()
        {
            var grid = new VirtualListLayout
            {
                Orientation = VirtualListOrientation.Vertical,
                ItemCount = 1000,
                LaneCount = 4,
                FixedItemExtent = 100f,
                CrossItemExtent = 80f,
                MainGap = 10f,
                CrossGap = 12f,
                PaddingStart = 20f,
                PaddingEnd = 30f,
                PaddingCrossStart = 15f,
                OverscanBefore = 1,
                OverscanAfter = 1
            };

            var visible = grid.ComputeVisibleRange(scrollOffset: 240f, viewportExtent: 250f);
            Assert.That(visible.VisibleCount, Is.LessThanOrEqualTo(24));
            var r5 = grid.GetItemRect(5);
            Assert.That(r5.X, Is.EqualTo(15f + 1f * (80f + 12f)).Within(0.01f));
            Assert.That(r5.Y, Is.EqualTo(20f + 1f * (100f + 10f)).Within(0.01f));

            // 变高条目 O(log N) 二分与前缀和定位验证
            var variable = new VirtualListLayout
            {
                ItemCount = 100,
                FixedItemExtent = 40f,
                MainGap = 5f,
                OverscanBefore = 0,
                OverscanAfter = 0
            };
            variable.SetItemExtent(0, 100f);
            variable.SetItemExtent(1, 200f);
            Assert.IsTrue(variable.HasVariableExtents);
            Assert.That(variable.GetItemRect(2).Y, Is.EqualTo(100f + 5f + 200f + 5f).Within(0.01f));
            var varRange = variable.ComputeVisibleRange(scrollOffset: 110f, viewportExtent: 250f);
            Assert.That(varRange.StartIndex, Is.EqualTo(1));
            Assert.That(varRange.EndIndex, Is.GreaterThanOrEqualTo(3));

            // SpaceAround 对齐验证（对齐 Flex space-around 语义）
            var aligned = new VirtualListLayout
            {
                Orientation = VirtualListOrientation.Horizontal,
                ItemCount = 3,
                FixedItemExtent = 100f,
                CrossItemExtent = 50f,
                MainViewportExtent = 420f,
                CrossViewportExtent = 100f,
                MainAlignment = VirtualListAlignment.SpaceAround,
                CrossAlignment = VirtualListAlignment.Center
            };
            var firstRect = aligned.GetItemRect(0);
            Assert.That(firstRect.X, Is.EqualTo(20f).Within(0.01f));
            Assert.That(firstRect.Y, Is.EqualTo(25f).Within(0.01f));
            Assert.That(aligned.GetItemRect(1).X, Is.EqualTo(160f).Within(0.01f));
            Assert.That(aligned.GetItemRect(2).X, Is.EqualTo(300f).Within(0.01f));
        }

        [Test]
        public void UpgradedListViewSupportsHorizontalMultiLaneAndVariableExtent()
        {
            document.LoadHtml(
                "<!doctype html><html><head><link rel='stylesheet' href='/urui/controls.css'>" +
                "<style>body{margin:0;}#list{width:300px;height:200px;overflow:scroll;}</style></head>" +
                "<body><urui-list-view id='list'></urui-list-view></body></html>",
                "/listview-grid-variable.html");

            var list = document.Q<ListView>("list");
            var items = new List<string>();
            for (var i = 0; i < 400; i++)
            {
                items.Add("Item-" + i);
            }
            list.Orientation = VirtualListOrientation.Horizontal;
            list.LaneCount = 2;
            list.FixedItemHeight = 90f;
            list.CrossItemExtent = 80f;
            list.MainGap = 10f;
            list.CrossGap = 8f;
            list.GetItemExtent = index => (index % 2 == 0) ? 90f : 120f;
            list.MakeItem = () => document.Create<Label>();
            list.BindItem = (el, idx) => el.Text = items[idx];
            list.ItemsSource = items;

            document.SynchronizeLayout();
            document.NotifyLayoutUpdated();

            Assert.That(list.RealizedItemCount, Is.GreaterThan(0));
            Assert.That(list.RealizedItemCount, Is.LessThan(30), "横向多行虚拟列表实例化节点必须受视口约束。");

            document.SynchronizeLayout();
            list.ScrollToItem(200);
            document.SynchronizeLayout();
            document.NotifyLayoutUpdated();
            Assert.That(list.RealizedItemCount, Is.LessThan(30));
            Assert.That(list.ScrollOffset.x, Is.GreaterThan(1000f));
        }

        [Test]
        public void VirtualListControllerBoundsRealizedNodesAcrossTenThousandItems()
        {
            document.LoadHtml(
                "<!doctype html><html><head><style>body{margin:0;}#vp{width:240px;height:300px;overflow-y:auto;}#content{position:relative;width:100%;}</style></head>" +
                "<body><div id='vp'><div id='content'></div></div></body></html>",
                "/virtual-controller.html");
            document.SynchronizeLayout();

            var vp = document.Q("vp");
            var content = document.Q("content");
            var boundIndices = new List<int>();
            using var controller = new VirtualListController(
                content,
                vp,
                () => document.CreateElement("div"),
                (el, idx) =>
                {
                    el.Text = "Row-" + idx;
                    boundIndices.Add(idx);
                });

            controller.Layout.FixedItemExtent = 50f;
            controller.Layout.CrossItemExtent = 240f;
            controller.SetItemCount(10000);
            document.SynchronizeLayout();

            Assert.That(controller.RealizedCount, Is.LessThanOrEqualTo(12), "10000 条数据仅应创建视口可见与缓冲区行数。");

            vp.ScrollOffset = new Vector2(0f, 5000f * 50f);
            controller.RefreshVisible();
            Assert.That(controller.RealizedCount, Is.LessThanOrEqualTo(12));
            Assert.Contains(5000, boundIndices);
        }
    }
}
