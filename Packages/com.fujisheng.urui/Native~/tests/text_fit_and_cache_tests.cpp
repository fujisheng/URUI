#include "CompiledDocument.h"
#include "test_document.h"
#include "urui.h"
#include <URUI/Core.h>
#include <URUI/Core/StyleSheetContainer.h>
#include <URUI/Core/StyleSheetSpecification.h>
#include <cassert>
#include <cmath>
#include <fstream>
#include <iostream>
#include <iterator>
#include <vector>

static void InstallDefaultFonts(URUISurfaceHandle surface, const char* fontDir)
{
    const char* families[] = {"LiberationSerif", "LiberationSans", "LiberationMono"};
    const char* faces[] = {"Regular", "Italic", "Bold", "BoldItalic"};
    for (int family = 0; family < 3; ++family)
    {
        for (int face = 0; face < 4; ++face)
        {
            const std::string path = std::string(fontDir) + "/" + families[family] + "-" + faces[face] + ".ttf.bytes";
            std::ifstream input(path, std::ios::binary);
            std::vector<uint8_t> bytes((std::istreambuf_iterator<char>(input)), {});
            assert(!bytes.empty());
            assert(urui_surface_set_default_font_face(surface, family, bytes.data(), int(bytes.size()), 0, face % 2,
                                                      face < 2 ? 400 : 700) == URUI_OK);
        }
    }
}

static void TestNativeTextFit(const char* fontDir)
{
    TestSurface surface(512, 256);
    InstallDefaultFonts(surface, fontDir);

    const URUIDocumentHandle doc = LoadTestDocument(
        surface,
        "<!doctype html><html><head><style>"
        "body{margin:0;}"
        "#big{width:400px;height:120px;overflow:hidden;}"
        "#big_txt{display:inline-block;font-family:sans-serif;}"
        "#tight{width:120px;height:28px;overflow:hidden;}"
        "#tight_txt{display:block;font-family:sans-serif;}"
        "#tiny{width:20px;height:10px;overflow:hidden;}"
        "#tiny_txt{display:block;font-family:sans-serif;}"
        "</style></head><body>"
        "<div id='big'><div id='big_txt'>Hi</div></div>"
        "<div id='tight'><div id='tight_txt'>Hello World Fit Text Shrink Test</div></div>"
        "<div id='tiny'><div id='tiny_txt'>MuchTooLongOverflowString</div></div>"
        "</body></html>",
        "/text-fit.html");
    assert(urui_surface_update(surface) == URUI_OK);

    // Fits comfortably at max.
    float best = 0.f;
    int fits = -1;
    assert(urui_element_fit_text(surface, doc, FindTestElement(surface, doc, "big"),
                                 FindTestElement(surface, doc, "big_txt"), 12.f, 48.f, 0.2f, &best, &fits) == URUI_OK);
    assert(fits == 1 && std::abs(best - 48.f) < 1e-4f);

    // Converges inside tighter box in one single call.
    const uint64_t tightHost = FindTestElement(surface, doc, "tight");
    const uint64_t tightContent = FindTestElement(surface, doc, "tight_txt");
    assert(urui_element_fit_text(surface, doc, tightHost, tightContent, 8.f, 48.f, 0.2f, &best, &fits) == URUI_OK);
    assert(fits == 1 && best >= 8.f && best < 48.f);
    assert(urui_surface_update(surface) == URUI_OK);
    float hostBox[4]{};
    float contentBox[4]{};
    assert(TestGetElementBox(surface, doc, "tight", hostBox) == URUI_OK);
    assert(TestGetElementBox(surface, doc, "tight_txt", contentBox) == URUI_OK);
    assert(contentBox[3] <= hostBox[3] + 0.21f);

    // Overflows even at min -> clamps to min_px and reports fits == 0.
    assert(urui_element_fit_text(surface, doc, FindTestElement(surface, doc, "tiny"),
                                 FindTestElement(surface, doc, "tiny_txt"), 14.f, 40.f, 0.2f, &best, &fits) == URUI_OK);
    assert(fits == 0 && std::abs(best - 14.f) < 1e-4f);

    // Invalid args validation.
    assert(urui_element_fit_text(surface, doc, tightHost, tightContent, 20.f, 10.f, 0.2f, &best, &fits) ==
           URUI_ERR_INVALID_ARG);
}

static void TestCompiledDocumentCacheAndMediaMerge()
{
    TestSurface surface(400, 300);
    URUI::ClearCompiledDocumentCache();
    assert(URUI::GetCompiledDocumentCacheBytes() == 0);

    const URUI::String html =
        "<!doctype html><html><head><style>"
        "@media (min-width: 100px) { .a { width: 10px; } }"
        "@media (min-width: 100px) { .b { height: 20px; } }"
        "</style></head><body><div id='x' class='a b'>ok</div></body></html>";
    URUI::Vector<URUI::byte> bytes;
    URUI::Vector<URUI::Diagnostic> diagnostics;
    assert(URUI::CompileDocument(html, "/cache-media.html", nullptr, bytes, diagnostics));
    assert(!bytes.empty());

    URUI::String error;
    auto first = URUI::ReadCompiledDocumentCached(bytes.data(), bytes.size(), error);
    assert(first != nullptr);
    assert(URUI::GetCompiledDocumentCacheBytes() == bytes.size());

    auto second = URUI::ReadCompiledDocumentCached(bytes.data(), bytes.size(), error);
    assert(second != nullptr && second.get() == first.get());

    // Tampered payload with mismatched digest must reject and not hit cache.
    auto bad = bytes;
    bad.back() ^= 0x5Au;
    assert(URUI::ReadCompiledDocumentCached(bad.data(), bad.size(), error) == nullptr);

    // Load into live surface and verify adjacent same-media blocks both apply after merge.
    URUIDocumentHandle doc = 0;
    assert(urui_document_create(surface, &doc) == URUI_OK);
    assert(urui_document_set_presentation(surface, doc, 0, 0, 1, 0) == URUI_OK);
    assert(urui_document_load_compiled(surface, doc, bytes.data(), int(bytes.size())) == URUI_OK);
    assert(urui_surface_update(surface) == URUI_OK);
    float box[4]{};
    assert(TestGetElementBox(surface, doc, "x", box) == URUI_OK);
    assert(std::abs(box[2] - 10.f) < 0.01f && std::abs(box[3] - 20.f) < 0.01f);

    // COW isolation on StyleSheetContainer::CombineStyleSheet.
    URUI::Vector<URUI::byte> bytes2;
    assert(URUI::CompileDocument(
        "<!doctype html><html><head><style>@media (min-width: 100px) { .c { color: #ff0000; } }</style></head><body></body></html>",
        "/cache-media-2.html", nullptr, bytes2, diagnostics));
    auto third = URUI::ReadCompiledDocumentCached(bytes2.data(), bytes2.size(), error);
    assert(first->styles != nullptr && third != nullptr && third->styles != nullptr);
    auto combined = first->styles->CombineStyleSheetContainer(*third->styles);
    assert(combined != nullptr && combined != first->styles && combined != third->styles);

    URUI::ClearCompiledDocumentCache();
    assert(URUI::GetCompiledDocumentCacheBytes() == 0);
}

int main(int argc, char** argv)
{
    assert(argc == 2);
    TestNativeTextFit(argv[1]);
    TestCompiledDocumentCacheAndMediaMerge();
    std::cout << "text fit, compiled doc cache, and media merge tests passed\n";
    return 0;
}
