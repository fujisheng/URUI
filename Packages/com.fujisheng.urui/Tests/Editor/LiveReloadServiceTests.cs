using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using URUI.Editor.LiveReload;

namespace URUI.Editor.Tests
{
    public sealed class LiveReloadServiceTests
    {
        [Test]
        public void Watcher_CoalescesAtomicTempRenameBurst_AndIgnoresTempFiles()
        {
            var dir = Path.GetFullPath(Path.Combine("Temp", "LiveReloadWatcherTests_" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(dir);
            using var watcher = new LiveReloadWatcher();
            try
            {
                var targetCss = Path.GetFullPath(Path.Combine(dir, "panel.css"));
                var tempFile = Path.GetFullPath(Path.Combine(dir, "panel.css.tmp"));
                var vimSwp = Path.GetFullPath(Path.Combine(dir, ".panel.css.swp"));
                var tildeFile = Path.GetFullPath(Path.Combine(dir, "panel.css~"));
                var metaFile = Path.GetFullPath(Path.Combine(dir, "panel.css.meta"));

                var baseTicks = Stopwatch.GetTimestamp();
                // Simulate IDE write-temp-then-rename burst within ~5ms.
                watcher.EnqueueEventForTest(tempFile, baseTicks);
                watcher.EnqueueEventForTest(vimSwp, baseTicks);
                watcher.EnqueueEventForTest(tildeFile, baseTicks);
                watcher.EnqueueEventForTest(metaFile, baseTicks);
                watcher.EnqueueEventForTest(targetCss, baseTicks);
                var ms5 = (long)(Stopwatch.Frequency * 0.005);
                watcher.EnqueueEventForTest(targetCss, baseTicks + ms5);

                var drained = new List<string>();
                var debounceTicks = (long)(Stopwatch.Frequency * 0.100);
                // Not enough quiet time yet (< 100ms since last event).
                Assert.IsFalse(watcher.TryDrainDebounced(debounceTicks, baseTicks + (long)(Stopwatch.Frequency * 0.050), drained));
                Assert.AreEqual(0, drained.Count);

                // After debounce window elapses, exactly one canonical path is drained.
                Assert.IsTrue(watcher.TryDrainDebounced(debounceTicks, baseTicks + ms5 + debounceTicks + 1, drained));
                Assert.AreEqual(1, drained.Count);
                Assert.AreEqual(targetCss, drained[0]);

                // Subsequent drain with no new events returns false.
                drained.Clear();
                Assert.IsFalse(watcher.TryDrainDebounced(debounceTicks, baseTicks + ms5 + debounceTicks * 2, drained));
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }

        [Test]
        public void Watcher_RealDirectoryBurst_CoalescesAndIgnoresTempFiles()
        {
            var dir = Path.GetFullPath(Path.Combine("Temp", "LiveReloadWatcherFs_" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(dir);
            using var watcher = new LiveReloadWatcher();
            try
            {
                watcher.SyncDirectories(new[] { dir });
                var tmpPath = Path.Combine(dir, "styles.css.tmp");
                var finalPath = Path.Combine(dir, "styles.css");
                File.WriteAllText(tmpPath, "body{color:red;}");
                File.Move(tmpPath, finalPath);
                File.WriteAllText(finalPath, "body{color:blue;}");

                var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
                var debounceTicks = (long)(Stopwatch.Frequency * 0.050);
                var drained = new List<string>();
                while (Stopwatch.GetTimestamp() < deadline)
                {
                    if (watcher.TryDrainDebounced(debounceTicks, Stopwatch.GetTimestamp(), drained))
                    {
                        break;
                    }
                    Thread.Sleep(20);
                }

                Assert.GreaterOrEqual(drained.Count, 1);
                Assert.AreEqual(Path.GetFullPath(finalPath), drained[0]);
                foreach (var path in drained)
                {
                    Assert.IsFalse(path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
                }
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }

        [Test]
        public void Mounts_ResolveBidirectionally_AndRejectTraversal()
        {
            var tempRoot = Path.GetFullPath(Path.Combine("Temp", "LiveReloadMountTest_" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(Path.Combine(tempRoot, "sub"));
            LiveReloadMounts.Register("/custom-lr-test/", tempRoot);
            try
            {
                // Built-in URUI mount
                Assert.IsTrue(LiveReloadMounts.TryResolveToDiskPath("/urui/base.css", out var baseCssPath));
                Assert.IsTrue(File.Exists(baseCssPath));
                Assert.IsTrue(LiveReloadMounts.TryResolveFromDiskPath(baseCssPath, out var roundTripBase));
                Assert.AreEqual("/urui/base.css", roundTripBase);

                // URUI Effect mount registered by URUI.Effect.Editor
                Assert.IsTrue(LiveReloadMounts.TryResolveToDiskPath("/urui-effect/Effect.css", out var effectCssPath));
                Assert.IsTrue(File.Exists(effectCssPath));
                Assert.IsTrue(LiveReloadMounts.TryResolveFromDiskPath(effectCssPath, out var roundTripEffect));
                Assert.AreEqual("/urui-effect/Effect.css", roundTripEffect);

                // Custom mount & percent-encoding
                var subFile = Path.Combine(tempRoot, "sub", "page.html");
                Assert.IsTrue(LiveReloadMounts.TryResolveToDiskPath("/custom-lr-test/sub/page.html", out var resolved));
                Assert.AreEqual(Path.GetFullPath(subFile), resolved);
                Assert.IsTrue(LiveReloadMounts.TryResolveFromDiskPath(subFile, out var reversed));
                Assert.AreEqual("/custom-lr-test/sub/page.html", reversed);

                var spacedFile = Path.Combine(tempRoot, "sub", "my file.html");
                Assert.IsTrue(LiveReloadMounts.TryResolveToDiskPath("/custom-lr-test/sub/my%20file.html", out var resolvedSpaced));
                Assert.AreEqual(Path.GetFullPath(spacedFile), resolvedSpaced);

                // Traversal and bad URL rejection
                Assert.IsFalse(LiveReloadMounts.TryResolveToDiskPath("/urui/../outside.css", out _));
                Assert.IsFalse(LiveReloadMounts.TryResolveToDiskPath("/custom-lr-test/%2e%2e/outside.css", out _));
                Assert.IsFalse(LiveReloadMounts.TryResolveToDiskPath("/custom-lr-test/sub/../../etc/passwd", out _));
                Assert.IsFalse(LiveReloadMounts.TryResolveToDiskPath("/custom-lr-test/bad\0.css", out _));
                Assert.IsFalse(LiveReloadMounts.TryResolveToDiskPath("", out _));
                Assert.IsFalse(LiveReloadMounts.TryResolveFromDiskPath(Path.GetFullPath("Packages/com.fujisheng.urui"), out _));
            }
            finally
            {
                LiveReloadMounts.Unregister("/custom-lr-test/");
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }

        [Test]
        public void IdleUpdate_AllocatesZeroGc_AndTakesUnder50Microseconds()
        {
            // Warm up static paths before measuring.
            for (var i = 0; i < 8; i++)
            {
                LiveReloadService.TickIdleForTest();
            }

            const int iterations = 100;
            var sw = new Stopwatch();
            var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            sw.Start();
            for (var i = 0; i < iterations; i++)
            {
                LiveReloadService.TickIdleForTest();
            }
            sw.Stop();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;

            var avgMs = sw.Elapsed.TotalMilliseconds / iterations;
            Assert.AreEqual(0L, allocated, $"Idle live-reload update allocated {allocated} bytes.");
            Assert.Less(avgMs, 0.05d, $"Average idle tick {avgMs:F5} ms exceeded 0.05 ms budget.");
        }
    }
}
