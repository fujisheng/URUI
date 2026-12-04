using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using URUI.Editor.Compilation;
using URUI.Resources;
using Object = UnityEngine.Object;

namespace URUI.Editor.Tests
{
    public sealed class LiveReloadCompilerTests
    {
        [Test]
        public void CompileFromDisk_UsesUpdatedDiskHtmlCssAndTemplate_WhilePreservingBaselineStaticResourceRefs()
        {
            const string folder = "Assets/LiveReloadCompilerTests_Main";
            AssetDatabase.CreateFolder("Assets", "LiveReloadCompilerTests_Main");
            CompiledDocumentAsset transient = null;
            try
            {
                File.WriteAllText(folder + "/page.html",
                    "<!doctype html><html><head><link rel='stylesheet' href='a.css'><link rel='urui-fragment' href='row.html'></head><body><div id='list'></div></body></html>");
                File.WriteAllText(folder + "/a.css", "#list{width:100px;color:#ff0000;}");
                File.WriteAllText(folder + "/row.html", "<div class='row-v1'></div>");
                AssetDatabase.Refresh();

                var source = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/page.html");
                var baseline = CompiledDocumentCompiler.CompileAndSave(source, "/ui/page.html", folder + "/page.asset");
                var oldFingerprint = baseline.Fingerprint;

                // Modify HTML, CSS, and fragment on disk WITHOUT importing into AssetDatabase.
                File.WriteAllText(folder + "/page.html",
                    "<!doctype html><html><head><link rel='stylesheet' href='a.css'><link rel='urui-fragment' href='row.html'></head><body><div id='list' class='updated'></div></body></html>");
                File.WriteAllText(folder + "/a.css", "#list{width:220px;color:#00ff00;}");
                File.WriteAllText(folder + "/row.html", "<div class='row-v2'></div>");

                string ResolveDisk(string url) => url switch
                {
                    "/ui/page.html" => Path.GetFullPath(folder + "/page.html"),
                    "/ui/a.css" => Path.GetFullPath(folder + "/a.css"),
                    "/ui/row.html" => Path.GetFullPath(folder + "/row.html"),
                    _ => null,
                };

                transient = CompiledDocumentCompiler.CompileFromDisk(baseline, ResolveDisk);
                Assert.IsNotNull(transient);
                Assert.AreNotEqual(0, (int)(transient.hideFlags & HideFlags.DontSave));
                Assert.AreNotEqual(oldFingerprint, transient.Fingerprint);
                Assert.AreEqual(oldFingerprint, baseline.Fingerprint);

                var template = transient.GetTemplate("/ui/row.html");
                Assert.IsNotNull(template);
                Assert.AreEqual(1, template.NodeIndex.Query(".row-v2", 0, template.NodeIndex.NodeCount, out _).Count);
                Assert.AreEqual(0, template.NodeIndex.Query(".row-v1", 0, template.NodeIndex.NodeCount, out _).Count);

                var baselineMap = new Dictionary<string, TextAsset>(StringComparer.Ordinal);
                foreach (var dep in baseline.Dependencies)
                {
                    baselineMap[dep.Source] = dep.Asset;
                }
                foreach (var dep in transient.Dependencies)
                {
                    Assert.IsTrue(baselineMap.TryGetValue(dep.Source, out var expectedAsset),
                        $"Unexpected static resource entry: {dep.Source}");
                    Assert.AreSame(expectedAsset, dep.Asset, $"Expected baseline TextAsset preserved for {dep.Source}");
                }
            }
            finally
            {
                if (transient)
                {
                    Object.DestroyImmediate(transient);
                }
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void CompileFromDisk_AddsNewlyReferencedFontOrCss_FromMountResolver()
        {
            const string folder = "Assets/LiveReloadCompilerTests_AddDep";
            AssetDatabase.CreateFolder("Assets", "LiveReloadCompilerTests_AddDep");
            var tempDiskDir = Path.GetFullPath(Path.Combine("Temp", "LiveReloadCompilerTests_" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(tempDiskDir);
            CompiledDocumentAsset transient = null;
            try
            {
                File.WriteAllText(folder + "/page.html",
                    "<!doctype html><html><head><link rel='stylesheet' href='a.css'></head><body><div id='box'>Hi</div></body></html>");
                File.WriteAllText(folder + "/a.css", "#box{width:100px;}");
                AssetDatabase.Refresh();

                var source = AssetDatabase.LoadAssetAtPath<TextAsset>(folder + "/page.html");
                var baseline = CompiledDocumentCompiler.CompileAndSave(source, "/ui/page.html", folder + "/page.asset");

                var fontBytesPath = Path.GetFullPath("Packages/com.fujisheng.urui/Runtime/Resources/URUI/Fonts/LiberationMono-Regular.ttf.bytes");
                var newCssPath = Path.Combine(tempDiskDir, "b.css");
                var newFontPath = Path.Combine(tempDiskDir, "added.ttf");
                File.Copy(fontBytesPath, newFontPath, overwrite: true);
                File.WriteAllText(newCssPath,
                    "@font-face{font-family:LiveAddedFont;src:url('/ui/added.ttf');}#box{font-family:LiveAddedFont;width:180px;}");

                File.WriteAllText(folder + "/page.html",
                    "<!doctype html><html><head><link rel='stylesheet' href='a.css'><link rel='stylesheet' href='b.css'></head><body><div id='box'>Hi</div></body></html>");

                string ResolveDisk(string url) => url switch
                {
                    "/ui/page.html" => Path.GetFullPath(folder + "/page.html"),
                    "/ui/a.css" => Path.GetFullPath(folder + "/a.css"),
                    "/ui/b.css" => newCssPath,
                    "/ui/added.ttf" => newFontPath,
                    _ => null,
                };

                transient = CompiledDocumentCompiler.CompileFromDisk(baseline, ResolveDisk);
                Assert.IsNotNull(transient);
                Assert.AreNotEqual(baseline.Fingerprint, transient.Fingerprint);
                foreach (var dep in transient.Dependencies)
                {
                    Assert.IsNotNull(dep.Asset, $"Dependency TextAsset must not be null for {dep.Source}");
                }
                Assert.IsNotNull(transient.EditorExtraResources);
                Assert.AreEqual(1, transient.EditorExtraResources.Length);
                Assert.AreEqual("/ui/added.ttf", transient.EditorExtraResources[0].Source);
                Assert.Greater(transient.EditorExtraResources[0].Bytes.Length, 1000);
            }
            finally
            {
                if (transient)
                {
                    Object.DestroyImmediate(transient);
                }
                if (Directory.Exists(tempDiskDir))
                {
                    Directory.Delete(tempDiskDir, recursive: true);
                }
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void CompiledAssetPostprocessor_DefersRecompileDuringPlayModeFlag()
        {
            Assert.IsTrue(CompiledAssetPostprocessor.ShouldDefer(isCompiling: false, isUpdating: false, isPlayingOrWillChange: true));
            Assert.IsTrue(CompiledAssetPostprocessor.ShouldDefer(isCompiling: true, isUpdating: false, isPlayingOrWillChange: false));
            Assert.IsTrue(CompiledAssetPostprocessor.ShouldDefer(isCompiling: false, isUpdating: true, isPlayingOrWillChange: false));
            Assert.IsFalse(CompiledAssetPostprocessor.ShouldDefer(isCompiling: false, isUpdating: false, isPlayingOrWillChange: false));
        }
    }
}
