using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace URUI.Editor.LiveReload
{
    /// <summary>
    /// Thread-safe, debounced, zero-idle-allocation directory watcher for URUI source assets.
    /// </summary>
    internal sealed class LiveReloadWatcher : IDisposable
    {
        readonly object sync = new();
        readonly Dictionary<string, FileSystemWatcher> watchers = new(PathComparer);
        readonly HashSet<string> pendingPaths = new(PathComparer);
        long pendingVersion;
        long processedVersion;
        long lastEventTicks;
        bool disposed;

        static StringComparer PathComparer =>
#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN
            StringComparer.OrdinalIgnoreCase;
#else
            StringComparer.Ordinal;
#endif

        public void SyncDirectories(IEnumerable<string> directories)
        {
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }
                var desired = new HashSet<string>(PathComparer);
                if (directories != null)
                {
                    foreach (var dir in directories)
                    {
                        if (string.IsNullOrEmpty(dir))
                        {
                            continue;
                        }
                        var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
                        if (Directory.Exists(full))
                        {
                            desired.Add(full);
                        }
                    }
                }

                var toRemove = new List<string>();
                foreach (var kv in watchers)
                {
                    if (!desired.Contains(kv.Key))
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                for (var i = 0; i < toRemove.Count; i++)
                {
                    var key = toRemove[i];
                    watchers[key].Dispose();
                    watchers.Remove(key);
                }

                foreach (var dir in desired)
                {
                    if (watchers.ContainsKey(dir))
                    {
                        continue;
                    }
                    var fsw = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                        EnableRaisingEvents = true,
                    };
                    fsw.Changed += OnFsChanged;
                    fsw.Created += OnFsChanged;
                    fsw.Renamed += OnFsRenamed;
                    watchers.Add(dir, fsw);
                }
            }
        }

        public bool TryDrainDebounced(long debounceTicks, long nowTicks, List<string> output)
        {
            if (Volatile.Read(ref pendingVersion) == Volatile.Read(ref processedVersion))
            {
                return false;
            }
            var lastTicks = Interlocked.Read(ref lastEventTicks);
            if (nowTicks - lastTicks < debounceTicks)
            {
                return false;
            }
            lock (sync)
            {
                var currentVersion = Volatile.Read(ref pendingVersion);
                if (currentVersion == processedVersion || nowTicks - lastEventTicks < debounceTicks)
                {
                    return false;
                }
                processedVersion = currentVersion;
                if (pendingPaths.Count == 0)
                {
                    return false;
                }
                foreach (var path in pendingPaths)
                {
                    output.Add(path);
                }
                pendingPaths.Clear();
                return output.Count > 0;
            }
        }

        internal void EnqueueEventForTest(string fullPath, long timestampTicks)
        {
            EnqueuePath(fullPath, timestampTicks);
        }

        public void ClearPending()
        {
            lock (sync)
            {
                pendingPaths.Clear();
                processedVersion = Volatile.Read(ref pendingVersion);
            }
        }

        void OnFsChanged(object sender, FileSystemEventArgs e)
        {
            EnqueuePath(e.FullPath, Stopwatch.GetTimestamp());
        }

        void OnFsRenamed(object sender, RenamedEventArgs e)
        {
            EnqueuePath(e.FullPath, Stopwatch.GetTimestamp());
        }

        void EnqueuePath(string fullPath, long timestampTicks)
        {
            if (!IsWatchedSourceFile(fullPath))
            {
                return;
            }
            string normalized;
            try
            {
                normalized = Path.GetFullPath(fullPath);
            }
            catch (Exception)
            {
                return;
            }
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }
                pendingPaths.Add(normalized);
                Interlocked.Exchange(ref lastEventTicks, timestampTicks);
                Interlocked.Increment(ref pendingVersion);
            }
        }

        internal static bool IsWatchedSourceFile(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
            {
                return false;
            }
            var fileName = Path.GetFileName(fullPath);
            if (string.IsNullOrEmpty(fileName) ||
                fileName.StartsWith(".", StringComparison.Ordinal) ||
                fileName.StartsWith("~", StringComparison.Ordinal) ||
                fileName.StartsWith("#", StringComparison.Ordinal) ||
                fileName.EndsWith("~", StringComparison.Ordinal))
            {
                return false;
            }
            var ext = Path.GetExtension(fileName);
            return string.Equals(ext, ".html", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".css", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".ttf", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".otf", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".bytes", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }
                disposed = true;
                pendingPaths.Clear();
                foreach (var watcher in watchers.Values)
                {
                    watcher.Dispose();
                }
                watchers.Clear();
            }
        }
    }
}
