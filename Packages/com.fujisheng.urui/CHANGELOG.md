# Changelog

## 0.9.0-preview.1 — Linear Pipeline, Native ABI15, VirtualListLayout & Unity Input System

- **Linear-Only Color Pipeline & ABI15**: Standardized URUI Core and URUI Effect strictly on Unity Linear color space (`QualitySettings.activeColorSpace == ColorSpace.Linear`), removing legacy Gamma shader/test branches and obsolete debug directories. Upgraded native bridge to **ABI15 / render-plan9 / element4 / 177 production exports** across all 7 target platforms (`macOS ARM64/x86_64`, `Windows x86_64`, `Android ARM64/x86_64`, `iOS ARM64`, `WebGL wasm32`).
- **Rendering, Glyph Atlas & Cold-Start Optimizations**:
  - Switched dynamic CJK/font glyph atlases to A8 monochrome R8 shelf packing with per-frame `resourceSerial` polling suppression, cutting glyph atlas VRAM and upload overhead by 75%–93.75%.
  - Added 4-compile hysteresis caching (`prevStaticLayerStates`) for static image/filter layers, single-leaf opacity fast paths, text-fit convergence optimizations, and anti-cost-shifting conservation benchmarks (`Tools/Performance/compare_conservation.py`).
- **General Virtual List Architecture**: Added engine-agnostic `VirtualListLayout` and `VirtualListController` supporting vertical/horizontal flow, multi-column grids, positive/negative spacing, and variable item sizes.
- **Unity Input System, Spatial Navigation & TouchScreenKeyboard**:
  - Decoupled `SurfaceInput` polling behind `ISurfaceInputSource` and `UnityInputBackend` (`Auto`, `InputSystem`, `Legacy`, `Custom`) with `#if ENABLE_LEGACY_INPUT_MANAGER` isolation so `URUI.Runtime` maintains zero hard package dependencies and zero legacy `UnityEngine.Input` calls under Input System Only builds.
  - Added conditional assembly `URUI.InputSystem` providing `InputSystemSurfaceInputSource` (zero-GC Mouse/Touchscreen/Pen/Keyboard polling, Touch -> Pen -> Mouse arbitration, same-frame tap handling, cross-platform wheel normalization, keyboard hot-swap, UTF-16 surrogates, explicit OS IME lifecycle) and `InputActionSurfaceInputSource` (`InputActionMap`/`InputActionAsset` navigation repeat and cooperative text editing).
  - Added zero-GC geometric spatial navigation (`SurfaceInput.Navigate`), `Submit()`, `Cancel()`, and `VirtualKeyboardController` for mobile `TouchScreenKeyboard` editing/submission/cancel restoration.
  - Migrated **Tideglass Beacon** shortcuts in `TideglassDemo` to URUI `KeyDownEvent` callbacks for full compatibility with Input System Only projects.
- **Play Mode Live Reload & Teardown Stability**: Added Unity Editor Play Mode HTML/CSS hot reload (including `EffectLiveReloadMount`), froze `UnityUIClock` during Play Mode application quit teardown, fixed wasm32 event size alignment, and deferred URP RenderGraph draws when hitting full submission budget.

## 0.8.0-preview.1 — Native ABI14, rendering statistics and Tideglass Beacon

- Upgraded native bridge to **ABI14 / render-plan9 / element4 / 173 production exports** across all 7 target platforms with unified memory safety fixes across native layout, GPU resource fences, `UnityUIClock`, and cached render layers.
- Added public `Surface.GetRenderingStatistics()` returning `SurfaceRenderingStatistics` in both Unity Editor and release Players (`Ready`, `LoadedDocuments`, `RecordedGeometryDraws`, `NativePlanCommandCount`, `NativePlanGeometryBytes`, `NativePlanFrameBytes`, `GeometryUploadBytes`, `ParameterUploadBytes`, `ParameterCopyBytes`).
- Added AOT `CompiledDocumentAsset` compilation (`CompiledDocumentCompiler.CompileAndSave`), template cloning (`<template>` + `CloneContentTo`), and compiled query snapshots.
- Shipped **Tideglass Beacon** as the Core package sample and in the standalone URP project. Open it with **Tools → URUI → Open Tideglass Beacon Sample** to try crew selection, station management, equipment and combat. The bilingual project homepage includes a recording of the sample running in Unity.

## 0.7.1-preview.1 — Visual Fixes

- Preserved HTML `hidden` state in shared text layout; unified standard `border-image` rendering with image effects without extra overlays.
- Improved glyph `dilate` color preservation and subpixel `px`/`em` outlines, plus source dimension validation diagnostics.

## 0.7.0-preview.1 — Profiler-Driven Runtime Optimizations

- Converted paint callback windows and `EffectFrame` to generation-guarded readonly structs; removed per-call deferred closures and duplicated native sync calls.
- Introduced native frame memcmp stability tracking, `UnityUIClock` monotonic sub-microsecond rounding guard, and strict GPU-fence resource retirement.

## 0.6.1-preview.1 & 0.6.0-preview.1 — Default Control Skins & 8-Texture Batching

- Unified 8-texture slot shader batching across images and glyphs, spatial overlap-aware sorting, and UGUI-compatible neutral default control skins with `@supports` preview selection.

## 0.4.0-preview.1 — 0.2.0-preview.1 — Core HTML/CSS Engine & Controls

- Established shared `Surface` + multi-`Document` architecture, `ImageAsset` zero-copy GPU borrowing, typed UI controls, virtualized `ListView`, synchronous event propagation, and multi-platform plugin pipeline.
