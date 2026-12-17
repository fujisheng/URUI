#pragma once

#include "ResourceContext.h"

#include "Element.h"

namespace URUI
{

    class Context;
    class Stream;
    class DocumentHeader;
    class ElementText;
    class StyleSheet;
    class StyleSheetContainer;
    class DocumentFontContext;
    enum class NavigationSearchDirection;

    /** ModalFlag controls the modal state of the document. */
    enum class ModalFlag
    {
        // Remove modal state.
        None,
        // Set modal state, other documents cannot receive focus.
        Modal,
        // Modal state unchanged.
        Keep,
    };
    /** FocusFlag controls the focus when showing the document. */
    enum class FocusFlag
    {
        // No focus.
        None,
        // Focus the document.
        Document,
        // Focus the element in the document which last had focus.
        Keep,
        // Focus the first tab element with the 'autofocus' attribute or else the document.
        Auto,
    };
    /** ScrollFlag controls whether an element is scrolled into view when showing the document. */
    enum class ScrollFlag
    {
        // Never scroll.
        None,
        // Scroll the focused element into view, if applicable.
        Auto,
    };

    /**
    Represents a document in the dom tree.
 */

    class URUI_CORE_API ElementDocument : public Element
    {
    public:
        bool SynchronizeSequenceLayout();
        URUI_RTTI_DeclareWithParent(ElementDocument, Element)

        ElementDocument(const String& tag);
        virtual ~ElementDocument();
        PropertySpecification& GetStyleSpecification();
        const PropertySpecification& GetStyleSpecification() const;
        const SharedPtr<PropertySpecification>& GetStyleSpecificationStorage() const
        {
            return style_specification;
        }
        const SharedPtr<PropertySpecification>& EnsureMutableStyleSpecificationStorage();
        uint64_t GetCompiledIdentity() const
        {
            return compiled_identity;
        }
        void SetCompiledIdentity(uint64_t identity)
        {
            compiled_identity = identity;
        }
        DocumentFontContext& GetFontContext();
        const SharedPtr<ResourceContext>& GetResourceContext() const
        {
            return resource_context;
        }
        void SetResourceContext(SharedPtr<ResourceContext> resources);
        FileInterface* GetResourceFileInterface() const;
        uint64_t GetEffectStructureRevision() const noexcept
        {
            return effect_structure_revision;
        }
        void NotifyEffectStructureChange() noexcept
        {
            if (!++effect_structure_revision)
            {
                ++effect_structure_revision;
            }
        }
        uint64_t GetLayoutVersion() const noexcept
        {
            return layout_version;
        }
        uint64_t GetSyncVersion() const noexcept
        {
            return sync_version;
        }
        void BumpSyncVersion() noexcept
        {
            if (!++sync_version)
            {
                ++sync_version;
            }
        }
        void BumpLayoutVersion() noexcept
        {
            if (!++layout_version)
            {
                ++layout_version;
            }
            BumpSyncVersion();
        }
        uint64_t GetRenderVersion() const noexcept
        {
            return render_version;
        }
        void BumpRenderVersion() noexcept
        {
            if (!++render_version)
            {
                ++render_version;
            }
        }
        bool CanSkipSynchronizeGeometry() const noexcept
        {
            return native_idle_sync_version != 0 && native_idle_sync_version == sync_version;
        }
        void MarkSynchronizeGeometryComplete() noexcept
        {
            native_idle_sync_version = sync_version;
        }
        int GetBackdropFilterElementCount() const noexcept
        {
            return backdrop_filter_element_count;
        }
        void AdjustBackdropFilterElementCount(int delta) noexcept
        {
            backdrop_filter_element_count += delta;
        }

        /// Process given document header
        bool ProcessHeader(const DocumentHeader* header);
        bool ProcessCompiledHeader(const String& source, const String& title,
                                   SharedPtr<PropertySpecification> specification,
                                   SharedPtr<StyleSheetContainer> styles);
        const String& GetResourceError() const
        {
            return resource_error;
        }

        /// Returns the document's context.
        Context* GetContext();

        /// Sets the document's title.
        void SetTitle(const String& title);
        /// Returns the title of this document.
        const String& GetTitle() const;

        /// Returns the source address of this document.
        const String& GetSourceURL() const;

        /// Returns the document's compiled style sheet.
        /// @note The style sheet may be regenerated when media query parameters change, invalidating the pointer.
        const StyleSheet* GetStyleSheet() const override;
        /// Reload the document's style sheet from source files.
        /// Styles will be reloaded from <style> tags and external style sheets, but not inline 'style' attributes.
        /// @note The source url originally used to load the document must still be a valid HTML document.
        void ReloadStyleSheet();

        /// Returns the document's style sheet container.
        const StyleSheetContainer* GetStyleSheetContainer() const;
        const SharedPtr<StyleSheetContainer>& GetStyleSheetContainerStorage() const
        {
            return style_sheet_container;
        }
        /// Sets the style sheet this document, and all of its children, uses.
        void SetStyleSheetContainer(SharedPtr<StyleSheetContainer> style_sheet);
        void RefreshStyleProperties(float dp_ratio, Vector2f vp_dimensions)
        {
            UpdateProperties(dp_ratio, vp_dimensions);
        }

        /// Brings the document to the front of the document stack.
        void PullToFront();
        /// Sends the document to the back of the document stack.
        void PushToBack();

        /// Show the document.
        /// @param[in] modal_flag Flag controlling the modal state of the document, see the 'ModalFlag' description for details.
        /// @param[in] focus_flag Flag controlling the focus, see the 'FocusFlag' description for details.
        /// @param[in] scroll_flag Flag controlling scrolling, see the 'ScrollFlag' description for details.
        /// A host may skip the update only after preparing the candidate before publication.
        void Show(ModalFlag modal_flag = ModalFlag::None, FocusFlag focus_flag = FocusFlag::Auto,
                  ScrollFlag scroll_flag = ScrollFlag::Auto, bool update_document = true);
        /// Hide the document.
        void Hide();
        bool IsPresented() const
        {
            return presented;
        }
        void SetStackOrder(int layer, int order);
        int GetPresentationLayer() const
        {
            return presentation_layer;
        }
        int GetPresentationOrder() const
        {
            return presentation_order;
        }
        /// Close the document.
        /// @note The destruction of the document is deferred until the next call to Context::Update().
        void Close();

        /// Creates the named element.
        /// @param[in] name The tag name of the element.
        ElementPtr CreateElement(const String& name);
        /// Create a text element with the given text content.
        /// @param[in] text The text content of the text element.
        ElementPtr CreateTextNode(const String& text);

        /// Does the document have modal display set.
        /// @return True if the document is hogging focus.
        bool IsModal() const;

        /// Finds the next tabbable element in the document tree, starting at the given element, possibly wrapping around the document.
        /// @param[in] current_element The element to start from.
        /// @param[in] forward True to search forward, false to search backward.
        /// @param[in] wrap_around True to continue searching wrapping around the document root.
        /// @return The next tabbable element, or nullptr if none could be found.
        Element* FindNextTabElement(Element* current_element, bool forward, bool wrap_around = true);

        /// Updates the document, including its layout. Users must call this manually before requesting information such as
        /// the size or position of an element if any element in the document was recently changed, unless Context::Update
        /// has already been called after the change. This has a performance penalty, only call when necessary.
        void UpdateDocument();

    protected:
        /// Repositions the document if necessary.
        void OnPropertyChange(const PropertyIdSet& changed_properties) override;

        /// Processes any events specially handled by the document.
        void ProcessDefaultAction(Event& event) override;

        /// Called during update if the element size has been changed.
        void OnResize() override;

        /// Returns whether the document can receive focus during click when another document is modal.
        bool IsFocusableFromModal() const;
        /// Sets whether the document can receive focus when another document is modal.
        void SetFocusableFromModal(bool focusable);

    private:
        uint64_t compiled_identity = 0;
        uint64_t effect_structure_revision = 1;
        uint64_t layout_version = 1;
        uint64_t sync_version = 1;
        uint64_t render_version = 1;
        /// Searches forwards or backwards for a focusable element in the given subtree.
        Element* SearchFocusSubtree(Element* element, bool forward);
        /// Searches children of the given subtree for a focusable child.
        Element* SearchFocusSubtreeChildren(Element* element, bool forward);
        /// Find the next element to navigate to, starting at the current element.
        Element* FindNextNavigationElement(Element* current_element, NavigationSearchDirection direction,
                                           const Property& property);

        /// Sets the dirty flag on the layout so the document will format its children before the next render.
        void DirtyLayout() override;
        /// Returns true if the document has been marked as needing a re-layout.
        bool IsLayoutDirty() override;

        /// Notify the document that media query-related properties have changed and that style sheets need to be re-evaluated.
        void DirtyMediaQueries();

        /// Updates all sizes defined by the 'vw' and the 'vh' units.
        void DirtyVwAndVhProperties();

        /// Updates the layout if necessary.
        void UpdateLayout();

        /// Updates the position of the document based on the style properties.
        void UpdatePosition();
        /// Retries presentation focus after a transient allocation failure.
        void UpdatePendingPresentation();
        /// Sets the dirty flag for document positioning
        void DirtyPosition();

        String title;
        String source_url;

        SharedPtr<StyleSheetContainer> style_sheet_container;
        SharedPtr<PropertySpecification> style_specification;
        bool owns_style_specification = false;
        UniquePtr<DocumentFontContext> font_context;
        SharedPtr<ResourceContext> resource_context;
        String resource_error;

        Context* context;

        bool modal;
        bool presented = false;
        FocusFlag pending_focus = FocusFlag::None;
        ScrollFlag pending_focus_scroll = ScrollFlag::Auto;
        bool pending_show = false;
        int presentation_layer = 0;
        int presentation_order = 0;
        bool focusable_from_modal;

        bool layout_dirty;
        bool position_dirty;
        bool opaque_native_rendering = false;
        int backdrop_filter_element_count = 0;
        // 0 表示尚未证明静态，最大值表示正在更新；只保存文档代际，不保存节点快照。
        uint64_t native_idle_update_revision = 0;
        uint64_t native_idle_sync_version = 0;

        friend class URUI::Context;
        friend class URUI::Factory;
        friend class URUI::Element;
    };

}
