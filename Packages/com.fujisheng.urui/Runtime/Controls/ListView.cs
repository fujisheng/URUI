using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using URUI.Elements;
using URUI.Events;

namespace URUI.Controls
{
    /// <summary>
    /// 虚拟列表组件：默认定高纵向模式兼容既有行为，同时通过 <see cref="VirtualListLayout"/> 支持横向、多列网格与变高条目。
    /// </summary>
    public class ListView : ScrollView
    {
        sealed class Row
        {
            internal Element Element;
            internal int Index = -1;
            internal int BindingVersion;
            internal Action<Element, int> Unbind;
            internal float WrittenLeft = float.NaN;
            internal float WrittenTop = float.NaN;
            internal float WrittenWidth = float.NaN;
            internal float WrittenHeight = float.NaN;
            internal bool Selected;
            internal readonly Dictionary<int, int> PressedVersions = new Dictionary<int, int>();
        }
        readonly List<Row> rows = new List<Row>();
        readonly Dictionary<int, Row> activeByIndex = new Dictionary<int, Row>();
        readonly List<Row> recyclable = new List<Row>();
        readonly VirtualListLayout layout = new VirtualListLayout();
        IList items;
        float itemHeight = 24;
        float crossItemExtent = float.NaN;
        int laneCount = 1;
        float mainGap;
        float crossGap;
        VirtualListOrientation orientation = VirtualListOrientation.Vertical;
        Func<int, float> getItemExtent;
        int selectedIndex = -1;
        bool refreshing;
        bool hasRenderedRange;
        int lastCount = -1;
        int lastFirst = -1;
        int lastEnd = -1;
        float lastTotalExtent = float.NaN;
        float lastItemHeight = float.NaN;
        /// <summary>
        /// 文档工厂构造入口。
        /// </summary>
        protected internal ListView(ElementContext context) : base(context) { }

        internal override bool HasUpdateHook => true;
        internal override bool StretchContentWidth => orientation == VirtualListOrientation.Vertical;
        /// <summary>
        /// 数据源；设置会重建行。原地修改后调用 RefreshItems。
        /// </summary>
        public IList ItemsSource
        {
            get
            {
                RequireValid();
                return items;
            }
            set
            {
                RequireValid();
                items = value;
                Rebuild();
            }
        }
        /// <summary>
        /// 创建可复用行的工厂；返回同一文档、未挂载且未被其他行使用的元素。
        /// </summary>
        public Func<Element> MakeItem
        {
            get;
            set;
        }
        /// <summary>
        /// 把数据索引绑定到行；应与 UnbindItem 配合清理业务订阅。
        /// </summary>
        public Action<Element, int> BindItem
        {
            get;
            set;
        }
        /// <summary>
        /// 行更换数据或退役前调用，索引代表旧绑定。
        /// </summary>
        public Action<Element, int> UnbindItem
        {
            get;
            set;
        }
        /// <summary>
        /// 每行像素高度，必须为正有限值。
        /// </summary>
        public float FixedItemHeight
        {
            get
            {
                RequireValid();
                return itemHeight;
            }
            set
            {
                RequireValid();
                ElementStyle.RequireFinite(value);
                if (value <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                itemHeight = value;
                Rebuild();
            }
        }
        /// <summary>
        /// 主滚动轴方向，默认纵向。
        /// </summary>
        public VirtualListOrientation Orientation
        {
            get
            {
                RequireValid();
                return orientation;
            }
            set
            {
                RequireValid();
                if (orientation != value)
                {
                    orientation = value;
                    Rebuild();
                }
            }
        }
        /// <summary>
        /// 交叉轴列数（纵向）或行数（横向），默认为 1。
        /// </summary>
        public int LaneCount
        {
            get
            {
                RequireValid();
                return laneCount;
            }
            set
            {
                RequireValid();
                if (value < 1)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                if (laneCount != value)
                {
                    laneCount = value;
                    Rebuild();
                }
            }
        }
        /// <summary>
        /// 主轴条目间距（像素）。
        /// </summary>
        public float MainGap
        {
            get
            {
                RequireValid();
                return mainGap;
            }
            set
            {
                RequireValid();
                ElementStyle.RequireFinite(value);
                if (mainGap != value)
                {
                    mainGap = value;
                    Rebuild();
                }
            }
        }
        /// <summary>
        /// 交叉轴轨道间距（像素）。
        /// </summary>
        public float CrossGap
        {
            get
            {
                RequireValid();
                return crossGap;
            }
            set
            {
                RequireValid();
                ElementStyle.RequireFinite(value);
                if (crossGap != value)
                {
                    crossGap = value;
                    Rebuild();
                }
            }
        }
        /// <summary>
        /// 可选交叉轴固定尺寸（横向模式或多列网格建议使用；NaN 表示单列 100% 铺满）。
        /// </summary>
        public float CrossItemExtent
        {
            get
            {
                RequireValid();
                return crossItemExtent;
            }
            set
            {
                RequireValid();
                if (!float.IsNaN(value) && (!float.IsFinite(value) || value <= 0f))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                if (!Equals(crossItemExtent, value))
                {
                    crossItemExtent = value;
                    Rebuild();
                }
            }
        }
        /// <summary>
        /// 可选按索引提供变长主轴尺寸回调；为空时使用 FixedItemHeight 定长 O(1) 模式。
        /// </summary>
        public Func<int, float> GetItemExtent
        {
            get => getItemExtent;
            set
            {
                RequireValid();
                if (!ReferenceEquals(getItemExtent, value))
                {
                    getItemExtent = value;
                    Rebuild();
                }
            }
        }
        /// <summary>
        /// 当前已实例化行数量，可用于检查虚拟化范围。
        /// </summary>
        public int RealizedItemCount
        {
            get
            {
                RequireValid();
                return rows.Count;
            }
        }
        /// <summary>
        /// 单选索引，-1 取消选择。
        /// </summary>
        public int SelectedIndex
        {
            get
            {
                RequireValid();
                return selectedIndex;
            }
            set
            {
                RequireValid();
                if (value < -1 || value >= (items?.Count ?? 0))
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                if (selectedIndex == value)
                {
                    return;
                }

                selectedIndex = value;
                RefreshSelection();
                NotifyIndex(SelectionChanged, value);
            }
        }
        /// <summary>
        /// 选中索引改变时触发；数据缩短导致选择失效时也触发。
        /// </summary>
        public event Action<int> SelectionChanged;
        /// <summary>
        /// 列表自身获得焦点后，Enter 确认当前选中项。
        /// </summary>
        public event Action<int> ItemChosen;
        /// <summary>
        /// 刷新现有数据绑定，保留可复用行。
        /// </summary>
        public void RefreshItems() => RefreshVisible(true);
        /// <summary>
        /// 销毁现有行并使用当前工厂重新构建。
        /// </summary>
        public void Rebuild()
        {
            RequireValid();
            if (refreshing)
            {
                throw new InvalidOperationException("不能在行绑定/解绑中重建列表。");
            }

            Document.BeginControlUpdate();
            try
            {
                hasRenderedRange = false;
                lastTotalExtent = float.NaN;
                layout.ResetVariableExtents();
                activeByIndex.Clear();
                recyclable.Clear();
                foreach (var row in rows)
                {
                    Retire(row);
                    if (Document.HasPendingInvalidation)
                    {
                        return;
                    }
                }
                rows.Clear();
                if (HasLayout)
                {
                    RefreshVisible(true);
                }
            }
            finally
            {
                Document.EndControlUpdate();
            }
        }
        /// <summary>
        /// 滚动到指定项。
        /// </summary>
        public void ScrollToItem(int index)
        {
            RequireValid();
            int count = items?.Count ?? 0;
            if (index < 0 || index >= count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            SyncLayout(count, false);
            var vp = HasLayout ? ViewportRect : default;
            float vpMain = orientation == VirtualListOrientation.Vertical ? vp.height : vp.width;
            float cur = orientation == VirtualListOrientation.Vertical ? ScrollOffset.y : ScrollOffset.x;
            float target = vpMain > 0f
                ? layout.GetScrollOffsetForItem(index, vpMain, cur, true)
                : (index / laneCount) * Mathf.Max(0.001f, itemHeight + mainGap);
            ScrollOffset = orientation == VirtualListOrientation.Vertical
                ? new Vector2(ScrollOffset.x, target)
                : new Vector2(target, ScrollOffset.y);
            if (IsValid && !Document.HasPendingInvalidation)
            {
                RefreshVisible(false);
            }
        }
        /// <summary>
        /// 布局完成后按视口和偏移更新可见行。
        /// </summary>
        protected override void OnUpdate()
        {
            base.OnUpdate();
            RefreshVisible(false);
        }

        void SyncLayout(int count, bool refreshVariableExtents)
        {
            layout.Orientation = orientation;
            layout.ItemCount = count;
            layout.LaneCount = laneCount;
            layout.FixedItemExtent = itemHeight;
            var crossFallback = HasLayout ? (orientation == VirtualListOrientation.Vertical ? ViewportRect.width : ViewportRect.height) : itemHeight;
            var resolvedCross = !float.IsNaN(crossItemExtent) ? crossItemExtent : Mathf.Max(1f, crossFallback);
            layout.CrossItemExtent = resolvedCross;
            layout.MainGap = mainGap;
            layout.CrossGap = crossGap;
            if (getItemExtent != null)
            {
                if (refreshVariableExtents || !layout.HasVariableExtents)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float ext = getItemExtent(i);
                        layout.SetItemExtent(i, ext > 0f && float.IsFinite(ext) ? ext : itemHeight);
                    }
                }
            }
            else if (layout.HasVariableExtents)
            {
                layout.ResetVariableExtents();
            }
        }

        void RefreshVisible(bool rebind)
        {
            RequireValid();
            if (refreshing)
            {
                throw new InvalidOperationException("不能在行回调中刷新列表。");
            }

            if (!HasLayout)
            {
                return;
            }

            int count = items?.Count ?? 0;
            SyncLayout(count, rebind);
            var vp = ViewportRect;
            float viewportMain = orientation == VirtualListOrientation.Vertical ? vp.height : vp.width;
            float scrollMain = orientation == VirtualListOrientation.Vertical ? ScrollOffset.y : ScrollOffset.x;
            VirtualListRange range;
            if (viewportMain > 0f)
            {
                range = layout.ComputeVisibleRange(scrollMain, viewportMain);
            }
            else
            {
                int fallbackEnd = Mathf.Min(count, 2 * laneCount);
                range = new VirtualListRange(0, fallbackEnd, layout.TotalContentExtent);
            }

            float totalExtent = range.TotalContentExtent;
            if (!float.IsFinite(totalExtent))
            {
                throw new InvalidOperationException("列表总尺寸超出可表示范围。");
            }

            int first = range.StartIndex;
            int end = range.EndIndex;
            int visible = range.VisibleCount;
            if (!rebind && hasRenderedRange && count == lastCount && first == lastFirst && end == lastEnd
                && totalExtent == lastTotalExtent && itemHeight == lastItemHeight && rows.Count == visible)
            {
                return;
            }

            if (lastTotalExtent != totalExtent)
            {
                if (orientation == VirtualListOrientation.Vertical)
                {
                    ContentContainer.Style.Height = totalExtent;
                }
                else
                {
                    ContentContainer.Style.Width = totalExtent;
                    ContentContainer.Style.Height = Length.Percent(100);
                }
                lastTotalExtent = totalExtent;
            }

            hasRenderedRange = false;
            refreshing = true;
            Document.BeginControlUpdate();
            try
            {
                activeByIndex.Clear();
                recyclable.Clear();
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    if (!rebind && row.Index >= first && row.Index < end && !activeByIndex.ContainsKey(row.Index))
                    {
                        activeByIndex.Add(row.Index, row);
                    }
                    else
                    {
                        recyclable.Add(row);
                    }
                }

                while (rows.Count > visible && recyclable.Count > 0)
                {
                    var row = recyclable[recyclable.Count - 1];
                    recyclable.RemoveAt(recyclable.Count - 1);
                    rows.Remove(row);
                    Retire(row);
                    if (Document.HasPendingInvalidation)
                    {
                        return;
                    }
                }

                bool stretchCross = orientation == VirtualListOrientation.Vertical && laneCount == 1 && float.IsNaN(crossItemExtent);
                for (int index = first; index < end; index++)
                {
                    var rect = layout.GetItemRect(index);
                    if (activeByIndex.TryGetValue(index, out var kept))
                    {
                        ApplyRowRect(kept, rect, stretchCross);
                        continue;
                    }

                    Row row;
                    if (recyclable.Count > 0)
                    {
                        row = recyclable[recyclable.Count - 1];
                        recyclable.RemoveAt(recyclable.Count - 1);
                    }
                    else
                    {
                        var element = MakeItem != null ? MakeItem() : Document.Create<Label>();
                        if (Document.HasPendingInvalidation)
                        {
                            return;
                        }

                        if (element == null || !element.IsValid || element.IsAttached || !ReferenceEquals(element.Document, Document)
                                                || rows.Exists(existing => ReferenceEquals(existing.Element, element)))
                        {
                            throw new InvalidOperationException("行工厂必须返回唯一、同文档、脱离层级的有效元素。");
                        }

                        row = new Row { Element = element };
                        element.Style.Position = Position.Absolute;
                        if (stretchCross)
                        {
                            element.Style.Width = Length.Percent(100);
                        }
                        element.RegisterCallback<PointerDownEvent>(evt => row.PressedVersions[evt.PointerId] = row.BindingVersion);
                        element.RegisterCallback<PointerCancelEvent>(evt => row.PressedVersions.Remove(evt.PointerId));
                        element.RegisterCallback<ClickEvent>(evt =>
                        {
                            bool current = !row.PressedVersions.TryGetValue(evt.PointerId, out var version) || version == row.BindingVersion;
                            row.PressedVersions.Remove(evt.PointerId);
                            if (current && row.Index >= 0 && row.Index < (items?.Count ?? 0))
                            {
                                SelectedIndex = row.Index;
                                if (IsValid && !Document.HasPendingInvalidation && !evt.Target.Focusable)
                                {
                                    Focus();
                                }
                            }
                        });
                        ContentContainer.Add(element);
                        rows.Add(row);
                    }

                    if (row.Index >= 0)
                    {
                        row.Unbind?.Invoke(row.Element, row.Index);
                        row.Unbind = null;
                        if (Document.HasPendingInvalidation)
                        {
                            row.Index = -1;
                            return;
                        }
                    }

                    row.BindingVersion++;
                    row.Index = index;
                    row.Unbind = UnbindItem;
                    if (BindItem != null)
                    {
                        BindItem(row.Element, index);
                        if (Document.HasPendingInvalidation)
                        {
                            return;
                        }
                    }
                    else
                    {
                        row.Element.Text = items[index]?.ToString() ?? "";
                    }

                    ApplyRowRect(row, rect, stretchCross);
                }
                if (selectedIndex >= count)
                {
                    selectedIndex = -1;
                    NotifyIndex(SelectionChanged, -1);
                }
                if (Document.HasPendingInvalidation)
                {
                    return;
                }

                RefreshSelection();
                lastCount = count;
                lastFirst = first;
                lastEnd = end;
                lastItemHeight = itemHeight;
                hasRenderedRange = true;
            }
            finally
            {
                activeByIndex.Clear();
                recyclable.Clear();
                refreshing = false;
                Document.EndControlUpdate();
            }
        }
        static void ApplyRowRect(Row row, VirtualListItemRect rect, bool stretchCross)
        {
            if (!stretchCross && row.WrittenLeft != rect.X)
            {
                row.Element.Style.Left = rect.X;
                row.WrittenLeft = rect.X;
            }
            if (row.WrittenTop != rect.Y)
            {
                row.Element.Style.Top = rect.Y;
                row.WrittenTop = rect.Y;
            }
            if (!stretchCross && row.WrittenWidth != rect.Width)
            {
                row.Element.Style.Width = rect.Width;
                row.WrittenWidth = rect.Width;
            }
            if (row.WrittenHeight != rect.Height)
            {
                row.Element.Style.Height = rect.Height;
                row.WrittenHeight = rect.Height;
            }
        }
        void RefreshSelection()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                bool selected = row.Index == selectedIndex;
                if (row.Selected != selected && row.Element.IsValid)
                {
                    row.Element.EnableInClassList("urui-selected", selected);
                    row.Selected = selected;
                }
            }
        }
        void Retire(Row row)
        {
            if (row.Index >= 0)
            {
                row.Unbind?.Invoke(row.Element, row.Index);
                row.Unbind = null;
            }

            row.Index = -1;
            if (row.Element.IsValid && !Document.HasPendingInvalidation)
            {
                row.Element.Destroy();
            }
        }
        /// <summary>
        /// 文档或节点失效后释放数据及业务委托；此时不再访问原生行。
        /// </summary>
        protected override void OnInvalidated()
        {
            foreach (var row in rows)
            {
                if (row.Index < 0)
                {
                    continue;
                }

                try
                {
                    row.Unbind?.Invoke(row.Element, row.Index);
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                }
                row.Index = -1;
            }
            rows.Clear();
            activeByIndex.Clear();
            recyclable.Clear();
            hasRenderedRange = false;
            items = null;
            MakeItem = null;
            BindItem = null;
            UnbindItem = null;
            getItemExtent = null;
            SelectionChanged = null;
            ItemChosen = null;
            base.OnInvalidated();
        }
        /// <summary>
        /// 只处理列表自身焦点的导航，不截获行内输入控件的编辑按键。
        /// </summary>
        protected override void OnEvent(EventBase evt)
        {
            if (evt is KeyDownEvent key && ReferenceEquals(evt.Target, this) && EnabledInHierarchy)
            {
                int count = items?.Count ?? 0;
                int next = selectedIndex;
                switch (key.KeyCode)
                {
                    case KeyCode.DownArrow:
                        next = selectedIndex < 0 ? 0 : selectedIndex + 1;
                        break;
                    case KeyCode.UpArrow:
                        next = selectedIndex < 0 ? count - 1 : selectedIndex - 1;
                        break;
                    case KeyCode.Home:
                        next = 0;
                        break;
                    case KeyCode.End:
                        next = count - 1;
                        break;
                    case KeyCode.PageDown:
                        next = Math.Max(0, selectedIndex) + Math.Max(1, Mathf.FloorToInt(ViewportRect.height / itemHeight));
                        break;
                    case KeyCode.PageUp:
                        next = Math.Max(0, selectedIndex) - Math.Max(1, Mathf.FloorToInt(ViewportRect.height / itemHeight));
                        break;
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter:
                        key.PreventDefault();
                        if (selectedIndex >= 0 && selectedIndex < count)
                        {
                            NotifyIndex(ItemChosen, selectedIndex);
                        }

                        return;
                    default:
                        base.OnEvent(evt);
                        return;
                }
                key.PreventDefault();
                if (count > 0)
                {
                    SelectedIndex = Mathf.Clamp(next, 0, count - 1);
                    if (IsValid && !Document.HasPendingInvalidation)
                    {
                        ScrollToItem(selectedIndex);
                    }
                }
                return;
            }
            base.OnEvent(evt);
        }
        void NotifyIndex(Action<int> callbacks, int index)
        {
            if (callbacks == null)
            {
                return;
            }

            foreach (Action<int> callback in callbacks.GetInvocationList())
            {
                if (!IsValid || Document.HasPendingInvalidation)
                {
                    break;
                }

                try
                {
                    callback(index);
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                }
            }
        }
    }
}
