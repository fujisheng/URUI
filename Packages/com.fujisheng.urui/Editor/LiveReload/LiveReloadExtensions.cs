using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using URUI.Documents;
using URUI.Editor.Compilation;
using URUI.Resources;

namespace URUI.Editor.LiveReload
{
    public static class LiveReloadExtensions
    {
        sealed class Subscription : IDisposable
        {
            Func<Document, string, ImageLease> callback;

            public Subscription(Func<Document, string, ImageLease> callback)
            {
                this.callback = callback;
            }

            public void Dispose()
            {
                if (callback == null)
                {
                    return;
                }
                lock (sync)
                {
                    imageFallbacks.Remove(callback);
                }
                callback = null;
            }
        }

        static readonly object sync = new();
        static readonly List<Func<Document, string, ImageLease>> imageFallbacks = new();
        static readonly HashSet<Texture2D> transientTextures = new();

        public static bool IsPlayModeLiveReloadActive =>
            EditorApplication.isPlaying && LiveReloadSettings.PlayModeEnabled;

        public static int TransientTextureCount => transientTextures.Count;

        static StringComparison PathComparison =>
#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN
            StringComparison.OrdinalIgnoreCase;
#else
            StringComparison.Ordinal;
#endif

        public static IDisposable RegisterImageFallback(Func<Document, string, ImageLease> resolver)
        {
            if (resolver == null)
            {
                throw new ArgumentNullException(nameof(resolver));
            }
            lock (sync)
            {
                imageFallbacks.Add(resolver);
            }
            return new Subscription(resolver);
        }

        public static void ReportGenerationRestoreFailure(Document document, Exception error)
        {
            LiveReloadService.NotifyGenerationRestoreFailed(document, error);
        }

        public static ImageLease LoadDiskImageLease(string diskPath)
        {
            if (string.IsNullOrEmpty(diskPath))
            {
                return null;
            }
            var projectRoot = Path.GetFullPath(".");
            if (!projectRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                projectRoot += Path.DirectorySeparatorChar;
            }
            var full = Path.GetFullPath(diskPath);
            if (full.StartsWith(projectRoot, PathComparison))
            {
                var rel = full.Substring(projectRoot.Length).Replace('\\', '/');
                if (rel.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    var assetTex = AssetDatabase.LoadAssetAtPath<Texture2D>(rel);
                    if (assetTex)
                    {
                        return new ImageLease(assetTex);
                    }
                }
            }

            if (!File.Exists(full))
            {
                return null;
            }

            var bytes = CompiledDocumentCompiler.ReadFileWithRetry(full);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false)
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
            if (!tex.LoadImage(bytes, markNonReadable: false))
            {
                UnityEngine.Object.DestroyImmediate(tex);
                return null;
            }
            transientTextures.Add(tex);
            return new ImageLease(tex, () => GpuRetirement.Retire(() =>
            {
                transientTextures.Remove(tex);
                GpuRetirement.DestroyOwnedObject(tex);
            }));
        }

        public static void PurgeTransientTextures()
        {
            if (transientTextures.Count == 0)
            {
                return;
            }
            foreach (var tex in transientTextures)
            {
                if (tex)
                {
                    GpuRetirement.DestroyOwnedObject(tex);
                }
            }
            transientTextures.Clear();
        }

        internal static ImageLease InvokeFallbacks(Document document, string sourceUrl)
        {
            Func<Document, string, ImageLease>[] snapshot;
            lock (sync)
            {
                if (imageFallbacks.Count == 0)
                {
                    return null;
                }
                snapshot = imageFallbacks.ToArray();
            }
            for (var i = 0; i < snapshot.Length; i++)
            {
                var lease = snapshot[i](document, sourceUrl);
                if (lease != null)
                {
                    return lease;
                }
            }
            return null;
        }
    }
}
