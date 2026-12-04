using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace URUI.Editor.LiveReload
{
    /// <summary>
    /// Maps normalized URUI virtual URL prefixes (e.g. "/urui/", "/URUI/") to physical disk directories.
    /// </summary>
    public static class LiveReloadMounts
    {
        readonly struct MountEntry
        {
            public readonly string UrlPrefix;
            public readonly string DiskRoot;
            public readonly string DiskRootWithSeparator;

            public MountEntry(string urlPrefix, string diskRoot)
            {
                UrlPrefix = urlPrefix;
                DiskRoot = diskRoot;
                DiskRootWithSeparator = diskRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    ? diskRoot
                    : diskRoot + Path.DirectorySeparatorChar;
            }
        }

        static readonly object sync = new();
        static readonly List<MountEntry> entries = new();
        static MountEntry[] sorted = Array.Empty<MountEntry>();

        [InitializeOnLoadMethod]
        static void RegisterBuiltInMount()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(LiveReloadMounts).Assembly);
            var diskRoot = package != null
                ? Path.Combine(package.resolvedPath, "Runtime", "Resources", "URUI")
                : Path.GetFullPath(Path.Combine("Packages", "com.fujisheng.urui", "Runtime", "Resources", "URUI"));
            Register("/urui/", diskRoot);
        }

        public static void Register(string urlPrefix, string projectRelativeRoot)
        {
            var normalizedPrefix = NormalizePrefix(urlPrefix);
            var resolvedRoot = ResolveRootDirectory(projectRelativeRoot);
            lock (sync)
            {
                for (var i = entries.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(entries[i].UrlPrefix, normalizedPrefix, StringComparison.Ordinal))
                    {
                        entries.RemoveAt(i);
                    }
                }
                entries.Add(new MountEntry(normalizedPrefix, resolvedRoot));
                RebuildSortedLocked();
            }
        }

        internal static void Unregister(string urlPrefix)
        {
            if (string.IsNullOrEmpty(urlPrefix))
            {
                return;
            }
            var normalizedPrefix = NormalizePrefix(urlPrefix);
            lock (sync)
            {
                for (var i = entries.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(entries[i].UrlPrefix, normalizedPrefix, StringComparison.Ordinal))
                    {
                        entries.RemoveAt(i);
                    }
                }
                RebuildSortedLocked();
            }
        }

        public static bool TryResolveToDiskPath(string url, out string fullPath)
        {
            fullPath = null;
            if (!TryNormalizeUrl(url, out var normalizedUrl))
            {
                return false;
            }
            var snapshot = sorted;
            for (var i = 0; i < snapshot.Length; i++)
            {
                var entry = snapshot[i];
                if (!normalizedUrl.StartsWith(entry.UrlPrefix, StringComparison.Ordinal))
                {
                    continue;
                }
                var relative = normalizedUrl.Substring(entry.UrlPrefix.Length);
                if (string.IsNullOrEmpty(relative))
                {
                    return false;
                }
                var candidate = Path.GetFullPath(Path.Combine(entry.DiskRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!candidate.StartsWith(entry.DiskRootWithSeparator, PathComparison))
                {
                    return false;
                }
                fullPath = candidate;
                return true;
            }
            return false;
        }

        public static bool TryResolveFromDiskPath(string fullPath, out string url)
        {
            url = null;
            if (string.IsNullOrEmpty(fullPath) || fullPath.IndexOf('\0') >= 0)
            {
                return false;
            }
            string normalizedDiskPath;
            try
            {
                normalizedDiskPath = Path.GetFullPath(fullPath);
            }
            catch (Exception)
            {
                return false;
            }

            MountEntry best = default;
            var bestLen = -1;
            var snapshot = sorted;
            for (var i = 0; i < snapshot.Length; i++)
            {
                var entry = snapshot[i];
                if (normalizedDiskPath.StartsWith(entry.DiskRootWithSeparator, PathComparison) &&
                    entry.DiskRootWithSeparator.Length > bestLen)
                {
                    best = entry;
                    bestLen = entry.DiskRootWithSeparator.Length;
                }
            }
            if (bestLen < 0)
            {
                return false;
            }
            var relative = normalizedDiskPath.Substring(best.DiskRootWithSeparator.Length).Replace('\\', '/');
            if (string.IsNullOrEmpty(relative))
            {
                return false;
            }
            url = best.UrlPrefix + relative;
            return true;
        }

        static StringComparison PathComparison =>
#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN
            StringComparison.OrdinalIgnoreCase;
#else
            StringComparison.Ordinal;
#endif

        static void RebuildSortedLocked()
        {
            var copy = entries.ToArray();
            Array.Sort(copy, (a, b) => b.UrlPrefix.Length.CompareTo(a.UrlPrefix.Length));
            sorted = copy;
        }

        static string NormalizePrefix(string urlPrefix)
        {
            if (string.IsNullOrWhiteSpace(urlPrefix) || urlPrefix.IndexOf('\0') >= 0 || urlPrefix.IndexOf('\\') >= 0)
            {
                throw new ArgumentException("Invalid mount URL prefix.", nameof(urlPrefix));
            }
            var normalized = urlPrefix.Trim();
            if (!normalized.StartsWith("/", StringComparison.Ordinal))
            {
                normalized = "/" + normalized;
            }
            if (!normalized.EndsWith("/", StringComparison.Ordinal))
            {
                normalized += "/";
            }
            if (normalized.Contains("/../", StringComparison.Ordinal) || normalized == "/../" || normalized.StartsWith("//", StringComparison.Ordinal))
            {
                throw new ArgumentException("Mount URL prefix cannot contain traversal segments.", nameof(urlPrefix));
            }
            return normalized;
        }

        static string ResolveRootDirectory(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || root.IndexOf('\0') >= 0)
            {
                throw new ArgumentException("Mount root directory cannot be empty.", nameof(root));
            }
            var normalized = root.Replace('\\', '/').TrimEnd('/');
            if (normalized.StartsWith("Packages/", StringComparison.Ordinal))
            {
                var slash = normalized.IndexOf('/', "Packages/".Length);
                var pkgId = slash > 0 ? normalized.Substring("Packages/".Length, slash - "Packages/".Length) : normalized.Substring("Packages/".Length);
                var sub = slash > 0 ? normalized.Substring(slash + 1) : "";
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/" + pkgId + "/package.json");
                if (info != null)
                {
                    normalized = string.IsNullOrEmpty(sub) ? info.resolvedPath : Path.Combine(info.resolvedPath, sub);
                }
            }
            return Path.GetFullPath(normalized).TrimEnd(Path.DirectorySeparatorChar);
        }

        static bool TryNormalizeUrl(string raw, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }
            string unescaped;
            try
            {
                unescaped = Uri.UnescapeDataString(raw);
            }
            catch (UriFormatException)
            {
                return false;
            }
            if (unescaped.IndexOf('\0') >= 0 || unescaped.IndexOf('\\') >= 0 ||
                unescaped.IndexOf('?') >= 0 || unescaped.IndexOf('#') >= 0)
            {
                return false;
            }
            var value = unescaped.Trim();
            if (value.StartsWith("//", StringComparison.Ordinal) || value.Contains("://", StringComparison.Ordinal))
            {
                return false;
            }
            if (!value.StartsWith("/", StringComparison.Ordinal))
            {
                value = "/" + value;
            }
            var segments = value.Split('/');
            for (var i = 0; i < segments.Length; i++)
            {
                if (segments[i] == ".." || segments[i] == ".")
                {
                    return false;
                }
            }
            normalized = value;
            return true;
        }
    }
}
