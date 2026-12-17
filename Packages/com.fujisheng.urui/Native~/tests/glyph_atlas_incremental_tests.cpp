#include "test_document.h"
#include "urui.h"
#include <cassert>
#include <fstream>
#include <iostream>
#include <iterator>
#include <set>
#include <string>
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

int main(int argc, char** argv)
{
    assert(argc == 2);
    TestSurface surface(512, 256);
    InstallDefaultFonts(surface, argv[1]);

    // 1. Lazy glyph loading: empty document generates zero font atlas textures.
    const URUIDocumentHandle doc = LoadTestDocument(
        surface,
        "<!doctype html><html><head><style>body{margin:0;}#txt{font-family:sans-serif;font-size:24px;color:#ffffff;}"
        "#fx{font-family:sans-serif;font-size:24px;color:#ffffff;--urui-font-effect:shadow(2px 2px #ff0000);}</style></head>"
        "<body><div id='txt'></div><div id='fx'></div></body></html>",
        "/glyph-incremental.html");
    assert(urui_surface_update(surface) == URUI_OK);
    assert(urui_surface_render(surface) == URUI_OK);
    assert(urui_command_count(surface) == 0);

    // 2. First monochrome text draw produces A8 format (1 byte/pixel).
    const uint64_t txtTok = FindTestElement(surface, doc, "txt");
    assert(txtTok != 0);
    assert(urui_element_write(surface, doc, txtTok, 4, nullptr, nullptr) != URUI_OK);
    assert(urui_element_write(surface, doc, txtTok, 1, nullptr, "Hello") == URUI_OK);
    assert(urui_surface_update(surface) == URUI_OK);
    assert(urui_surface_render(surface) == URUI_OK);
    const int cmdCount0 = urui_command_count(surface);
    assert(cmdCount0 >= 1);
    std::vector<URUICommand> cmds(static_cast<size_t>(cmdCount0));
    assert(urui_get_commands(surface, cmds.data(), cmdCount0) == cmdCount0);
    uint64_t atlasId = 0;
    for (const auto& cmd : cmds)
    {
        if (cmd.texture != 0)
        {
            atlasId = cmd.texture;
            break;
        }
    }
    assert(atlasId != 0);

    int fmt = -1;
    uint32_t rev0 = 0;
    int w = 0, h = 0, bytes = 0;
    assert(urui_get_texture_format(surface, atlasId, &fmt) == URUI_OK);
    assert(fmt == URUI_TEXTURE_FORMAT_A8);
    assert(urui_get_texture_revision(surface, atlasId, &rev0) == URUI_OK && rev0 >= 1);
    assert(urui_get_texture_info(surface, atlasId, &w, &h, &bytes) == URUI_OK);
    assert(w > 0 && h > 0 && bytes == w * h);

    // 3. Incremental glyph appends reuse the same TextureHandle in-place while advancing revision.
    std::string text = "Hello";
    const char* chunks[] = {" 01234567", " ABCDEFGH", " IJKLMNOP", " QRSTUVWX", " YZ!@#$%&"};
    uint32_t prevRev = rev0;
    std::set<uint64_t> seenAtlasIds;
    seenAtlasIds.insert(atlasId);
    for (const char* chunk : chunks)
    {
        text += chunk;
        assert(urui_element_write(surface, doc, txtTok, 1, nullptr, text.c_str()) == URUI_OK);
        assert(urui_surface_update(surface) == URUI_OK);
        assert(urui_surface_render(surface) == URUI_OK);
        const int c = urui_command_count(surface);
        assert(c >= 1);
        cmds.resize(static_cast<size_t>(c));
        assert(urui_get_commands(surface, cmds.data(), c) == c);
        uint64_t currentId = 0;
        for (const auto& cmd : cmds)
        {
            if (cmd.texture != 0)
            {
                currentId = cmd.texture;
                break;
            }
        }
        assert(currentId != 0);
        seenAtlasIds.insert(currentId);
        uint32_t rev = 0;
        int curFmt = -1, curW = 0, curH = 0, curBytes = 0;
        assert(urui_get_texture_format(surface, currentId, &curFmt) == URUI_OK);
        assert(curFmt == URUI_TEXTURE_FORMAT_A8);
        assert(urui_get_texture_revision(surface, currentId, &rev) == URUI_OK);
        assert(urui_get_texture_info(surface, currentId, &curW, &curH, &curBytes) == URUI_OK);
        assert(curBytes == curW * curH);
        assert(rev > prevRev);
        prevRev = rev;
    }
    assert(seenAtlasIds.size() == 1);

    // 4. Monochrome font effects (shadow) use compact A8 (1 byte/px), while generated/RGBA textures remain RGBA8 (4 bytes/px).
    const uint64_t fxTok = FindTestElement(surface, doc, "fx");
    assert(fxTok != 0);
    assert(urui_element_write(surface, doc, fxTok, 3, nullptr, "<span>Shadow</span>") == URUI_OK);
    assert(urui_surface_update(surface) == URUI_OK);
    assert(urui_surface_render(surface) == URUI_OK);

    URUIDocumentHandle doc2 = 0;
    assert(urui_document_create(surface, &doc2) == URUI_OK);
    assert(urui_document_set_presentation(surface, doc2, 1, 0, 1, 0) == URUI_OK);
    const uint8_t rgbaPixels[16] = {255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255};
    uint64_t rgbaHandle = 0;
    assert(urui_document_register_rgba_texture(surface, doc2, "/swatch.png", 2, 2, rgbaPixels, sizeof(rgbaPixels),
                                               &rgbaHandle) == URUI_OK);
    assert(urui_document_load_html(
               surface, doc2,
               "<!doctype html><html><head><style>body{margin:0;font-family:sans-serif;font-size:20px;}"
               "</style></head><body><img src='swatch.png' style='width:16px;height:16px;'></body></html>",
               "/glyph-rgba.html") == URUI_OK);
    assert(urui_surface_update(surface) == URUI_OK);
    assert(urui_surface_render(surface) == URUI_OK);
    const int c2 = urui_command_count(surface);
    cmds.resize(static_cast<size_t>(c2));
    assert(urui_get_commands(surface, cmds.data(), c2) == c2);
    bool foundRgba8 = false;
    bool foundA8 = false;
    for (const auto& cmd : cmds)
    {
        if (!cmd.texture)
        {
            continue;
        }
        int f = -1, tw = 0, th = 0, tb = 0;
        assert(urui_get_texture_format(surface, cmd.texture, &f) == URUI_OK);
        assert(urui_get_texture_info(surface, cmd.texture, &tw, &th, &tb) == URUI_OK);
        if (f == URUI_TEXTURE_FORMAT_A8 && tb == tw * th)
        {
            foundA8 = true;
        }
        else if (f == URUI_TEXTURE_FORMAT_RGBA8 && tb == tw * th * 4)
        {
            foundRgba8 = true;
        }
    }
    assert(foundA8 && foundRgba8);
    std::cout << "glyph atlas R8, lazy load, and incremental update tests passed\n";
    return 0;
}
