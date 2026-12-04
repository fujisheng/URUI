using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using URUI.Documents;
using URUI.Editor.Authoring;
using URUI.Editor.Compilation;
using URUI.Hosting;
using URUI.Internal.Interop;
using URUI.Resources;

namespace URUI.Editor.LiveReload
{
    internal static class LiveReloadService
    {
        sealed class DocumentRecord
        {
            public readonly HashSet<string> DiskPaths = new(PathComparer);
        }

        static readonly long DebounceTicks = (long)(Stopwatch.Frequency * 0.100);
        static readonly LiveReloadWatcher watcher = new();
        static readonly Dictionary<Document, DocumentRecord> docIndex = new();
        static readonly Dictionary<string, HashSet<Document>> pathToDocs = new(PathComparer);
        static readonly HashSet<string> modifiedDuringPlayMode = new(PathComparer);
        static readonly Dictionary<Document, Exception> pendingGenerationFailures = new();
        static readonly HashSet<Document> reloadingDocuments = new();
        static readonly List<string> drainScratch = new();
        static readonly List<Document> docScratch = new();
        static readonly List<string> watchDirScratch = new();
        static readonly List<string> extraUrlScratch = new();
        static bool updateHooked;

        static StringComparer PathComparer =>
#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN
            StringComparer.OrdinalIgnoreCase;
#else
            StringComparer.Ordinal;
#endif

        [InitializeOnLoadMethod]
        static void Initialize()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= CleanupAll;
            AssemblyReloadEvents.beforeAssemblyReload += CleanupAll;
            Surface.EditorDocumentLoaded -= OnEditorDocumentLoaded;
            Surface.EditorDocumentLoaded += OnEditorDocumentLoaded;
            Surface.EditorDocumentUnloaded -= OnEditorDocumentUnloaded;
            Surface.EditorDocumentUnloaded += OnEditorDocumentUnloaded;
            Document.EditorExtraStyleSheetRecorded -= OnEditorExtraStyleSheetRecorded;
            Document.EditorExtraStyleSheetRecorded += OnEditorExtraStyleSheetRecorded;
            LiveReloadSettings.Changed -= OnSettingsChanged;
            LiveReloadSettings.Changed += OnSettingsChanged;

            if (EditorApplication.isPlaying)
            {
                IndexAllLoadedDocuments();
                SyncUpdateHook();
            }
        }

        static void OnSettingsChanged(bool enabled)
        {
            if (EditorApplication.isPlaying)
            {
                SyncUpdateHook();
                if (!enabled)
                {
                    watcher.ClearPending();
                    LiveReloadErrorOverlay.ClearAll();
                }
            }
        }

        static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                IndexAllLoadedDocuments();
                SyncUpdateHook();
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                CleanupPlayModeSession(purgeTextures: false);
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                CleanupPlayModeSession(purgeTextures: true);
            }
        }

        static void SyncUpdateHook()
        {
            var wantHook = EditorApplication.isPlaying && LiveReloadSettings.PlayModeEnabled;
            if (wantHook == updateHooked)
            {
                return;
            }
            if (wantHook)
            {
                EditorApplication.update += OnEditorUpdate;
                updateHooked = true;
            }
            else
            {
                EditorApplication.update -= OnEditorUpdate;
                updateHooked = false;
            }
        }

        static void OnEditorUpdate()
        {
            if (!LiveReloadSettings.PlayModeEnabled)
            {
                return;
            }
            if (!watcher.TryDrainDebounced(DebounceTicks, Stopwatch.GetTimestamp(), drainScratch))
            {
                return;
            }
            try
            {
                ProcessChangedPaths(drainScratch);
            }
            finally
            {
                drainScratch.Clear();
            }
        }

        internal static void TickIdleForTest()
        {
            if (!LiveReloadSettings.PlayModeEnabled)
            {
                return;
            }
            if (!watcher.TryDrainDebounced(DebounceTicks, Stopwatch.GetTimestamp(), drainScratch))
            {
                return;
            }
            drainScratch.Clear();
        }

        internal static void ProcessPathsForTest(IReadOnlyCollection<string> fullPaths)
        {
            if (fullPaths == null || fullPaths.Count == 0)
            {
                return;
            }
            drainScratch.Clear();
            foreach (var p in fullPaths)
            {
                if (!string.IsNullOrEmpty(p))
                {
                    drainScratch.Add(Path.GetFullPath(p));
                }
            }
            try
            {
                ProcessChangedPaths(drainScratch);
            }
            finally
            {
                drainScratch.Clear();
            }
        }

        internal static void ResetPlayModeStateForTest()
        {
            CleanupPlayModeSession(purgeTextures: true);
            if (EditorApplication.isPlaying)
            {
                SyncUpdateHook();
            }
        }

        internal static void NotifyGenerationRestoreFailed(Document document, Exception error)
        {
            if (document)
            {
                pendingGenerationFailures[document] = error ?? new InvalidOperationException("View restore failed.");
            }
        }

        internal static void ReloadAllActiveDocumentsNow()
        {
            if (!EditorApplication.isPlaying)
            {
                return;
            }
            Surface.CopyEditorLoadedDocuments(docScratch);
            for (var i = 0; i < docScratch.Count; i++)
            {
                var doc = docScratch[i];
                if (doc && doc.IsLoaded)
                {
                    ReloadDocumentHtml(doc);
                }
            }
            docScratch.Clear();
        }

        static void CleanupAll()
        {
            CleanupPlayModeSession(purgeTextures: true);
            watcher.Dispose();
        }

        static void CleanupPlayModeSession(bool purgeTextures)
        {
            if (updateHooked)
            {
                EditorApplication.update -= OnEditorUpdate;
                updateHooked = false;
            }
            watcher.SyncDirectories(Array.Empty<string>());
            watcher.ClearPending();
            docIndex.Clear();
            pathToDocs.Clear();
            modifiedDuringPlayMode.Clear();
            pendingGenerationFailures.Clear();
            reloadingDocuments.Clear();
            LiveReloadErrorOverlay.ClearAll();
            if (purgeTextures)
            {
                GpuRetirement.Collect();
                LiveReloadExtensions.PurgeTransientTextures();
            }
        }

        static void IndexAllLoadedDocuments()
        {
            Surface.CopyEditorLoadedDocuments(docScratch);
            for (var i = 0; i < docScratch.Count; i++)
            {
                var doc = docScratch[i];
                if (doc && doc.IsLoaded)
                {
                    OnEditorDocumentLoaded(doc);
                }
            }
            docScratch.Clear();
        }

        static void OnEditorExtraStyleSheetRecorded(Document doc)
        {
            if (!EditorApplication.isPlaying || !LiveReloadSettings.PlayModeEnabled || !doc || !doc.IsLoaded)
            {
                return;
            }
            IndexDocument(doc);
            SyncWatchedDirectories();
        }

        static void OnEditorDocumentLoaded(Document doc)
        {
            if (!EditorApplication.isPlaying || !doc || !doc.IsLoaded)
            {
                return;
            }

            doc.SetEditorFallbackImageResolver(sourceUrl => ResolveFallbackImage(doc, sourceUrl));
            IndexDocument(doc);
            SyncWatchedDirectories();

            if (!LiveReloadSettings.PlayModeEnabled || reloadingDocuments.Contains(doc))
            {
                return;
            }

            if (!docIndex.TryGetValue(doc, out var record))
            {
                return;
            }

            var baseline = doc.EditorBaselineCompiledAsset ?? doc.EditorCompiledAsset;
            var resolver = CreateDiskPathResolver(doc, baseline);
            CheckStaleDependencies(doc, baseline, record, resolver, out var anyModified, out var htmlModified);
            if (!anyModified)
            {
                return;
            }

            doc.Surface.RunAfterEvent(() =>
            {
                if (!doc || !doc.IsLoaded || reloadingDocuments.Contains(doc))
                {
                    return;
                }
                if (htmlModified)
                {
                    ReloadDocumentHtml(doc);
                }
                else
                {
                    ReloadDocumentCss(doc);
                }
            });
        }

        static void CheckStaleDependencies(
            Document doc,
            CompiledDocumentAsset baseline,
            DocumentRecord record,
            Func<string, string> resolver,
            out bool anyStale,
            out bool htmlStale)
        {
            anyStale = false;
            htmlStale = false;

            foreach (var diskPath in record.DiskPaths)
            {
                if (!modifiedDuringPlayMode.Contains(diskPath))
                {
                    continue;
                }
                anyStale = true;
                if (diskPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                {
                    htmlStale = true;
                    return;
                }
            }

            var authorAsset = doc.EditorBaselineSourceAsset
                ? doc.EditorBaselineSourceAsset
                : (baseline ? baseline.AuthorSource : null);
            var authorBytes = authorAsset
                ? authorAsset.bytes
                : (!string.IsNullOrEmpty(doc.EditorBaselineMarkup)
                    ? Encoding.UTF8.GetBytes(doc.EditorBaselineMarkup)
                    : null);
            var mainDiskPath = resolver(doc.SourceUrl);
            if (!string.IsNullOrEmpty(mainDiskPath) && !DiskBytesMatch(mainDiskPath, authorBytes))
            {
                anyStale = true;
                htmlStale = true;
                return;
            }

            var deps = baseline ? baseline.Dependencies : doc.EditorTextResources;
            var canCheckFingerprint = baseline && baseline.AuthorSource && !string.IsNullOrEmpty(baseline.Fingerprint);
            if (deps != null)
            {
                for (var i = 0; i < deps.Count; i++)
                {
                    var dep = deps[i];
                    var depAsset = dep.Asset;
                    if (!depAsset)
                    {
                        canCheckFingerprint = false;
                    }
                    var depDiskPath = resolver(dep.Source);
                    if (!string.IsNullOrEmpty(depDiskPath) && depAsset && !DiskBytesMatch(depDiskPath, depAsset.bytes))
                    {
                        anyStale = true;
                        if (!string.IsNullOrEmpty(dep.Source) && dep.Source.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                        {
                            htmlStale = true;
                            return;
                        }
                    }
                }
            }

            if (!anyStale && canCheckFingerprint &&
                TryNormalizeLocalUrl("/", baseline.SourceUrl, out var normalizedUrl))
            {
                try
                {
                    var currentFp = CompiledDocumentCompiler.Fingerprint(
                        baseline.AuthorSource, normalizedUrl, baseline.Dependencies, baseline.IsFragment);
                    if (!string.Equals(currentFp, baseline.Fingerprint, StringComparison.Ordinal))
                    {
                        anyStale = true;
                        htmlStale = true;
                    }
                }
                catch (Exception)
                {
                    // Ignore malformed dependencies when probing staleness.
                }
            }
        }

        static bool DiskBytesMatch(string diskPath, byte[] loadedBytes)
        {
            if (loadedBytes == null)
            {
                return true;
            }
            try
            {
                var info = new FileInfo(diskPath);
                if (!info.Exists)
                {
                    return true;
                }
                if (info.Length != loadedBytes.Length)
                {
                    return false;
                }
                var diskBytes = CompiledDocumentCompiler.ReadFileWithRetry(diskPath);
                return diskBytes.AsSpan().SequenceEqual(loadedBytes);
            }
            catch (IOException)
            {
                return true;
            }
        }

        static void OnEditorDocumentUnloaded(Document doc)
        {
            if (ReferenceEquals(doc, null))
            {
                return;
            }
            UnindexDocument(doc);
            pendingGenerationFailures.Remove(doc);
            LiveReloadErrorOverlay.Clear(doc.SourceUrl ?? doc.name);
            SyncWatchedDirectories();
        }

        static void IndexDocument(Document doc)
        {
            UnindexDocument(doc);
            var record = new DocumentRecord();
            var baseline = doc.EditorBaselineCompiledAsset ?? doc.EditorCompiledAsset;
            var resolver = CreateDiskPathResolver(doc, baseline);

            var mainPath = resolver(doc.SourceUrl);
            if (!string.IsNullOrEmpty(mainPath))
            {
                record.DiskPaths.Add(mainPath);
            }

            var deps = baseline ? baseline.Dependencies : doc.EditorTextResources;
            if (deps != null)
            {
                for (var i = 0; i < deps.Count; i++)
                {
                    var depPath = resolver(deps[i].Source);
                    if (!string.IsNullOrEmpty(depPath))
                    {
                        record.DiskPaths.Add(depPath);
                    }
                }
            }

            extraUrlScratch.Clear();
            doc.CopyEditorExtraStyleSheetUrls(extraUrlScratch);
            for (var i = 0; i < extraUrlScratch.Count; i++)
            {
                var extraPath = resolver(extraUrlScratch[i]);
                if (!string.IsNullOrEmpty(extraPath))
                {
                    record.DiskPaths.Add(extraPath);
                }
            }
            extraUrlScratch.Clear();

            // Also index newly added links/fonts discovered on disk HTML without touching AssetDatabase.
            if (!string.IsNullOrEmpty(mainPath) && File.Exists(mainPath))
            {
                try
                {
                    var isFrag = baseline && baseline.IsFragment;
                    var graph = HtmlResourceDependencies.CollectFromBytes(
                        doc.SourceUrl,
                        url =>
                        {
                            var p = resolver(url);
                            if (!string.IsNullOrEmpty(p) && File.Exists(p))
                            {
                                record.DiskPaths.Add(p);
                                return CompiledDocumentCompiler.ReadFileWithRetry(p);
                            }
                            return ReadBaselineFallbackBytes(doc, baseline, url);
                        },
                        isFrag);
                    for (var i = 0; i < graph.RawFiles.Count; i++)
                    {
                        var depPath = resolver(graph.RawFiles[i].Source);
                        if (!string.IsNullOrEmpty(depPath))
                        {
                            record.DiskPaths.Add(depPath);
                        }
                    }
                }
                catch (Exception)
                {
                    // Broken disk HTML/CSS must still keep baseline paths indexed so the user's fix triggers a reload.
                }
            }

            docIndex[doc] = record;
            foreach (var p in record.DiskPaths)
            {
                if (!pathToDocs.TryGetValue(p, out var set))
                {
                    pathToDocs[p] = set = new HashSet<Document>();
                }
                set.Add(doc);
            }
        }

        static void UnindexDocument(Document doc)
        {
            if (!docIndex.TryGetValue(doc, out var record))
            {
                return;
            }
            foreach (var p in record.DiskPaths)
            {
                if (pathToDocs.TryGetValue(p, out var set))
                {
                    set.Remove(doc);
                    if (set.Count == 0)
                    {
                        pathToDocs.Remove(p);
                    }
                }
            }
            docIndex.Remove(doc);
        }

        static void SyncWatchedDirectories()
        {
            watchDirScratch.Clear();
            foreach (var path in pathToDocs.Keys)
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    watchDirScratch.Add(dir);
                }
            }
            watcher.SyncDirectories(watchDirScratch);
            watchDirScratch.Clear();
        }

        static void ProcessChangedPaths(IReadOnlyCollection<string> changedPaths)
        {
            if (!EditorApplication.isPlaying || !LiveReloadSettings.PlayModeEnabled)
            {
                return;
            }

            var htmlDocs = new HashSet<Document>();
            var cssDocs = new HashSet<Document>();

            foreach (var rawPath in changedPaths)
            {
                if (string.IsNullOrEmpty(rawPath))
                {
                    continue;
                }
                var fullPath = Path.GetFullPath(rawPath);
                modifiedDuringPlayMode.Add(fullPath);

                if (!pathToDocs.TryGetValue(fullPath, out var affectedDocs))
                {
                    continue;
                }
                var isHtml = fullPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
                foreach (var doc in affectedDocs)
                {
                    if (!doc || !doc.IsLoaded)
                    {
                        continue;
                    }
                    if (isHtml)
                    {
                        htmlDocs.Add(doc);
                        cssDocs.Remove(doc);
                    }
                    else if (!htmlDocs.Contains(doc))
                    {
                        cssDocs.Add(doc);
                    }
                }
            }

            foreach (var doc in cssDocs)
            {
                var target = doc;
                target.Surface.RunAfterEvent(() =>
                {
                    if (target && target.IsLoaded)
                    {
                        ReloadDocumentCss(target);
                    }
                });
            }

            foreach (var doc in htmlDocs)
            {
                var target = doc;
                target.Surface.RunAfterEvent(() =>
                {
                    if (target && target.IsLoaded)
                    {
                        ReloadDocumentHtml(target);
                    }
                });
            }
        }

        static void ReportReloadError(string docKey, string message)
        {
            var resolved = string.IsNullOrEmpty(message) ? "Hot reload failed." : message;
            UnityEngine.Debug.LogError($"[URUI LiveReload] Failed {docKey}: {resolved}");
            LiveReloadErrorOverlay.Show(docKey, resolved);
        }

        static void ReloadDocumentCss(Document doc)
        {
            if (!doc || !doc.IsLoaded || !LiveReloadSettings.PlayModeEnabled)
            {
                return;
            }
            var sw = Stopwatch.StartNew();
            var docKey = doc.SourceUrl ?? doc.name;
            var baseline = doc.EditorBaselineCompiledAsset ?? doc.EditorCompiledAsset;
            var resolver = CreateDiskPathResolver(doc, baseline);

            string html;
            List<EditorLiveResource> resources;
            try
            {
                var htmlPath = resolver(doc.SourceUrl);
                var htmlBytes = !string.IsNullOrEmpty(htmlPath) && File.Exists(htmlPath)
                    ? CompiledDocumentCompiler.ReadFileWithRetry(htmlPath)
                    : ReadBaselineFallbackBytes(doc, baseline, doc.SourceUrl);
                html = htmlBytes != null
                    ? Encoding.UTF8.GetString(htmlBytes)
                    : doc.EditorLoadedMarkup;
                if (string.IsNullOrEmpty(html))
                {
                    ReportReloadError(docKey, "HTML source unavailable for CSS hot reload: " + docKey);
                    return;
                }

                byte[] LoadRes(string url)
                {
                    var p = resolver(url);
                    if (!string.IsNullOrEmpty(p) && File.Exists(p))
                    {
                        return CompiledDocumentCompiler.ReadFileWithRetry(p);
                    }
                    return ReadBaselineFallbackBytes(doc, baseline, url);
                }

                var isFrag = baseline && baseline.IsFragment;
                // Collect raw files even if CSS itself has a syntax error so Native's exact source:line:col diagnostic runs.
                resources = CollectCssChannelResources(doc, doc.SourceUrl, html, LoadRes, baseline, isFrag);
            }
            catch (Exception error)
            {
                ReportReloadError(docKey, error.Message);
                return;
            }

            if (doc.TryEditorReloadStylesheets(html, doc.SourceUrl, resources, out var status, out var nativeError))
            {
                LiveReloadErrorOverlay.Clear(docKey);
                IndexDocument(doc);
                SyncWatchedDirectories();
                UnityEngine.Debug.Log($"[URUI LiveReload] CSS {docKey} ({sw.Elapsed.TotalMilliseconds:F1} ms)");
                return;
            }

            if (status == NativeStatus.StaleRevision)
            {
                // Incompatible @property change/removal falls back automatically to full HTML reload.
                ReloadDocumentHtml(doc);
                return;
            }

            ReportReloadError(docKey, string.IsNullOrEmpty(nativeError) ? "Stylesheet reload failed (" + status + ")." : nativeError);
        }

        static List<EditorLiveResource> CollectCssChannelResources(
            Document doc,
            string docUrl,
            string html,
            Func<string, byte[]> loadBytes,
            CompiledDocumentAsset baseline,
            bool isFragment)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var resolvedDoc = HtmlResourceDependencies.ResolveUrl("/", docUrl);
            var parsed = HtmlCssValidator.Validate(html, resolvedDoc, isFragment);

            void TryLoadAndAdd(string url, bool inspectCssFonts)
            {
                if (result.ContainsKey(url))
                {
                    return;
                }
                var bytes = loadBytes(url);
                if (bytes == null)
                {
                    return;
                }
                result[url] = bytes;
                if (inspectCssFonts)
                {
                    var cssText = Encoding.UTF8.GetString(bytes);
                    var cssRes = HtmlCssValidator.ValidateCss(cssText, url);
                    for (var r = 0; r < cssRes.Rules.Count; r++)
                    {
                        var rule = cssRes.Rules[r];
                        if (!string.Equals(rule.AtRule, "font-face", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        for (var d = 0; d < rule.Declarations.Count; d++)
                        {
                            var urls = rule.Declarations[d].Urls;
                            for (var u = 0; u < urls.Count; u++)
                            {
                                var fontUrl = HtmlResourceDependencies.ResolveUrl(url, urls[u]);
                                TryLoadAndAdd(fontUrl, inspectCssFonts: false);
                            }
                        }
                    }
                }
            }

            for (var i = 0; i < parsed.Nodes.Count; i++)
            {
                var node = parsed.Nodes[i];
                if (node.Tag == "link" && !string.IsNullOrEmpty(node.Href) && HasStylesheetRel(node.Rel))
                {
                    var cssUrl = HtmlResourceDependencies.ResolveUrl(resolvedDoc, node.Href);
                    TryLoadAndAdd(cssUrl, inspectCssFonts: true);
                }
                if (!string.IsNullOrEmpty(node.StyleText))
                {
                    var inlineRes = HtmlCssValidator.ValidateCss(node.StyleText, resolvedDoc);
                    for (var r = 0; r < inlineRes.Rules.Count; r++)
                    {
                        var rule = inlineRes.Rules[r];
                        if (!string.Equals(rule.AtRule, "font-face", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        for (var d = 0; d < rule.Declarations.Count; d++)
                        {
                            var urls = rule.Declarations[d].Urls;
                            for (var u = 0; u < urls.Count; u++)
                            {
                                var fontUrl = HtmlResourceDependencies.ResolveUrl(resolvedDoc, urls[u]);
                                TryLoadAndAdd(fontUrl, inspectCssFonts: false);
                            }
                        }
                    }
                }
            }

            // Include existing baseline/text resource CSS & font dependencies not explicitly rediscovered.
            var deps = baseline ? baseline.Dependencies : doc.EditorTextResources;
            if (deps != null)
            {
                for (var i = 0; i < deps.Count; i++)
                {
                    var source = deps[i].Source;
                    if (!string.IsNullOrEmpty(source) && !result.ContainsKey(source) &&
                        !source.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    {
                        TryLoadAndAdd(source, source.EndsWith(".css", StringComparison.OrdinalIgnoreCase));
                    }
                }
            }

            // Include runtime Document.AddStyleSheet extras so disk edits update them as well.
            extraUrlScratch.Clear();
            doc.CopyEditorExtraStyleSheetUrls(extraUrlScratch);
            for (var i = 0; i < extraUrlScratch.Count; i++)
            {
                var extraUrl = extraUrlScratch[i];
                if (!result.ContainsKey(extraUrl))
                {
                    TryLoadAndAdd(extraUrl, inspectCssFonts: true);
                }
            }
            extraUrlScratch.Clear();

            var list = new List<EditorLiveResource>(result.Count);
            foreach (var kv in result)
            {
                list.Add(new EditorLiveResource(kv.Key, kv.Value));
            }
            return list;
        }

        static bool HasStylesheetRel(string rel)
        {
            if (string.IsNullOrWhiteSpace(rel))
            {
                return false;
            }
            var i = 0;
            while (i < rel.Length)
            {
                while (i < rel.Length && char.IsWhiteSpace(rel[i])) i++;
                var start = i;
                while (i < rel.Length && !char.IsWhiteSpace(rel[i])) i++;
                if (i - start == "stylesheet".Length &&
                    string.Compare(rel, start, "stylesheet", 0, "stylesheet".Length, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    return true;
                }
            }
            return false;
        }

        static void ReloadDocumentHtml(Document doc)
        {
            if (!doc || !doc.IsLoaded || !LiveReloadSettings.PlayModeEnabled)
            {
                return;
            }
            var sw = Stopwatch.StartNew();
            var docKey = doc.SourceUrl ?? doc.name;
            var baseline = doc.EditorBaselineCompiledAsset ?? doc.EditorCompiledAsset;
            var baselineSource = doc.EditorBaselineSourceAsset;
            var baselineMarkup = doc.EditorBaselineMarkup;
            var resolver = CreateDiskPathResolver(doc, baseline);
            var snapshot = LiveReloadStateSnapshot.Capture(doc);

            CompiledDocumentAsset transient;
            try
            {
                var deps = baseline ? baseline.Dependencies : doc.EditorTextResources;
                var isFrag = baseline && baseline.IsFragment;
                transient = CompiledDocumentCompiler.CompileFromDisk(
                    doc.SourceUrl,
                    baselineSource ? baselineSource : (baseline ? baseline.AuthorSource : null),
                    deps,
                    isFrag,
                    resolver,
                    url => ReadBaselineFallbackBytes(doc, baseline, url),
                    baseline ? baseline.name : doc.name);
            }
            catch (Exception error)
            {
                ReportReloadError(docKey, error.Message);
                return;
            }

            CompiledDocumentAsset previousCompiled = null;
            pendingGenerationFailures.Remove(doc);
            reloadingDocuments.Add(doc);
            try
            {
                previousCompiled = doc.LoadEditorTransient(transient);
            }
            catch (Exception error)
            {
                reloadingDocuments.Remove(doc);
                UnityEngine.Object.DestroyImmediate(transient);
                ReportReloadError(docKey, error.Message);
                return;
            }

            if (pendingGenerationFailures.TryGetValue(doc, out var syncFailure))
            {
                pendingGenerationFailures.Remove(doc);
                RollbackFailedTransient(doc, transient, previousCompiled, baselineSource, baselineMarkup, snapshot, docKey, syncFailure);
                reloadingDocuments.Remove(doc);
                return;
            }

            snapshot.AttachAndRestore(doc);

            doc.Surface.RunAfterEvent(() =>
            {
                try
                {
                    if (!doc)
                    {
                        if (transient && (transient.hideFlags & HideFlags.DontSave) != 0)
                        {
                            UnityEngine.Object.DestroyImmediate(transient);
                        }
                        return;
                    }
                    if (pendingGenerationFailures.TryGetValue(doc, out var deferredFailure))
                    {
                        pendingGenerationFailures.Remove(doc);
                        RollbackFailedTransient(doc, transient, previousCompiled, baselineSource, baselineMarkup, snapshot, docKey, deferredFailure);
                        return;
                    }
                    LiveReloadErrorOverlay.Clear(docKey);
                    if (previousCompiled &&
                        !ReferenceEquals(previousCompiled, doc.EditorBaselineCompiledAsset) &&
                        !ReferenceEquals(previousCompiled, doc.EditorCompiledAsset) &&
                        (previousCompiled.hideFlags & HideFlags.DontSave) != 0)
                    {
                        UnityEngine.Object.DestroyImmediate(previousCompiled);
                    }
                    UnityEngine.Debug.Log($"[URUI LiveReload] HTML {docKey} ({sw.Elapsed.TotalMilliseconds:F1} ms)");
                }
                finally
                {
                    reloadingDocuments.Remove(doc);
                }
            });
        }

        static void RollbackFailedTransient(
            Document doc,
            CompiledDocumentAsset failedTransient,
            CompiledDocumentAsset previousCompiled,
            TextAsset previousSource,
            string previousMarkup,
            LiveReloadStateSnapshot snapshot,
            string docKey,
            Exception error)
        {
            if (doc)
            {
                reloadingDocuments.Add(doc);
                try
                {
                    if (previousCompiled)
                    {
                        doc.LoadEditorTransient(previousCompiled);
                    }
                    else if (previousSource)
                    {
                        doc.Load(previousSource, doc.SourceUrl);
                    }
                    else if (!string.IsNullOrEmpty(previousMarkup))
                    {
                        doc.LoadHtml(previousMarkup, doc.SourceUrl);
                    }
                    snapshot?.AttachAndRestore(doc);
                }
                catch (Exception rollbackEx)
                {
                    UnityEngine.Debug.LogException(rollbackEx);
                }
            }
            if (failedTransient &&
                !ReferenceEquals(failedTransient, doc ? doc.EditorCompiledAsset : null) &&
                (failedTransient.hideFlags & HideFlags.DontSave) != 0)
            {
                UnityEngine.Object.DestroyImmediate(failedTransient);
            }
            ReportReloadError(docKey, error?.Message ?? "Failed to restore bindings after hot reload.");
        }

        static bool TryNormalizeLocalUrl(string baseUrl, string rawUrl, out string resolved)
        {
            resolved = null;
            if (string.IsNullOrWhiteSpace(rawUrl) ||
                rawUrl.Contains("://", StringComparison.Ordinal) ||
                rawUrl.IndexOf('?') >= 0 ||
                rawUrl.IndexOf('#') >= 0)
            {
                return false;
            }
            try
            {
                resolved = HtmlResourceDependencies.ResolveUrl(baseUrl, rawUrl);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static Func<string, string> CreateDiskPathResolver(Document doc, CompiledDocumentAsset baseline)
        {
            var knownAssets = new Dictionary<string, TextAsset>(StringComparer.Ordinal);
            var authorAsset = doc.EditorBaselineSourceAsset
                ? doc.EditorBaselineSourceAsset
                : (baseline ? baseline.AuthorSource : null);
            TryNormalizeLocalUrl("/", doc.SourceUrl, out var normalizedDocUrl);
            if (authorAsset && !string.IsNullOrEmpty(normalizedDocUrl))
            {
                knownAssets[normalizedDocUrl] = authorAsset;
            }
            var deps = baseline ? baseline.Dependencies : doc.EditorTextResources;
            if (deps != null)
            {
                for (var i = 0; i < deps.Count; i++)
                {
                    if (!string.IsNullOrEmpty(deps[i].Source) && deps[i].Asset)
                    {
                        knownAssets[deps[i].Source] = deps[i].Asset;
                    }
                }
            }

            string authorDiskPath = null;
            if (authorAsset)
            {
                var assetPath = AssetDatabase.GetAssetPath(authorAsset);
                if (!string.IsNullOrEmpty(assetPath))
                {
                    authorDiskPath = Path.GetFullPath(assetPath);
                }
            }

            return url =>
            {
                if (string.IsNullOrEmpty(url))
                {
                    return null;
                }
                if (LiveReloadMounts.TryResolveToDiskPath(url, out var mounted))
                {
                    return mounted;
                }
                if (knownAssets.TryGetValue(url, out var asset) && asset)
                {
                    var assetPath = AssetDatabase.GetAssetPath(asset);
                    if (!string.IsNullOrEmpty(assetPath))
                    {
                        return Path.GetFullPath(assetPath);
                    }
                }
                if (!string.IsNullOrEmpty(authorDiskPath) && !string.IsNullOrEmpty(normalizedDocUrl) &&
                    TryNormalizeLocalUrl("/", url, out var resolvedUrl))
                {
                    var relative = RelativePosixUri(normalizedDocUrl, resolvedUrl);
                    if (!string.IsNullOrEmpty(relative))
                    {
                        var baseDir = Path.GetDirectoryName(authorDiskPath) ?? string.Empty;
                        var combined = Path.GetFullPath(Path.Combine(baseDir, Uri.UnescapeDataString(relative)));
                        if (File.Exists(combined))
                        {
                            return combined;
                        }
                    }
                }
                return null;
            };
        }

        static string RelativePosixUri(string fromUrl, string toUrl)
        {
            var baseUri = new Uri("https://urui.invalid" + (fromUrl.StartsWith("/", StringComparison.Ordinal) ? fromUrl : "/" + fromUrl));
            var targetUri = new Uri("https://urui.invalid" + (toUrl.StartsWith("/", StringComparison.Ordinal) ? toUrl : "/" + toUrl));
            return Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).ToString());
        }

        static byte[] ReadBaselineFallbackBytes(Document doc, CompiledDocumentAsset baseline, string url)
        {
            if (string.Equals(url, doc.SourceUrl, StringComparison.Ordinal))
            {
                var src = doc.EditorBaselineSourceAsset;
                if (src)
                {
                    return src.bytes;
                }
                if (baseline && baseline.AuthorSource)
                {
                    return baseline.AuthorSource.bytes;
                }
                var markup = doc.EditorBaselineMarkup;
                if (!string.IsNullOrEmpty(markup))
                {
                    return Encoding.UTF8.GetBytes(markup);
                }
            }
            var deps = baseline ? baseline.Dependencies : doc.EditorTextResources;
            if (deps != null)
            {
                for (var i = 0; i < deps.Count; i++)
                {
                    if (string.Equals(deps[i].Source, url, StringComparison.Ordinal) && deps[i].Asset)
                    {
                        return deps[i].Asset.bytes;
                    }
                }
            }
            return null;
        }

        static ImageLease ResolveFallbackImage(Document doc, string sourceUrl)
        {
            if (!LiveReloadExtensions.IsPlayModeLiveReloadActive || string.IsNullOrEmpty(sourceUrl))
            {
                return null;
            }
            var extLease = LiveReloadExtensions.InvokeFallbacks(doc, sourceUrl);
            if (extLease != null)
            {
                return extLease;
            }
            if (!LiveReloadMounts.TryResolveToDiskPath(sourceUrl, out var diskPath) || !File.Exists(diskPath))
            {
                return null;
            }
            return LiveReloadExtensions.LoadDiskImageLease(diskPath);
        }
    }
}
