using System;
using System.Collections.Generic;
using UnityEngine;
using URUI.Documents;
using URUI.Elements;

namespace URUI.Editor.LiveReload
{
    /// <summary>
    /// Captures and restores scroll offsets and keyboard focus across full HTML document reloads.
    /// </summary>
    internal sealed class LiveReloadStateSnapshot
    {
        readonly struct ScrollEntry
        {
            public readonly string Id;
            public readonly int[] Path;
            public readonly Vector2 Offset;

            public ScrollEntry(string id, int[] path, Vector2 offset)
            {
                Id = id;
                Path = path;
                Offset = offset;
            }
        }

        readonly List<ScrollEntry> scrollEntries = new();
        string focusedId;
        int[] focusedPath;
        bool hasFocus;

        public static LiveReloadStateSnapshot Capture(Document document)
        {
            var snapshot = new LiveReloadStateSnapshot();
            if (!document || !document.IsLoaded)
            {
                return snapshot;
            }

            var body = document.Body;
            if (body == null || !body.IsValid)
            {
                return snapshot;
            }

            var idCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            CountIds(body, idCounts);

            var focused = document.FocusedElement;
            var pathStack = new List<int>(16);
            WalkCapture(body, focused, idCounts, pathStack, snapshot);
            return snapshot;
        }

        public void AttachAndRestore(Document document)
        {
            if (!document || (scrollEntries.Count == 0 && !hasFocus))
            {
                return;
            }
            var pending = true;

            void OnUnloaded(Document doc)
            {
                if (!pending)
                {
                    return;
                }
                pending = false;
                doc.LayoutUpdated -= OnLayoutUpdated;
                doc.Unloaded -= OnUnloaded;
            }

            void OnLayoutUpdated(Document doc)
            {
                if (!pending)
                {
                    return;
                }
                pending = false;
                doc.LayoutUpdated -= OnLayoutUpdated;
                doc.Unloaded -= OnUnloaded;
                if (doc && doc.IsLoaded)
                {
                    Apply(doc);
                }
            }

            document.LayoutUpdated += OnLayoutUpdated;
            document.Unloaded += OnUnloaded;
        }

        void Apply(Document document)
        {
            var body = document.Body;
            if (body == null || !body.IsValid)
            {
                return;
            }

            for (var i = 0; i < scrollEntries.Count; i++)
            {
                var entry = scrollEntries[i];
                var element = ResolveElement(document, body, entry.Id, entry.Path);
                if (element == null || !element.IsValid)
                {
                    continue;
                }
                element.ScrollOffset = entry.Offset;
            }

            if (hasFocus)
            {
                var focusTarget = ResolveElement(document, body, focusedId, focusedPath);
                if (focusTarget != null && focusTarget.IsValid && focusTarget.Focusable && focusTarget.EnabledInHierarchy)
                {
                    focusTarget.Focus();
                }
            }
        }

        static Element ResolveElement(Document document, Element body, string id, int[] path)
        {
            if (!string.IsNullOrEmpty(id))
            {
                var byId = document.Q(id);
                if (byId != null && byId.IsValid)
                {
                    return byId;
                }
            }
            if (path == null)
            {
                return null;
            }
            var current = body;
            for (var i = 0; i < path.Length; i++)
            {
                var childIndex = path[i];
                var children = current.Children();
                if (childIndex < 0 || childIndex >= children.Count)
                {
                    return null;
                }
                current = children[childIndex];
                if (current == null || !current.IsValid)
                {
                    return null;
                }
            }
            return current;
        }

        static void CountIds(Element element, Dictionary<string, int> counts)
        {
            if (element == null || !element.IsValid)
            {
                return;
            }
            var name = element.Name;
            if (!string.IsNullOrEmpty(name))
            {
                counts.TryGetValue(name, out var existing);
                counts[name] = existing + 1;
            }
            var children = element.Children();
            for (var i = 0; i < children.Count; i++)
            {
                CountIds(children[i], counts);
            }
        }

        static void WalkCapture(
            Element element,
            Element focused,
            Dictionary<string, int> idCounts,
            List<int> pathStack,
            LiveReloadStateSnapshot snapshot)
        {
            if (element == null || !element.IsValid)
            {
                return;
            }

            string uniqueId = null;
            var name = element.Name;
            if (!string.IsNullOrEmpty(name) && idCounts.TryGetValue(name, out var count) && count == 1)
            {
                uniqueId = name;
            }

            if (element.HasLayout)
            {
                var scroll = element.ScrollOffset;
                if (scroll.sqrMagnitude > 0.0001f)
                {
                    snapshot.scrollEntries.Add(new ScrollEntry(uniqueId, pathStack.ToArray(), scroll));
                }
            }

            if (focused != null && ReferenceEquals(element, focused))
            {
                snapshot.hasFocus = true;
                snapshot.focusedId = uniqueId;
                snapshot.focusedPath = pathStack.ToArray();
            }

            var children = element.Children();
            for (var i = 0; i < children.Count; i++)
            {
                pathStack.Add(i);
                WalkCapture(children[i], focused, idCounts, pathStack, snapshot);
                pathStack.RemoveAt(pathStack.Count - 1);
            }
        }
    }
}
