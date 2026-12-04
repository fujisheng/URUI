#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using URUI.Internal.Interop;
using URUI.Resources;

namespace URUI.Documents
{
    internal readonly struct EditorLiveResource
    {
        public readonly string Source;
        public readonly byte[] Bytes;

        public EditorLiveResource(string source, byte[] bytes)
        {
            Source = source;
            Bytes = bytes;
        }
    }

    public sealed partial class Document
    {
        readonly struct EditorExtraStyleSheetEntry
        {
            public readonly string Css;
            public readonly string SourceUrl;
            public readonly bool BeforeAuthor;

            public EditorExtraStyleSheetEntry(string css, string sourceUrl, bool beforeAuthor)
            {
                Css = css;
                SourceUrl = sourceUrl;
                BeforeAuthor = beforeAuthor;
            }
        }

        readonly List<EditorExtraStyleSheetEntry> editorExtraStyleSheets = new();
        CompiledDocumentAsset editorTransientCompiled;
        CompiledDocumentAsset editorBaselineCompiled;
        TextAsset editorBaselineSource;
        string editorBaselineMarkup;
        Func<string, ImageLease> editorFallbackImageResolver;
        bool editorLoadingTransient;

        internal CompiledDocumentAsset EditorCompiledAsset => compiledSource;
        internal CompiledDocumentAsset EditorBaselineCompiledAsset => editorBaselineCompiled;
        internal TextAsset EditorBaselineSourceAsset => editorBaselineSource ? editorBaselineSource : source;
        internal string EditorBaselineMarkup => editorBaselineMarkup ?? activeContent?.SourceMarkup;
        internal TextAsset EditorSourceAsset => source;
        internal IReadOnlyList<TextResource> EditorTextResources => activeContent?.TextResources ?? textResources;
        internal string EditorLoadedMarkup => activeContent?.SourceMarkup;

        internal static event Action<Document> EditorExtraStyleSheetRecorded;

        internal void RecordEditorExtraStyleSheet(string css, string sourceUrl, bool beforeAuthor)
        {
            editorExtraStyleSheets.Add(new EditorExtraStyleSheetEntry(css, sourceUrl, beforeAuthor));
            EditorExtraStyleSheetRecorded?.Invoke(this);
        }

        internal void CopyEditorExtraStyleSheetUrls(List<string> output)
        {
            for (var i = 0; i < editorExtraStyleSheets.Count; i++)
            {
                var url = editorExtraStyleSheets[i].SourceUrl;
                if (!string.IsNullOrEmpty(url))
                {
                    output.Add(url);
                }
            }
        }

        internal void ClearEditorExtraStyleSheets()
        {
            editorExtraStyleSheets.Clear();
        }

        internal Func<string, ImageLease> WrapEditorImageResolver(Func<string, ImageLease> baseResolver)
        {
            return sourcePath =>
            {
                var resolved = baseResolver?.Invoke(sourcePath);
                if (resolved != null)
                {
                    return resolved;
                }
                return editorFallbackImageResolver?.Invoke(sourcePath);
            };
        }

        internal void SetEditorFallbackImageResolver(Func<string, ImageLease> fallback)
        {
            editorFallbackImageResolver = fallback;
        }

        internal CompiledDocumentAsset LoadEditorTransient(CompiledDocumentAsset next)
        {
            if (!next)
            {
                throw new ArgumentNullException(nameof(next));
            }
            var previous = compiledSource;
            editorLoadingTransient = true;
            try
            {
                Load(next);
            }
            finally
            {
                editorLoadingTransient = false;
            }
            editorTransientCompiled = (next.hideFlags & HideFlags.DontSave) != 0 ? next : null;
            return previous;
        }

        internal void DisposeEditorTransientCompiled(bool restoreBaseline = false)
        {
            if (restoreBaseline && editorTransientCompiled && ReferenceEquals(compiledSource, editorTransientCompiled))
            {
                compiledSource = editorBaselineCompiled;
                if (!editorBaselineCompiled)
                {
                    source = editorBaselineSource;
                    requestedMarkup = editorBaselineMarkup;
                }
            }
            if (editorTransientCompiled)
            {
                UnityEngine.Object.DestroyImmediate(editorTransientCompiled);
                editorTransientCompiled = null;
            }
        }

        internal void OnEditorContentCommitted(CompiledDocumentAsset compiled)
        {
            editorExtraStyleSheets.Clear();
            if (editorLoadingTransient)
            {
                return;
            }
            if (compiled && (compiled.hideFlags & HideFlags.DontSave) == 0)
            {
                editorBaselineCompiled = compiled;
                editorBaselineSource = null;
                editorBaselineMarkup = null;
            }
            else if (!compiled)
            {
                editorBaselineCompiled = null;
                editorBaselineSource = source;
                editorBaselineMarkup = activeContent?.SourceMarkup;
            }
            if (editorTransientCompiled && !ReferenceEquals(compiled, editorTransientCompiled))
            {
                DisposeEditorTransientCompiled(restoreBaseline: false);
            }
        }

        internal bool TryEditorReloadStylesheets(
            string html,
            string sourceUrl,
            IReadOnlyList<EditorLiveResource> resources,
            out int nativeStatus,
            out string error)
        {
            CheckThread();
            if (!IsLoaded || string.IsNullOrEmpty(html) || string.IsNullOrEmpty(sourceUrl))
            {
                nativeStatus = NativeStatus.NotReady;
                error = "Document is not loaded or HTML/source URL is empty.";
                return false;
            }

            var resourceCount = resources?.Count ?? 0;
            var nativeResources = resourceCount == 0 ? null : new NativeMethods.EditorCompileResource[resourceCount];
            var pins = resourceCount == 0 ? null : new GCHandle[resourceCount];
            var resourceUris = resourceCount == 0 ? null : new IntPtr[resourceCount];

            var extraCount = editorExtraStyleSheets.Count;
            var nativeExtras = extraCount == 0 ? null : new NativeMethods.EditorExtraStyleSheet[extraCount];
            var extraCssPtrs = extraCount == 0 ? null : new IntPtr[extraCount];
            var extraUrlPtrs = extraCount == 0 ? null : new IntPtr[extraCount];

            try
            {
                for (var i = 0; i < resourceCount; i++)
                {
                    var item = resources[i];
                    var bytes = item.Bytes ?? Array.Empty<byte>();
                    if (bytes.Length > 0)
                    {
                        pins[i] = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                    }
                    resourceUris[i] = AllocUtf8(item.Source);
                    nativeResources[i] = new NativeMethods.EditorCompileResource
                    {
                        Uri = resourceUris[i],
                        Bytes = pins[i].IsAllocated ? pins[i].AddrOfPinnedObject() : IntPtr.Zero,
                        Length = bytes.Length,
                    };
                }

                for (var i = 0; i < extraCount; i++)
                {
                    var extra = editorExtraStyleSheets[i];
                    var css = extra.Css;
                    for (var j = 0; j < resourceCount; j++)
                    {
                        if (string.Equals(resources[j].Source, extra.SourceUrl, StringComparison.Ordinal) &&
                            resources[j].Bytes != null)
                        {
                            css = resources[j].Bytes.Length == 0
                                ? "/* empty */"
                                : Encoding.UTF8.GetString(resources[j].Bytes);
                            break;
                        }
                    }
                    extraCssPtrs[i] = AllocUtf8(css);
                    extraUrlPtrs[i] = AllocUtf8(extra.SourceUrl);
                    nativeExtras[i] = new NativeMethods.EditorExtraStyleSheet
                    {
                        Css = extraCssPtrs[i],
                        SourceUrl = extraUrlPtrs[i],
                        BeforeAuthor = extra.BeforeAuthor ? 1 : 0,
                        Reserved = 0,
                    };
                }

                nativeStatus = NativeMethods.urui_document_reload_stylesheets(
                    SurfaceHandle,
                    NativeHandle,
                    html,
                    sourceUrl,
                    nativeResources,
                    resourceCount,
                    nativeExtras,
                    extraCount);

                if (nativeStatus == NativeStatus.Ok)
                {
                    styles?.DiscardInvalid();
                    MarkGeometryChanged();
                    error = null;
                    return true;
                }

                error = NativeMethods.LastError(SurfaceHandle);
                return false;
            }
            finally
            {
                if (pins != null)
                {
                    for (var i = 0; i < pins.Length; i++)
                    {
                        if (pins[i].IsAllocated)
                        {
                            pins[i].Free();
                        }
                    }
                }
                if (resourceUris != null)
                {
                    for (var i = 0; i < resourceUris.Length; i++)
                    {
                        if (resourceUris[i] != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(resourceUris[i]);
                        }
                    }
                }
                if (extraCssPtrs != null)
                {
                    for (var i = 0; i < extraCssPtrs.Length; i++)
                    {
                        if (extraCssPtrs[i] != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(extraCssPtrs[i]);
                        }
                    }
                }
                if (extraUrlPtrs != null)
                {
                    for (var i = 0; i < extraUrlPtrs.Length; i++)
                    {
                        if (extraUrlPtrs[i] != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(extraUrlPtrs[i]);
                        }
                    }
                }
            }
        }

        static void RegisterEditorExtraResources(ulong surfaceHandle, ulong documentHandle, CompiledDocumentAsset compiled)
        {
            var extras = compiled?.EditorExtraResources;
            if (extras == null || extras.Length == 0)
            {
                return;
            }
            for (var i = 0; i < extras.Length; i++)
            {
                var entry = extras[i];
                var bytes = entry.Bytes ?? Array.Empty<byte>();
                var pin = bytes.Length > 0 ? GCHandle.Alloc(bytes, GCHandleType.Pinned) : default;
                try
                {
                    var status = NativeMethods.urui_document_register_resource(
                        surfaceHandle,
                        documentHandle,
                        entry.Source,
                        pin.IsAllocated ? pin.AddrOfPinnedObject() : IntPtr.Zero,
                        bytes.Length);
                    if (status != NativeStatus.Ok)
                    {
                        throw new InvalidOperationException(
                            "URUI Editor extra resource registration failed: " + NativeMethods.LastError(surfaceHandle));
                    }
                }
                finally
                {
                    if (pin.IsAllocated)
                    {
                        pin.Free();
                    }
                }
            }
        }

        static IntPtr AllocUtf8(string value)
        {
            var utf8 = Encoding.UTF8.GetBytes((value ?? "") + '\0');
            var ptr = Marshal.AllocHGlobal(utf8.Length);
            Marshal.Copy(utf8, 0, ptr, utf8.Length);
            return ptr;
        }
    }
}
#endif
