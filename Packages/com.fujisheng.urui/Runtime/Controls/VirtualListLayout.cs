using System;

namespace URUI.Controls
{
    /// <summary>
    /// 虚拟列表主滚动轴方向。
    /// </summary>
    public enum VirtualListOrientation
    {
        Vertical = 0,
        Horizontal = 1
    }

    /// <summary>
    /// 对齐模式，语义与 CSS Flexbox justify-content / align-items 一致。
    /// </summary>
    public enum VirtualListAlignment
    {
        Start = 0,
        Center = 1,
        End = 2,
        SpaceBetween = 3,
        SpaceAround = 4,
        SpaceEvenly = 5
    }

    /// <summary>
    /// 可见窗口与预加载缓冲区覆盖的半开条目区间 [StartIndex, EndIndex)。
    /// </summary>
    public readonly struct VirtualListRange : IEquatable<VirtualListRange>
    {
        public VirtualListRange(int startIndex, int endIndex, float totalContentExtent)
        {
            StartIndex = startIndex;
            EndIndex = endIndex;
            TotalContentExtent = totalContentExtent;
        }

        public int StartIndex { get; }
        public int EndIndex { get; }
        public int VisibleCount => EndIndex > StartIndex ? EndIndex - StartIndex : 0;
        public float TotalContentExtent { get; }

        public bool Equals(VirtualListRange other)
            => StartIndex == other.StartIndex && EndIndex == other.EndIndex && TotalContentExtent.Equals(other.TotalContentExtent);

        public override bool Equals(object obj) => obj is VirtualListRange other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(StartIndex, EndIndex, TotalContentExtent);
        public static bool operator ==(VirtualListRange left, VirtualListRange right) => left.Equals(right);
        public static bool operator !=(VirtualListRange left, VirtualListRange right) => !left.Equals(right);
    }

    /// <summary>
    /// 单个虚拟条目在容器内容区内的绝对像素矩形。
    /// </summary>
    public readonly struct VirtualListItemRect : IEquatable<VirtualListItemRect>
    {
        public VirtualListItemRect(int index, float x, float y, float width, float height)
        {
            Index = index;
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public int Index { get; }
        public float X { get; }
        public float Y { get; }
        public float Width { get; }
        public float Height { get; }

        public bool Equals(VirtualListItemRect other)
            => Index == other.Index && X.Equals(other.X) && Y.Equals(other.Y) && Width.Equals(other.Width) && Height.Equals(other.Height);

        public override bool Equals(object obj) => obj is VirtualListItemRect other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Index, X, Y, Width, Height);
        public static bool operator ==(VirtualListItemRect left, VirtualListItemRect right) => left.Equals(right);
        public static bool operator !=(VirtualListItemRect left, VirtualListItemRect right) => !left.Equals(right);
    }

    /// <summary>
    /// 纯核心虚拟列表几何排版器（零 UnityEngine 依赖），支持纵向/横向、多列网格、对齐与定高 O(1) / 变高 O(log N) 计算。
    /// </summary>
    public sealed class VirtualListLayout
    {
        const float MinStep = 0.001f;

        VirtualListOrientation orientation = VirtualListOrientation.Vertical;
        int itemCount;
        int laneCount = 1;
        float fixedItemExtent = 24f;
        float crossItemExtent = 24f;
        float mainGap;
        float crossGap;
        float paddingStart;
        float paddingEnd;
        float paddingCrossStart;
        float paddingCrossEnd;
        int overscanBefore = 1;
        int overscanAfter = 1;
        VirtualListAlignment mainAlignment = VirtualListAlignment.Start;
        VirtualListAlignment crossAlignment = VirtualListAlignment.Start;
        float mainViewportExtent;
        float crossViewportExtent;

        float[] variableExtents;
        float[] lineExtents;
        float[] linePrefixSums;
        bool prefixDirty = true;

        public VirtualListOrientation Orientation
        {
            get => orientation;
            set => orientation = value;
        }

        public int ItemCount
        {
            get => itemCount;
            set
            {
                if (value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                if (itemCount == value)
                {
                    return;
                }
                var previous = itemCount;
                itemCount = value;
                if (variableExtents != null)
                {
                    if (value > variableExtents.Length)
                    {
                        var grown = new float[Math.Max(value, variableExtents.Length * 2)];
                        Array.Copy(variableExtents, grown, previous);
                        Array.Fill(grown, fixedItemExtent, previous, grown.Length - previous);
                        variableExtents = grown;
                    }
                    else if (value > previous)
                    {
                        Array.Fill(variableExtents, fixedItemExtent, previous, value - previous);
                    }
                    prefixDirty = true;
                }
            }
        }

        public int LaneCount
        {
            get => laneCount;
            set
            {
                if (value < 1)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                if (laneCount != value)
                {
                    laneCount = value;
                    prefixDirty = true;
                }
            }
        }

        public float FixedItemExtent
        {
            get => fixedItemExtent;
            set
            {
                RequirePositiveFinite(value, nameof(value));
                if (fixedItemExtent != value)
                {
                    fixedItemExtent = value;
                    prefixDirty = true;
                }
            }
        }

        public float CrossItemExtent
        {
            get => crossItemExtent;
            set
            {
                RequirePositiveFinite(value, nameof(value));
                crossItemExtent = value;
            }
        }

        public float MainGap
        {
            get => mainGap;
            set
            {
                RequireFinite(value, nameof(value));
                if (mainGap != value)
                {
                    mainGap = value;
                    prefixDirty = true;
                }
            }
        }

        public float CrossGap
        {
            get => crossGap;
            set
            {
                RequireFinite(value, nameof(value));
                crossGap = value;
            }
        }

        public float PaddingStart
        {
            get => paddingStart;
            set => paddingStart = RequireNonNegativeFinite(value, nameof(value));
        }

        public float PaddingEnd
        {
            get => paddingEnd;
            set => paddingEnd = RequireNonNegativeFinite(value, nameof(value));
        }

        public float PaddingCrossStart
        {
            get => paddingCrossStart;
            set => paddingCrossStart = RequireNonNegativeFinite(value, nameof(value));
        }

        public float PaddingCrossEnd
        {
            get => paddingCrossEnd;
            set => paddingCrossEnd = RequireNonNegativeFinite(value, nameof(value));
        }

        public int OverscanBefore
        {
            get => overscanBefore;
            set
            {
                if (value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                overscanBefore = value;
            }
        }

        public int OverscanAfter
        {
            get => overscanAfter;
            set
            {
                if (value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                overscanAfter = value;
            }
        }

        public VirtualListAlignment MainAlignment
        {
            get => mainAlignment;
            set => mainAlignment = value;
        }

        public VirtualListAlignment CrossAlignment
        {
            get => crossAlignment;
            set => crossAlignment = value;
        }

        public float MainViewportExtent
        {
            get => mainViewportExtent;
            set => mainViewportExtent = RequireNonNegativeFinite(value, nameof(value));
        }

        public float CrossViewportExtent
        {
            get => crossViewportExtent;
            set => crossViewportExtent = RequireNonNegativeFinite(value, nameof(value));
        }

        public bool HasVariableExtents => variableExtents != null;
        public int LineCount => itemCount <= 0 ? 0 : (itemCount + laneCount - 1) / laneCount;
        public float TotalContentExtent => paddingStart + paddingEnd + RawMainContentSpan();

        public void SetItemExtent(int index, float mainExtent)
        {
            if (index < 0 || index >= itemCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            RequirePositiveFinite(mainExtent, nameof(mainExtent));
            if (variableExtents == null)
            {
                variableExtents = new float[Math.Max(16, itemCount)];
                Array.Fill(variableExtents, fixedItemExtent);
            }
            else if (index >= variableExtents.Length)
            {
                var next = new float[Math.Max(index + 1, variableExtents.Length * 2)];
                Array.Copy(variableExtents, next, variableExtents.Length);
                Array.Fill(next, fixedItemExtent, variableExtents.Length, next.Length - variableExtents.Length);
                variableExtents = next;
            }
            if (variableExtents[index] != mainExtent)
            {
                variableExtents[index] = mainExtent;
                prefixDirty = true;
            }
        }

        public float GetItemExtent(int index)
        {
            if (index < 0 || index >= itemCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            if (variableExtents != null && index < variableExtents.Length)
            {
                return variableExtents[index];
            }
            return fixedItemExtent;
        }

        public void ResetVariableExtents()
        {
            variableExtents = null;
            prefixDirty = true;
        }

        public VirtualListRange ComputeVisibleRange(float scrollOffset, float viewportExtent)
        {
            var totalExtent = TotalContentExtent;
            if (itemCount == 0)
            {
                return new VirtualListRange(0, 0, totalExtent);
            }
            if (float.IsPositiveInfinity(viewportExtent))
            {
                return new VirtualListRange(0, itemCount, totalExtent);
            }
            if (float.IsNaN(viewportExtent) || viewportExtent <= 0f)
            {
                return new VirtualListRange(0, 0, totalExtent);
            }

            var lines = LineCount;
            var viewStart = float.IsNaN(scrollOffset) || scrollOffset < 0f ? 0f : scrollOffset;
            var viewEnd = viewStart + viewportExtent;
            ComputeMainOffsets(out var originMain, out var extraMainGap);

            int firstVisibleLine;
            int lastVisibleLine;
            if (variableExtents == null)
            {
                var step = Math.Max(MinStep, fixedItemExtent + mainGap + extraMainGap);
                firstVisibleLine = (int)Math.Floor((viewStart - originMain - fixedItemExtent) / step) + 1;
                if (firstVisibleLine < 0)
                {
                    firstVisibleLine = 0;
                }
                else if (firstVisibleLine >= lines)
                {
                    firstVisibleLine = lines - 1;
                }

                lastVisibleLine = (int)Math.Ceiling((viewEnd - originMain) / step);
                if (lastVisibleLine < firstVisibleLine)
                {
                    lastVisibleLine = firstVisibleLine;
                }
                else if (lastVisibleLine > lines)
                {
                    lastVisibleLine = lines;
                }
            }
            else
            {
                EnsurePrefixSums();
                var relStart = viewStart - originMain;
                var relEnd = viewEnd - originMain;

                // 二分定位首尾可见行，复杂度 O(log L)。
                var lo = 0;
                var hi = lines - 1;
                while (lo < hi)
                {
                    var mid = lo + ((hi - lo) >> 1);
                    var lineEnd = linePrefixSums[mid] + mid * extraMainGap + lineExtents[mid];
                    if (lineEnd <= relStart)
                    {
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid;
                    }
                }
                firstVisibleLine = lo;

                lo = firstVisibleLine;
                hi = lines;
                while (lo < hi)
                {
                    var mid = lo + ((hi - lo) >> 1);
                    var lineStart = linePrefixSums[mid] + mid * extraMainGap;
                    if (lineStart < relEnd)
                    {
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid;
                    }
                }
                lastVisibleLine = lo;
            }

            var startLine = Math.Max(0, firstVisibleLine - overscanBefore);
            var endLine = Math.Min(lines, lastVisibleLine + overscanAfter);
            var startIndex = startLine * laneCount;
            var endIndex = Math.Min(itemCount, endLine * laneCount);
            return new VirtualListRange(startIndex, endIndex, totalExtent);
        }

        public VirtualListItemRect GetItemRect(int index)
        {
            if (index < 0 || index >= itemCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            var line = index / laneCount;
            var lane = index % laneCount;

            ComputeMainOffsets(out var originMain, out var extraMainGap);
            float mainPos;
            float mainSize;
            if (variableExtents == null)
            {
                var step = Math.Max(MinStep, fixedItemExtent + mainGap + extraMainGap);
                mainPos = originMain + line * step;
                mainSize = fixedItemExtent;
            }
            else
            {
                EnsurePrefixSums();
                mainPos = originMain + linePrefixSums[line] + line * extraMainGap;
                mainSize = GetItemExtent(index);
            }

            ComputeCrossOffsets(out var originCross, out var extraCrossGap);
            var crossStep = Math.Max(MinStep, crossItemExtent + crossGap + extraCrossGap);
            var crossPos = originCross + lane * crossStep;

            return orientation == VirtualListOrientation.Vertical
                ? new VirtualListItemRect(index, crossPos, mainPos, crossItemExtent, mainSize)
                : new VirtualListItemRect(index, mainPos, crossPos, mainSize, crossItemExtent);
        }

        public float GetScrollOffsetForItem(int index, float viewportExtent, float currentOffset, bool alignStart = false)
        {
            if (index < 0 || index >= itemCount)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            if (float.IsNaN(viewportExtent) || viewportExtent <= 0f || float.IsPositiveInfinity(viewportExtent))
            {
                return 0f;
            }

            var line = index / laneCount;
            ComputeMainOffsets(out var originMain, out var extraMainGap);
            float itemStart;
            float itemEnd;
            if (variableExtents == null)
            {
                var step = Math.Max(MinStep, fixedItemExtent + mainGap + extraMainGap);
                itemStart = originMain + line * step;
                itemEnd = itemStart + fixedItemExtent;
            }
            else
            {
                EnsurePrefixSums();
                itemStart = originMain + linePrefixSums[line] + line * extraMainGap;
                itemEnd = itemStart + lineExtents[line];
            }

            var maxScroll = Math.Max(0f, TotalContentExtent - viewportExtent);
            var safeCurrent = float.IsNaN(currentOffset) ? 0f : Clamp(currentOffset, 0f, maxScroll);
            if (alignStart)
            {
                return Clamp(itemStart, 0f, maxScroll);
            }
            if (itemStart < safeCurrent)
            {
                return Clamp(itemStart, 0f, maxScroll);
            }
            if (itemEnd > safeCurrent + viewportExtent)
            {
                return Clamp(itemEnd - viewportExtent, 0f, maxScroll);
            }
            return safeCurrent;
        }

        float RawMainContentSpan()
        {
            var lines = LineCount;
            if (lines == 0)
            {
                return 0f;
            }
            if (variableExtents == null)
            {
                var step = Math.Max(MinStep, fixedItemExtent + mainGap);
                return Math.Max(fixedItemExtent, (lines - 1) * step + fixedItemExtent);
            }
            EnsurePrefixSums();
            return linePrefixSums[lines];
        }

        void ComputeMainOffsets(out float originMain, out float extraGap)
        {
            var lines = LineCount;
            var rawSpan = RawMainContentSpan();
            var available = mainViewportExtent > 0f ? Math.Max(0f, mainViewportExtent - paddingStart - paddingEnd) : 0f;
            var initial = 0f;
            extraGap = 0f;
            if (lines > 0 && mainViewportExtent > 0f && available > rawSpan)
            {
                ComputeAlignment(mainAlignment, lines, rawSpan, available, true, out initial, out extraGap);
            }
            originMain = paddingStart + initial;
        }

        void ComputeCrossOffsets(out float originCross, out float extraGap)
        {
            var crossStep = Math.Max(MinStep, crossItemExtent + crossGap);
            var contentCross = laneCount == 1
                ? crossItemExtent
                : Math.Max(crossItemExtent, (laneCount - 1) * crossStep + crossItemExtent);
            var available = crossViewportExtent > 0f ? crossViewportExtent - paddingCrossStart - paddingCrossEnd : 0f;
            var initial = 0f;
            extraGap = 0f;
            if (crossViewportExtent > 0f)
            {
                ComputeAlignment(crossAlignment, laneCount, contentCross, available, false, out initial, out extraGap);
            }
            originCross = paddingCrossStart + initial;
        }

        static void ComputeAlignment(
            VirtualListAlignment alignment,
            int count,
            float contentSpan,
            float availableSpan,
            bool clampNegativeSlack,
            out float initialOffset,
            out float extraGap)
        {
            initialOffset = 0f;
            extraGap = 0f;
            var slack = availableSpan - contentSpan;
            if (clampNegativeSlack && slack <= 0f)
            {
                return;
            }
            switch (alignment)
            {
                case VirtualListAlignment.Center:
                    initialOffset = slack * 0.5f;
                    break;
                case VirtualListAlignment.End:
                    initialOffset = slack;
                    break;
                case VirtualListAlignment.SpaceBetween:
                    if (slack > 0f && count > 1)
                    {
                        extraGap = slack / (count - 1);
                    }
                    break;
                case VirtualListAlignment.SpaceAround:
                    if (slack > 0f && count > 0)
                    {
                        var step = slack / count;
                        initialOffset = step * 0.5f;
                        extraGap = step;
                    }
                    break;
                case VirtualListAlignment.SpaceEvenly:
                    if (slack > 0f && count > 0)
                    {
                        var step = slack / (count + 1);
                        initialOffset = step;
                        extraGap = step;
                    }
                    break;
            }
        }

        void EnsurePrefixSums()
        {
            if (!prefixDirty && linePrefixSums != null)
            {
                return;
            }
            var lines = LineCount;
            if (lineExtents == null || lineExtents.Length < lines)
            {
                lineExtents = new float[Math.Max(16, lines)];
            }
            if (linePrefixSums == null || linePrefixSums.Length < lines + 1)
            {
                linePrefixSums = new float[Math.Max(17, lines + 1)];
            }
            linePrefixSums[0] = 0f;
            if (lines == 0)
            {
                prefixDirty = false;
                return;
            }
            for (var line = 0; line < lines; line++)
            {
                var start = line * laneCount;
                var end = Math.Min(itemCount, start + laneCount);
                var maxExt = 0f;
                for (var idx = start; idx < end; idx++)
                {
                    var ext = variableExtents != null && idx < variableExtents.Length ? variableExtents[idx] : fixedItemExtent;
                    if (ext > maxExt)
                    {
                        maxExt = ext;
                    }
                }
                lineExtents[line] = maxExt;
                if (line < lines - 1)
                {
                    linePrefixSums[line + 1] = linePrefixSums[line] + Math.Max(MinStep, maxExt + mainGap);
                }
                else
                {
                    linePrefixSums[lines] = linePrefixSums[line] + maxExt;
                }
            }
            prefixDirty = false;
        }

        static float Clamp(float value, float min, float max) => value < min ? min : (value > max ? max : value);

        static void RequireFinite(float value, string paramName)
        {
            if (!float.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(paramName);
            }
        }

        static void RequirePositiveFinite(float value, string paramName)
        {
            if (!float.IsFinite(value) || value <= 0f)
            {
                throw new ArgumentOutOfRangeException(paramName);
            }
        }

        static float RequireNonNegativeFinite(float value, string paramName)
        {
            if (!float.IsFinite(value) || value < 0f)
            {
                throw new ArgumentOutOfRangeException(paramName);
            }
            return value;
        }
    }
}
