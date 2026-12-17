#include "FontFaceLayer.h"
#include "../../../Include/URUI/Core/RenderManager.h"
#include "FontFaceHandleDefault.h"
#include <algorithm>
#include <cstring>
#include <type_traits>

namespace URUI
{
    namespace
    {
        int NextPow2AtLeast(int value, int base_dim) noexcept
        {
            int dim = std::max(64, base_dim);
            while (dim < value && dim < 2048)
            {
                dim *= 2;
            }
            return std::max(dim, value);
        }
    }

    FontFaceLayer::FontFaceLayer(const SharedPtr<const FontEffect>& _effect, float _font_size)
        : colour(255, 255, 255), font_size(_font_size)
    {
        source_effect = _effect;
        effect = _effect ? _effect->ResolveForFontSize(_font_size) : nullptr;
        if (!effect)
        {
            effect = _effect;
        }
        if (effect)
        {
            colour = effect->GetColour();
        }
    }

    FontFaceLayer::~FontFaceLayer()
    {
    }

    int FontFaceLayer::AllocateGlyphSlot(Vector2i dimensions, bool is_a8, Vector2i& out_position)
    {
        const int gw = dimensions.x;
        const int gh = dimensions.y;
        for (int i = 0; i < (int)pages.size(); ++i)
        {
            Page& page = pages[i];
            if (page.is_a8 != is_a8)
            {
                continue;
            }
            if (page.cursor_x + gw + 1 <= page.width && page.cursor_y + gh + 1 <= page.height)
            {
                out_position = {page.cursor_x, page.cursor_y};
                page.cursor_x += gw + 1;
                page.row_height = std::max(page.row_height, gh);
                return i;
            }
            const int next_y = page.cursor_y + page.row_height + 1;
            if (1 + gw + 1 <= page.width && next_y + gh + 1 <= page.height)
            {
                out_position = {1, next_y};
                page.cursor_x = 1 + gw + 1;
                page.cursor_y = next_y;
                page.row_height = gh;
                return i;
            }
        }

        const int base_dim = (font_size > 0.f && font_size <= 16.f) ? 256 : 512;
        const int width = NextPow2AtLeast(gw + 2, base_dim);
        const int height = NextPow2AtLeast(gh + 2, base_dim);

        Page page;
        page.width = width;
        page.height = height;
        page.is_a8 = is_a8;
        page.pixels.assign(size_t(width) * size_t(height) * (is_a8 ? size_t(1) : size_t(4)), 0);
        out_position = {1, 1};
        page.cursor_x = 1 + gw + 1;
        page.cursor_y = 1;
        page.row_height = gh;
        pages.push_back(std::move(page));
        return int(pages.size()) - 1;
    }

    void FontFaceLayer::BlitGlyphToPage(Page& page, Vector2i position, Vector2i glyph_dimensions,
                                        const FontGlyph& glyph, const byte* effect_rgba)
    {
        const int gw = glyph_dimensions.x;
        const int gh = glyph_dimensions.y;
        const int page_bpp = page.is_a8 ? 1 : 4;
        const int page_stride = page.width * page_bpp;
        byte* dst_base = page.pixels.data() + size_t(position.y) * size_t(page_stride) + size_t(position.x) * size_t(page_bpp);

        if (effect_rgba)
        {
            const int src_stride = gw * 4;
            for (int y = 0; y < gh; ++y)
            {
                const byte* src = effect_rgba + size_t(y) * size_t(src_stride);
                byte* dst = dst_base + size_t(y) * size_t(page_stride);
                if (page.is_a8)
                {
                    for (int x = 0; x < gw; ++x)
                    {
                        dst[x] = src[x * 4 + 3];
                    }
                }
                else
                {
                    std::memcpy(dst, src, size_t(src_stride));
                }
            }
            return;
        }

        if (!glyph.bitmap_data)
        {
            return;
        }
        const int src_bpp = glyph.color_format == ColorFormat::RGBA8 ? 4 : 1;
        const int src_stride = gw * src_bpp;
        for (int y = 0; y < gh; ++y)
        {
            const byte* src = glyph.bitmap_data + size_t(y) * size_t(src_stride);
            byte* dst = dst_base + size_t(y) * size_t(page_stride);
            if (page.is_a8)
            {
                // 单色字体以 1 B/px A8(R8) 存放，着色器按线性 (a, a, a, a) 读取。
                if (glyph.color_format == ColorFormat::A8)
                {
                    std::memcpy(dst, src, size_t(gw));
                }
                else
                {
                    for (int x = 0; x < gw; ++x)
                    {
                        dst[x] = src[x * 4 + 3];
                    }
                }
            }
            else if (glyph.color_format == ColorFormat::A8)
            {
                for (int x = 0; x < gw; ++x)
                {
                    const byte a = src[x];
                    dst[x * 4 + 0] = a;
                    dst[x * 4 + 1] = a;
                    dst[x * 4 + 2] = a;
                    dst[x * 4 + 3] = a;
                }
            }
            else
            {
                std::memcpy(dst, src, size_t(src_stride));
            }
        }
    }

    bool FontFaceLayer::Generate(const FontFaceHandleDefault* handle, const FontFaceLayer* clone,
                                 bool clone_glyph_origins)
    {
        const FontGlyphMap& glyphs = handle->GetGlyphs();

        // 增量式图集装箱：保留已有页、句柄与 UV，仅追加尚未打包的新字形。
        if (clone)
        {
            texture_owner = clone;
            if (!textures_owned.empty())
            {
                textures_owned.clear();
            }
            textures_ptr = clone->textures_ptr;

            if (clone->character_boxes.size() > character_boxes.size())
            {
                character_boxes.reserve(clone->character_boxes.size());
            }

            for (const auto& pair : clone->character_boxes)
            {
                const Character character = pair.first;
                if (character_boxes.find(character) != character_boxes.end())
                {
                    continue;
                }

                TextureBox box = pair.second;
                if (effect && !clone_glyph_origins && box.texture_index >= 0)
                {
                    auto it = glyphs.find(character);
                    if (it == glyphs.end())
                    {
                        continue;
                    }
                    const FontGlyph& glyph = it->second;
                    Vector2i glyph_origin = Vector2i(box.origin);
                    Vector2i glyph_dimensions = Vector2i(box.dimensions);
                    if (effect->GetGlyphMetrics(glyph_origin, glyph_dimensions, glyph))
                    {
                        box.origin = Vector2f(glyph_origin);
                    }
                    else
                    {
                        box.texture_index = -1;
                    }
                }
                character_boxes.emplace(character, box);
            }
            return true;
        }

        texture_owner = nullptr;
        textures_ptr = &textures_owned;

        if (glyphs.size() > character_boxes.size())
        {
            character_boxes.reserve(glyphs.size());
        }

        const FontEffect* effect_ptr = source_effect.get();
        const int handle_version = handle->GetVersion();
        Vector<byte> effect_scratch;

        for (const auto& pair : glyphs)
        {
            const Character character = pair.first;
            if (character_boxes.find(character) != character_boxes.end())
            {
                continue;
            }
            const FontGlyph& glyph = pair.second;

            Vector2i glyph_origin(0, 0);
            Vector2i glyph_dimensions = glyph.bitmap_dimensions;

            if (effect)
            {
                if (!effect->GetGlyphMetrics(glyph_origin, glyph_dimensions, glyph))
                {
                    TextureBox skipped;
                    skipped.texture_index = -1;
                    character_boxes.emplace(character, skipped);
                    continue;
                }
            }

            TextureBox box;
            box.origin = Vector2f(float(glyph_origin.x + glyph.bearing.x), float(glyph_origin.y - glyph.bearing.y));
            box.dimensions = Vector2f(glyph_dimensions);
            URUI_ASSERT(box.dimensions.x >= 0 && box.dimensions.y >= 0);

            if (glyph_dimensions.x <= 0 || glyph_dimensions.y <= 0)
            {
                box.texture_index = -1;
                character_boxes.emplace(character, box);
                continue;
            }

            bool glyph_is_a8 = false;
            const byte* effect_rgba = nullptr;
            if (effect == nullptr)
            {
                glyph_is_a8 = (glyph.color_format == ColorFormat::A8);
            }
            else
            {
                const size_t rgba_bytes = size_t(glyph_dimensions.x) * size_t(glyph_dimensions.y) * size_t(4);
                effect_scratch.assign(rgba_bytes, 0);
                effect->GenerateGlyphTexture(effect_scratch.data(), glyph_dimensions, glyph_dimensions.x * 4, glyph);
                bool mono = true;
                const size_t px_count = size_t(glyph_dimensions.x) * size_t(glyph_dimensions.y);
                for (size_t px = 0; px < px_count; ++px)
                {
                    const byte a = effect_scratch[px * 4 + 3];
                    if (effect_scratch[px * 4 + 0] != a || effect_scratch[px * 4 + 1] != a ||
                        effect_scratch[px * 4 + 2] != a)
                    {
                        mono = false;
                        break;
                    }
                }
                glyph_is_a8 = mono;
                effect_rgba = effect_scratch.data();
            }

            Vector2i placed_pos;
            const int page_index = AllocateGlyphSlot(glyph_dimensions, glyph_is_a8, placed_pos);
            if (page_index < 0)
            {
                return false;
            }

            while (int(textures_owned.size()) < int(pages.size()))
            {
                const int texture_id = int(textures_owned.size());
                CallbackTextureFunction texture_callback =
                    [handle, effect_ptr, texture_id,
                     handle_version](const CallbackTextureInterface& texture_interface) -> bool
                {
                    Vector2i dimensions;
                    Vector<byte> data;
                    if (!handle->GenerateLayerTexture(data, dimensions, effect_ptr, texture_id, handle_version) ||
                        data.empty())
                    {
                        return false;
                    }
                    if (!texture_interface.GenerateTexture(data, dimensions))
                    {
                        return false;
                    }
                    return true;
                };

                static_assert(
                    std::is_nothrow_move_constructible<CallbackTextureSource>::value,
                    "CallbackTextureSource must be nothrow move constructible so that it can be placed in the vector below.");

                textures_owned.emplace_back(std::move(texture_callback));
            }

            Page& page = pages[page_index];
            BlitGlyphToPage(page, placed_pos, glyph_dimensions, glyph, effect_rgba);
            page.content_revision++;

            box.texture_index = page_index;
            box.texcoords[0].x = float(placed_pos.x) / float(page.width);
            box.texcoords[0].y = float(placed_pos.y) / float(page.height);
            box.texcoords[1].x = float(placed_pos.x + glyph_dimensions.x) / float(page.width);
            box.texcoords[1].y = float(placed_pos.y + glyph_dimensions.y) / float(page.height);
            character_boxes.emplace(character, box);
        }

        return true;
    }

    bool FontFaceLayer::GenerateTexture(Vector<byte>& texture_data, Vector2i& texture_dimensions, int texture_id,
                                        const FontGlyphMap& /*glyphs*/)
    {
        if (texture_id < 0 || texture_id >= int(pages.size()))
        {
            return false;
        }
        const Page& page = pages[texture_id];
        texture_dimensions = {page.width, page.height};
        texture_data = page.pixels;
        return !texture_data.empty();
    }

    const FontEffect* FontFaceLayer::GetFontEffect() const
    {
        return source_effect.get();
    }

    Texture FontFaceLayer::GetTexture(RenderManager& render_manager, int index)
    {
        URUI_ASSERT(index >= 0);
        URUI_ASSERT(index < GetNumTextures());

        Texture result = (*textures_ptr)[index].GetTexture(render_manager);
        const FontFaceLayer* owner = texture_owner ? texture_owner : this;
        if (index >= 0 && index < int(owner->pages.size()))
        {
            Page& page = const_cast<FontFaceLayer*>(owner)->pages[index];
            auto it = page.uploaded_revisions.find(&render_manager);
            if (it == page.uploaded_revisions.end() || it->second != page.content_revision)
            {
                (*textures_ptr)[index].UpdateTexture(render_manager, page.pixels, {page.width, page.height});
                page.uploaded_revisions[&render_manager] = page.content_revision;
            }
        }
        return result;
    }

    int FontFaceLayer::GetNumTextures() const
    {
        return (int)textures_ptr->size();
    }

    void FontFaceLayer::ReleaseTextures(RenderManager& render_manager)
    {
        for (const auto& source : textures_owned)
        {
            source.ReleaseTextures(render_manager);
        }
        for (auto& page : pages)
        {
            page.uploaded_revisions.erase(&render_manager);
        }
    }

    ColourbPremultiplied FontFaceLayer::GetColour(float opacity) const
    {
        return colour.ToPremultiplied(opacity);
    }

}
