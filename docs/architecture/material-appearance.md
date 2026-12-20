# Material appearance and model context

For designers and developers checking whether an image still describes the Rhino model.

## What determines the image

A [path tracer](https://pbr-book.org/4ed/Light_Transport_I_Surface_Reflection/Path_Tracing) estimates the light reaching the camera by sampling paths through the scene. The geometry determines where each ray intersects a surface. The sampling can be random.

In VisoLoom the image model sees a projection of that scene. For example, the local FLUX.2 model starts with noise and uses the prepared Rhino image and encoded text to guide successive updates. It can infer timber grain from the description of a brown wall. It can also infer a staircase where the designer left an opening. A fixed seed controls the starting noise. It gives the model no measurements of the opening.

Use **Compare** to check where a post meets a slab, whether an opening is still clear and where a finish stops. Check the texture separately. A convincing grain can still have the wrong scale or run onto the next surface.

## Pavilion comparison

The [pavilion](../../examples/pavilion.md) has two steel posts, a pale roof and floor, and a single offset timber wall. The Rhino materials use plain colours. Any grain in the result comes from the model.

Eleven edits used native FLUX.2 klein 4B on Apple Silicon, backend `sdcpp-80c4707-flux2-native-1`, 512 × 384 px, four steps, seed 1 and Material Study revision 1. Each framing used one prepared image. The second framing is a small variation of the same view. The observations below are visual checks.

| Instructions | Observed result | Framings |
| --- | --- | --- |
| Standard preservation and vegetation instructions | Added a staircase and planting. | Both |
| Standard instructions plus three colour swatches | Kept the staircase. | First |
| Standard instructions plus a timber wall cue | Added grain to the wall. The stairs remained. | First |
| Removed just the word “stairs” | The staircase disappeared. A window and planting appeared. | First |
| Preserve visible shapes, openings and material boundaries, with no list of objects or planting | Kept the open bay and both posts. Timber colour spread to the roof. | Both |
| Same, plus “Keep each surface its original colour.” | The roof and floor still took on the wall colour. | Both |
| Same geometry instructions with “Keep the warm timber on the back wall only.” | The slabs stayed pale. Grain followed the back wall and the bay stayed open. | Both |

**Pavilion experiment.** Local native FLUX.2 klein 4B uses the visible geometry wording for the supplied Material Study preset. The wall cue in this experiment was a user instruction. The later opt-in material guidance below generates location-specific notes from Rhino material assignments. Personal presets, other local models and server requests retain their standard instructions.

[Reproduce the comparison](../../DEVELOPMENT.md#check-material-fidelity-in-rhino-for-mac). Before extending the change, check a real staircase, planting and a section cut across several seeds. This study cannot establish whether those features would survive, or predict results for a different model.

## Locating a finish in the view

The [pavilion visibility check](../../tests/native/PavilionVisibility.cs) records the first local experiment. The Render panel offers [Use visible Rhino materials](../first-render.md#use-visible-rhino-materials) for native local FLUX.2 klein 4B with Material Study.

For each of 128 × 96 sample positions, undo the prepared image’s padding, scale and centred crop. Project that point through the [Rhino viewport](https://developer.rhino3d.com/api/rhinocommon/type/rhino.display.rhinoviewport/) and trace the [first mesh intersection](https://developer.rhino3d.com/api/rhinocommon/type/rhino.geometry.intersect.intersection/). Follow the hit face to its object and the object’s material binding. Check the line direction against the camera. The first Mac run traced from the far end and lost the post in front of the wall.

Keep hits separate by object. The roof and floor use the same material, but the space between them is mostly air and timber. A bounding rectangle around both would be misleading. The rectangles in `regions.json` describe the extent of sampled hits. Only the grid records which samples the post obscures.

### Local comparison

Two further FLUX.2 klein 4B edits used the second pavilion reference above, with the same model digest, seed and steps. The only change from the visible geometry baseline was the optional text derived from the grid and the fixture’s material names. The model received no extra image.

| Input | Observation |
| --- | --- |
| No cue | The roof and floor picked up the wall colour. |
| Largest sampled object and its horizontal position, “Keep warm timber on the centre-right surface only.” | The timber stayed on the wall. The boards ran vertically. |
| A position and shape description for each of the five objects | The slabs stayed pale and both dark posts remained visible. The boards ran horizontally. |

The plain Rhino colour gave no grain direction to check. A region can locate a finish without specifying its texture mapping. These two edits cover one opaque, unclipped scene and one seed.

### Nested blocks, glass and section cuts

The [material surface fixture](../../DEVELOPMENT.md#check-blocks-glass-clipping-and-mapped-textures) checks three cases in the same Rhino view.

- A steel finish on the outer block passes through two placements to a member set to inherit its parent's material. The probe composes the block transforms before testing visibility.
- A ray through the glass records the pane and the concrete behind it. The viewport reference carries the actual tint and appearance. The probe checks surface order.
- A solid in front of the active clipping plane disappears and exposes the wall. Where the plane cuts into a closed solid, the probe marks the section separately. Rhino's section style controls the cut's appearance. [Rhino clipping plane display settings](https://docs.mcneel.com/rhino/8/help/en-us/options/view_display_mode_clippingplanes.htm)

### Mapped concrete

The test assigns a bitmap with formwork joints and tie holes to the back wall in Rhino. The prepared reference shows the pattern through the blue glass and around the two foreground solids. In a paired FLUX.2 klein 4B material study with four steps and seed 1, the textured source carried those landmarks into the output. The flat source yielded a flat wall. In a paired pencil-and-wash study, the textured source carried the main joint and hole positions through, with extra small fasteners. The flat source produced a different panel layout even though the same wording requested details only where present.

Use Rhino's rendered pixels as the primary evidence for finish, pattern scale and mapping. Position cues can say which surface to preserve. A bare material name leaves the pattern and scale for the model to infer. This check covers a mapped bitmap, one camera, and one model and seed.

### Render panel limits

The optional setting samples a 48 × 36 grid inside the prepared frame and adds up to three notes. It uses connected visible regions, a fixed vocabulary for finish terms and representative colour words from interior pixels of the actual prepared capture. It keeps the original user prompt intact. Raw material names and the sampled map stay local. The rendered capture carries the texture mapping. The sampler leaves out ambiguous or insufficiently sampled colours and locations, cut faces and opaque surfaces seen through glazing. Standard and compatible custom display styles that show the assigned Rhino material can use the notes.

Supported cases include render meshes with one material, nested block inheritance, legacy and physically based transparent materials, and a single viewport-wide clipping plane. Conservative screen-space bounds reduce intersection work, and the sampler accepts up to 1,024 parts within its face and time budgets. On complex views, the preview falls back to the image and existing prompt when sampling exceeds its limits or the panel encounters scoped or depth-limited clipping. Subobject materials and surfaces without usable geometry are treated as uncertain. See the [native fixture](../../DEVELOPMENT.md#check-blocks-glass-clipping-and-mapped-textures) for the cases checked in Rhino.

## What a Rhino swatch describes

The current `BaseColorSrgb` value comes from Rhino's legacy `Material.DiffuseColor`. It is neither a texture average nor the resolved PBR base colour. Rhino documents texture enablement and influence independently of the colour swatch. A texture, transparency, roughness, lighting and mapping can therefore make the visible surface differ from that swatch. [Rhino Materials](https://docs.mcneel.com/rhino/8/help/en-us/commands/materials.htm).

Keep the captured image authoritative for appearance. The composed prompt now explicitly labels material colours as approximate legacy swatches. Existing colour values and opt-in names remain unchanged. This is a clarification of ADR 0012, not a new material-assignment instruction. Eligible material summaries are not proven visible regions, so even an accurate average would not identify where to apply it.

## Is a texture average useful?

Possibly, as a labelled summary of tone. It cannot describe timber grain, concrete pores, tile size, repeating patterns or a mixture of colours. A naïve average can also misrepresent transparent foliage, a disabled texture, an uncoloured data map or an unresolved procedural material. Do not replace every diffuse swatch with the mean of the first image file found.

A future sampler should resolve the effective colour/albedo input, its enablement, tint/influence, colour space and alpha handling. It must distinguish colour maps from roughness, metalness, normal, displacement and AO maps. Define the averaging method explicitly—for example, a linear-light mean converted back to sRGB—and record its provenance and completeness. That method is a proposed descriptive statistic, not a claim about Rhino's complete shading calculation. Reject or label unresolved procedural, nested, subobject and render-content cases; do not invent a resolved appearance.

Use a bounded local cache tied to material/texture changes, with no raw paths or texture files in the provider prompt. Source appearance remains editable in Rhino. Any additional rendered swatch/reference is a separate supported input with visible disclosure, not an automatic extra upload.

## Next experiment

Use the same authored concrete, timber and foliage fixtures to compare image + concise preservation/preset text, the current bounded context, and then a correctly labelled colour summary. Evaluate material region, tone, grain/scale and geometry separately. Keep full scene/camera information locally for capture validation in all variants. Neither OpenAI nor the researched Google/xAI edit guides establishes that a longer Rhino JSON prompt improves fidelity; this requires matched outputs rather than inference from endpoint support.

Build the texture resolver only if this comparison shows useful improvement. Material descriptions may prove more useful than a colour statistic, but opt-in names/descriptions can contain confidential information. The existing privacy choice remains necessary.

One provider fact supports the cue-variant's colour form: BFL's own single-reference editing guide instructs users to "specify colors with hex codes" when describing an edit — so where variant C names a colour for a visible region, the hex code is the documented way to write it, not an invented convention. [BFL single-reference editing guide](https://docs.bfl.ml/guides/prompting_editing_single_reference.md)

## Evidence review and payload decision — 2026-11-27

We have enough evidence to keep the Rhino capture and concise representation instructions as the baseline. We have not established a fidelity gain from automatically attaching layer lists or unlocated material swatches. The authored façade comparison varied the Rhino display style and the preset instructions using one model and seed. It exposed geometry and material drift and found that removing unrelated references to skylights and planting helped that one case. It did not isolate the effect of layer or material metadata. [Façade capture and prompt check](../development/phase-4-review.md#facade-capture-and-prompt-check--2026-11-08)

Provider documentation establishes that reference images and text can be used together for edits. It does not establish that coordinate JSON, a layer list or a palette without assignments improves architectural fidelity. McNeel documents that material appearance combines properties like finish, transparency and texture, and that block materials can be inherited. A physically meaningful input has to explain where it applies in the prepared view. Research on spatial conditioning shows a way to use aligned depth, edge or segmentation maps with a model trained to use those inputs. It is evidence for testing a compatible path, not for sending extra images to every edit endpoint. [Google image-editing documentation](https://ai.google.dev/gemini-api/docs/image-generation) · [Rhino materials](https://docs.mcneel.com/rhino/8/help/en-us/commands/materials.htm) · [ControlNet paper](https://arxiv.org/abs/2302.05543)

| Input | Current path | Decision for the next pass |
| --- | --- | --- |
| Prepared Rhino reference image, preset, preservation instructions and optional prompt | Local managed and cloud edits. Local models include the vegetation policy except in the Material Study case above. | Keep as the common baseline. The visible frame is the authority for camera and materials. |
| Camera, framing, units and clipping | Cloud prompt includes camera position/orientation/frustum, frame plan, units and up to 16 active planes. Actual image transforms and local validation use the captured metadata independently. | Keep local capture and validation detail. Measure whether a concise description of visible effects, such as preserving a cut stair, helps more than raw coordinates. The panel redesign does not change payloads. |
| Material properties | Cloud requests include up to 32 distinct material summaries after privacy filtering. Empty rows and repeated finishes do not consume slots. The five pavilion parts yielded three summaries with names off. The Rhino extractor presently populates legacy diffuse color and opacity for eligible ordinary objects. Roughness and metallic fields exist in the schema. Table entries have no screen-space assignment, texture map or resolved block/subobject appearance. | Do not expand by default. Test explicit, spatially identifiable material cues before choosing new fields. Treat swatches as approximate. |
| Layer or material names and descriptions | Cloud only and subject to the connection setting. Up to 32 layer names and 32 material summaries, with bounded strings. The composer supports descriptions when present. Names by themselves do not map a material to image pixels. | Keep opt-in. Keep raw names out of core prompt instructions. Test short descriptions tied to recognizable visible regions, for example “retain vertical timber grain on the entrance wall.” |
| Geometry, textures and ancillary image passes | The current edit request uses its prepared reference image. The .3dm geometry and texture files are not uploaded as additional inputs. | Keep scene files and raw assets local. Test a separate aligned pass only with an adapter that explicitly supports its intended conditioning semantics, and disclose the extra image. |

### Matched architectural comparison

1. Freeze authored fixtures covering a repeated façade with openings, a clipped stair section, and a material scene with adjacent concrete, timber, glass and vegetation. Use the same prepared image, preset, requested size and exact model within each comparison. Use a matched seed where supported and multiple outputs per case.
2. Compare **A** image plus short preservation and preset prompt, **B** current structured context with names off, and **C** short spatially identifiable architectural or material cues. If B offers a repeatable gain, isolate clipping/camera context, material properties, and opt-in names separately before keeping them by default. Test a compatible aligned pass in a later experiment if geometry drift remains.
3. Blind the review to prompt variant. Check crop and landmarks, opening and stair counts, section voids, planted positions, material boundaries, tone, and texture scale. Score representation quality separately from geometric or material correctness. Record the exact payload, output dimensions, latency, and the tested model/revision.
4. Change each provider's default only when repeat comparisons show a meaningful improvement on the relevant fixtures. Until then the native panel should accurately describe the current inputs and let the user inspect the prepared prompt.

The [material guidance implementation plan](../development/material-guidance-plan.md) records the current Render panel and engine behaviour, further matched tests, and the next improvements.
