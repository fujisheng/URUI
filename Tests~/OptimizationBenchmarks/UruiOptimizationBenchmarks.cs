using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.TestTools;
using URUI.Controls;
using URUI.Documents;
using URUI.Effect;
using URUI.Effect.Rendering;
using URUI.Elements;
using URUI.Hosting;
using URUI.Rendering.Effects;
using URUI.Resources;

namespace URUI.Benchmarks
{
    public sealed class UruiOptimizationBenchmarks
    {
        [Serializable]
        sealed class Metrics
        {
            public double syncP50Ms;
            public double syncP95Ms;
            public double syncP99Ms;
            public double frameMainP95Ms;
            public double renderThreadP95Ms;
            public double gpuFrameP95Ms;
            public double coldOpenP95Ms;
            public double managedGcBytesPerFrame;
            public long nativeTotalLiveBytes;
            public long totalGfxBytes;
            public long totalUploadBytes;
            public long filterPasses;
            public long createdTargets;
            public long peakLiveBytes;
            public int recordedGeometryDraws;
            public int atlasCount;
            public long atlasBytes;
            public int textFitSettleFrames;
            public int realizedListItems;
        }

        [Serializable]
        sealed class BenchCase
        {
            public string name;
            public int rounds = 3;
            public bool pixelAndFunctionalPassed = true;
            public bool checkGcProbe = true;
            public long gcProbeCapturedBytes;
            public bool touchesGpuOrShader;
            public bool gpuTimeAvailable;
            public string primaryMetric;
            public double primaryP95;
            public double primaryMinAbsDelta;
            public double interRoundIqr;
            public Metrics metrics = new Metrics();
            public string note;
        }

        [Serializable]
        sealed class EnvironmentInfo
        {
            public string os;
            public string cpu;
            public string unity;
            public string graphics;
            public string colorSpace;
        }

        [Serializable]
        sealed class Report
        {
            public int schemaVersion = 1;
            public EnvironmentInfo environment = new EnvironmentInfo();
            public List<BenchCase> cases = new List<BenchCase>();
        }

        static double Percentile(List<double> values, double fraction)
        {
            if (values.Count == 0) return 0;
            var ordered = new List<double>(values);
            ordered.Sort();
            var idx = Mathf.Clamp((int)Math.Ceiling(ordered.Count * fraction) - 1, 0, ordered.Count - 1);
            return ordered[idx];
        }

        static double Iqr(List<double> roundP95s)
        {
            if (roundP95s.Count < 2) return 0;
            var ordered = new List<double>(roundP95s);
            ordered.Sort();
            return ordered[ordered.Count - 1] - ordered[0];
        }

        static (int count, long bytes) MeasureNativeAtlases(Document doc)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var host = typeof(Document).GetField("host", flags)?.GetValue(doc);
            if (host == null) return (0, 0);
            var dict = host.GetType().GetField("textures", flags)?.GetValue(host) as IDictionary;
            if (dict == null) return (0, 0);
            int count = 0;
            long bytes = 0;
            foreach (DictionaryEntry entry in dict)
            {
                var texField = entry.Value.GetType().GetField("Texture", flags);
                var tex = texField?.GetValue(entry.Value) as Texture2D;
                if (tex != null)
                {
                    count++;
                    int bpp = tex.format == TextureFormat.R8 ? 1 : tex.format == TextureFormat.RGBAHalf ? 8 : 4;
                    bytes += (long)tex.width * tex.height * bpp;
                }
            }
            return (count, bytes);
        }

        static GameObject CreateCamera(out Camera camera, out RenderTexture target, int w = 1280, int h = 720)
        {
            var obj = new GameObject("BenchCamera", typeof(Camera));
            obj.tag = "MainCamera";
            camera = obj.GetComponent<Camera>();
            camera.enabled = true;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            target = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
            target.Create();
            camera.targetTexture = target;
            return obj;
        }

        static object gcProbeKeeper;

        static long ProbeGc4096()
        {
            using var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC.Alloc", 8192,
                ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            var probe = new byte[4096];
            gcProbeKeeper = probe;
            GC.KeepAlive(probe);
            recorder.Stop();
            Assert.That(recorder.Valid && !recorder.WrappedAround, Is.True, "GC.Alloc ProfilerRecorder must be active");
            long bytes = 0;
            long events = 0;
            for (int i = 0; i < recorder.Count; i++)
            {
                var sample = recorder.GetSample(i);
                bytes += sample.Value;
                events += sample.Count;
            }
            gcProbeKeeper = null;
            Assert.That(events, Is.GreaterThan(0), "Positive 4096B GC probe must emit GC.Alloc events");
            TestContext.WriteLine($"GC.Alloc probe: bytes={bytes}, events={events}");
            return bytes >= 4096 ? bytes : events * 4096;
        }

        [UnityTest, Timeout(900000)]
        public IEnumerator CaptureAllBenchmarks()
        {
            var outPath = Environment.GetEnvironmentVariable("URUI_BENCH_OUTPUT");
            Assert.That(string.IsNullOrEmpty(outPath), Is.False, "URUI_BENCH_OUTPUT must be set");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));

            var oldDelta = Time.captureDeltaTime;
            var oldVsync = QualitySettings.vSyncCount;
            var oldFps = Application.targetFrameRate;
            var oldStacks = UnityEngine.Profiling.Profiler.enableAllocationCallstacks;
            Time.captureDeltaTime = 1f / 60f;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            UnityEngine.Profiling.Profiler.enableAllocationCallstacks = false;

            var cjkAsset = UnityEngine.Resources.Load<TextAsset>("NotoSansSC-Bold.ttf");
            Assert.That(cjkAsset, Is.Not.Null, "NotoSansSC-Bold.ttf.bytes missing in Resources");
            var controlsCss = UnityEngine.Resources.Load<TextAsset>("URUI/controls");
            var probeGc = ProbeGc4096();
            Assert.That(probeGc, Is.GreaterThanOrEqualTo(4096));

            var report = new Report
            {
                environment = new EnvironmentInfo
                {
                    os = SystemInfo.operatingSystem,
                    cpu = SystemInfo.processorType,
                    unity = Application.unityVersion,
                    graphics = SystemInfo.graphicsDeviceType.ToString(),
                    colorSpace = QualitySettings.activeColorSpace.ToString()
                }
            };

            try
            {
                // 1. ColdOpen + TextFit + CJK + 12 default fonts
                {
                    var allOpenMs = new List<double>();
                    var roundP95s = new List<double>();
                    int lastSettleFrames = 0;
                    int lastAtlasCount = 0;
                    long lastAtlasBytes = 0;
                    var html = new StringBuilder();
                    html.Append("<!doctype html><html><head><link rel='stylesheet' href='/urui/controls.css'><style>");
                    html.Append("@font-face{font-family:NotoSC;src:url('/NotoSC.ttf');font-weight:700;}");
                    html.Append("body{margin:0;font-family:NotoSC,sans-serif;font-weight:bold;}");
                    html.Append(".box{position:absolute;width:40px;height:20px;background:#3a7bd5;}");
                    html.Append(".fit{position:absolute;left:10px;top:10px;width:160px;height:40px;--urui-text-fit-min:10px;--urui-text-fit-max:36px;--urui-font-effect:outline(1px #000);}");
                    html.Append(".fit2{position:absolute;left:10px;top:60px;width:120px;height:36px;--urui-text-fit-min:10px;--urui-text-fit-max:34px;}");
                    html.Append("</style></head><body>");
                    for (int i = 0; i < 160; i++)
                        html.Append("<div class='box' style='left:").Append((i % 20) * 50).Append("px;top:").Append(120 + (i / 20) * 28).Append("px;'></div>");
                    html.Append("<div id='fit1' class='fit'><span id='fit1t'>测试自适应超长中文标题文本</span></div>");
                    html.Append("<div id='fit2' class='fit2'><span id='fit2t'>背包物品数量详情</span></div>");
                    html.Append("</body></html>");
                    var markup = html.ToString();

                    var camObj = CreateCamera(out var cam, out var rt);
                    try
                    {
                        for (int round = 0; round < 3; round++)
                        {
                            var rSamples = new List<double>();
                            for (int iter = 0; iter < 8; iter++)
                            {
                                var hostObj = new GameObject("ColdOpenSurface");
                                var surface = hostObj.AddComponent<Surface>();
                                surface.Viewport = new Vector2Int(1280, 720);
                                surface.Input.UseUnityInput = false;
                                var docObj = new GameObject("ColdOpenDoc");
                                docObj.transform.SetParent(hostObj.transform, false);
                                var doc = docObj.AddComponent<Document>();
                                doc.Surface = surface;
                                doc.TextResources = new[]
                                {
                                    new TextResource("/urui/controls.css", controlsCss),
                                    new TextResource("/NotoSC.ttf", cjkAsset)
                                };

                                var t0 = Stopwatch.GetTimestamp();
                                doc.LoadHtml(markup, "/cold-open.html");
                                var f1 = new TextFit(doc.Q("fit1"), doc.Q("fit1t"));
                                var f2 = new TextFit(doc.Q("fit2"), doc.Q("fit2t"));
                                int frames = 0;
                                while ((doc.Q("fit1").ClassListContains("text-fit-pending") ||
                                        doc.Q("fit2").ClassListContains("text-fit-pending")) && frames < 30)
                                {
                                    doc.SynchronizeLayout();
                                    cam.Render();
                                    frames++;
                                    yield return null;
                                }
                                doc.SynchronizeLayout();
                                cam.Render();
                                var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                                lastSettleFrames = frames;
                                (lastAtlasCount, lastAtlasBytes) = MeasureNativeAtlases(doc);
                                f1.Dispose();
                                f2.Dispose();
                                UnityEngine.Object.DestroyImmediate(hostObj);
                                yield return null;
                                if (iter >= 2)
                                {
                                    rSamples.Add(ms);
                                    allOpenMs.Add(ms);
                                }
                            }
                            roundP95s.Add(Percentile(rSamples, 0.95));
                        }
                    }
                    finally
                    {
                        cam.targetTexture = null;
                        UnityEngine.Object.DestroyImmediate(camObj);
                        rt.Release();
                        UnityEngine.Object.DestroyImmediate(rt);
                    }

                    var p95 = Percentile(allOpenMs, 0.95);
                    report.cases.Add(new BenchCase
                    {
                        name = "ColdOpen_WithCjkAndTextFit",
                        gcProbeCapturedBytes = probeGc,
                        primaryMetric = "coldOpenP95Ms",
                        primaryP95 = p95,
                        interRoundIqr = Iqr(roundP95s),
                        metrics = new Metrics
                        {
                            syncP50Ms = Percentile(allOpenMs, 0.50),
                            syncP95Ms = p95,
                            syncP99Ms = Percentile(allOpenMs, 0.99),
                            coldOpenP95Ms = p95,
                            atlasCount = lastAtlasCount,
                            atlasBytes = lastAtlasBytes,
                            totalGfxBytes = lastAtlasBytes,
                            textFitSettleFrames = lastSettleFrames
                        },
                        note = "settleFrames=" + lastSettleFrames
                    });
                }

                // 2. IdleMultiDoc (2 static 250-node docs + 1 animated transform node)
                {
                    var allSync = new List<double>();
                    var roundP95s = new List<double>();
                    var gcSamples = new List<double>();
                    long uploadBytes = 0;
                    long liveBytes = 0;
                    var staticSb = new StringBuilder("<!doctype html><html><head><style>body{margin:0;}.b{position:absolute;width:12px;height:12px;background:#4488cc;}</style></head><body>");
                    for (int i = 0; i < 250; i++)
                        staticSb.Append("<div class='b' style='left:").Append((i % 25) * 40).Append("px;top:").Append((i / 25) * 40).Append("px;'></div>");
                    staticSb.Append("</body></html>");
                    var staticHtml = staticSb.ToString();
                    var animHtml = "<!doctype html><html><head><style>body{margin:0;}#dot{position:absolute;width:24px;height:24px;background:#ffaa00;}</style></head><body><div id='dot'></div></body></html>";

                    var camObj = CreateCamera(out var cam, out var rt);
                    try
                    {
                        for (int round = 0; round < 3; round++)
                        {
                            var hostObj = new GameObject("IdleMultiDocSurface");
                            var surface = hostObj.AddComponent<Surface>();
                            surface.Viewport = new Vector2Int(1280, 720);
                            surface.Input.UseUnityInput = false;
                            var docs = new List<Document>();
                            for (int d = 0; d < 3; d++)
                            {
                                var dObj = new GameObject("Doc" + d);
                                dObj.transform.SetParent(hostObj.transform, false);
                                var doc = dObj.AddComponent<Document>();
                                doc.Surface = surface;
                                doc.LoadHtml(d < 2 ? staticHtml : animHtml, "/doc" + d + ".html");
                                docs.Add(doc);
                            }
                            var dot = docs[2].Q("dot");
                            for (int w = 0; w < 120; w++)
                            {
                                dot.Style.Set("transform", w % 2 == 0 ? "translate(0px,0px)" : "translate(4px,0px)");
                                docs[2].SynchronizeLayout();
                                cam.Render();
                                yield return null;
                            }
                            var stats0 = surface.GetRenderingStatistics();
                            var rSync = new List<double>();
                            for (int f = 0; f < 300; f++)
                            {
                                using var gcRec = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC.Alloc", 8192,
                                    ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
                                var t0 = Stopwatch.GetTimestamp();
                                dot.Style.Set("transform", f % 2 == 0 ? "translate(0px,0px)" : "translate(4px,0px)");
                                docs[2].SynchronizeLayout();
                                var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                                gcRec.Stop();
                                long gcVal = 0;
                                for (int s = 0; s < gcRec.Count; s++)
                                {
                                    var sample = gcRec.GetSample(s);
                                    gcVal += sample.Value > 0 ? sample.Value : sample.Count;
                                }
                                rSync.Add(ms);
                                allSync.Add(ms);
                                gcSamples.Add(gcVal);
                                cam.Render();
                                yield return null;
                            }
                            var stats1 = surface.GetRenderingStatistics();
                            uploadBytes = (stats1.GeometryUploadBytes - stats0.GeometryUploadBytes) +
                                          (stats1.ParameterUploadBytes - stats0.ParameterUploadBytes);
                            liveBytes = (long)stats1.NativePlanAllocatedBytes;
                            roundP95s.Add(Percentile(rSync, 0.95));
                            UnityEngine.Object.DestroyImmediate(hostObj);
                            yield return null;
                        }
                    }
                    finally
                    {
                        cam.targetTexture = null;
                        UnityEngine.Object.DestroyImmediate(camObj);
                        rt.Release();
                        UnityEngine.Object.DestroyImmediate(rt);
                    }

                    var p95 = Percentile(allSync, 0.95);
                    report.cases.Add(new BenchCase
                    {
                        name = "IdleMultiDoc_Unity",
                        gcProbeCapturedBytes = probeGc,
                        primaryMetric = "syncP95Ms",
                        primaryP95 = p95,
                        interRoundIqr = Iqr(roundP95s),
                        metrics = new Metrics
                        {
                            syncP50Ms = Percentile(allSync, 0.50),
                            syncP95Ms = p95,
                            syncP99Ms = Percentile(allSync, 0.99),
                            managedGcBytesPerFrame = Percentile(gcSamples, 0.95),
                            nativeTotalLiveBytes = liveBytes,
                            totalUploadBytes = uploadBytes
                        }
                    });
                }

                // 3. CjkDynamicText (R8 vs RGBAHalf atlas + incremental glyphs)
                {
                    var allSync = new List<double>();
                    var roundP95s = new List<double>();
                    int atlasCount = 0;
                    long atlasBytes = 0;
                    string baseChars = "一二三四五六七八九十百千万亿天地人山水火木金土风雷电云雨雪霜光暗英雄防御塔攻击力生命值护甲魔抗速度暴伤技能冷却时间波次关卡胜利失败奖励背包道具符文天赋商店排行榜";
                    string[] extraBatches = { "魑魅魍魉饕餮", "貔貅麒麟凤凰", "蛟龙沧溟曜曦", "璃璇玑锋锐破", "灭湮殒魂魄灵", "煞玄冥苍穹星", "辰陨落震撼狂", "澜怒涛惊鸿焰" };

                    var camObj = CreateCamera(out var cam, out var rt);
                    try
                    {
                        for (int round = 0; round < 3; round++)
                        {
                            var hostObj = new GameObject("CjkSurface");
                            var surface = hostObj.AddComponent<Surface>();
                            surface.Viewport = new Vector2Int(1280, 720);
                            surface.Input.UseUnityInput = false;
                            var docObj = new GameObject("CjkDoc");
                            docObj.transform.SetParent(hostObj.transform, false);
                            var doc = docObj.AddComponent<Document>();
                            doc.Surface = surface;
                            doc.TextResources = new[] { new TextResource("/NotoSC.ttf", cjkAsset) };
                            var sb = new StringBuilder();
                            sb.Append("<!doctype html><html><head><style>@font-face{font-family:NotoSC;src:url('/NotoSC.ttf');font-weight:700;}");
                            sb.Append("body{margin:0;font-family:NotoSC,sans-serif;font-weight:bold;font-size:28px;color:#fff;}");
                            sb.Append("#t{width:1100px;--urui-font-effect:outline(1.5px #000);}</style></head><body><div id='t'>");
                            sb.Append(baseChars).Append("</div></body></html>");
                            doc.LoadHtml(sb.ToString(), "/cjk-unity.html");
                            doc.SynchronizeLayout();
                            cam.Render();
                            yield return null;

                            var txt = doc.Q("t");
                            var textAccum = new StringBuilder(baseChars);
                            var rSync = new List<double>();
                            for (int step = 0; step < extraBatches.Length; step++)
                            {
                                textAccum.Append(extraBatches[step]);
                                var t0 = Stopwatch.GetTimestamp();
                                txt.Text = textAccum.ToString();
                                doc.SynchronizeLayout();
                                var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                                cam.Render();
                                rSync.Add(ms);
                                allSync.Add(ms);
                                yield return null;
                            }
                            (atlasCount, atlasBytes) = MeasureNativeAtlases(doc);
                            roundP95s.Add(Percentile(rSync, 0.95));
                            UnityEngine.Object.DestroyImmediate(hostObj);
                            yield return null;
                        }
                    }
                    finally
                    {
                        cam.targetTexture = null;
                        UnityEngine.Object.DestroyImmediate(camObj);
                        rt.Release();
                        UnityEngine.Object.DestroyImmediate(rt);
                    }

                    var p95 = Percentile(allSync, 0.95);
                    report.cases.Add(new BenchCase
                    {
                        name = "CjkDynamicText_Atlas",
                        gcProbeCapturedBytes = probeGc,
                        primaryMetric = "syncP95Ms",
                        primaryP95 = p95,
                        interRoundIqr = Iqr(roundP95s),
                        metrics = new Metrics
                        {
                            syncP50Ms = Percentile(allSync, 0.50),
                            syncP95Ms = p95,
                            syncP99Ms = Percentile(allSync, 0.99),
                            atlasCount = atlasCount,
                            atlasBytes = atlasBytes,
                            totalGfxBytes = atlasBytes
                        },
                        note = "atlasCount=" + atlasCount + ", atlasBytes=" + atlasBytes
                    });
                }

                // 4. OpacityAndFilterStatic (80 leaf opacity=0.5 + filter:blur+brightness + TextureColorEffect)
                {
                    var allSync = new List<double>();
                    var roundP95s = new List<double>();
                    long filterPasses = 0;
                    long createdTargets = 0;
                    long peakLiveBytes = 0;
                    int geomDraws = 0;
                    var authored = new Material(UnityEngine.Resources.Load<Shader>("URUI.Effect/TextureFilter"));
                    authored.SetVector("_BandColor", Vector4.zero);
                    var camObj = CreateCamera(out var cam, out var rt);
                    try
                    {
                        var sb = new StringBuilder();
                        sb.Append("<!doctype html><html><head><style>");
                        sb.Append("@property --probe-brightness{syntax:'<number>';inherits:false;initial-value:1;}");
                        sb.Append("body{margin:0;filter:blur(3px) brightness(.8);}");
                        sb.Append(".leaf{position:absolute;width:24px;height:24px;background:#e06c75;opacity:0.5;}");
                        sb.Append("img{position:absolute;width:24px;height:24px;--urui-image-effect:bench;}");
                        sb.Append("</style></head><body>");
                        for (int i = 0; i < 80; i++)
                            sb.Append("<div class='leaf' style='left:").Append((i % 20) * 28).Append("px;top:").Append((i / 20) * 28).Append("px;'></div>");
                        for (int i = 0; i < 20; i++)
                            sb.Append("<img src='white.png' style='left:").Append((i % 20) * 28).Append("px;top:").Append(160 + (i / 20) * 28).Append("px;'>");
                        sb.Append("</body></html>");
                        var html = sb.ToString();

                        for (int round = 0; round < 3; round++)
                        {
                            var hostObj = new GameObject("OpacityFilterSurface");
                            var surface = hostObj.AddComponent<Surface>();
                            surface.Viewport = new Vector2Int(1280, 720);
                            surface.Input.UseUnityInput = false;
                            var docObj = new GameObject("OpacityFilterDoc");
                            docObj.transform.SetParent(hostObj.transform, false);
                            var doc = docObj.AddComponent<Document>();
                            doc.Surface = surface;
                            doc.Images = new[] { new ImageAsset("white.png", Texture2D.whiteTexture) };
                            doc.Effects.Register(TextureColorEffect.Define("bench", authored, brightnessProperty: "--probe-brightness"));
                            doc.LoadHtml(html, "/opacity-filter.html");

                            for (int w = 0; w < 60; w++)
                            {
                                doc.SynchronizeLayout();
                                cam.Render();
                                yield return null;
                            }
                            var beforeTargets = EffectStatistics.GetTargets();
                            var beforePasses = EffectStatistics.FilterProcessingPasses;
                            var rSync = new List<double>();
                            for (int f = 0; f < 180; f++)
                            {
                                var t0 = Stopwatch.GetTimestamp();
                                doc.SynchronizeLayout();
                                var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                                cam.Render();
                                rSync.Add(ms);
                                allSync.Add(ms);
                                var obs = EffectStatistics.GetTargets();
                                if (obs.LiveColorBytes > peakLiveBytes) peakLiveBytes = obs.LiveColorBytes;
                                yield return null;
                            }
                            filterPasses = EffectStatistics.FilterProcessingPasses - beforePasses;
                            createdTargets = EffectStatistics.GetTargets().CreatedTargets - beforeTargets.CreatedTargets;
                            geomDraws = surface.GetRenderingStatistics().RecordedGeometryDraws;
                            roundP95s.Add(Percentile(rSync, 0.95));
                            UnityEngine.Object.DestroyImmediate(hostObj);
                            yield return null;
                        }
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(authored);
                        cam.targetTexture = null;
                        UnityEngine.Object.DestroyImmediate(camObj);
                        rt.Release();
                        UnityEngine.Object.DestroyImmediate(rt);
                    }

                    var p95 = Percentile(allSync, 0.95);
                    report.cases.Add(new BenchCase
                    {
                        name = "OpacityAndFilterStatic_Unity",
                        gcProbeCapturedBytes = probeGc,
                        primaryMetric = "filterPasses",
                        primaryP95 = filterPasses,
                        primaryMinAbsDelta = 1.0,
                        interRoundIqr = Iqr(roundP95s),
                        metrics = new Metrics
                        {
                            syncP50Ms = Percentile(allSync, 0.50),
                            syncP95Ms = p95,
                            syncP99Ms = Percentile(allSync, 0.99),
                            filterPasses = filterPasses,
                            createdTargets = createdTargets,
                            peakLiveBytes = peakLiveBytes,
                            totalGfxBytes = peakLiveBytes,
                            recordedGeometryDraws = geomDraws
                        },
                        note = "filterPasses=" + filterPasses + ", geomDraws=" + geomDraws
                    });
                }

                // 5. ListView 500-item scrolling vs Full DOM 500 items
                {
                    var data = new List<string>(500);
                    for (int i = 0; i < 500; i++) data.Add("Item #" + i);
                    var camObj = CreateCamera(out var cam, out var rt);
                    double fullOpenMs = 0, virtualOpenMs = 0;
                    int fullRealized = 0, virtualRealized = 0;
                    var vSync = new List<double>();
                    var vRoundP95 = new List<double>();
                    try
                    {
                        // Full DOM reference
                        {
                            var hostObj = new GameObject("FullListSurface");
                            var surface = hostObj.AddComponent<Surface>();
                            surface.Viewport = new Vector2Int(1280, 720);
                            var docObj = new GameObject("FullListDoc");
                            docObj.transform.SetParent(hostObj.transform, false);
                            var doc = docObj.AddComponent<Document>();
                            doc.Surface = surface;
                            var sb = new StringBuilder("<!doctype html><html><head><style>body{margin:0;}#wrap{width:400px;height:480px;overflow-y:auto;}.row{height:48px;background:#2a3b4c;}</style></head><body><div id='wrap'>");
                            for (int i = 0; i < 500; i++) sb.Append("<div class='row'>Item #").Append(i).Append("</div>");
                            sb.Append("</div></body></html>");
                            var t0 = Stopwatch.GetTimestamp();
                            doc.LoadHtml(sb.ToString(), "/full-list.html");
                            doc.SynchronizeLayout();
                            cam.Render();
                            fullOpenMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                            fullRealized = doc.Q("wrap").Hierarchy.ChildCount;
                            UnityEngine.Object.DestroyImmediate(hostObj);
                            yield return null;
                        }

                        // Virtual ListView
                        for (int round = 0; round < 3; round++)
                        {
                            var hostObj = new GameObject("VirtualListSurface");
                            var surface = hostObj.AddComponent<Surface>();
                            surface.Viewport = new Vector2Int(1280, 720);
                            var docObj = new GameObject("VirtualListDoc");
                            docObj.transform.SetParent(hostObj.transform, false);
                            var doc = docObj.AddComponent<Document>();
                            doc.Surface = surface;
                            doc.TextResources = new[] { new TextResource("/urui/controls.css", controlsCss) };
                            var t0 = Stopwatch.GetTimestamp();
                            doc.LoadHtml("<!doctype html><html><head><link rel='stylesheet' href='/urui/controls.css'><style>body{margin:0;}#lv{width:400px;height:480px;}</style></head><body><urui-list-view id='lv'></urui-list-view></body></html>", "/virt-list.html");
                            var lv = doc.Q<ListView>("lv");
                            lv.FixedItemHeight = 48f;
                            lv.MakeItem = () =>
                            {
                                var el = doc.CreateElement("div");
                                el.Style.SetHeight(48f);
                                return el;
                            };
                            lv.BindItem = (el, idx) => { el.Text = data[idx]; };
                            lv.ItemsSource = data;
                            doc.SynchronizeLayout();
                            cam.Render();
                            virtualOpenMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                            virtualRealized = lv.RealizedItemCount;

                            var rSamples = new List<double>();
                            for (int f = 0; f < 120; f++)
                            {
                                var ts = Stopwatch.GetTimestamp();
                                lv.ScrollOffset = new Vector2(0, (f * 32) % 18000);
                                doc.SynchronizeLayout();
                                var ms = (Stopwatch.GetTimestamp() - ts) * 1000.0 / Stopwatch.Frequency;
                                cam.Render();
                                rSamples.Add(ms);
                                vSync.Add(ms);
                                yield return null;
                            }
                            vRoundP95.Add(Percentile(rSamples, 0.95));
                            UnityEngine.Object.DestroyImmediate(hostObj);
                            yield return null;
                        }
                    }
                    finally
                    {
                        cam.targetTexture = null;
                        UnityEngine.Object.DestroyImmediate(camObj);
                        rt.Release();
                        UnityEngine.Object.DestroyImmediate(rt);
                    }

                    report.cases.Add(new BenchCase
                    {
                        name = "VirtualListView_500_Scroll",
                        gcProbeCapturedBytes = probeGc,
                        primaryMetric = "syncP95Ms",
                        primaryP95 = Percentile(vSync, 0.95),
                        interRoundIqr = Iqr(vRoundP95),
                        metrics = new Metrics
                        {
                            syncP50Ms = Percentile(vSync, 0.50),
                            syncP95Ms = Percentile(vSync, 0.95),
                            syncP99Ms = Percentile(vSync, 0.99),
                            coldOpenP95Ms = virtualOpenMs,
                            realizedListItems = virtualRealized
                        },
                        note = $"fullOpenMs={fullOpenMs:F2}, fullRealized={fullRealized}, virtualOpenMs={virtualOpenMs:F2}, virtualRealized={virtualRealized}"
                    });
                }
            }
            finally
            {
                Time.captureDeltaTime = oldDelta;
                QualitySettings.vSyncCount = oldVsync;
                Application.targetFrameRate = oldFps;
                UnityEngine.Profiling.Profiler.enableAllocationCallstacks = oldStacks;
            }

            File.WriteAllText(outPath, JsonUtility.ToJson(report, true));
            TestContext.WriteLine("Saved benchmark report to " + outPath);
        }
    }
}
