#include "bridge_runtime.h"
#include "test_document.h"
#include <URUI/Core.h>
#include <URUI/Core/RenderManager.h>
#include <cassert>
#include <cmath>
#include <iostream>
#include <vector>

static void TestHeapStatsAndCpuMeshRelease()
{
    TestSurface surface(400, 300);
    LoadTestDocument(
        surface,
        "<!doctype html><html><head><style>body{margin:0;}.card{width:40px;height:20px;background-color:#224466;}</style></head>"
        "<body><div class='card'></div><div class='card'></div></body></html>",
        "/heap-stats.html");
    assert(urui_surface_update(surface) == URUI_OK);
    assert(urui_surface_render(surface) == URUI_OK);

    URUINativeHeapStats stats{};
    assert(urui_native_heap_stats(surface, &stats) == URUI_OK);
    assert(stats.total_bytes ==
           stats.dom_bytes + stats.style_bytes + stats.geometry_bytes + stats.atlas_bytes + stats.plan_bytes);
    assert(stats.dom_bytes > 0);
    assert(stats.geometry_bytes > 0);

    // Core RenderManager frees duplicate CPU mesh copy when surface renderer releases after compile.
    auto* ctx = URUI::GetContext(0);
    assert(ctx != nullptr);
    auto& rm = ctx->GetRenderManager();
    URUI::Mesh mesh;
    mesh.vertices = {
        {{0.f, 0.f}, {255, 255, 255, 255}, {0.f, 0.f}},
        {{10.f, 0.f}, {255, 255, 255, 255}, {1.f, 0.f}},
        {{10.f, 10.f}, {255, 255, 255, 255}, {1.f, 1.f}},
        {{0.f, 10.f}, {255, 255, 255, 255}, {0.f, 1.f}},
    };
    mesh.indices = {0, 1, 2, 0, 2, 3};
    URUI::Mesh copy = mesh;
    auto geom = rm.MakeGeometry(std::move(copy));
    assert(geom);
    assert(!geom.GetMesh().vertices.empty());
    geom.Render({0.f, 0.f});
    assert(geom.MatchesMesh(mesh));
    mesh.vertices[0].position.x = 3.f;
    assert(!geom.MatchesMesh(mesh));
    // Core's internal duplicate CPU mesh was released after compiling into bridge renderer.
    assert(geom.GetMesh().vertices.empty());
}

static void TestSingleLeafOpacityFold()
{
    TestSurface surface(400, 300);
    LoadTestDocument(
        surface,
        "<!doctype html><html><head><style>"
        "body{margin:0;}"
        "#leaf{width:64px;height:64px;background-color:#ff8040;opacity:0.5;}"
        "</style></head><body><div id='leaf'></div></body></html>",
        "/leaf-opacity.html");
    assert(urui_surface_update(surface) == URUI_OK);
    assert(urui_surface_render(surface) == URUI_OK);

    // Zero offscreen layers should be pushed for a single solid leaf with opacity < 1.
    assert(urui_get_layer_commands(surface, nullptr, 0) == 0);
    assert(urui_command_count(surface) == 1);

    auto* internalSurface = URUI::Bridge::FindSurfaceInternal(surface);
    assert(internalSurface != nullptr);
    assert(internalSurface->renderer.commandUniforms.size() == 1);
    const auto& u = internalSurface->renderer.commandUniforms[0];
    assert(std::abs(u.tint[3] - 0.5f) < 1e-3f);
    assert(std::abs(u.tint[0] - 0.5f) < 1e-2f);

    // Non-leaf (with child) or filtered element must keep its own offscreen layer for strict correctness.
    TestSurface nestedSurface(400, 300);
    LoadTestDocument(
        nestedSurface,
        "<!doctype html><html><head><style>"
        "body{margin:0;}"
        "#parent{width:64px;height:64px;background-color:#ff0000;opacity:0.5;}"
        "#child{width:32px;height:32px;background-color:#00ff00;}"
        "</style></head><body><div id='parent'><div id='child'></div></div></body></html>",
        "/nested-opacity.html");
    assert(urui_surface_update(nestedSurface) == URUI_OK);
    assert(urui_surface_render(nestedSurface) == URUI_OK);
    assert(urui_get_layer_commands(nestedSurface, nullptr, 0) > 0);
}

int main()
{
    TestHeapStatsAndCpuMeshRelease();
    TestSingleLeafOpacityFold();
    std::cout << "native heap budget, CPU mesh release, and single-leaf opacity tests passed\n";
    return 0;
}
