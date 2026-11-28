# VisoLoom roadmap

The local slice proves the scene and service boundary. The OpenAI editing adapter and native Settings are implemented, with a first real generation and PNG export completed; the Google, xAI and BFL adapters are wired for account-listed selection, and BFL renders through its documented FLUX 3 profiles (2026-11-25). Named Views, custom native display styles and two-point capture have initial Mac host evidence. UX and geometry preservation guide the next work; the phases are checkpoints, not recurring approval steps. See the [implementation review](development/phase-4-review.md) for remaining host and appearance checks.

## Current implementation sequence

The [render workflow plan](development/render-workflow-plan.md) brings the latest Rhino feedback into one sequence covering the model picker, image toolbar and recent-render gallery, durable source/result pairs, and automatic local engine startup with memory checks. It links to the separate fidelity, packaging, self-hosting and Library milestones. Use it for the current Render work and the sections below for the broader track history.

## Next: validate capture and everyday use

Run the [Rhino acceptance checklist](development/plugin-smoke-test.md) on supported Apple Silicon and Windows hosts. Observe the first connection, view and resolution readouts, capture, source/result comparison, cancellation, reconnect and save. Test architectural sections, clipping, material inheritance and instance visibility. Measure pauses and memory at larger sizes. Fix confusing interactions and extraction gaps before adding more controls.

Continue validating the user's custom rendered display style with ambient occlusion and edges, which is now supported for capture. Its frame has initial native evidence; visible textures, line widths, AO, sun/scene shadows and clipping need broader appearance checks. Include deliberately chosen material tones and real-world texture scale in authored fixtures; aim for the desired appearance in Rhino before image editing. See the [reference-image strategy](architecture/proposed-architecture.md#reference-image-and-visible-intent).

## Capture preview and next UX work

Keep the current Rhino display style as the default. Do not label another style as producing the best result without matched scene comparisons. A future optional VisoLoom style could provide restrained edges, materials and lighting, while leaving custom Rhino styles available.

**Preview view** is implemented locally, with the source image, chosen view/style, dimensions, capture time and prompt review before submission. Render uses the reviewed image/prompt without recapturing. Changed inputs and a previous submission require Update preview. Enlarge now supports Fit, display-pixel 100%, zoom and pan. Completed results have a large source/result toggle using the unpadded original capture. The source-linked viewer passed an authored Mac fixture; registered-panel acceptance, broader DPI/themes and Windows UI remain next work. See [ADR 0015](adr/0015-preview-before-submission.md) and [ADR 0019](adr/0019-result-inspection-and-saving.md). Browsing a view must remain read-only; showing a Named View stays an explicit Rhino action.

The latest interview direction keeps one ordinary Render workflow for local and cloud models. No draft/final stage is planned: a smaller generation is not assumed to predict a later generation. Prioritise automatic durable PNG saving and an optional additional output folder, with explicit save failures and no regeneration. Those paths are implemented with fixture tests; full native saving/folder-selection checks remain open. Settings → Models presents the two implemented editing paths with strengths, hardware fit, storage and local/cloud location. Read-only setup reports explain preparation, verification, edit acceptance and the remaining live connection check for existing folders. Cancellable preparation/activation and clean-machine installation remain next work; catalogue choices are separate from ready rendering models.

The first panel polish grouped View, Image, Output size, Preview and render, and Result; Settings holds connection details. A read-only Named View browser provides local composition thumbnails. The exact upload comes from Preview view after explicit Show. Narrow-label wrapping, compact unused states and collapsible prompt controls are implemented; full docked-panel, keyboard, themes and Windows checks remain open. See [ADR 0016](adr/0016-panel-and-named-view-browser.md). Next framing work should make safe frames and independent output ratios explicit without silently changing the saved camera.

The November refinement uses View → Representation → Model → Prompt → Output size, one status area, and Settings pages for Models, Connections and Image saving. Technical setup is collapsed. Save warnings belong to the recorded result and must remain visible when revisiting it, including when just one copy failed. See the [current panel notes](ux/panel-wireframe.md#settings-and-shared-wording--2026-11-12).

Keep the compact view selector and read-only thumbnail browser; saved view editing stays in Rhino's Named Views panel. Browsing thumbnails communicate view identity and do not replace an up-to-date capture preview. Broader lighting/clipping fidelity, full docked-panel acceptance and Windows validation remain open.

Custom export dimensions currently follow the selected view. Editing one side sets the other from the viewport ratio, rounded to the nearest pixel. See [ADR 0023](adr/0023-linked-export-dimensions.md).

For independent dimensions, add **Lock to viewport ratio** to Custom and keep it on by default. With the lock off, keep both typed dimensions and show their aspect ratio as a centered safe frame inside the selected Rhino view. The designer composes with Rhino's existing viewport or Named View, then reviews the image inside that frame before rendering. The first version should frame a subset of the visible view, with the edges outside the frame visibly excluded. An option to fit the whole view with borders can be evaluated separately. Rhino's own [Safe Frame](https://docs.mcneel.com/rhino/8/help/en-us/properties/safeframe.htm) is the interaction reference. The implementation is sequenced by the [safe-frame plan](development/framing-safe-frame-plan.md).

Prototype capture from the safe frame on the original Rhino 8.0 SDK. If direct window capture changes the projection or display appearance, test extracting the visible rectangle from the validated viewport capture and scaling it uniformly. Use a single rectangle for the overlay, captured reference and comparison. Validate landscape, square and portrait frames against visible landmarks in perspective, two-point and parallel views, including named views and clipped scenes. The overlay must stay out of the source image, and the document, camera and Rhino render settings must be preserved. Model limits still apply to native generation, with the final PNG sized to the two requested dimensions within VisoLoom's export limits.

## Proposed context review

The OpenAI adapter currently sends one prepared image and a composed prompt with bounded camera, frame, units, clipping and material summaries. Layer/material names are opt-in. The local reference server is a capture test, not a FLUX image integration; its receipt of a manifest is not evidence that FLUX would use every field.

The current material colour comes from Rhino's legacy `Material.DiffuseColor`, stored as `BaseColorSrgb`. It is not a texture average or a resolved PBR appearance. Material summaries describe eligible objects, including potentially off-screen or occluded ones, and have no proven pixel mapping. Preserve the image as the appearance authority; do not turn these colours into replacement instructions.

Evaluate a concise OpenAI prompt against the current detailed context on the same representative scenes. Keep the complete scene snapshot and numeric camera/frame information locally for capture validation and history regardless of which fields the provider prompt uses. Test explicit preservation instructions and supported, spatially meaningful context before assuming that more JSON improves fidelity. Proposed prompt reduction must refine the existing [first OpenAI adapter decision](adr/0012-first-openai-image-edit.md) explicitly; the uploaded fields remain unchanged; the prompt now identifies legacy colour swatches explicitly. See the [material appearance review](architecture/material-appearance.md) for the proposed texture-summary experiment. Define future local-model conditioning around the actual endpoint's capabilities rather than sending the same context by default.

## Next: validate the first real image integration

The [model selection implementation plan](development/model-selection-plan.md) defines project pins, model discovery, compatibility updates, and the rollout for local and cloud providers.

The planned local catalogue gives designers an entry-level recommendation, newer FLUX models and larger workstation options through the same Render workflow. Some weights are offered directly and others come from their publisher. The [local editor research](providers/local-image-editors.md) covers competition sketches, photorealism, material studies, hardware, and commercial use. [Catalogue and installation plan](adr/0022-engine-bundling-and-one-click-model-install.md#local-download-catalogue) The [engine productization plan](development/engine-productization-plan.md) sequences the install flow, per-platform runner qualification and the measured hardware budgets.

The [FLUX 3 Image Klein review](providers/flux3-klein.md) records its separate captioning requirements and the limits of the native-runner spike. The local adapter now exists; controlled architectural comparisons and hardware validation remain necessary.

Use the implemented OpenAI adapter with explicit cloud opt-in and secure credentials. Build on the successful first real requests before broadening provider scope. The [updated provider review](providers/current-capabilities.md) identifies Google Nano Banana as the next comparison candidate and xAI as another image-edit option, with separate framing/size validation required; neither is implemented. Benchmark openings, stairs, section voids, proportions and complete-frame composition separately from visual style. Preserve architecture in every representation mode; vegetation interpretation may change its drawn appearance while retaining its location, scale and overall mass. A model's nondeterminism does not relax that objective.

See the [implementation review](development/phase-4-review.md#recommended-first-real-image-integration) for the current first-provider recommendation. Add aligned structural passes only where the chosen adapter can meaningfully consume them. Sending an arbitrary extra image does not establish spatial control.

Benchmark the custom AO/edge capture against a matched view with restrained linework and deliberate lighting. Add a completed conventional-render comparison only once its input path is validated. Measure material appearance, planting character and shadow retention alongside geometry; do not assume one display style is best for every model or representation. Full lighting provenance and complex material/texture extraction need separate implementation work.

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
