#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using URUI.Documents;
using URUI.Hosting;
using URUI.Resources;

namespace URUI.Tests
{
    public sealed class LiveReloadPlayModeTests
    {
        static readonly List<string> tempFolders = new();
        static readonly List<string> tempMounts = new();
        readonly List<UnityEngine.Object> createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            LiveReloadEditorTestBridge.ResetPlayModeState();
            for (var i = createdObjects.Count - 1; i >= 0; i--)
            {
                var obj = createdObjects[i];
                if (obj)
                {
                    UnityEngine.Object.DestroyImmediate(obj);
                }
            }
            createdObjects.Clear();

            for (var i = tempMounts.Count - 1; i >= 0; i--)
            {
                LiveReloadEditorTestBridge.UnregisterMount(tempMounts[i]);
            }
            tempMounts.Clear();

            for (var i = tempFolders.Count - 1; i >= 0; i--)
            {
                var folder = tempFolders[i];
                if (AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }
            }
            tempFolders.Clear();
        }

        (Surface Surface, Document Document) CreateSurfaceAndDocument()
        {
            var cameraGo = new GameObject("LiveReloadTestCamera", typeof(Camera));
            cameraGo.tag = "MainCamera";
            createdObjects.Add(cameraGo);
            var surfaceGo = new GameObject("LiveReloadTestSurface");
            createdObjects.Add(surfaceGo);
            var surface = surfaceGo.AddComponent<Surface>();
            surface.Input.UseUnityInput = false;
            var doc = surfaceGo.AddComponent<Document>();
            doc.Surface = surface;
            return (surface, doc);
        }

        string CreateMountedAssetFolder(string prefix)
        {
            var name = "LiveReloadPlayMode_" + Guid.NewGuid().ToString("N");
            var assetFolder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            tempFolders.Add(assetFolder);
            LiveReloadEditorTestBridge.RegisterMount(prefix, assetFolder);
            tempMounts.Add(prefix);
            return assetFolder;
        }

        static IEnumerator PumpFrames(int count = 3)
        {
            for (var i = 0; i < count; i++)
            {
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator CssFastPath_UpdatesStyleWithoutUnloadedEvent_PreservesElementAndScroll()
        {
            const string mount = "/lr-pm-fast/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/page.html",
                "<!doctype html><html><head><link rel='stylesheet' href='style.css'></head>" +
                "<body><div id='scroller'><div id='inner'></div></div></body></html>");
            File.WriteAllText(folder + "/style.css",
                "body{margin:0;}#scroller{width:120px;height:100px;overflow-y:auto;background-color:#ff0000;}#inner{width:80px;height:400px;}");
            AssetDatabase.Refresh();

            var source = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/page.html");
            var baseline = LiveReloadEditorTestBridge.CompileAndSave(source, mount + "page.html", folder + "/page.asset");

            var (_, doc) = CreateSurfaceAndDocument();
            var unloadedCount = 0;
            doc.Unloaded += _ => unloadedCount++;
            doc.Load(baseline);
            yield return PumpFrames(3);

            var scroller = doc.Q("scroller");
            Assert.IsNotNull(scroller);
            Assert.IsTrue(scroller.IsValid);
            scroller.ScrollOffset = new Vector2(0f, 40f);
            yield return PumpFrames(2);
            Assert.That(scroller.ScrollOffset.y, Is.EqualTo(40f).Within(1f));
            Assert.That(scroller.Layout.width, Is.EqualTo(120f).Within(0.5f));

            var cssDiskPath = Path.GetFullPath(folder + "/style.css");
            File.WriteAllText(cssDiskPath,
                "body{margin:0;}#scroller{width:200px;height:100px;overflow-y:auto;background-color:#00ff00;}#inner{width:80px;height:400px;}");
            LiveReloadEditorTestBridge.ProcessPaths(cssDiskPath);
            yield return PumpFrames(3);

            Assert.AreEqual(0, unloadedCount, "CSS fast-path reload must not fire Document.Unloaded.");
            Assert.IsTrue(scroller.IsValid, "Existing Element wrapper must stay valid on CSS fast path.");
            Assert.That(scroller.Layout.width, Is.EqualTo(200f).Within(0.5f));
            Assert.That(scroller.ScrollOffset.y, Is.EqualTo(40f).Within(1f));
            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
        }

        [UnityTest]
        public IEnumerator SharedCss_TwoDocumentsOneHidden_UpdatesBothWithoutConflict_KeepsHidden()
        {
            const string mount = "/lr-pm-shared/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/a.html",
                "<!doctype html><html><head><link rel='stylesheet' href='shared.css'></head><body><div id='box'></div></body></html>");
            File.WriteAllText(folder + "/b.html",
                "<!doctype html><html><head><link rel='stylesheet' href='shared.css'></head><body><div id='box'></div></body></html>");
            File.WriteAllText(folder + "/shared.css", "body{margin:0;}#box{width:90px;height:30px;}");
            AssetDatabase.Refresh();

            var compiledA = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/a.html"), mount + "a.html", folder + "/a.asset");
            var compiledB = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/b.html"), mount + "b.html", folder + "/b.asset");

            var (surface, docA) = CreateSurfaceAndDocument();
            var docBGo = new GameObject("DocB");
            createdObjects.Add(docBGo);
            var docB = docBGo.AddComponent<Document>();
            docB.Surface = surface;
            docA.Load(compiledA);
            docB.Load(compiledB);
            docB.SetPresentation(docB.Layer, 1, visible: false, modal: false);
            yield return PumpFrames(3);

            var sharedDiskPath = Path.GetFullPath(folder + "/shared.css");
            File.WriteAllText(sharedDiskPath, "body{margin:0;}#box{width:210px;height:30px;}");
            LiveReloadEditorTestBridge.ProcessPaths(sharedDiskPath);
            yield return PumpFrames(3);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.IsFalse(docB.Presented);
            Assert.That(docA.Q("box").Layout.width, Is.EqualTo(210f).Within(0.5f));
            Assert.That(docB.Q("box").Layout.width, Is.EqualTo(210f).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator CssPropertySchemaChange_AutomaticallyFallsBackToFullHtmlReload()
        {
            const string mount = "/lr-pm-prop/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/page.html",
                "<!doctype html><html><head><link rel='stylesheet' href='fx.css'></head><body><div id='box'></div></body></html>");
            File.WriteAllText(folder + "/fx.css",
                "@property --pm-a { syntax: '<number>'; inherits: false; initial-value: 1; }" +
                "#box{width:100px;height:40px;--pm-a:2;}");
            AssetDatabase.Refresh();

            var baseline = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/page.html"), mount + "page.html", folder + "/page.asset");

            var (_, doc) = CreateSurfaceAndDocument();
            doc.Load(baseline);
            yield return PumpFrames(3);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(100f).Within(0.5f));

            var cssDiskPath = Path.GetFullPath(folder + "/fx.css");
            File.WriteAllText(cssDiskPath,
                "@property --pm-a { syntax: '<length>'; inherits: false; initial-value: 10px; }" +
                "#box{width:180px;height:40px;--pm-a:16px;}");
            LiveReloadEditorTestBridge.ProcessPaths(cssDiskPath);
            yield return PumpFrames(4);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(180f).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator HtmlAndFragmentReload_UpdatesDomAndTemplate_RestoresScroll_ZeroTransientLeak()
        {
            const string mount = "/lr-pm-html/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/page.html",
                "<!doctype html><html><head><link rel='stylesheet' href='page.css'><link rel='urui-fragment' href='row.html'></head>" +
                "<body><div id='scroller'><div id='inner'><input id='field' type='text'></div><div id='host'></div></div></body></html>");
            File.WriteAllText(folder + "/page.css",
                "body{margin:0;}#scroller{width:200px;height:100px;overflow-y:auto;}#inner{width:100px;height:400px;}#field{width:120px;height:28px;}");
            File.WriteAllText(folder + "/row.html", "<div class='tpl-v1'>V1</div>");
            AssetDatabase.Refresh();

            var baseline = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/page.html"), mount + "page.html", folder + "/page.asset");

            var (_, doc) = CreateSurfaceAndDocument();
            doc.Load(baseline);
            yield return PumpFrames(3);

            doc.Q("scroller").ScrollOffset = new Vector2(0f, 55f);
            doc.Q("field").Focus();
            yield return PumpFrames(2);
            Assert.That(doc.Q("scroller").ScrollOffset.y, Is.EqualTo(55f).Within(1f));
            Assert.AreEqual("field", doc.FocusedElement?.Name);

            var htmlDiskPath = Path.GetFullPath(folder + "/page.html");
            var rowDiskPath = Path.GetFullPath(folder + "/row.html");
            File.WriteAllText(htmlDiskPath,
                "<!doctype html><html><head><link rel='stylesheet' href='page.css'><link rel='urui-fragment' href='row.html'></head>" +
                "<body><div id='scroller'><div id='inner'><input id='field' type='text'></div><div id='host'></div><div id='added-v2'></div></div></body></html>");
            File.WriteAllText(rowDiskPath, "<div class='tpl-v2'>V2</div>");

            LiveReloadEditorTestBridge.ProcessPaths(htmlDiskPath, rowDiskPath);
            yield return PumpFrames(5);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.IsNotNull(doc.Q("added-v2"));
            Assert.That(doc.Q("scroller").ScrollOffset.y, Is.EqualTo(55f).Within(1.5f));
            Assert.AreEqual("field", doc.FocusedElement?.Name, "Focused element must restore across HTML reload.");

            var tplV2 = doc.EditorCompiledAsset.GetTemplate(mount + "row.html");
            Assert.IsNotNull(tplV2);
            doc.Q("host").SetInnerHtml(tplV2);
            yield return PumpFrames(2);
            Assert.IsNotNull(doc.Q(className: "tpl-v2"));

            var transientV2 = doc.EditorCompiledAsset;
            Assert.AreNotSame(baseline, transientV2);

            // Second HTML reload must destroy transientV2 once rollback window finishes.
            File.WriteAllText(htmlDiskPath,
                "<!doctype html><html><head><link rel='stylesheet' href='page.css'><link rel='urui-fragment' href='row.html'></head>" +
                "<body><div id='scroller'><div id='inner'></div><div id='added-v3'></div></div></body></html>");
            LiveReloadEditorTestBridge.ProcessPaths(htmlDiskPath);
            yield return PumpFrames(5);

            Assert.IsNotNull(doc.Q("added-v3"));
            Assert.IsFalse(transientV2, "Previous transient CompiledDocumentAsset must be destroyed after subsequent reload.");
        }

        [UnityTest]
        public IEnumerator NewlyOpenedDocument_PicksUpPriorPlayModeDiskEdits()
        {
            const string mount = "/lr-pm-stale/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/delayed.html",
                "<!doctype html><html><head><link rel='stylesheet' href='delayed.css'></head><body><div id='panel'></div></body></html>");
            File.WriteAllText(folder + "/delayed.css", "body{margin:0;}#panel{width:100px;height:40px;}");
            AssetDatabase.Refresh();

            var compiled = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/delayed.html"), mount + "delayed.html", folder + "/delayed.asset");

            // Simulate user editing delayed.css during Play Mode BEFORE delayed.html is opened.
            var cssDiskPath = Path.GetFullPath(folder + "/delayed.css");
            File.WriteAllText(cssDiskPath, "body{margin:0;}#panel{width:240px;height:40px;}");
            LiveReloadEditorTestBridge.ProcessPaths(cssDiskPath);
            yield return null;

            var (_, doc) = CreateSurfaceAndDocument();
            Assert.DoesNotThrow(() => doc.Load(compiled));
            yield return PumpFrames(5);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.That(doc.Q("panel").Layout.width, Is.EqualTo(240f).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator SyntaxError_RollsBackAndShowsErrorOverlay_ClearsOnFix()
        {
            const string mount = "/lr-pm-err/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/page.html",
                "<!doctype html><html><head><link rel='stylesheet' href='err.css'></head><body><div id='box'></div></body></html>");
            File.WriteAllText(folder + "/err.css", "body{margin:0;}#box{width:120px;height:40px;background-color:#ff0000;}");
            AssetDatabase.Refresh();

            var compiled = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/page.html"), mount + "page.html", folder + "/page.asset");

            var (_, doc) = CreateSurfaceAndDocument();
            doc.Load(compiled);
            yield return PumpFrames(3);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(120f).Within(0.5f));

            var cssDiskPath = Path.GetFullPath(folder + "/err.css");
            File.WriteAllText(cssDiskPath, "{ color: ;");
            LogAssert.Expect(LogType.Error, new Regex(@"\[URUI LiveReload\] Failed"));
            LiveReloadEditorTestBridge.ProcessPaths(cssDiskPath);
            yield return PumpFrames(3);

            Assert.IsTrue(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(120f).Within(0.5f));

            File.WriteAllText(cssDiskPath, "body{margin:0;}#box{width:220px;height:40px;background-color:#00ff00;}");
            LiveReloadEditorTestBridge.ProcessPaths(cssDiskPath);
            yield return PumpFrames(3);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(220f).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator NonCompiledDocument_LoadTextAsset_ReloadsCssFastAndHtmlFull()
        {
            const string mount = "/lr-pm-raw/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/raw.html",
                "<!doctype html><html><head><link rel='stylesheet' href='raw.css'></head><body><div id='box'></div></body></html>");
            File.WriteAllText(folder + "/raw.css", "body{margin:0;}#box{width:110px;height:40px;}");
            AssetDatabase.Refresh();

            var htmlAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/raw.html");
            var cssAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/raw.css");

            var (_, doc) = CreateSurfaceAndDocument();
            doc.TextResources = new[] { new TextResource(mount + "raw.css", cssAsset) };
            var unloadedCount = 0;
            doc.Unloaded += _ => unloadedCount++;
            doc.Load(htmlAsset, mount + "raw.html");
            yield return PumpFrames(3);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(110f).Within(0.5f));

            var cssDiskPath = Path.GetFullPath(folder + "/raw.css");
            File.WriteAllText(cssDiskPath, "body{margin:0;}#box{width:175px;height:40px;}");
            LiveReloadEditorTestBridge.ProcessPaths(cssDiskPath);
            yield return PumpFrames(3);
            Assert.AreEqual(0, unloadedCount);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(175f).Within(0.5f));

            var htmlDiskPath = Path.GetFullPath(folder + "/raw.html");
            File.WriteAllText(htmlDiskPath,
                "<!doctype html><html><head><link rel='stylesheet' href='raw.css'></head><body><div id='box'></div><div id='raw-v2'></div></body></html>");
            LiveReloadEditorTestBridge.ProcessPaths(htmlDiskPath);
            yield return PumpFrames(4);
            Assert.IsNotNull(doc.Q("raw-v2"));
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(175f).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator DisableAndReenable_AfterHtmlReload_RestoresDocumentAndReappliesDiskEdits()
        {
            const string mount = "/lr-pm-reenable/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/page.html",
                "<!doctype html><html><head></head><body><div id='v1'>V1</div></body></html>");
            AssetDatabase.Refresh();

            var baseline = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/page.html"), mount + "page.html", folder + "/page.asset");

            var (surface, _) = CreateSurfaceAndDocument();
            // Host Document on child GameObject so Surface remains active while Document toggles SetActive(false/true).
            var childGo = new GameObject("PanelDoc");
            childGo.transform.SetParent(surface.transform, false);
            var doc = childGo.AddComponent<Document>();
            doc.Surface = surface;
            doc.Load(baseline);
            yield return PumpFrames(3);
            Assert.IsNotNull(doc.Q("v1"));

            var htmlDiskPath = Path.GetFullPath(folder + "/page.html");
            File.WriteAllText(htmlDiskPath,
                "<!doctype html><html><head></head><body><div id='v2'>V2</div></body></html>");
            LiveReloadEditorTestBridge.ProcessPaths(htmlDiskPath);
            yield return PumpFrames(4);
            Assert.IsNotNull(doc.Q("v2"));
            Assert.AreNotSame(baseline, doc.EditorCompiledAsset);

            childGo.SetActive(false);
            yield return PumpFrames(2);
            Assert.IsFalse(doc.IsLoaded);

            childGo.SetActive(true);
            yield return PumpFrames(5);
            Assert.IsTrue(doc.IsLoaded, "Re-enabled document must recover after transient disposal.");
            Assert.IsNotNull(doc.Q("v2"), "Re-enabled document must re-apply prior Play Mode disk edits.");
            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
        }

        [UnityTest]
        public IEnumerator NonCompiledDocument_AddStylesheet_AndPropertySchemaChange_ReloadsCleanly()
        {
            const string mount = "/lr-pm-nc-schema/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/nc.html",
                "<!doctype html><html><head><link rel='stylesheet' href='nc.css'></head><body><div id='box'></div></body></html>");
            File.WriteAllText(folder + "/nc.css",
                "@property --nc-a { syntax: '<number>'; inherits: false; initial-value: 1; }" +
                "body{margin:0;}#box{width:100px;height:40px;--nc-a:2;}");
            AssetDatabase.Refresh();

            var htmlAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/nc.html");
            var cssAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/nc.css");

            var (_, doc) = CreateSurfaceAndDocument();
            doc.TextResources = new[] { new TextResource(mount + "nc.css", cssAsset) };
            doc.Load(htmlAsset, mount + "nc.html");
            yield return PumpFrames(3);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(100f).Within(0.5f));

            // Add an unimported stylesheet on disk AND change @property schema from <number> to <length>.
            var extraCssPath = Path.GetFullPath(folder + "/extra.css");
            var cssDiskPath = Path.GetFullPath(folder + "/nc.css");
            var htmlDiskPath = Path.GetFullPath(folder + "/nc.html");
            File.WriteAllText(extraCssPath, "#box{height:70px;}");
            File.WriteAllText(cssDiskPath,
                "@property --nc-a { syntax: '<length>'; inherits: false; initial-value: 10px; }" +
                "body{margin:0;}#box{width:185px;--nc-a:14px;}");
            File.WriteAllText(htmlDiskPath,
                "<!doctype html><html><head><link rel='stylesheet' href='nc.css'><link rel='stylesheet' href='extra.css'></head><body><div id='box'></div></body></html>");
            LiveReloadEditorTestBridge.ProcessPaths(htmlDiskPath, cssDiskPath, extraCssPath);
            yield return PumpFrames(4);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(185f).Within(0.5f));
            Assert.That(doc.Q("box").Layout.height, Is.EqualTo(70f).Within(0.5f));

            // Mutate @property schema via CSS-only path to verify StaleRevision fallback works on non-compiled baseline too.
            File.WriteAllText(cssDiskPath,
                "@property --nc-a { syntax: '<number>'; inherits: false; initial-value: 3; }" +
                "body{margin:0;}#box{width:230px;--nc-a:5;}");
            LiveReloadEditorTestBridge.ProcessPaths(cssDiskPath);
            yield return PumpFrames(4);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.That(doc.Q("box").Layout.width, Is.EqualTo(230f).Within(0.5f));
        }

        [UnityTest]
        public IEnumerator NewlyOpenedDocument_UnwatchedDirectory_PicksUpPriorDiskEditWithoutWatcherEvent()
        {
            const string mount = "/lr-pm-unwatched/";
            var folder = CreateMountedAssetFolder(mount);
            File.WriteAllText(folder + "/shop.html",
                "<!doctype html><html><head><link rel='stylesheet' href='shop.css'></head><body><div id='card'></div></body></html>");
            File.WriteAllText(folder + "/shop.css", "body{margin:0;}#card{width:110px;height:40px;}");
            AssetDatabase.Refresh();

            var compiled = LiveReloadEditorTestBridge.CompileAndSave(
                AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/shop.html"), mount + "shop.html", folder + "/shop.asset");

            // Modify CSS directly on disk without opening the document first or firing ProcessPaths.
            var cssDiskPath = Path.GetFullPath(folder + "/shop.css");
            File.WriteAllText(cssDiskPath, "body{margin:0;}#card{width:260px;height:40px;}");
            yield return null;

            var (_, doc) = CreateSurfaceAndDocument();
            doc.Load(compiled);
            yield return PumpFrames(5);

            Assert.IsFalse(LiveReloadEditorTestBridge.IsErrorOverlayVisible);
            Assert.That(doc.Q("card").Layout.width, Is.EqualTo(260f).Within(0.5f));
        }

        static class LiveReloadEditorTestBridge
        {
            static readonly Assembly EditorAssembly = typeof(EditorApplication).Assembly.GetName().Name != null
                ? Assembly.Load("URUI.Editor")
                : null;

            static Type GetEditorType(string fullName) =>
                EditorAssembly?.GetType(fullName, throwOnError: true);

            public static void RegisterMount(string urlPrefix, string projectRelativeRoot) =>
                GetEditorType("URUI.Editor.LiveReload.LiveReloadMounts")
                    .GetMethod("Register", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { urlPrefix, projectRelativeRoot });

            public static void UnregisterMount(string urlPrefix) =>
                GetEditorType("URUI.Editor.LiveReload.LiveReloadMounts")
                    .GetMethod("Unregister", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .Invoke(null, new object[] { urlPrefix });

            public static CompiledDocumentAsset CompileAndSave(TextAsset source, string sourceUrl, string destination) =>
                (CompiledDocumentAsset)GetEditorType("URUI.Editor.Compilation.CompiledDocumentCompiler")
                    .GetMethod("CompileAndSave", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { source, sourceUrl, destination, null, false });

            public static void ProcessPaths(params string[] fullPaths) =>
                GetEditorType("URUI.Editor.LiveReload.LiveReloadService")
                    .GetMethod("ProcessPathsForTest", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { (IReadOnlyCollection<string>)fullPaths });

            public static void ResetPlayModeState() =>
                GetEditorType("URUI.Editor.LiveReload.LiveReloadService")
                    .GetMethod("ResetPlayModeStateForTest", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, null);

            public static bool IsErrorOverlayVisible =>
                (bool)GetEditorType("URUI.Editor.LiveReload.LiveReloadErrorOverlay")
                    .GetProperty("IsVisible", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
                    .GetValue(null);
        }
    }
}
#endif
