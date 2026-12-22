# VisoLoom roadmap

For contributors preparing a first public build. The goal is for a designer to install VisoLoom, render a saved view and reopen a trustworthy comparison without help. The [first render guide](first-render.md) describes the development build available from source.

## Current implementation sequence

| Milestone | Evidence needed before distribution |
| --- | --- |
| First use | Install on a clean machine, open the panel, configure one destination and finish the [pavilion study](../examples/pavilion.md). Repeat after a Rhino restart. |
| Render reliability | Exercise cancellation during startup and sampling, low memory, interrupted downloads and a failed save. Check that Rhino stays usable, the next render works and a paid job never silently resubmits. |
| Design fidelity | Compare the same named views in sketch and realistic presets. Record changes to geometry and finishes separately from drawing quality. |
| Platform support | Record the Rhino version, OS, processor, graphics hardware and exact route tested. Separate native macOS, native Windows, Wine and remote server results. |
| Distribution | Verify a clean install, upgrade and removal for each advertised platform. Check [third-party notices](legal/third-party-dependencies.md), model download terms and the source corresponding to each binary. |

Keep the plug-in, local runtime and weights distinct in the installation instructions. A cloud user should be able to start without downloading model weights. A local user needs a clear installation path for the runtime and a visible choice of where compatible weights live. See [engine packaging](development/engine-productization-plan.md) and [server setup](architecture/your-server.md).

## Next: validate capture and everyday use

Run the [Rhino acceptance checks](development/plugin-smoke-test.md) with a saved document. Test a Named View, a clipped section and a custom display mode. Check **Custom** with **Lock** on and off. Compare all four frame edges after generation, including a model size that requires padding. See [framing](adr/0030-safe-frame-framing.md).

Save the model, reopen it and use **Compare** on an earlier result after changing the camera. Move the model together with its default render folder. Repeat with a missing source and an unwritable destination. Confirm the panel identifies temporary images and makes recovery possible. See [project render storage](adr/0034-project-render-index.md).

## Proposed context review

See the [depth and material region comparison](providers/spatial-guidance.md) for model support and the first matched Rhino experiment.

The image is the primary reference. Cloud requests include a bounded summary of camera, frame, units, clipping and materials. OpenAI can also receive names and descriptions when enabled. The local FLUX path uses compact instructions. A field in the local scene record does not establish that the image model receives it.

Start with the [pavilion](../examples/pavilion.md). Compare one capture at a fixed size, model and seed where supported. Test the current instructions first, then change one material cue at a time. Check whether timber stays on the back wall, whether the open bay remains clear and whether the two posts move. Repeat on a clipped section, an interior with glass and a small object with a visible joint. Record the prepared image, exact instructions, model version and sampling settings with each comparison outside Git.

Rhino’s legacy diffuse swatch can differ from a rendered texture. Eligible objects may be off screen or occluded, and the material list does not locate them in the image. Evaluate [material appearance](architecture/material-appearance.md) and matched display modes before adding more metadata or additional images.

## Model coverage

Test the same views locally and through each advertised provider. Keep model discovery, successful generation and visual quality as separate results. Confirm the exact model is restored with the project and an unavailable choice never silently changes provider. Use the [model selection plan](development/model-selection-plan.md), [local editor research](providers/local-image-editors.md) and [FLUX 3 review](providers/flux3-klein.md) for the adapter decisions.

### Additional image connections

Validate [named image connections](architecture/image-gateways.md) with the same saved view and reference image. Record model discovery and successful editing separately. [Amber](architecture/amber-image-editing.md) is on hold pending public API support for reference edits.

## Rhino material collection

The material collection and asset browser are two areas of the planned [VisoLoom Library](ux/library.md). The core rendering workflow remains the current priority. The Library's panel placement and navigation are deferred until a usable collection can be tested in Rhino. The [asset production plan](development/library-asset-production-plan.md) sequences the first collection milestone and its extraction prerequisites.

**Planned, not implemented.** Add a curated material collection alongside the geometry assets. Materials must look useful in Rhino before image generation: a concrete finish should already communicate its color, grain, roughness and scale. A short description supplies additional architectural intent, such as fine board marking or warm mineral render. Avoid an appearance workflow based on arbitrary placeholder colors plus material labels.

Use ordinary Rhino render materials and texture mappings. A small browser may provide discovery and an explicit **Add to Rhino** action; assignment and subsequent editing stay in Rhino's Materials panel. Imported materials remain editable and useful without VisoLoom. Users can use their own materials and any suitable existing libraries without catalogue or quantity restrictions. Assigning or replacing a material is an intentional model edit with Rhino undo; capture never reassigns it. Rhino already supports [material-library import and PBR creation from texture files](https://docs.mcneel.com/rhino/8mac/help/en-us/commands/materials.htm); evaluate native `.rmtl` content before inventing another format or editor.

Begin with a few differentiated concrete finishes, plaster, timber and planting materials used by the first asset fixtures. Include clear real-world mapping guidance and useful editable defaults. Check repeat seams, texture resolution, color, roughness/bump where supported, transparent foliage and performance in the chosen capture mode. Preview the actual Rhino appearance. Verify texture packaging, relinking and save/reopen behavior before distributing the collection.

Record source, creator, revision, adaptations and redistribution rights for every material and texture set, following the asset rights process below. No textures, thumbnails or material library have been downloaded or bundled by this plan. The captured image may show textures; sending their raw maps or separate reference swatches remains a distinct, explicitly supported and authorized provider operation.

## Lightweight asset browser

**Planned, not implemented.** Build a purpose-built asset library whose objects already look close to the intended result in Rhino. Lightweight means optimized, recognizable 3D assets with useful geometry and materials. A tree should already read as the chosen kind of tree; a shrub should have credible shape, volume and foliage. The image model refines this visible appearance using extra information. Begin with plants: trees, shrubs and low planting. People and furniture can follow once the placement and depiction workflow works well.

Creating that library is substantial product work alongside the browser: asset creation or sourcing, geometry cleanup, materials, variations, optimization, thumbnails, rights records and visual acceptance. Grow a coherent VisoLoom collection over time, rather than assuming a few generic symbols can supply enough information for a reliable rendering.

### Interaction

Use a small native browser with search, a few categories, clear thumbnails and **Insert into Model**. The designer chooses a plant and an appearance or growth variation, places it in Rhino, and uses ordinary Rhino move, rotate, scale, layers and block tools afterwards. Assets remain useful when VisoLoom is closed. Keep this out of the primary capture controls; the [Library UX plan](ux/library.md) compares a shared panel and a separate dock.

Use shared, embedded Rhino block definitions containing optimized meshes with credible silhouette, branching, canopy and foliage distribution. Use ordinary Rhino materials to establish color and surface appearance. Define real units and a useful ground-level insertion point. Reuse one definition across instances. Start with a handful of predictable variations; record the selected variation rather than randomizing it on each render. Evaluate transparency, leaf cards and billboards separately because their appearance and section behavior depend on the view and display mode. This is a proposed design based on Rhino's existing [block workflow](https://docs.mcneel.com/rhino/8mac/help/en-us/commands/block.htm).

Insertion is an intentional model edit and must participate in Rhino undo. Capture remains read-only. Do not add a second camera, material editor, placement system or separate scene database.

### Information for the image model

Give each asset a stable identifier and revision. Store a short description with the definition, and selected species, growth, appearance and variation with each instance. Prototype the editable instance values through Rhino Attribute User Text, which Rhino already uses for [block attributes](https://docs.mcneel.com/rhino/8mac/help/en-us/commands/converttexttoblockattribute.htm). Confirm how definition metadata, copies and instance overrides survive editing before fixing the storage format.

Extend scene extraction to resolve asset instances and their transforms. Package only the visible reference, bounded descriptions and any validated aligned control passes the adapter uses. Do not upload asset meshes, local paths or the complete `.3dm` by default. User-authored asset descriptions follow the same privacy rules as layer and material names.

The Rhino asset supplies **placement, scale, form and a first visual appearance**. Its description adds information such as species, growth, leaf character and season. The captured asset should already be a useful reference before any image generation. Text alone cannot reliably bind a plant description to a particular pixel region. Evaluate aligned object/semantic masks and projected bounds, with explicit provider support. Test placement, scale, variety and overlap in the final image. The model should aim to retain the selected species and appearance as well, but these are benchmark criteria, not guarantees. Asset depiction must not authorize invented architecture or unintended changes to context.

The current slice does not yet resolve nested blocks or capture asset-specific metadata. This plan requires that extraction work; it is not a claim that the existing adapter already supports it.

### Assets and rights

Begin with a small, locally available collection of finished assets with clear provenance, then expand it into a larger consistent library. Sources can include original modelling, suitably licensed existing assets and AI-assisted creation. Keep a record per asset: creator, source or generation process, revision, units, dimensions, mesh size, license evidence and adaptations. Set file-size and triangle budgets after measuring a planting-heavy scene. Generate our own browser thumbnails from the actual Rhino assets.

AI-assisted creation must produce usable 3D geometry and materials. A generated image can be a design reference, but it is not an insertable Rhino asset. Evaluate a separate mesh-generation or reconstruction workflow, then clean up geometry, simplify detail, repair normals, establish units/pivot and prepare materials. Review its tool, model and output terms before choosing a service. Keep that production workflow outside the lightweight Rhino plug-in; no asset-generation runtime is included now.

Whether created manually, generated or sourced, every asset needs checks in Rhino: recognizable appearance without image generation, several camera angles, expected scale, correct normals/materials, clipping, save/reopen and acceptable performance with many instances. Preserve the detail that communicates the asset's character when simplifying it. Image-model enhancement is an additional acceptance test after these basics work.

[Poly Haven](https://polyhaven.com/license) is a candidate source for assets or reference: its asset license is CC0, while website content and access terms are separate. Evaluate individual models for suitability and simplify them where useful; do not assume every source model is lightweight. A future live connection must separately review its [API terms](https://github.com/Poly-Haven/Public-API/blob/master/ToS.md). Asset rights, API access and the license of a provider's code are separate questions. No external asset collection or API integration has been added.

Keep asset rights independent from VisoLoom's own GPL-3.0-or-later source licence ([licence status](legal/licensing-status.md)). Do not copy restricted catalogue thumbnails or bundle assets whose redistribution rights are unclear. No new runtime dependency is needed to record this plan.

### First asset milestone

Produce three recognizable plant types with a few variations, including their actual geometry and Rhino materials. Include a small set of representative architectural materials on adjacent building surfaces. Test one tree, a row of trees and dense mixed planting in perspective, parallel and section views. Assess the unprocessed Rhino appearance first, then compare image-model refinement. Compare model weight, placement speed, ordinary Rhino editing, undo and fidelity. Use the results to choose the browser layout, asset detail budget, metadata contract and control-pass strategy before expanding the catalogue. Plan asset and material production as sustained work.
