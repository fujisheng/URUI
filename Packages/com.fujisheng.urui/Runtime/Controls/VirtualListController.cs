using System;
using System.Collections.Generic;
using UnityEngine;
using URUI.Documents;
using URUI.Elements;
using URUI.Events;

namespace URUI.Controls
{
    /// <summary>
    /// 通用虚拟列表控制器：将任意 URUI 容器与滚动视口组合为可回收子树的虚拟列表，零全量 DOM 开销。
    /// </summary>
    public sealed class VirtualListController : IDisposable
    {
        sealed class Entry
        {
            internal Element Element;
            internal int Index = -1;
            internal Vector4 AppliedRect = new Vector4(float.NaN, float.NaN, float.NaN, float.NaN);
        }

        readonly Element container;
        readonly Element viewport;
        readonly Document document;
        readonly VirtualListLayout layout = new VirtualListLayout();
        readonly Func<Element> createItem;
        readonly Action<Element, int> bindItem;
        readonly Action<Element, int> unbindItem;
        readonly Func<Element, int, float> measureItemExtent;
        readonly List<Entry> activeEntries = new List<Entry>();
        readonly Dictionary<int, Entry> activeByIndex = new Dictionary<int, Entry>();
        readonly List<Entry> pool = new List<Entry>();
        readonly IDisposable scrollSubscription;
        readonly Action<Document> layoutHandler;
        readonly Action refreshAfterEvent;

        float lastWrittenMainExtent = float.NaN;
        int lastStart = -1;
        int lastEnd = -1;
        int lastCount = -1;
        bool refreshing;
        bool refreshQueued;
        bool disposed;

        public VirtualListController(
            Element container,
            Element viewport,
            Func<Element> createItem,
            Action<Element, int> bindItem,
            Action<Element, int> unbindItem = null,
            Func<Element, int, float> measureItemExtent = null)
        {
            this.container = container ?? throw new ArgumentNullException(nameof(container));
            this.viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
            if (!ReferenceEquals(container.Document, viewport.Document))
            {
                throw new ArgumentException("虚拟列表容器与视口必须属于同一文档。", nameof(viewport));
            }
            document = container.Document;
            this.createItem = createItem ?? throw new ArgumentNullException(nameof(createItem));
            this.bindItem = bindItem ?? throw new ArgumentNullException(nameof(bindItem));
            this.unbindItem = unbindItem;
            this.measureItemExtent = measureItemExtent;

            refreshAfterEvent = RefreshAfterEvent;
            layoutHandler = _ => QueueRefresh();
            scrollSubscription = this.viewport.RegisterCallback<ScrollEvent>(_ => QueueRefresh());
            document.LayoutUpdated += layoutHandler;
        }

        void QueueRefresh()
        {
            if (disposed || refreshing || refreshQueued)
            {
                return;
            }
            refreshQueued = true;
            document.RunAfterEvent(refreshAfterEvent);
        }

        void RefreshAfterEvent()
        {
            refreshQueued = false;
            RefreshVisible(false);
        }

        public VirtualListLayout Layout => layout;
        public int RealizedCount => activeEntries.Count;
        public int PooledCount => pool.Count;

        public void SetItemCount(int count, bool forceRebind = true)
        {
            RequireAlive();
            layout.ItemCount = count;
            if (layout.HasVariableExtents && forceRebind)
            {
                layout.ResetVariableExtents();
            }
            RefreshVisible(forceRebind);
        }

        public void ScrollToIndex(int index, bool alignStart = false)
        {
            RequireAlive();
            if (index < 0 || index >= layout.ItemCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            if (!viewport.HasLayout)
            {
                return;
            }
            var viewportSize = viewport.ContentRect.size;
            var mainExtent = layout.Orientation == VirtualListOrientation.Vertical ? viewportSize.y : viewportSize.x;
            var currentOffset = layout.Orientation == VirtualListOrientation.Vertical ? viewport.ScrollOffset.y : viewport.ScrollOffset.x;
            var target = layout.GetScrollOffsetForItem(index, mainExtent, currentOffset, alignStart);
            var offset = viewport.ScrollOffset;
            if (layout.Orientation == VirtualListOrientation.Vertical)
            {
                offset.y = target;
            }
            else
            {
                offset.x = target;
            }
            viewport.ScrollOffset = offset;
            RefreshVisible(false);
        }

        public void RefreshVisible(bool forceRebind = false)
        {
            if (disposed || refreshing || !container.IsValid || !viewport.IsValid || !viewport.HasLayout || !container.HasLayout)
            {
                return;
            }

            refreshing = true;
            document.BeginControlUpdate();
            try
            {
                if (container.ResolvedStyle.Get("position") == "static")
                {
                    container.Style.Set("position", "relative");
                }

                var crossSize = container.ContentRect.size;
                layout.CrossViewportExtent = layout.Orientation == VirtualListOrientation.Vertical ? crossSize.x : crossSize.y;
                var vpSize = viewport.ContentRect.size;
                var mainViewport = layout.Orientation == VirtualListOrientation.Vertical ? vpSize.y : vpSize.x;
                layout.MainViewportExtent = mainViewport;

                var scrollOffset = layout.Orientation == VirtualListOrientation.Vertical ? viewport.ScrollOffset.y : viewport.ScrollOffset.x;
                var range = layout.ComputeVisibleRange(scrollOffset, mainViewport);

                if (!forceRebind && range.StartIndex == lastStart && range.EndIndex == lastEnd && layout.ItemCount == lastCount &&
                    lastWrittenMainExtent == range.TotalContentExtent)
                {
                    return;
                }

                ApplyContainerExtent(range.TotalContentExtent);
                activeByIndex.Clear();

                for (var i = activeEntries.Count - 1; i >= 0; i--)
                {
                    var entry = activeEntries[i];
                    if (!forceRebind && entry.Index >= range.StartIndex && entry.Index < range.EndIndex && !activeByIndex.ContainsKey(entry.Index))
                    {
                        activeByIndex.Add(entry.Index, entry);
                        continue;
                    }
                    if (entry.Index >= 0)
                    {
                        unbindItem?.Invoke(entry.Element, entry.Index);
                        entry.Index = -1;
                    }
                    if (entry.Element.IsValid)
                    {
                        entry.Element.Style.Set("display", "none");
                    }
                    activeEntries.RemoveAt(i);
                    pool.Add(entry);
                }

                var measuredChanged = false;
                for (var index = range.StartIndex; index < range.EndIndex; index++)
                {
                    if (!activeByIndex.TryGetValue(index, out var entry))
                    {
                        if (pool.Count > 0)
                        {
                            var last = pool.Count - 1;
                            entry = pool[last];
                            pool.RemoveAt(last);
                            if (!entry.Element.IsValid)
                            {
                                entry = null;
                            }
                            else
                            {
                                entry.Element.Style.Remove("display");
                            }
                        }
                        if (entry == null)
                        {
                            var element = createItem();
                            if (element == null || !element.IsValid || !ReferenceEquals(element.Document, document))
                            {
                                throw new InvalidOperationException("虚拟列表条目工厂必须返回同文档有效元素。");
                            }
                            element.Style.Position = Position.Absolute;
                            container.Add(element);
                            entry = new Entry { Element = element };
                        }
                        entry.Index = index;
                        activeEntries.Add(entry);
                        bindItem(entry.Element, index);
                        if (disposed || !container.IsValid)
                        {
                            return;
                        }
                        if (measureItemExtent != null)
                        {
                            var measured = measureItemExtent(entry.Element, index);
                            if (float.IsFinite(measured) && measured > 0f)
                            {
                                var prevExtent = layout.GetItemExtent(index);
                                if (Mathf.Abs(prevExtent - measured) > 0.01f)
                                {
                                    layout.SetItemExtent(index, measured);
                                    measuredChanged = true;
                                }
                            }
                        }
                    }

                    ApplyItemRect(entry, layout.GetItemRect(index));
                }

                if (measuredChanged)
                {
                    ApplyContainerExtent(layout.TotalContentExtent);
                    for (var i = 0; i < activeEntries.Count; i++)
                    {
                        var entry = activeEntries[i];
                        if (entry.Index >= 0 && entry.Index < layout.ItemCount)
                        {
                            ApplyItemRect(entry, layout.GetItemRect(entry.Index));
                        }
                    }
                }

                lastStart = range.StartIndex;
                lastEnd = range.EndIndex;
                lastCount = layout.ItemCount;
            }
            finally
            {
                activeByIndex.Clear();
                refreshing = false;
                document.EndControlUpdate();
            }
        }

        void ApplyContainerExtent(float totalExtent)
        {
            if (lastWrittenMainExtent == totalExtent)
            {
                return;
            }
            if (layout.Orientation == VirtualListOrientation.Vertical)
            {
                container.Style.Height = totalExtent;
            }
            else
            {
                container.Style.Width = totalExtent;
            }
            lastWrittenMainExtent = totalExtent;
        }

        static void ApplyItemRect(Entry entry, VirtualListItemRect rect)
        {
            var packed = new Vector4(rect.X, rect.Y, rect.Width, rect.Height);
            if (entry.AppliedRect == packed)
            {
                return;
            }
            var style = entry.Element.Style;
            if (entry.AppliedRect.x != packed.x)
            {
                style.Left = packed.x;
            }
            if (entry.AppliedRect.y != packed.y)
            {
                style.Top = packed.y;
            }
            if (entry.AppliedRect.z != packed.z)
            {
                style.Width = packed.z;
            }
            if (entry.AppliedRect.w != packed.w)
            {
                style.Height = packed.w;
            }
            entry.AppliedRect = packed;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            document.LayoutUpdated -= layoutHandler;
            scrollSubscription.Dispose();
            for (var i = 0; i < activeEntries.Count; i++)
            {
                var entry = activeEntries[i];
                if (entry.Index >= 0)
                {
                    try
                    {
                        unbindItem?.Invoke(entry.Element, entry.Index);
                    }
                    catch (Exception error)
                    {
                        Debug.LogException(error);
                    }
                }
                if (entry.Element.IsValid && !document.HasPendingInvalidation)
                {
                    entry.Element.Destroy();
                }
            }
            for (var i = 0; i < pool.Count; i++)
            {
                if (pool[i].Element.IsValid && !document.HasPendingInvalidation)
                {
                    pool[i].Element.Destroy();
                }
            }
            activeEntries.Clear();
            activeByIndex.Clear();
            pool.Clear();
        }

        void RequireAlive()
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(VirtualListController));
            }
        }
    }
}
