#include "bridge_runtime.h"
#include "test_document.h"
#include <URUI/Core.h>
#include <URUI/Core/Element.h>
#include <URUI/Core/ElementDocument.h>
#include <cassert>
#include <chrono>
#include <iostream>
#include <string>

static std::string BuildBoxDocumentHtml(int count, const char* extraStyle = "")
{
    std::string html =
        "<!doctype html><html><head><style>body{margin:0;}.box{position:absolute;width:16px;height:16px;background-color:#ff0000;}"
        ".wide{width:48px;}" +
        std::string(extraStyle) + "</style></head><body>";
    for (int i = 0; i < count; ++i)
    {
        if (i == 0)
        {
            html += "<div id='target' class='box'></div>";
        }
        else
        {
            html += "<div class='box'></div>";
        }
    }
    html += "</body></html>";
    return html;
}

static void TestMultiDocVersionIsolationAndIdleSkip()
{
    TestSurface surface(512, 512);
    assert(urui_surface_set_ui_time(surface, 0.0) == URUI_OK);

    const std::string htmlA = BuildBoxDocumentHtml(200);
    const std::string htmlB = BuildBoxDocumentHtml(40);
    const URUIDocumentHandle docA = LoadTestDocument(surface, htmlA.c_str(), "/idle-iso-a.html");
    const URUIDocumentHandle docB = LoadTestDocument(surface, htmlB.c_str(), "/idle-iso-b.html");

    for (int i = 0; i < 4; ++i)
    {
        assert(urui_surface_update(surface) == URUI_OK);
        assert(urui_surface_synchronize_geometry(surface) == URUI_OK);
        assert(urui_surface_render(surface) == URUI_OK);
    }

    auto* ctx = URUI::GetContext(0);
    assert(ctx && ctx->GetNumDocuments() >= 2);
    URUI::ElementDocument* coreDocA = ctx->GetDocument(0);
    URUI::ElementDocument* coreDocB = ctx->GetDocument(1);
    assert(coreDocA && coreDocB);
    assert(coreDocA->CanSkipSynchronizeGeometry());
    assert(coreDocB->CanSkipSynchronizeGeometry());

    uint64_t lA0 = 0, sA0 = 0, rA0 = 0;
    uint64_t lB0 = 0, sB0 = 0, rB0 = 0;
    assert(urui_document_state_versions(surface, docA, &lA0, &sA0, &rA0) == URUI_OK);
    assert(urui_document_state_versions(surface, docB, &lB0, &sB0, &rB0) == URUI_OK);
    assert(lA0 > 0 && sA0 > 0 && rA0 > 0);
    assert(lB0 > 0 && sB0 > 0 && rB0 > 0);

    // Idle frame: versions remain unchanged and skip proof holds.
    assert(urui_surface_update(surface) == URUI_OK);
    assert(urui_surface_synchronize_geometry(surface) == URUI_OK);
    uint64_t lA1 = 0, sA1 = 0, rA1 = 0;
    uint64_t lB1 = 0, sB1 = 0, rB1 = 0;
    assert(urui_document_state_versions(surface, docA, &lA1, &sA1, &rA1) == URUI_OK);
    assert(urui_document_state_versions(surface, docB, &lB1, &sB1, &rB1) == URUI_OK);
    assert(lA1 == lA0 && sA1 == sA0 && rA1 == rA0);
    assert(lB1 == lB0 && sB1 == sB0 && rB1 == rB0);

    // Mutate layout/size on docB: docB layout/sync advance, docA stays completely isolated.
    assert(TestSetStyle(surface, docB, "target", "width", "64px") == URUI_OK);
    assert(urui_surface_update(surface) == URUI_OK);
    uint64_t lB2 = 0, sB2 = 0, rB2 = 0;
    assert(urui_document_state_versions(surface, docA, &lA1, &sA1, &rA1) == URUI_OK);
    assert(lA1 == lA0 && sA1 == sA0 && rA1 == rA0);
    assert(urui_document_state_versions(surface, docB, &lB2, &sB2, &rB2) == URUI_OK);
    assert(sB2 > sB0 && rB2 > rB0);
    assert(!coreDocB->CanSkipSynchronizeGeometry());
    assert(coreDocA->CanSkipSynchronizeGeometry());
    assert(urui_surface_synchronize_geometry(surface) == URUI_OK);
    assert(coreDocB->CanSkipSynchronizeGeometry());

    // Mutate background color only on docB: render_version advances, docA stays isolated.
    assert(TestSetStyle(surface, docB, "target", "background-color", "#00ff00") == URUI_OK);
    assert(urui_surface_update(surface) == URUI_OK);
    uint64_t lB3 = 0, sB3 = 0, rB3 = 0;
    assert(urui_document_state_versions(surface, docA, &lA1, &sA1, &rA1) == URUI_OK);
    assert(lA1 == lA0 && sA1 == sA0 && rA1 == rA0);
    assert(urui_document_state_versions(surface, docB, &lB3, &sB3, &rB3) == URUI_OK);
    assert(rB3 > rB2);

    // Idle update delay vs active animation delay.
    double delay = 123.0;
    assert(urui_surface_next_update_delay(surface, &delay) == URUI_OK);
    assert(delay < 0.0 || delay > 1000.0);

    auto* targetB = coreDocB->GetElementById("target");
    assert(targetB != nullptr);
    assert(targetB->Animate("width", URUI::Property(96.f, URUI::Unit::PX), 1.0f, URUI::Tween{}, 1, false, 0.2f));
    assert(urui_surface_update(surface) == URUI_OK);
    double animDelay = -1.0;
    assert(urui_surface_next_update_delay(surface, &animDelay) == URUI_OK);
    assert(animDelay >= 0.0 && animDelay <= 1.0);
}

static double MeasureSyncUs(int nodeCount)
{
    TestSurface surface(512, 512);
    const std::string html = BuildBoxDocumentHtml(nodeCount);
    LoadTestDocument(surface, html.c_str(), "/idle-sync-perf.html");
    for (int i = 0; i < 4; ++i)
    {
        assert(urui_surface_update(surface) == URUI_OK);
        assert(urui_surface_synchronize_geometry(surface) == URUI_OK);
    }
    const auto t0 = std::chrono::steady_clock::now();
    for (int i = 0; i < 1000; ++i)
    {
        assert(urui_surface_synchronize_geometry(surface) == URUI_OK);
    }
    const auto t1 = std::chrono::steady_clock::now();
    return std::chrono::duration<double, std::micro>(t1 - t0).count() / 1000.0;
}

int main()
{
    TestMultiDocVersionIsolationAndIdleSkip();
    const double us50 = MeasureSyncUs(50);
    const double us2000 = MeasureSyncUs(2000);
    std::cout << "idle sync 50=" << us50 << "us 2000=" << us2000 << "us ratio=" << (us2000 / us50) << '\n';
    assert(us2000 / std::max(0.01, us50) < 3.0);
    std::cout << "idle document isolation and O(1) sync tests passed\n";
    return 0;
}
