#include "urui.h"
#include "style_properties.h"
#include "test_document.h"
#include <cassert>
#include <cmath>
#include <cstring>
#include <fstream>
#include <iostream>
#include <iterator>
#include <string>
#include <vector>

namespace
{
    struct StyleSnap
    {
        uint64_t revision = 0;
        std::vector<URUIStyleValue> values;
        std::vector<char> names;

        StyleSnap(URUISurfaceHandle surface, URUIDocumentHandle owner, uint64_t token)
        {
            int count = 0;
            int bytes = 0;
            const int probe = urui_element_style_snapshot(surface, owner, token, 0, nullptr, 0, nullptr, 0, &revision,
                                                          &count, &bytes);
            assert(probe == URUI_ERR_BUFFER_TOO_SMALL || probe == URUI_OK);
            values.resize(static_cast<size_t>(count));
            names.resize(static_cast<size_t>(bytes));
            assert(urui_element_style_snapshot(surface, owner, token, revision, values.data(), count, names.data(),
                                               bytes, &revision, &count, &bytes) == URUI_OK);
        }

        const URUIStyleValue& Get(const char* name) const
        {
            for (const auto& value : values)
            {
                if (!std::strcmp(names.data() + value.name_offset, name))
                {
                    return value;
                }
            }
            std::cerr << "Missing style property: " << name << std::endl;
            std::abort();
        }

        bool Has(const char* name) const
        {
            for (const auto& value : values)
            {
                if (!std::strcmp(names.data() + value.name_offset, name))
                {
                    return true;
                }
            }
            return false;
        }
    };

    int RegisterText(URUISurfaceHandle surface, URUIDocumentHandle owner, const char* source, const char* text)
    {
        return urui_document_register_resource(surface, owner, source, reinterpret_cast<const uint8_t*>(text),
                                               static_cast<int>(std::strlen(text)));
    }

    URUICompileResource TextRes(const char* uri, const char* text)
    {
        return URUICompileResource{uri, reinterpret_cast<const uint8_t*>(text), static_cast<int>(std::strlen(text))};
    }

    void TestInPlaceSwapPreservesDomInlineStyleAndScroll()
    {
        TestSurface surface(400, 300);
        const char* html =
            "<!doctype html><html><head><link rel='stylesheet' href='/app/page.css'></head>"
            "<body><div id='scroller'><div id='inner'></div></div></body></html>";
        const char* cssV1 =
            "body{margin:0;}#scroller{width:160px;height:100px;overflow-y:auto;background-color:#ff0000;}"
            "#inner{width:100px;height:300px;}";
        const char* cssV2 =
            "body{margin:0;}#scroller{width:240px;height:100px;overflow-y:auto;background-color:#00ff00;}"
            "#inner{width:100px;height:300px;}";

        URUIDocumentHandle owner = 0;
        assert(urui_document_create(surface, &owner) == URUI_OK);
        assert(RegisterText(surface, owner, "/app/page.css", cssV1) == URUI_OK);
        assert(urui_document_load_html(surface, owner, html, "/app/page.html") == URUI_OK);
        assert(urui_document_set_presentation(surface, owner, 0, 0, 1, 0) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const uint64_t scroller = FindTestElement(surface, owner, "scroller");
        assert(scroller != 0);
        assert(urui_element_write(surface, owner, scroller, 4, "height", "140px") == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);
        assert(urui_element_scroll(surface, owner, scroller, 0.f, 45.f) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        StyleSnap before(surface, owner, scroller);
        assert((before.Get("width").kind & 255) == 2 && std::abs(before.Get("width").x - 160.f) < 0.01f);
        assert((before.Get("height").kind & 255) == 2 && std::abs(before.Get("height").x - 140.f) < 0.01f);
        assert((before.Get("background-color").kind & 255) == 4 && before.Get("background-color").x > 0.99f &&
               before.Get("background-color").y < 0.01f);

        const URUICompileResource res[] = {TextRes("/app/page.css", cssV2)};
        assert(urui_document_reload_stylesheets(surface, owner, html, "/app/page.html", res, 1, nullptr, 0) ==
               URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);
        assert(urui_surface_render(surface) == URUI_OK);

        assert(urui_element_ref_valid(surface, owner, scroller) == URUI_OK);
        assert(FindTestElement(surface, owner, "scroller") == scroller);

        StyleSnap after(surface, owner, scroller);
        assert(after.revision > before.revision);
        assert((after.Get("width").kind & 255) == 2 && std::abs(after.Get("width").x - 240.f) < 0.01f);
        assert((after.Get("height").kind & 255) == 2 && std::abs(after.Get("height").x - 140.f) < 0.01f);
        assert((after.Get("background-color").kind & 255) == 4 && after.Get("background-color").x < 0.01f &&
               after.Get("background-color").y > 0.99f);

        URUIElementSpatialSnapshot spatial{};
        assert(urui_element_spatial_snapshot(surface, owner, scroller, &spatial) == URUI_OK);
        assert(std::abs(spatial.scroll[1] - 45.f) < 0.01f);
        std::cout << "  [PASS] TestInPlaceSwapPreservesDomInlineStyleAndScroll\n";
    }

    void TestStrictValidationRollback()
    {
        TestSurface surface(400, 200);
        const char* html =
            "<!doctype html><html><head><link rel='stylesheet' href='/app/page.css'></head>"
            "<body><div id='box'></div></body></html>";
        const char* validCss = "body{margin:0;}#box{width:120px;height:40px;background-color:#ff0000;}";

        URUIDocumentHandle owner = 0;
        assert(urui_document_create(surface, &owner) == URUI_OK);
        assert(RegisterText(surface, owner, "/app/page.css", validCss) == URUI_OK);
        assert(urui_document_load_html(surface, owner, html, "/app/page.html") == URUI_OK);
        assert(urui_document_set_presentation(surface, owner, 0, 0, 1, 0) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const uint64_t box = FindTestElement(surface, owner, "box");
        assert(box != 0);

        const char* brokenCases[] = {
            "#box{width:220px;",
            "div..bad{width:220px;}",
            "#box{width:nope;}",
        };
        for (const char* broken : brokenCases)
        {
            const URUICompileResource res[] = {TextRes("/app/page.css", broken)};
            assert(urui_document_reload_stylesheets(surface, owner, html, "/app/page.html", res, 1, nullptr, 0) ==
                   URUI_ERR_VALIDATION);
            const std::string err = TestLastError(surface);
            assert(err.find("/app/page.css:") != std::string::npos);
            assert(urui_surface_update(surface) == URUI_OK);
            StyleSnap snap(surface, owner, box);
            assert(std::abs(snap.Get("width").x - 120.f) < 0.01f);
        }

        const char* missingLinkHtml =
            "<!doctype html><html><head><link rel='stylesheet' href='/app/missing.css'></head>"
            "<body><div id='box'></div></body></html>";
        const URUICompileResource emptyRes[] = {TextRes("/app/page.css", validCss)};
        assert(urui_document_reload_stylesheets(surface, owner, missingLinkHtml, "/app/page.html", emptyRes, 1,
                                                nullptr, 0) == URUI_ERR_VALIDATION);
        assert(urui_surface_update(surface) == URUI_OK);
        StyleSnap afterMissing(surface, owner, box);
        assert(std::abs(afterMissing.Get("width").x - 120.f) < 0.01f);
        std::cout << "  [PASS] TestStrictValidationRollback\n";
    }

    void TestUaAndRuntimeAddStyleSheetOrder()
    {
        TestSurface surface(400, 200);
        const char* html =
            "<!doctype html><html><head><link rel='stylesheet' href='/app/author.css'></head>"
            "<body><div id='box'></div></body></html>";
        const char* authorV1 = "body{margin:0;}#box{width:100px;height:40px;}";
        const char* authorV2 = "body{margin:0;}#box{width:150px;height:60px;}";
        const char* beforeCss = "#box{width:80px;height:30px;}";
        const char* afterCss = "#box{height:90px;}";

        URUIDocumentHandle owner = 0;
        assert(urui_document_create(surface, &owner) == URUI_OK);
        assert(RegisterText(surface, owner, "/app/author.css", authorV1) == URUI_OK);
        assert(urui_document_load_html(surface, owner, html, "/app/page.html") == URUI_OK);
        assert(urui_document_set_presentation(surface, owner, 0, 0, 1, 0) == URUI_OK);
        assert(urui_document_add_stylesheet(surface, owner, beforeCss, "/skins/before.css", 1) == URUI_OK);
        assert(urui_document_add_stylesheet(surface, owner, afterCss, "/skins/after.css", 0) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const URUIExtraStyleSheet extras[] = {
            {beforeCss, "/skins/before.css", 1, 0},
            {afterCss, "/skins/after.css", 0, 0},
        };
        const URUICompileResource res[] = {TextRes("/app/author.css", authorV2)};
        assert(urui_document_reload_stylesheets(surface, owner, html, "/app/page.html", res, 1, extras, 2) ==
               URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const uint64_t root = urui_document_root(surface, owner);
        const uint64_t head = urui_element_find(surface, owner, root, nullptr, nullptr);
        (void)head;
        // UA stylesheet keeps <head> hidden (display: none).
        const int childCount = urui_element_child_count(surface, owner, root);
        assert(childCount >= 1);
        const uint64_t firstChild = urui_element_child_at(surface, owner, root, 0);
        char displayBuf[32]{};
        int req = 0;
        assert(urui_element_style_read(surface, owner, firstChild, 0, "display", displayBuf, sizeof(displayBuf),
                                       &req) == URUI_OK);
        assert(!std::strcmp(displayBuf, "none"));

        const uint64_t box = FindTestElement(surface, owner, "box");
        StyleSnap snap(surface, owner, box);
        // before_author (80) < authorV2 (150), while authorV2 (60) < after_author (90).
        assert(std::abs(snap.Get("width").x - 150.f) < 0.01f);
        assert(std::abs(snap.Get("height").x - 90.f) < 0.01f);
        std::cout << "  [PASS] TestUaAndRuntimeAddStyleSheetOrder\n";
    }

    void TestSharedCssAcrossTwoDocumentsNoConflict()
    {
        TestSurface surface(400, 200);
        const char* htmlA =
            "<!doctype html><html><head><link rel='stylesheet' href='/common/shared.css'></head>"
            "<body><div id='box'></div></body></html>";
        const char* htmlB =
            "<!doctype html><html><head><link rel='stylesheet' href='/common/shared.css'></head>"
            "<body><div id='box'></div></body></html>";
        const char* sharedV1 = "body{margin:0;}#box{width:90px;height:20px;}";
        const char* sharedV2 = "body{margin:0;}#box{width:210px;height:20px;}";

        URUIDocumentHandle docA = 0;
        URUIDocumentHandle docB = 0;
        assert(urui_document_create(surface, &docA) == URUI_OK);
        assert(urui_document_create(surface, &docB) == URUI_OK);
        assert(RegisterText(surface, docA, "/common/shared.css", sharedV1) == URUI_OK);
        assert(RegisterText(surface, docB, "/common/shared.css", sharedV1) == URUI_OK);
        assert(urui_document_load_html(surface, docA, htmlA, "/a.html") == URUI_OK);
        assert(urui_document_load_html(surface, docB, htmlB, "/b.html") == URUI_OK);
        assert(urui_document_set_presentation(surface, docA, 0, 0, 1, 0) == URUI_OK);
        assert(urui_document_set_presentation(surface, docB, 0, 1, 0, 0) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const URUICompileResource res[] = {TextRes("/common/shared.css", sharedV2)};
        assert(urui_document_reload_stylesheets(surface, docA, htmlA, "/a.html", res, 1, nullptr, 0) == URUI_OK);
        assert(urui_document_reload_stylesheets(surface, docB, htmlB, "/b.html", res, 1, nullptr, 0) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const uint64_t boxA = FindTestElement(surface, docA, "box");
        const uint64_t boxB = FindTestElement(surface, docB, "box");
        assert((urui_element_state_flags(surface, docA, boxA) & URUI_STATE_VISIBLE_IN_HIERARCHY) != 0);
        assert((urui_element_state_flags(surface, docB, boxB) & URUI_STATE_VISIBLE_IN_HIERARCHY) == 0);

        StyleSnap snapA(surface, docA, boxA);
        StyleSnap snapB(surface, docB, boxB);
        assert(std::abs(snapA.Get("width").x - 210.f) < 0.01f);
        assert(std::abs(snapB.Get("width").x - 210.f) < 0.01f);
        std::cout << "  [PASS] TestSharedCssAcrossTwoDocumentsNoConflict\n";
    }

    void TestCustomPropertyAddVsSchemaChangeAndDelete()
    {
        TestSurface surface(400, 200);
        const char* html =
            "<!doctype html><html><head><link rel='stylesheet' href='/app/fx.css'></head>"
            "<body><div id='box'></div></body></html>";
        const char* cssV1 =
            "@property --fx-a { syntax: \"<number>\"; inherits: false; initial-value: 0.2; }"
            "#box{width:100px;height:40px;}";
        const char* cssAdd =
            "@property --fx-a { syntax: \"<number>\"; inherits: false; initial-value: 0.2; }"
            "@property --fx-b { syntax: \"<color>\"; inherits: false; initial-value: #ff0000; }"
            "#box{width:100px;height:40px;--fx-a:0.75;--fx-b:#00ff00;}";
        const char* cssSchemaChange =
            "@property --fx-a { syntax: \"<length>\"; inherits: false; initial-value: 10px; }"
            "@property --fx-b { syntax: \"<color>\"; inherits: false; initial-value: #ff0000; }"
            "#box{width:100px;height:40px;--fx-a:12px;}";
        const char* cssDeleted =
            "@property --fx-b { syntax: \"<color>\"; inherits: false; initial-value: #ff0000; }"
            "#box{width:100px;height:40px;}";

        URUIDocumentHandle owner = 0;
        assert(urui_document_create(surface, &owner) == URUI_OK);
        assert(RegisterText(surface, owner, "/app/fx.css", cssV1) == URUI_OK);
        assert(urui_document_load_html(surface, owner, html, "/app/fx.html") == URUI_OK);
        assert(urui_document_set_presentation(surface, owner, 0, 0, 1, 0) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);
        const uint64_t box = FindTestElement(surface, owner, "box");

        // Reload 1: compatible --fx-a + new --fx-b.
        {
            const URUICompileResource res[] = {TextRes("/app/fx.css", cssAdd)};
            assert(urui_document_reload_stylesheets(surface, owner, html, "/app/fx.html", res, 1, nullptr, 0) ==
                   URUI_OK);
            assert(urui_surface_update(surface) == URUI_OK);
            StyleSnap snap(surface, owner, box);
            assert((snap.Get("--fx-a").kind & 255) == 1 && std::abs(snap.Get("--fx-a").x - 0.75f) < 0.001f);
            assert((snap.Get("--fx-b").kind & 255) == 4 && snap.Get("--fx-b").y > 0.99f);
        }

        // Reload 2: schema change returns URUI_ERR_STALE_REVISION and leaves --fx-a untouched.
        {
            const URUICompileResource res[] = {TextRes("/app/fx.css", cssSchemaChange)};
            assert(urui_document_reload_stylesheets(surface, owner, html, "/app/fx.html", res, 1, nullptr, 0) ==
                   URUI_ERR_STALE_REVISION);
            assert(urui_surface_update(surface) == URUI_OK);
            StyleSnap snap(surface, owner, box);
            assert((snap.Get("--fx-a").kind & 255) == 1 && std::abs(snap.Get("--fx-a").x - 0.75f) < 0.001f);
        }

        // Reload 3: removing --fx-a returns URUI_ERR_STALE_REVISION and leaves --fx-a untouched.
        {
            const URUICompileResource res[] = {TextRes("/app/fx.css", cssDeleted)};
            assert(urui_document_reload_stylesheets(surface, owner, html, "/app/fx.html", res, 1, nullptr, 0) ==
                   URUI_ERR_STALE_REVISION);
            assert(urui_surface_update(surface) == URUI_OK);
            StyleSnap snap(surface, owner, box);
            assert((snap.Get("--fx-a").kind & 255) == 1 && std::abs(snap.Get("--fx-a").x - 0.75f) < 0.001f);
        }
        std::cout << "  [PASS] TestCustomPropertyAddVsSchemaChangeAndDelete\n";
    }

    void TestNewFontFaceLoadsAndInvalidFontRollsBack(const std::string& fontsDir)
    {
        std::ifstream input(fontsDir + "/LiberationMono-Regular.ttf.bytes", std::ios::binary);
        assert(input.good());
        const std::vector<uint8_t> fontBytes((std::istreambuf_iterator<char>(input)),
                                             std::istreambuf_iterator<char>());
        assert(!fontBytes.empty());

        TestSurface surface(400, 200);
        const char* html =
            "<!doctype html><html><head><link rel='stylesheet' href='/app/font.css'></head>"
            "<body><div id='box'>Hello</div></body></html>";
        const char* cssV1 = "body{margin:0;}#box{width:100px;height:40px;}";
        const char* cssValidFont =
            "@font-face{font-family:LiveMono;src:url('/fonts/mono.ttf');}"
            "body{margin:0;}#box{font-family:LiveMono;width:140px;height:40px;}";
        const char* cssMissingFont =
            "@font-face{font-family:MissingFont;src:url('/fonts/missing.ttf');}"
            "body{margin:0;}#box{font-family:MissingFont;width:220px;height:40px;}";

        URUIDocumentHandle owner = 0;
        assert(urui_document_create(surface, &owner) == URUI_OK);
        assert(RegisterText(surface, owner, "/app/font.css", cssV1) == URUI_OK);
        assert(urui_document_load_html(surface, owner, html, "/app/font.html") == URUI_OK);
        assert(urui_document_set_presentation(surface, owner, 0, 0, 1, 0) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);

        const URUICompileResource validRes[] = {
            TextRes("/app/font.css", cssValidFont),
            URUICompileResource{"/fonts/mono.ttf", fontBytes.data(), static_cast<int>(fontBytes.size())},
        };
        assert(urui_document_reload_stylesheets(surface, owner, html, "/app/font.html", validRes, 2, nullptr, 0) ==
               URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);
        assert(urui_surface_render(surface) == URUI_OK);

        const uint64_t box = FindTestElement(surface, owner, "box");
        StyleSnap afterValid(surface, owner, box);
        assert(std::abs(afterValid.Get("width").x - 140.f) < 0.01f);

        const URUICompileResource badRes[] = {
            TextRes("/app/font.css", cssMissingFont),
        };
        assert(urui_document_reload_stylesheets(surface, owner, html, "/app/font.html", badRes, 1, nullptr, 0) ==
               URUI_ERR_VALIDATION);
        assert(urui_surface_update(surface) == URUI_OK);
        StyleSnap afterBad(surface, owner, box);
        assert(std::abs(afterBad.Get("width").x - 140.f) < 0.01f);
        std::cout << "  [PASS] TestNewFontFaceLoadsAndInvalidFontRollsBack\n";
    }
}

int main(int argc, char** argv)
{
    assert(argc == 2);
    assert(urui_bridge_abi_version() == 15);
    TestInPlaceSwapPreservesDomInlineStyleAndScroll();
    TestStrictValidationRollback();
    TestUaAndRuntimeAddStyleSheetOrder();
    TestSharedCssAcrossTwoDocumentsNoConflict();
    TestCustomPropertyAddVsSchemaChangeAndDelete();
    TestNewFontFaceLoadsAndInvalidFontRollsBack(argv[1]);
    std::cout << "All stylesheet_hot_reload_tests passed\n";
    return 0;
}
