#pragma once

#include "CompiledFilterShader.h"
#include "DrawParameters.h"
#include "Header.h"
#include "Mesh.h"
#include "Texture.h"
#include "UniqueRenderResource.h"

namespace URUI
{

    class RenderManager;

    /**
    A representation of geometry to be rendered through its underlying render interface.

    A unique resource constructed through the render manager.
 */
    class URUI_CORE_API Geometry final
        : public UniqueRenderResource<Geometry, StableVectorIndex, StableVectorIndex::Invalid>
    {
    public:
        enum class ReleaseMode
        {
            ReturnMesh,
            ClearMesh
        };

        Geometry() = default;

        void Render(Vector2f translation, Texture texture = {}, const CompiledShader& shader = {},
                    const DrawParameters& parameters = {}) const;

        Mesh Release(ReleaseMode mode = ReleaseMode::ReturnMesh);

        const Mesh& GetMesh() const;
        bool MatchesMesh(const Mesh& other) const;

    private:
        Geometry(RenderManager* render_manager, StableVectorIndex resource_handle);
        friend class RenderManager;
    };

}
