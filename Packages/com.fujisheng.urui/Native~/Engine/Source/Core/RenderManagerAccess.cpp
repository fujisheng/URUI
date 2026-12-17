#include "RenderManagerAccess.h"
#include "../../Include/URUI/Core/Texture.h"
#include "TextureDatabase.h"

namespace URUI
{

    Vector2i RenderManagerAccess::GetDimensions(RenderManager* render_manager, TextureFileIndex texture)
    {
        return render_manager->texture_database->file_database.GetDimensions(render_manager->render_interface, texture);
    }

    Vector2i RenderManagerAccess::GetDimensions(RenderManager* render_manager, StableVectorIndex callback_texture)
    {
        return render_manager->texture_database->callback_database.GetDimensions(
            render_manager, render_manager->render_interface, callback_texture);
    }

    void RenderManagerAccess::Render(RenderManager* render_manager, const Geometry& geometry, Vector2f translation,
                                     Texture texture, const CompiledShader& shader, const DrawParameters& parameters)
    {
        render_manager->Render(geometry, translation, texture, shader, parameters);
    }

    void RenderManagerAccess::GetTextureSourceList(RenderManager* render_manager, StringList& source_list)
    {
        render_manager->GetTextureSourceList(source_list);
    }

    const Mesh& RenderManagerAccess::GetMesh(RenderManager* render_manager, const Geometry& geometry)
    {
        return render_manager->GetMesh(geometry);
    }

    bool RenderManagerAccess::MatchesMesh(RenderManager* render_manager, const Geometry& geometry, const Mesh& other)
    {
        return render_manager->MatchesMesh(geometry, other);
    }

    bool RenderManagerAccess::UpdateCallbackTexture(RenderManager* render_manager, const CallbackTexture& texture,
                                                    Span<const byte> source, Vector2i dimensions)
    {
        return render_manager->UpdateCallbackTexture(texture, source, dimensions);
    }

    bool RenderManagerAccess::ReleaseTexture(RenderManager* render_manager, const String& texture_source)
    {
        return render_manager->ReleaseTexture(texture_source);
    }

    void RenderManagerAccess::ReleaseAllTextures(RenderManager* render_manager)
    {
        render_manager->ReleaseAllTextures();
    }

    void RenderManagerAccess::ReleaseAllCompiledGeometry(RenderManager* render_manager)
    {
        render_manager->ReleaseAllCompiledGeometry();
    }

}
