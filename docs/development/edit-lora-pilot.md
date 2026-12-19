# Editing LoRA pilot

For developers and designers preparing a studio-specific representation. The first experiment is an architectural drawing generated from a Rhino view. See the [studio visual language research](../architecture/studio-visual-language.md) for the broader approach and model terms.

## Prepare a first image collection

Start with 20–30 paired views for a training-process experiment and six held-out views from different projects. Build towards 60–120 pairs if the first results justify it. Use one coherent representation, such as a fine pencil drawing with a restrained watercolour wash. Each pair consists of the exact source capture that VisoLoom would render, a finished image of that view and a short editing instruction.

Choose a mix of exterior perspectives, interiors, simple and articulated building forms, repeated openings, glass, opaque material transitions and vegetation where it is already present. Include an architectural section if the intended representation covers sections. The finished examples should preserve the design and framing while establishing the treatment of line, colour, light and detail. A photograph of the same building is useful as a target when the Rhino camera and its crop can be matched closely. Other photographs are useful for editorial reference. Use approved images with training rights.

Export the source and output at the same aspect ratio and registration. The first training exercise can use 512-pixel resolution buckets matching the available images. Prepare higher-resolution pairs for later experiments when the training machine and model can handle them. Avoid stretching, recropping, overlaying text or changing camera position between a pair. Review each pair side by side before adding it. Keep the validation projects outside the training collection.

AI Toolkit matches the names of the source and target files. Keep the instruction next to the target.

```text
studio-drawing/
  train/
    reference/
      pavilion-01.png
      interior-01.png
    target/
      pavilion-01.png
      pavilion-01.txt
      interior-01.png
      interior-01.txt
  validation/
    reference/
      library-01.png
    target/
      library-01.png
      library-01.txt
```

An instruction for the pavilion might read as follows.

> Represent this view as a fine architectural pencil drawing with a light watercolour wash. Preserve the roof, columns, openings, material divisions and composition.

Use a similar instruction for every pair, with details specific to that view when helpful. Keep the original captures and full-resolution targets in the archive alongside image provenance. The training collection can be derived from them again for subsequent models.

## Train the first adapter

Use `black-forest-labs/FLUX.2-klein-base-4B` and the FLUX.2 klein recipe in [AI Toolkit](https://github.com/ostris/ai-toolkit) on a dedicated Linux GPU workstation. The [BFL editing LoRA walkthrough](https://huggingface.co/blog/black-forest-labs/flux-2-klein-lora#train-an-edit-lora) documents training with the following dataset configuration in its trainer recipe.

```yaml
datasets:
  - folder_path: /path/to/studio-drawing/train/target
    control_path: /path/to/studio-drawing/train/reference
    caption_ext: txt
    resolution: [512]
```

Use batch size 1, gradient checkpointing and the trainer's FLUX.2 klein Base defaults as a starting point. For a small first collection, evaluate saved checkpoints after 250, 500 and 750 updates before extending the run. These are experimental checkpoints, with the published examples using larger datasets and longer schedules. Inspect the held-out source views at each checkpoint. Choose a checkpoint based on the visual treatment and fidelity of the geometry rather than loss alone. Save the adapter as safetensors together with the training configuration, base model revision, data version and evaluation images.

A CUDA workstation with 24 GB of GPU memory is a documented starting point for the published FLUX.2 training recipes. MFLUX also has an [Apple Silicon editing training route](https://github.com/mflux-community/mflux/blob/main/src/mflux/models/flux2/README.md#edit-fine-tuning-image-conditioned), but its current guidance describes memory-saving options for machines with 32–36 GB. The 16 GB development Mac is suitable for the existing quantised inference workflow. Use a larger machine for the paired training experiment.

## Deploy a trained adapter in VisoLoom

The native engine already uses stable-diffusion.cpp for editing FLUX.2 klein 4B, with the distilled GGUF transformer, Qwen3 encoder and VAE. The runner supports supplying safetensors LoRAs from a directory and invoking them with a name and strength. Its runtime application mode is intended for quantised weights. [Runner LoRA documentation](https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/lora.md).

The pilot tests this through the installed runner before adding a product-facing adapter selector. In the eventual engine integration, store the adapter as a separate verified resource associated with its compatible base model revision and runner profile. Include its digest, strength and adapter version in the render record. Keep the source image, scene guidance, style preset and sampling settings as part of the ordinary render workflow. The engine should generate the runner's adapter options from the selected resource rather than requiring users to write invocation syntax in their prompts. A missing or incompatible adapter should return a specific failure.

A local workstation and a studio host can then offer the approved representation using the same base weights and a shared LoRA. The current Settings and Render panel have no adapter import or selection functionality. That is a further implementation task after the technical pilot.

## Native runner comparison, 19 December 2026

The installed Apple Silicon Metal runner (`80c4707`) was tested with the existing FLUX.2 klein 4B Q4_0 package and a 512 × 384 Rhino capture of the pavilion fixture. The [published image-to-sketch editing adapter](https://huggingface.co/ostris/sketch_to_image_klein_4b) is a 92,426,800-byte Apache 2.0 safetensors file trained by Ostris as a generic sketch generator. Pin revision `898fa73df3c60b8f7d83ec667345690b31c4d5da` and file `sketch_generator_klein_4b.safetensors`, SHA-256 `6fc9a2c3b42edbda1fd3629ba37c58318f97744688536daeae0faabd99b4ac3d`.

Use the existing native recipe from `engine/sdcpp_backend.py` with the same source PNG, seed 1, four Euler steps, CFG 1, dimensions and prompt for each run. For the adapted run, add the following options to the development runner invocation and append `<lora:sketch_generator_klein_4b:1>` to its prompt file. The base run uses the ordinary prompt and recipe.

```text
--lora-model-dir <adapter-directory> --lora-apply-mode at_runtime
```

Both runs used this representation instruction.

> Convert this view into a clean black and white architectural sketch on white paper. Preserve the camera, all geometry, roof, columns, openings, material boundaries and framing.

| Configuration | Elapsed time | Peak sampled process RSS | Result |
| --- | ---: | ---: | --- |
| Installed model alone | 65.4 s | 2.98 GiB | Completed, fine and relatively straight linework. |
| Installed model with the edit LoRA at strength 1.0 | 84.9 s | 2.80 GiB | Completed, noticeably heavier and less uniform linework. |

Both frames retain the recognisable pavilion composition and principal elements. The outputs differ, and the runner reported loading the adapter as safetensors and applying it at runtime. The comparison used the engine's existing memory thresholds and exclusive inference lock. The resident figures measure the sampled process RSS rather than total unified memory. One low-resolution fixture and one seed establish feasibility of this combination, with broader geometry fidelity, training quality, repeatability and cross-platform performance still to be evaluated.

This test called the installed runner directly using the engine recipe. It did not train an office adapter, exercise VisoLoom's job protocol with an adapter, or add an adapter to the Rhino model picker. The next training experiment will use the studio's own curated source and target pairs.
