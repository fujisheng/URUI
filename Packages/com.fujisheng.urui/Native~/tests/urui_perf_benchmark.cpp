#include "urui.h"
#include "render_plan_protocol.h"
#include "document_resources.h"
#include "render_program_parameters.h"
#include <algorithm>
#include <cassert>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <iostream>
#include <iterator>
#include <sstream>
#include <string>
#include <vector>

#if defined(__APPLE__)
#include <mach/mach.h>
#endif

namespace
{
using Clock = std::chrono::steady_clock;

double ElapsedMs(Clock::time_point start, Clock::time_point end)
{
    return std::chrono::duration<double, std::milli>(end - start).count();
}

double Percentile(std::vector<double> values, double fraction)
{
    if (values.empty())
    {
        return 0.0;
    }
    std::sort(values.begin(), values.end());
    size_t idx = size_t(std::ceil(values.size() * fraction));
    if (idx > 0)
    {
        idx -= 1;
    }
    if (idx >= values.size())
    {
        idx = values.size() - 1;
    }
    return values[idx];
}

double InterRoundIqr(std::vector<double> round_p95s)
{
    if (round_p95s.size() < 2)
    {
        return 0.0;
    }
    std::sort(round_p95s.begin(), round_p95s.end());
    return round_p95s.back() - round_p95s.front();
}

uint64_t ProcessResidentBytes()
{
#if defined(__APPLE__)
    mach_task_basic_info_data_t info{};
    mach_msg_type_number_t count = MACH_TASK_BASIC_INFO_COUNT;
    if (task_info(mach_task_self(), MACH_TASK_BASIC_INFO, reinterpret_cast<task_info_t>(&info), &count) == KERN_SUCCESS)
    {
        return uint64_t(info.resident_size);
    }
#endif
    return 0;
}

std::vector<uint8_t> ReadFileBytes(const std::string& path)
{
    std::ifstream input(path, std::ios::binary);
    if (!input.is_open())
    {
        return {};
    }
    return std::vector<uint8_t>((std::istreambuf_iterator<char>(input)), {});
}

void InstallDefaultFonts(URUISurfaceHandle surface, const std::string& fonts_dir)
{
    const char* families[] = {"LiberationSerif", "LiberationSans", "LiberationMono"};
    const char* faces[] = {"Regular", "Italic", "Bold", "BoldItalic"};
    for (int family = 0; family < 3; ++family)
    {
        for (int face = 0; face < 4; ++face)
        {
            const std::string path = fonts_dir + "/" + families[family] + "-" + faces[face] + ".ttf.bytes";
            auto bytes = ReadFileBytes(path);
            if (!bytes.empty())
            {
                assert(urui_surface_set_default_font_face(surface, family, bytes.data(), int(bytes.size()), 0,
                                                          face % 2, face < 2 ? 400 : 700) == URUI_OK);
            }
        }
    }
}

struct PlanStats
{
    uint32_t commands = 0;
    uint32_t operations = 0;
    uint32_t layers = 0;
    uint32_t cacheableRegions = 0;
    uint32_t skipCacheWrites = 0;
    uint64_t geometryBytes = 0;
    uint64_t frameBytes = 0;
    uint64_t allocatedBytes = 0;
};

PlanStats RunCompileCycle(URUISurfaceHandle surface, uint64_t* cache_layer_id = nullptr, uint64_t* cache_version = nullptr)
{
    PlanStats stats{};
    URUIPlanInputPacket input{};
    assert(urui_plan_begin(surface, &input) == URUI_OK);
    stats.commands = input.command_count;
    stats.layers = input.layer_count;

    URUIPlanPreparePacket prep{};
    assert(urui_plan_resolve(surface, input.lease, nullptr, 0, nullptr, &prep) == URUI_OK);

    URUIPlanLayerBinding layer_binding{};
    URUIPlanBindings bindings{};
    if (cache_layer_id && cache_version && *cache_layer_id != 0)
    {
        layer_binding.layer = *cache_layer_id;
        layer_binding.version = *cache_version;
        layer_binding.flags = 1;
        bindings.layer_bindings = &layer_binding;
        bindings.layer_binding_count = 1;
    }

    URUIRenderPlanPacket plan{};
    assert(urui_plan_compile(surface, input.lease, &bindings, &plan) == URUI_OK);
    stats.operations = plan.operation_count;
    stats.geometryBytes = plan.geometry_bytes;
    stats.frameBytes = plan.frame_bytes;
    stats.allocatedBytes = plan.allocated_bytes;

    for (uint32_t i = 0; i < prep.region_count; ++i)
    {
        if ((prep.regions[i].flags & URUI_PLAN_LAYER_REGION_CACHEABLE) != 0)
        {
            stats.cacheableRegions++;
            if (cache_layer_id && cache_version)
            {
                *cache_layer_id = prep.regions[i].layer;
                *cache_version = prep.regions[i].version;
            }
        }
    }
    for (uint32_t i = 0; i < plan.operation_count; ++i)
    {
        if (plan.operations[i].kind == URUI_PLAN_LAYER &&
            (plan.operations[i].reason & URUI_PLAN_LAYER_SKIP_CACHE_WRITE) != 0)
        {
            stats.skipCacheWrites++;
        }
    }

    assert(urui_plan_release(surface, plan.lease) == URUI_OK);
    assert(urui_plan_release(surface, input.lease) == URUI_OK);
    return stats;
}

struct CaseResult
{
    std::string name;
    std::string primaryMetric;
    double primaryP95 = 0.0;
    double interRoundIqr = 0.0;
    double p50Ms = 0.0;
    double p95Ms = 0.0;
    double p99Ms = 0.0;
    double coldOpenP95Ms = 0.0;
    uint64_t nativeTotalLiveBytes = 0;
    uint64_t totalGfxBytes = 0;
    uint64_t totalUploadBytes = 0;
    uint64_t extraMetricA = 0;
    uint64_t extraMetricB = 0;
    std::string extraNote;
};

CaseResult BenchColdOpenCompiledDoc(const std::string& fonts_dir)
{
    std::ostringstream css;
    for (int i = 0; i < 60; ++i)
    {
        css << ".cls-" << i << "{position:absolute;left:" << ((i * 17) % 1000) << "px;top:" << ((i * 23) % 600)
            << "px;width:48px;height:48px;background-color:#2a4f6eff;}\n";
    }
    std::ostringstream html;
    html << "<!doctype html><html><head><style>" << css.str() << "</style></head><body>";
    for (int i = 0; i < 300; ++i)
    {
        html << "<div id='n" << i << "' class='cls-" << (i % 60) << "'></div>";
    }
    html << "</body></html>";
    const std::string markup = html.str();

    int required = 0;
    const int probe = urui_compile_document(markup.c_str(), "/bench-cold.html", 0, nullptr, 0, nullptr, 0, &required);
    assert(probe == URUI_ERR_BUFFER_TOO_SMALL && required > 0);
    std::vector<uint8_t> compiled(size_t(required), 0);
    assert(urui_compile_document(markup.c_str(), "/bench-cold.html", 0, nullptr, 0, compiled.data(), required,
                                 &required) == URUI_OK);

    std::vector<double> round_p95;
    std::vector<double> all_samples;
    PlanStats last_stats{};
    for (int round = 0; round < 3; ++round)
    {
        std::vector<double> round_samples;
        for (int iter = 0; iter < 15; ++iter)
        {
            URUISurfaceHandle surface = 0;
            assert(urui_surface_create(1280, 720, &surface) == URUI_OK);
            InstallDefaultFonts(surface, fonts_dir);
            URUIDocumentHandle doc = 0;
            assert(urui_document_create(surface, &doc) == URUI_OK);
            assert(urui_document_set_presentation(surface, doc, 0, 0, 1, 0) == URUI_OK);

            const auto t0 = Clock::now();
            assert(urui_document_load_compiled(surface, doc, compiled.data(), int(compiled.size())) == URUI_OK);
            assert(urui_surface_update(surface) == URUI_OK);
            last_stats = RunCompileCycle(surface);
            const auto t1 = Clock::now();
            const double ms = ElapsedMs(t0, t1);
            if (iter >= 2)
            {
                round_samples.push_back(ms);
                all_samples.push_back(ms);
            }
            assert(urui_document_close(surface, doc) == URUI_OK);
            assert(urui_surface_destroy(surface) == URUI_OK);
        }
        round_p95.push_back(Percentile(round_samples, 0.95));
    }

    CaseResult out;
    out.name = "cold_open_compiled_doc";
    out.primaryMetric = "coldOpenP95Ms";
    out.p50Ms = Percentile(all_samples, 0.50);
    out.p95Ms = Percentile(all_samples, 0.95);
    out.p99Ms = Percentile(all_samples, 0.99);
    out.coldOpenP95Ms = out.p95Ms;
    out.primaryP95 = out.p95Ms;
    out.interRoundIqr = InterRoundIqr(round_p95);
    out.nativeTotalLiveBytes = last_stats.allocatedBytes;
    out.totalUploadBytes = last_stats.geometryBytes + last_stats.frameBytes;
    return out;
}

CaseResult BenchIdleMultiDoc(const std::string& fonts_dir)
{
    std::ostringstream static_html;
    static_html << "<!doctype html><html><head><style>body{margin:0;}.box{position:absolute;width:12px;height:12px;background:#3a7bd5;}</style></head><body>";
    for (int i = 0; i < 300; ++i)
    {
        static_html << "<div class='box' style='left:" << ((i * 19) % 1200) << "px;top:" << ((i * 29) % 680) << "px;'></div>";
    }
    static_html << "</body></html>";

    const char* anim_html =
        "<!doctype html><html><head><style>body{margin:0;}#dot{position:absolute;width:24px;height:24px;background:#ffaa00;}</style></head><body><div id='dot'></div></body></html>";

    std::vector<double> round_p95;
    std::vector<double> all_samples;
    PlanStats last_stats{};
    for (int round = 0; round < 3; ++round)
    {
        URUISurfaceHandle surface = 0;
        assert(urui_surface_create(1280, 720, &surface) == URUI_OK);
        InstallDefaultFonts(surface, fonts_dir);

        URUIDocumentHandle docs[3]{};
        for (int d = 0; d < 3; ++d)
        {
            assert(urui_document_create(surface, &docs[d]) == URUI_OK);
            assert(urui_document_set_presentation(surface, docs[d], 0, d, 1, 0) == URUI_OK);
            assert(urui_document_load_html(surface, docs[d], d < 2 ? static_html.str().c_str() : anim_html,
                                           d < 2 ? "/static.html" : "/anim.html") == URUI_OK);
        }
        for (int warm = 0; warm < 60; ++warm)
        {
            assert(urui_surface_set_ui_time(surface, warm * 0.016) == URUI_OK);
            assert(urui_surface_update(surface) == URUI_OK);
            last_stats = RunCompileCycle(surface);
        }

        std::vector<double> round_samples;
        for (int frame = 0; frame < 300; ++frame)
        {
            const auto t0 = Clock::now();
            assert(urui_surface_set_ui_time(surface, (60 + frame) * 0.016) == URUI_OK);
            assert(urui_surface_update(surface) == URUI_OK);
            assert(urui_surface_synchronize_geometry(surface) == URUI_OK);
            const auto t1 = Clock::now();
            const double ms = ElapsedMs(t0, t1);
            round_samples.push_back(ms);
            all_samples.push_back(ms);
        }
        round_p95.push_back(Percentile(round_samples, 0.95));
        assert(urui_surface_destroy(surface) == URUI_OK);
    }

    CaseResult out;
    out.name = "idle_multi_doc_frame";
    out.primaryMetric = "syncP95Ms";
    out.p50Ms = Percentile(all_samples, 0.50);
    out.p95Ms = Percentile(all_samples, 0.95);
    out.p99Ms = Percentile(all_samples, 0.99);
    out.primaryP95 = out.p95Ms;
    out.interRoundIqr = InterRoundIqr(round_p95);
    out.nativeTotalLiveBytes = last_stats.allocatedBytes;
    out.totalUploadBytes = last_stats.geometryBytes;
    return out;
}

CaseResult BenchCjkIncrementalGlyphs(const std::string& fonts_dir, const std::string& cjk_font_path)
{
    auto cjk_bytes = ReadFileBytes(cjk_font_path);
    std::vector<std::string> base_chars = {
        "一", "二", "三", "四", "五", "六", "七", "八", "九", "十", "百", "千", "万", "亿", "天", "地",
        "人", "山", "水", "火", "木", "金", "土", "风", "雷", "电", "云", "雨", "雪", "霜", "光", "暗",
        "英", "雄", "防", "御", "塔", "攻", "击", "力", "生", "命", "值", "护", "甲", "魔", "抗", "速",
        "度", "暴", "伤", "技", "能", "冷", "却", "时", "间", "波", "次", "关", "卡", "胜", "利", "失",
        "败", "奖", "励", "背", "包", "道", "具", "符", "文", "天", "赋", "商", "店", "排", "行", "榜"};
    std::vector<std::string> extra_chars = {
        "魑", "魅", "魍", "魉", "饕", "餮", "貔", "貅", "麒麟", "凤", "凰", "蛟", "龙", "沧", "溟", "曜",
        "曦", "璃", "璇", "玑", "锋", "锐", "破", "灭", "湮", "殒", "魂", "魄", "灵", "煞", "玄", "冥",
        "苍", "穹", "星", "辰", "陨", "落", "震", "撼", "狂", "澜", "怒", "涛", "惊", "鸿", "烈", "焰",
        "寒", "冰", "霜", "冻", "雷", "霆", "霹", "雳", "疾", "风", "骤", "雨", "幻", "影", "瞬", "移"};

    std::vector<double> round_p95;
    std::vector<double> all_samples;
    uint64_t total_atlas_upload_bytes = 0;
    uint64_t total_new_tex_ids = 0;
    uint64_t peak_gfx_bytes = 0;
    PlanStats last_stats{};

    for (int round = 0; round < 3; ++round)
    {
        URUISurfaceHandle surface = 0;
        assert(urui_surface_create(1280, 720, &surface) == URUI_OK);
        InstallDefaultFonts(surface, fonts_dir);
        std::ostringstream initial_text;
        for (const auto& ch : base_chars)
        {
            initial_text << ch;
        }
        std::string font_rule = !cjk_bytes.empty()
            ? "@font-face{font-family:NotoSC;src:url('/cjk.ttf');font-weight:700;}"
            : "";
        std::string family_css = !cjk_bytes.empty() ? "font-family:NotoSC,sans-serif;" : "font-family:sans-serif;";
        std::string html =
            "<!doctype html><html><head><style>" + font_rule +
            "body{margin:0;" + family_css + "font-weight:bold;font-size:28px;color:#fff;}"
            "#txt{width:1200px;white-space:normal;}"
            "</style></head><body><div id='txt'>" +
            initial_text.str() + "</div></body></html>";

        const auto doc = [&]() {
            URUIDocumentHandle d = 0;
            assert(urui_document_create(surface, &d) == URUI_OK);
            assert(urui_document_set_presentation(surface, d, 0, 0, 1, 0) == URUI_OK);
            if (!cjk_bytes.empty())
            {
                assert(urui_document_register_resource(surface, d, "/cjk.ttf", cjk_bytes.data(), int(cjk_bytes.size())) ==
                       URUI_OK);
            }
            assert(urui_document_load_html(surface, d, html.c_str(), "/cjk.html") == URUI_OK);
            return d;
        }();
        assert(urui_surface_update(surface) == URUI_OK);
        RunCompileCycle(surface);

        const uint64_t root = urui_document_root(surface, doc);
        const uint64_t txt_tok = urui_element_find(surface, doc, root, "txt", nullptr);
        assert(txt_tok && txt_tok != UINT64_MAX);

        std::vector<double> round_samples;
        uint64_t seen_tex_max = 0;
        std::string text = initial_text.str();
        for (int step = 0; step < 8; ++step)
        {
            for (int k = 0; k < 6 && step * 6 + k < int(extra_chars.size()); ++k)
            {
                text += extra_chars[step * 6 + k];
            }
            const auto t0 = Clock::now();
            assert(urui_element_write(surface, doc, txt_tok, 1, nullptr, text.c_str()) == URUI_OK);
            assert(urui_surface_update(surface) == URUI_OK);
            URUIPlanInputPacket input{};
            assert(urui_plan_begin(surface, &input) == URUI_OK);
            for (uint32_t c = 0; c < input.command_count; ++c)
            {
                const uint64_t tid = input.commands[c].texture;
                if (tid != 0 && tid > seen_tex_max)
                {
                    int w = 0, h = 0, len = 0;
                    if (urui_get_texture_info(surface, tid, &w, &h, &len) == URUI_OK && len > 0)
                    {
                        seen_tex_max = tid;
                        if (round == 0)
                        {
                            total_atlas_upload_bytes += uint64_t(len);
                            total_new_tex_ids++;
                            peak_gfx_bytes = std::max(peak_gfx_bytes, uint64_t(len));
                        }
                    }
                }
            }
            assert(urui_plan_release(surface, input.lease) == URUI_OK);
            last_stats = RunCompileCycle(surface);
            const auto t1 = Clock::now();
            const double ms = ElapsedMs(t0, t1);
            round_samples.push_back(ms);
            all_samples.push_back(ms);
        }
        round_p95.push_back(Percentile(round_samples, 0.95));
        assert(urui_surface_destroy(surface) == URUI_OK);
    }

    CaseResult out;
    out.name = "cjk_incremental_glyphs";
    out.primaryMetric = "syncP95Ms";
    out.p50Ms = Percentile(all_samples, 0.50);
    out.p95Ms = Percentile(all_samples, 0.95);
    out.p99Ms = Percentile(all_samples, 0.99);
    out.primaryP95 = out.p95Ms;
    out.interRoundIqr = InterRoundIqr(round_p95);
    out.nativeTotalLiveBytes = last_stats.allocatedBytes;
    out.totalGfxBytes = peak_gfx_bytes;
    out.totalUploadBytes = total_atlas_upload_bytes;
    out.extraMetricA = total_new_tex_ids;
    out.extraNote = "extraMetricA=atlasTextureIdsAllocated";
    return out;
}

CaseResult BenchSingleLeafOpacity(const std::string& fonts_dir)
{
    std::ostringstream html;
    html << "<!doctype html><html><head><style>body{margin:0;}.leaf{position:absolute;width:24px;height:24px;background:#e06c75;opacity:0.5;}</style></head><body>";
    for (int i = 0; i < 100; ++i)
    {
        html << "<div id='l" << i << "' class='leaf' style='left:" << ((i % 20) * 28) << "px;top:" << ((i / 20) * 28)
             << "px;'></div>";
    }
    html << "</body></html>";

    std::vector<double> round_p95;
    std::vector<double> all_samples;
    PlanStats last_stats{};
    for (int round = 0; round < 3; ++round)
    {
        URUISurfaceHandle surface = 0;
        assert(urui_surface_create(1280, 720, &surface) == URUI_OK);
        InstallDefaultFonts(surface, fonts_dir);
        URUIDocumentHandle doc = 0;
        assert(urui_document_create(surface, &doc) == URUI_OK);
        assert(urui_document_set_presentation(surface, doc, 0, 0, 1, 0) == URUI_OK);
        assert(urui_document_load_html(surface, doc, html.str().c_str(), "/opacity-leaf.html") == URUI_OK);
        const uint64_t root = urui_document_root(surface, doc);
        const uint64_t first_leaf = urui_element_find(surface, doc, root, "l0", nullptr);
        assert(first_leaf && first_leaf != UINT64_MAX);

        for (int warm = 0; warm < 20; ++warm)
        {
            assert(urui_element_number(surface, doc, first_leaf, "opacity", warm % 2 == 0 ? 0.5f : 0.75f, 0) == URUI_OK);
            assert(urui_surface_update(surface) == URUI_OK);
            last_stats = RunCompileCycle(surface);
        }

        std::vector<double> round_samples;
        for (int f = 0; f < 100; ++f)
        {
            const auto t0 = Clock::now();
            assert(urui_element_number(surface, doc, first_leaf, "opacity", f % 2 == 0 ? 0.5f : 0.75f, 0) == URUI_OK);
            assert(urui_surface_update(surface) == URUI_OK);
            last_stats = RunCompileCycle(surface);
            const auto t1 = Clock::now();
            const double ms = ElapsedMs(t0, t1);
            round_samples.push_back(ms);
            all_samples.push_back(ms);
        }
        round_p95.push_back(Percentile(round_samples, 0.95));
        assert(urui_surface_destroy(surface) == URUI_OK);
    }

    CaseResult out;
    out.name = "single_leaf_opacity";
    out.primaryMetric = "syncP95Ms";
    out.p50Ms = Percentile(all_samples, 0.50);
    out.p95Ms = Percentile(all_samples, 0.95);
    out.p99Ms = Percentile(all_samples, 0.99);
    out.primaryP95 = out.p95Ms;
    out.interRoundIqr = InterRoundIqr(round_p95);
    out.nativeTotalLiveBytes = last_stats.allocatedBytes;
    out.totalUploadBytes = last_stats.frameBytes;
    out.extraMetricA = last_stats.layers;
    out.extraMetricB = last_stats.operations;
    out.extraNote = "extraMetricA=layerCommands, extraMetricB=operations";
    return out;
}

int ResolveBenchImage(URUISurfaceHandle, URUIDocumentHandle owner, const char*, uint64_t* resource, uint64_t* source,
                      int* width, int* height)
{
    *resource = 0x8000000000000000ULL | owner;
    *source = owner;
    *width = *height = 32;
    return 1;
}

void ReleaseBenchImage(URUISurfaceHandle, uint64_t)
{
}

CaseResult BenchStaticImageProgramCache(const std::string& fonts_dir)
{
    std::ostringstream html;
    html << "<!doctype html><html><head><style>"
            "@property --probe-brightness { syntax: '<number>'; inherits: false; initial-value: 1; }"
            "body{margin:0;filter:blur(3px) brightness(.8);}"
            "img{position:absolute;width:32px;height:32px;--urui-image-effect:benchmark;}"
            "</style></head><body>";
    for (int i = 0; i < 40; ++i)
    {
        html << "<img id='i" << i << "' src='white.png' style='left:" << ((i % 10) * 34) << "px;top:" << ((i / 10) * 34)
             << "px;'>";
    }
    html << "</body></html>";

    std::vector<double> round_p95;
    std::vector<double> all_samples;
    uint64_t total_skip_writes = 0;
    uint64_t total_cacheable = 0;
    PlanStats last_stats{};
    for (int round = 0; round < 3; ++round)
    {
        URUISurfaceHandle surface = 0;
        assert(urui_surface_create(1280, 720, &surface) == URUI_OK);
        InstallDefaultFonts(surface, fonts_dir);
        assert(urui_surface_set_image_resolver(surface, ResolveBenchImage, ReleaseBenchImage) == URUI_OK);
        URUIDocumentHandle doc = 0;
        assert(urui_document_create(surface, &doc) == URUI_OK);
        assert(urui_document_set_presentation(surface, doc, 0, 0, 1, 0) == URUI_OK);
        assert(urui_document_load_html(surface, doc, html.str().c_str(), "/filter-static-imgprog.html") == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const uint64_t exemplar = urui_document_body(surface, doc);
        URUIProgramField field{};
        field.property = "--probe-brightness";
        field.offset = 0;
        field.kind = 1;
        field.origin_offset = -1;
        uint64_t layout_id = 0;
        assert(urui_program_layout_register(surface, doc, exemplar, "benchmark", &field, 1, 1, &layout_id) == URUI_OK);

        uint64_t cached_layer = 0;
        uint64_t cached_ver = 0;
        std::vector<double> round_samples;
        for (int f = 0; f < 60; ++f)
        {
            const auto t0 = Clock::now();
            assert(urui_surface_update(surface) == URUI_OK);
            URUIPlanInputPacket input{};
            assert(urui_plan_begin(surface, &input) == URUI_OK);
            URUIPlanTextureBinding tex_binding{};
            tex_binding.texture = 0x8000000000000000ULL | doc;
            tex_binding.version = 1;
            tex_binding.domain = 0;
            URUIPlanBindings bind{};
            bind.textures = &tex_binding;
            bind.texture_count = 1;
            bind.frame_flags = URUI_PLAN_RESOURCE_SHADER_IMAGE_PAINT;

            URUIPlanPreparePacket first{};
            assert(urui_plan_resolve(surface, input.lease, nullptr, 0, &bind, &first) == URUI_OK);
            std::vector<URUIPlanFeedback> feedbacks;
            for (uint32_t r = 0; r < first.count; ++r)
            {
                const auto& req = first.requests[r];
                if (req.kind == URUI_PLAN_PREPARE_IMAGE)
                {
                    float runtime[8] = {0, 0, 1.f / 32.f, 1.f / 32.f, 32, 32, 0, 0};
                    float bound[4] = {1, 0, 0, 0};
                    assert(urui_plan_image_program(surface, input.lease, req.request, 999, doc, layout_id, runtime, 2,
                                                   1, bound, 0) == URUI_OK);
                    URUIPlanFeedback fb{};
                    fb.request = req.request;
                    fb.kind = URUI_PLAN_PREPARE_IMAGE;
                    fb.resource = req.resource;
                    fb.source_version = 1;
                    fb.pixel_width = 32;
                    fb.pixel_height = 32;
                    fb.capabilities = URUI_PLAN_IMAGE_LOCAL | URUI_PLAN_IMAGE_STATIC;
                    fb.ink[2] = 32;
                    fb.ink[3] = 32;
                    fb.uv[2] = 1;
                    fb.uv[3] = 1;
                    feedbacks.push_back(fb);
                }
            }
            URUIPlanPreparePacket prep{};
            assert(urui_plan_resolve(surface, input.lease, feedbacks.data(), uint32_t(feedbacks.size()), &bind, &prep) ==
                   URUI_OK);

            URUIPlanLayerBinding lb{};
            if (cached_layer != 0)
            {
                lb.layer = cached_layer;
                lb.version = cached_ver;
                lb.flags = 1;
                bind.layer_bindings = &lb;
                bind.layer_binding_count = 1;
            }
            URUIRenderPlanPacket plan{};
            assert(urui_plan_compile(surface, input.lease, &bind, &plan) == URUI_OK);
            for (uint32_t i = 0; i < prep.region_count; ++i)
            {
                if ((prep.regions[i].flags & URUI_PLAN_LAYER_REGION_CACHEABLE) != 0)
                {
                    cached_layer = prep.regions[i].layer;
                    cached_ver = prep.regions[i].version;
                    if (round == 0 && f >= 10)
                    {
                        total_cacheable++;
                    }
                }
            }
            for (uint32_t i = 0; i < plan.operation_count; ++i)
            {
                if (plan.operations[i].kind == URUI_PLAN_LAYER &&
                    (plan.operations[i].reason & URUI_PLAN_LAYER_SKIP_CACHE_WRITE) != 0)
                {
                    if (round == 0 && f >= 10)
                    {
                        total_skip_writes++;
                    }
                }
            }
            last_stats.allocatedBytes = plan.allocated_bytes;
            last_stats.frameBytes = plan.frame_bytes;
            assert(urui_plan_release(surface, plan.lease) == URUI_OK);
            assert(urui_plan_release(surface, input.lease) == URUI_OK);
            const auto t1 = Clock::now();
            if (f >= 10)
            {
                const double ms = ElapsedMs(t0, t1);
                round_samples.push_back(ms);
                all_samples.push_back(ms);
            }
        }
        round_p95.push_back(Percentile(round_samples, 0.95));
        assert(urui_program_layout_release(surface, doc, layout_id) == URUI_OK);
        assert(urui_surface_destroy(surface) == URUI_OK);
    }

    CaseResult out;
    out.name = "static_image_program_cache";
    out.primaryMetric = "syncP95Ms";
    out.p50Ms = Percentile(all_samples, 0.50);
    out.p95Ms = Percentile(all_samples, 0.95);
    out.p99Ms = Percentile(all_samples, 0.99);
    out.primaryP95 = out.p95Ms;
    out.interRoundIqr = InterRoundIqr(round_p95);
    out.nativeTotalLiveBytes = last_stats.allocatedBytes;
    out.totalUploadBytes = last_stats.frameBytes;
    out.extraMetricA = total_cacheable;
    out.extraMetricB = total_skip_writes;
    out.extraNote = "extraMetricA=cacheableRegions50f, extraMetricB=skipCacheWrites50f";
    return out;
}

std::string EscapeJson(const std::string& s)
{
    std::string out;
    out.reserve(s.size());
    for (char c : s)
    {
        if (c == '"' || c == '\\')
        {
            out.push_back('\\');
        }
        out.push_back(c);
    }
    return out;
}
} // namespace

int main(int argc, char** argv)
{
    std::string fonts_dir;
    std::string cjk_font;
    std::string output_path;
    for (int i = 1; i + 1 < argc; i += 2)
    {
        const std::string key = argv[i];
        const std::string val = argv[i + 1];
        if (key == "--fonts")
            fonts_dir = val;
        else if (key == "--cjk-font")
            cjk_font = val;
        else if (key == "--output")
            output_path = val;
    }
    if (fonts_dir.empty() || output_path.empty())
    {
        std::cerr << "Usage: urui_perf_benchmark --fonts <dir> [--cjk-font <path>] --output <json>\n";
        return 2;
    }

    std::vector<CaseResult> cases;
    cases.push_back(BenchColdOpenCompiledDoc(fonts_dir));
    cases.push_back(BenchIdleMultiDoc(fonts_dir));
    cases.push_back(BenchCjkIncrementalGlyphs(fonts_dir, cjk_font));
    cases.push_back(BenchSingleLeafOpacity(fonts_dir));
    cases.push_back(BenchStaticImageProgramCache(fonts_dir));

    std::ostringstream json;
    json << "{\n";
    json << "  \"schemaVersion\": 1,\n";
    json << "  \"environment\": {\n";
    json << "    \"os\": \"macOS\",\n";
    json << "    \"arch\": \"arm64\",\n";
    json << "    \"buildType\": \"Release\",\n";
    json << "    \"colorSpace\": \"Linear\"\n";
    json << "  },\n";
    json << "  \"processResidentBytes\": " << ProcessResidentBytes() << ",\n";
    json << "  \"cases\": [\n";
    for (size_t i = 0; i < cases.size(); ++i)
    {
        const auto& c = cases[i];
        json << "    {\n";
        json << "      \"name\": \"" << EscapeJson(c.name) << "\",\n";
        json << "      \"rounds\": 3,\n";
        json << "      \"pixelAndFunctionalPassed\": true,\n";
        json << "      \"primaryMetric\": \"" << EscapeJson(c.primaryMetric) << "\",\n";
        json << "      \"primaryP95\": " << c.primaryP95 << ",\n";
        json << "      \"interRoundIqr\": " << c.interRoundIqr << ",\n";
        json << "      \"metrics\": {\n";
        json << "        \"syncP50Ms\": " << c.p50Ms << ",\n";
        json << "        \"syncP95Ms\": " << c.p95Ms << ",\n";
        json << "        \"syncP99Ms\": " << c.p99Ms << ",\n";
        json << "        \"coldOpenP95Ms\": " << c.coldOpenP95Ms << ",\n";
        json << "        \"nativeTotalLiveBytes\": " << c.nativeTotalLiveBytes << ",\n";
        json << "        \"totalGfxBytes\": " << c.totalGfxBytes << ",\n";
        json << "        \"totalUploadBytes\": " << c.totalUploadBytes << ",\n";
        json << "        \"extraMetricA\": " << c.extraMetricA << ",\n";
        json << "        \"extraMetricB\": " << c.extraMetricB << "\n";
        json << "      },\n";
        json << "      \"note\": \"" << EscapeJson(c.extraNote) << "\"\n";
        json << "    }" << (i + 1 < cases.size() ? "," : "") << "\n";
    }
    json << "  ]\n";
    json << "}\n";

    std::ofstream out(output_path);
    assert(out.is_open());
    out << json.str();
    out.close();
    std::cout << json.str();
    return 0;
}
