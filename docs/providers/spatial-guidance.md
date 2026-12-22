# Depth and material regions in Rhino renders

For developers deciding which spatial inputs to test with VisoLoom. This review covers the [local catalogue](../../src/VisoLoom.Providers/ModelCatalogue.cs), direct cloud providers and named connections. It compares published input contracts with the code. No spatial render has been qualified in Rhino.

**Start with a depth comparison for whole views.** A sketch may change every pixel while keeping every opening. A mask that protects most pixels solves a different problem. Use material regions first to check whether a finish crosses a boundary, and later to test a change confined to one finish.

## What the inputs mean

- **Depth** describes how far the visible surface lies along the view. A trained control model can use this to guide composition. A second reference image is a weaker experiment. A model that can draw a depth map may have no dedicated depth input.
- **Material IDs** label visible pixels by material. No reviewed route exposes a direct mapping from arbitrary Rhino IDs to finishes. An index colour has no inherent meaning to the model. Two coplanar finishes may share the same depth.
- **Edit mask** selects pixels that may change. Derive a binary mask from one or more visible IDs. It carries no information about what the finish should look like. Preserve the authored appearance in the source image.

## Current implementation

VisoLoom sends one prepared reference. The [scene manifest](../../src/VisoLoom.Core/SceneManifest.cs) names Depth, MaterialId and SectionMask, but [job validation](../../src/VisoLoom.Protocol/Validation.cs) rejects additional available passes. Its reference validator expects 8-bit RGB or RGBA. Keep analytical depth and ID buffers local and separate from that request. A future upload needs an explicit capability, encoding, size limit, digest and disclosure for each additional input.

The [native runner](../../engine/sdcpp_backend.py) and [MFLUX runner](../../engine/mflux_backend.py) consume one image. [Visible material guidance](../../src/VisoLoom.Plugin/RhinoMaterialGuidance.cs) samples a 48 × 36 grid to produce text for [native klein 4B Material Study](../../src/VisoLoom.Protocol/ManagedModels.cs). Upscaling those samples would miss thin frames and mislabel boundaries.

## Local models

The following are research options outside the current runner. A different checkpoint or inference pipeline must be tested separately.

| Catalogue model | Depth input | Region control |
| --- | --- | --- |
| FLUX.2 klein [4B](https://huggingface.co/black-forest-labs/FLUX.2-klein-4B) and [9B](https://huggingface.co/black-forest-labs/FLUX.2-klein-9B) | The [4B](https://huggingface.co/thedeoxen/refcontrol-FLUX.2-klein-4B-reference-depth-lora) and [9B](https://huggingface.co/thedeoxen/refcontrol-FLUX.2-klein-9B-reference-depth-lora) reference-plus-depth adapters target **Base**. Our checkpoints are distilled. Test Base separately. The examples focus on subject identity and pose, so architectural fidelity is an open question. | Diffusers has a [klein inpainting pipeline](https://github.com/huggingface/diffusers/blob/main/src/diffusers/pipelines/flux2/pipeline_flux2_klein_inpaint.py) illustrated with Base 9B. No verified equivalent in our quantised recipe. |
| FLUX.2 dev | [Alibaba PAI ControlNet Union](https://huggingface.co/alibaba-pai/FLUX.2-dev-Fun-Controlnet-Union) explicitly accepts depth and edges with this model family. Strong candidate for a workstation test. Verify simultaneous appearance-reference support before comparing with an RGB edit. | No material-ID input established. Edge control alone cannot specify a finish. |
| FLUX 3 Image Klein, including Q4K, and [Klein Base](https://huggingface.co/black-forest-labs/flux-3-image-klein-base) | Multiple ordinary references upstream. No dedicated depth input verified. | [Box editing](https://huggingface.co/black-forest-labs/flux-3-image-klein) can locate an element. A box around a wall includes its windows. No pixel mask verified. |
| [Qwen-Image-Edit-2511](https://huggingface.co/Qwen/Qwen-Image-Edit-2511) | No dedicated depth input verified for this checkpoint. | [Qwen edit inpainting](https://github.com/huggingface/diffusers/blob/main/src/diffusers/pipelines/qwenimage/pipeline_qwenimage_edit_inpaint.py) demonstrates the original editor. Verify 2511 separately. |
| [LongCat-Image-Edit-Turbo](https://huggingface.co/meituan-longcat/LongCat-Image-Edit-Turbo) and [LLaDA-Image-Turbo](https://huggingface.co/inclusionAI/LLaDA-Image-Turbo) | Reference editing documented. No dedicated depth input verified. | No dedicated edit mask verified for either recipe. |

For a separate geometry baseline, [FLUX.1 Depth](https://huggingface.co/black-forest-labs/FLUX.1-Depth-dev) and [SDXL Depth ControlNet](https://huggingface.co/diffusers/controlnet-depth-sdxl-1.0) accept depth. Neither is in the current catalogue. Check the terms for all weights before studio use.

## Cloud and server routes

No dedicated depth input was established on these routes. The mask capabilities below require changes to VisoLoom before use. Account discovery alone does not establish support.

| Route | What can be tested |
| --- | --- |
| Direct Google | [Nano Banana 3](https://ai.google.dev/gemini-api/docs/image-generation#hard-mask-editing) alone documents hard masking on v1beta. Tag the base and mask separately. Supply an exact-size lossless PNG, white for editable and black for protected. Check the documented resolution limits and decoded output. Our Google adapter requests JPEG, so measure compression changes separately. Do not extend the claim to 2.1, Pro or Flash. |
| Direct OpenAI | [GPT Image edits](https://developers.openai.com/api/docs/guides/image-generation) accept an alpha mask. Transparent pixels indicate the edit area. The model may cross the boundary. Verify the selected account model and request encoding. |
| Direct BFL | The [published schemas](https://api.bfl.ai/openapi.json) for the two [current profiles](../../src/VisoLoom.Providers/BflImageProvider.cs), FLUX 3 Image and Klein, expose reference images. **FLUX 3.1 Image** adds a separate [mask and boxes](https://docs.bfl.ml/flux_3_1/flux31_image_edit.md). White may change, black is kept, and the mask applies to image one. This requires a new direct profile. |
| [xAI Grok Imagine](https://docs.x.ai/developers/model-capabilities/images/multi-image-editing) | Multiple ordinary references. No dedicated mask verified on the reviewed edit route. |
| [OpenRouter](https://openrouter.ai/docs/guides/overview/multimodal/image-generation) | Of 70 public image model records checked, only the [BFL FLUX 3.1 Image endpoint](https://openrouter.ai/api/v1/images/models/black-forest-labs/flux-3-1-image/endpoints) listed `mask` in its provider-specific allowlist. None listed a depth, segmentation or ControlNet parameter there. Recheck each [catalogue](https://openrouter.ai/api/v1/images/models) ID at `GET /api/v1/images/models/{id}/endpoints` before use. Pin the serving provider, check `allowed_passthrough_parameters` and send supported options under `provider.options`. Unsupported keys may be dropped silently. |
| [Langdock](https://docs.langdock.com/en/developer/completion-api/openai-image-edits) | Explicitly rejects masks, even for an upstream model that accepts them directly. |
| [OpenAI-compatible connections](../architecture/image-gateways.md), Draw Things and [your server](../architecture/your-server.md) | No extra pass in our requests. Check each deployment and protocol separately. |

## Inspect a Rhino view locally

For contributors with Rhino 8, the .NET SDK, Python 3 and Pillow. For individual PNG exports use [Scene guidance in the Render panel](../first-render.md#save-depth-and-material-maps). The native check below uses the same capture code and also saves raw samples for analysis. It stores the image, material names and maps locally under `artifacts/native-inspection`. No provider receives them.

1. Build the [native checks](../../tests/native/ImageInspectionCheck.csproj) with the directory containing RhinoCommon, Rhino.UI and Eto.

   ```sh
   dotnet build tests/native/ImageInspectionCheck.csproj -c Release -p:RhinoSdkDirectory="<SDK directory>" -p:AssemblyName=VisoLoom.SpatialCheck -o artifacts/native-inspection
   ```

2. In Rhino, activate a Rendered model viewport up to 8,388,608 pixels. Run `RunPythonScript` with [check-spatial.py](../../tests/native/check-spatial.py). Leave the view unchanged during capture. Escape cancels the scan. Use a smaller view if the scan exceeds 45 seconds. Restart Rhino after rebuilding a loaded check assembly.
3. Run `python3 tests/native/spatial.py <capture-directory>` with the directory Rhino printed. Open the resulting `index.html` beside its PNGs. Compare depth or IDs against the viewport. Load a render with the same framing to check for shifted edges before applying masks.

The probe traces each pixel centre against visible render meshes. The first surface supplies both camera-axis depth and material identity. A pane therefore gets one depth even where the wall behind it shows through. Section cuts have their own ID. Background and unresolved geometry share ID zero. Per-face finishes and non-solid geometry in clipped views can leave gaps. The probe supports one ordinary clipping plane, up to 1,024 parts and 100,000 mesh faces. These maps describe the original viewport before model resizing or padding.

- **Depth**. The 16-bit PNG runs from 65535 at the near end to 1 at the far end. Zero means no measured surface. The preview lifts dark tones for readability. See `study.json` for the endpoints in document units and the number of saturated pixels. The full range and original samples always remain available in the capture folder. Each `surfaces.bin` pixel stores a little-endian unsigned 16-bit ID followed by a double-precision depth, in rows from top left.
- **Automatic**. Sample visible depths, trim 2% at each end and add 5% padding. A gap larger than a quarter of the scene depth after at least 60% of the samples can separate distant scenery. Keep the full range unless it spans more than 1.5 times the candidate range. This heuristic can miss an off-centre building or include a large background.
- **Focus rectangle**. Estimate the range from the central half of the width and height. For another area append four pixel coordinates to the export command, for example `300 200 850 650` for left, top, right and bottom. Right and bottom are exclusive. The whole image stays in frame.
- **Material masks**. Select a swatch to save a white-on-black PNG. Combine matching names only when the assignments should share a mask. The numeric values in `ids16.png` are capture-local IDs. Look up their Rhino material indices in `study.json`. Use nearest-neighbour scaling for IDs.

Run `python3 tests/native/test_spatial.py` to check the encoding and depth heuristics without Rhino.

## First experiment

1. Save a textured façade with repeated bays, a thin mullion, glazing and two adjacent coplanar finishes. Add a clipped section. Freeze the prepared RGB image for each view. Include one real project locally.
2. Compare the mesh depths with [Rhino ZBufferCapture](https://developer.rhino3d.com/api/rhinocommon/rhino.display.zbuffercapture) and inspect depth breaks over RGB at the final model size. Match the camera, clipping planes, crop, scaling and padding. Document near/far mapping, polarity and background for the chosen adapter. Check glass and cut faces by hand. Reject a misaligned pair before inference.
3. Annotate several visible material regions by hand for scoring first. Exclude ambiguous transparent pixels. Later verify a full-resolution ID pass against these regions, including repeated blocks, by-parent materials and window openings. Resample IDs with nearest neighbour.
4. Start with one façade and Competition Sketch. Run three fixed seeds on the same checkpoint with and without depth. Keep RGB, sampling, instructions and framing fixed wherever supported. A depth-only pipeline answers a separate question about geometry. Record any checkpoint or input change. Keep the current native 4B result as a practical baseline.
5. Count missing posts and openings. Measure corner drift relative to frame width, inspect finish spill and compare the drawing quality blind. Record runtime and peak memory. Repeat on the section and Photorealistic only if geometry improves consistently without losing the intended representation.
6. Separately test a mask on a wall surrounding a window. On a completed image, change the wall finish and measure changes inside, outside and along the mask boundary. A protected window must remain open. Record the exact model and compare a no-mask control. Require a clear benefit before adding panel controls.

Keep source images, maps and results outside Git. See the [material guidance plan](../development/material-guidance-plan.md) for the current text baseline.
