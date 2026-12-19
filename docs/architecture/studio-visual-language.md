# A visual language for the studio

Research note for architecture, design and visualisation studios. 19 December 2026.

## The idea

An architecture office often develops its own way of representing a design. The same attention to light, colour, material and atmosphere runs through its competition drawings, renderings and photographs. That visual language is part of how the office communicates its work.

An image model can be adapted to this way of representing things. Imagine someone working on a new building in Rhino. They compose a view, assign materials and select the office’s competition drawing preset. The model generates an image in a familiar visual language while working from the geometry, camera and material decisions in that project. The same approach can be used for interiors, industrial design, furniture and the images a marketing team produces.

The interesting part is that the office can build on its existing work. Its image archive contains decisions about how it wants spaces, objects and materials to be represented. We can use that archive in three different ways, depending on how much control and consistency is needed.

## Three ways of adapting an image model

**A shared representation preset.** Describe the way the studio wants an image to look. A preset can define the treatment of light, colour, texture, detail and background, along with instructions about the source geometry. Everyone uses the same preset and can add their own description of a particular view. This works with local and cloud models. A skill or a reusable set of instructions is one way of maintaining the description.

**Reference images.** Give an image-editing model examples of the studio’s work alongside the view to be represented. This communicates visual qualities that are difficult to express in words. The project view should define the subject and composition, with the other images serving as examples of its intended appearance. FLUX.2 klein and FLUX 3 Image Klein support multiple image references. [FLUX.2 overview](https://docs.bfl.ai/flux_2/flux2_overview) and [FLUX 3 Image Klein](https://bfl.ai/blog/flux-3-image-klein).

**Fine-tuning.** Adapt an existing model using images selected by the studio. A particularly practical form of fine-tuning is LoRA (low-rank adaptation). During training, the original weights stay fixed and the trainer learns a set of smaller weight adjustments. At inference, the model uses those adjustments alongside its original weights. This allows one installation of a model to serve several different visual languages, each with its own adapter. [LoRA research paper](https://arxiv.org/abs/2106.09685).

A preset or reference collection is a good starting point because it can be used immediately. I would then train a LoRA for a representation that the studio uses repeatedly.

### What changes in the model?

LoRA is a form of post-training, more specifically parameter-efficient fine-tuning. For a weight matrix `W` in the original network, training learns two smaller matrices `A` and `B`. Their product is the weight adjustment. At inference, the effective weight is `W + s × BA`, where `s` includes the adapter scaling. The trained matrices can stay in a separate file and the studio can set the adapter strength or select another representation. A full fine-tune instead updates the selected original parameters directly. Both methods learn from an image dataset through an optimisation process. [LoRA research paper](https://arxiv.org/abs/2106.09685).

For a small, curated studio image collection, an adapter is the first choice even when the studio has a large GPU. If a modest adapter fails consistently, test a higher rank or additional transformer layers, and use the reserved projects to decide whether the extra capacity improves the representation. A partial or full fine-tune becomes interesting when the office has enough diverse examples and a demonstrated requirement for changes beyond the adapter’s capacity. It needs a larger training budget, evaluation for loss of existing model abilities and storage for the modified checkpoint. Better hardware also allows higher-quality base models, higher training resolutions and more reference images. These are independent choices.

## What should the model learn?

For this purpose there are two useful types of LoRA. They correspond to two different ways of preparing the studio’s images.

### Learning the appearance of an image

A style LoRA can be trained on finished images with a common visual character. For instance, a collection of architectural photographs with soft daylight, restrained colours, natural material textures and a particular photographic treatment. Another collection might consist of competition sketches with fine graphite lines, translucent washes and carefully simplified vegetation.

Each example needs a description of its subject, such as a timber pavilion with a glazed wall, and a consistent style identifier in the caption. This helps the training associate the common appearance with that identifier while keeping the subject variable. Vary the buildings, materials, viewpoints and settings so that the model sees the same visual treatment applied to different designs. Otherwise, a model can associate the studio’s style with particular forms, cladding or landscaping that happen to recur in the archive.

As a first experiment, prepare 30–40 well-chosen images for one representation. The BFL FLUX.2 training walkthrough illustrates style adaptation with a small collection of images, and BFL’s FLUX 3 tutorial uses a collection of historical illustrations. Those examples establish a practical starting scale for training. The appropriate amount for a studio depends on the diversity of its work. [FLUX.2 LoRA walkthrough](https://huggingface.co/blog/black-forest-labs/flux-2-klein-lora) and [FLUX 3 LoRA guide](https://docs.us.bfl.ai/flux_3/flux3_image_klein_lora_guide).

An image-only collection is useful for developing photographic and illustrative qualities. Its effect on the model’s ability to retain an input view must be evaluated using actual source images.

### Learning how to represent an existing design

For an image model used as a renderer, I would also explore an editing LoRA. Here the training data consists of pairs of images showing the same design from the same camera. One is the source view and the other is the intended representation. The model learns from both images and a description of the transformation.

For example, the source could be a Rhino view of a housing project with assigned brick, concrete, glass and timber materials. The target could be a finished competition illustration based on exactly that view. In another pair, the source might be a shaded interior view and the target a photographic rendering of the same room. The glass, openings, furniture and material boundaries need to correspond between the two.

A conventional rendering, a drawing or an image that was manually finished can all be useful targets. An architectural photograph can serve as a paired target if the corresponding model, camera and crop can be accurately reconstructed. Otherwise it belongs in the visual reference collection.

FLUX.2 klein has a documented editing LoRA workflow with source and target images. One published example uses 120 pairs to teach a photographic-to-drawn transformation. SimpleTuner also documents paired-reference LoRA training for FLUX 3 Image Klein. These are working training methods for the respective models, though the effect on architectural representations still needs to be established. [FLUX.2 edit training](https://huggingface.co/blog/black-forest-labs/flux-2-klein-lora#train-an-edit-lora) and [FLUX 3 edit training](https://docs.simpletuner.io/quickstart/FLUX3_IMAGE/#edit-and-reference-training).

For a pilot, I would assemble 60–120 matched pairs of the best existing material for one representation, or produce them from a few deliberately chosen projects. A smaller set can establish whether the training process works. Check the registration of each pair before training, including the location of major edges and materials. Increase the dataset in response to specific failures on unseen designs.

## Choosing the images

The collection itself is a design task. Someone who understands how the office represents its work should select the examples and review the results. A large collection of inconsistent images will teach the model conflicting decisions.

| Material | How to use it |
| --- | --- |
| Architectural photography | Teach colour, exposure, light, texture and photographic treatment. Include different building types and settings. |
| Finished renderings | Teach the office’s approach to atmosphere, planting, lighting, backgrounds and material appearance. |
| Competition drawings and illustrations | Develop a separate representation with a deliberate line, tone, wash and degree of detail. |
| Rhino views and their finished images | Teach how a source view is translated into a representation. Match framing, camera and significant design elements. |
| Product photography or design drawings | Apply the same approach to object geometry, finishes, scale and a consistent presentation. |

I would start with two distinct collections, a photographic representation and a competition drawing. Each has a different purpose and different decisions about detail, texture and abstraction. Keep the approved images, their captions, a record of origin and the corresponding source views where available. Over time, the studio can add separate representations for other recurring types of work.

Use material the studio owns or has permission to use for model training. The right to publish a photographer’s image, for example, may differ from the right to use it in a training dataset. Client confidentiality, competition terms, third-party imagery and identifiable people also matter. Keep the archive and training results on controlled studio infrastructure when the material requires it. Record the permission or licence for each image, remove near-duplicates and exclude any project reserved for testing. If model-generated images are used as training targets, check that the generating model’s terms permit that use.

## Which model to use

The model must support image editing, because the project view is the principal input. It also needs a documented training route and terms that suit the way the office works. There are several realistic starting points.

| Model | Recommendation |
| --- | --- |
| FLUX.2 klein 4B Base | My first choice for the pilot. The undistilled checkpoint supports LoRA training and reference editing. Its Apache 2.0 licence allows commercial use and modification subject to the licence terms. [Model card](https://huggingface.co/black-forest-labs/FLUX.2-klein-base-4B). |
| FLUX 3 Image Klein Base | A strong follow-up candidate with a 5.6B image transformer, multi-reference editing and documented training. Use it for production adaptation once the studio has confirmed the applicable commercial fine-tuning rights. [Model card](https://huggingface.co/black-forest-labs/flux-3-image-klein-base). |
| FLUX.2 klein 9B Base / FLUX.2 dev | Larger FLUX alternatives worth comparing if the smaller model lacks detail or fidelity. Their non-commercial weight licences require a suitable commercial arrangement for production model use. [9B Base](https://huggingface.co/black-forest-labs/FLUX.2-klein-base-9B) and [dev](https://huggingface.co/black-forest-labs/FLUX.2-dev). |
| Qwen-Image-Edit-2511 | A useful independent alternative for a studio with more GPU memory. The 20B editor uses Apache 2.0, and the Qwen editing family has a documented paired-training route. [Model card](https://huggingface.co/Qwen/Qwen-Image-Edit-2511) and [SimpleTuner guide](https://docs.simpletuner.io/quickstart/QWEN_EDIT/). |
| LongCat-Image-Edit | Another Apache 2.0 editor with a documented paired LoRA training workflow. Start from the image-editing checkpoint and qualify its faster Turbo variant separately. [Model card](https://huggingface.co/meituan-longcat/LongCat-Image-Edit) and [SimpleTuner edit guide](https://docs.simpletuner.io/quickstart/LONGCAT_EDIT/). |

The faster distilled FLUX.2 klein 4B checkpoint is also available under Apache 2.0. BFL documents applying an adapter trained on the Base checkpoint to the distilled checkpoint for inference. Compare the adapted Base and distilled versions using the same project views before choosing which to serve. For FLUX 3, start on the matching Base checkpoint and qualify any distilled training or deployment route separately. FLUX 3 also expects comprehensive scene captions, so the caption preparation must be part of the evaluation. [FLUX.2 training](https://huggingface.co/blog/black-forest-labs/flux-2-klein-lora) and [FLUX 3 training](https://docs.simpletuner.io/quickstart/FLUX3_IMAGE/).

### A larger GPU workstation or server

On a dedicated studio server I would compare FLUX.2 klein 4B and Qwen-Image-Edit-2511 first. Qwen is a 20B image editor with Apache 2.0 weights, multi-reference editing and a paired fine-tuning workflow. The Qwen training guide recommends more than 40 GB of GPU memory for its more comfortable training configuration, although it describes a quantised 24 GB route. A 48 GB or larger GPU is therefore a sensible starting point for that comparison. [Qwen model card](https://huggingface.co/Qwen/Qwen-Image-Edit-2511) and [Qwen editing trainer](https://docs.simpletuner.io/quickstart/QWEN_EDIT/).

If the office has appropriate commercial rights, include FLUX 3 Image Klein Base and FLUX.2 klein 9B Base. On a multi-GPU machine, FLUX.2 dev is a further candidate for detailed photorealistic representations. Its reference-editing trainer supports paired data and describes distributed training because of the size of the model and text encoder. Use a licensed production checkpoint and measure the complete training recipe against the available hardware. [FLUX.2 dev model card](https://huggingface.co/black-forest-labs/FLUX.2-dev) and [FLUX.2 training guide](https://docs.simpletuner.io/quickstart/FLUX2/).

Other editors can be assessed as they become available. FireRed-Image-Edit-1.0, for example, is a 20B Apache 2.0 editor with published adapters. Its precise paired-training and deployment recipe would need validation before adopting it. A model family's text-to-image training support alone does not establish that its editor can be trained with paired views. [FireRed model card](https://huggingface.co/FireRedTeam/FireRed-Image-Edit-1.0) and [published adapters](https://huggingface.co/FireRedTeam/FireRed-Image-Edit-LoRA-Zoo).

First compare the ordinary editing models using the same Rhino source views and representation brief, including approved references where supported. Select the most useful candidates based on geometry, material fidelity and representation quality. Then train each candidate on the same paired dataset and evaluate the improvement on the reserved projects. Use model-specific caption formats and training recipes, and record those settings. An adapter belongs to its particular model architecture and checkpoint. The paired image archive can be reused across model families. Parameter count and public editing benchmarks alone cannot establish which model will render a particular architectural view best.

### Spatial guidance for architectural fidelity

When geometry preservation is the main deficiency, it may be more productive to improve the conditioning inputs before increasing the number of trainable weights. Rhino can provide aligned depth, edges and material-region information. A compatible model or ControlNet-style control adapter can learn to use those spatial inputs alongside an image representation prompt. This is a separate capability from an appearance LoRA. It needs its own conditioning data, model support and evaluation. The ControlNet research demonstrates depth, edge and other spatial guidance for diffusion models. [ControlNet paper](https://arxiv.org/abs/2302.05543) and [SDXL control training](https://github.com/huggingface/diffusers/blob/main/examples/controlnet/README_sdxl.md).

For VisoLoom, the reusable investment is the paired dataset, source capture, material guidance and fidelity benchmark. Training is a studio-side task. The engine can serve an approved base model and its compatible adapters once their inference route is qualified. The [first native runner experiment](../development/edit-lora-pilot.md#native-runner-comparison-19-december-2026) has established local FLUX.2 adapter loading. A larger model and a full fine-tuning workflow remain separate research options.

### Commercial use of FLUX 3

The FLUX Kommunity License v1.0 makes FLUX 3 Image Klein and its Base checkpoint available for non-commercial work, with conditional permission for users whose combined annualised gross revenue with affiliates is below US$5 million to produce commercial images. The licence describes the creation of derivatives separately. Its permission to generate commercial output does not clearly grant unrestricted commercial fine-tuning. It also requires output review or content filtering and disclosures where the law requires them. For a model trained specifically for a firm's paid client work, obtain written confirmation or the applicable commercial licence from BFL. A fine-tuned model remains subject to derivative terms. [Full licence, sections 1–4](https://huggingface.co/black-forest-labs/flux-3-image-klein-base/blob/main/LICENSE.md).

BFL offers paid self-hosted licences that include fine-tuning rights. Its published Builder plan is intended for internal and marketing work, Professional for work on behalf of named clients, and Enterprise for broader arrangements. An architecture firm should describe its intended use, including competitions, client deliverables, number of users and use of shared GPU infrastructure, before choosing a plan. Confirm the actual reporting requirements, offline operation and rights to retain adapters when the contract ends. The separate cloud API is another way to use the current FLUX models, including FLUX 3.1 Image. The API announcement and enterprise customisation offering do not by themselves establish that downloadable FLUX 3.1 weights are available on the same terms as Klein. [BFL weight licensing](https://bfl.ai/open-weights) and [FLUX 3.1 announcement](https://bfl.ai/blog/flux-3-1/).

For the proposed pilot I would use FLUX.2 klein 4B Base under Apache 2.0. Apache 2.0 permits commercial use, modification and distribution subject to the applicable notice and other licence requirements. The studio still needs rights to its dataset. [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0.html).

## How to train and use it

1. Establish one desired representation using a small set of approved images and a written description. Test the ordinary editor with that description and with optional visual references on several source views. Save the settings and source images.
2. Prepare the training set on the GPU workstation. Use one folder of image-and-caption pairs for the style LoRA. For the edit LoRA, maintain corresponding source and target files with an instruction describing the desired representation. Preserve the aspect ratio and registration of the paired views when preparing the images.
3. Train against `FLUX.2-klein-base-4B` using [AI Toolkit](https://github.com/ostris/ai-toolkit) or [SimpleTuner](https://docs.simpletuner.io/quickstart/FLUX2/). AI Toolkit provides a browser interface. A separate training environment keeps this work independent of Rhino and VisoLoom. Train a LoRA first with the model's training recipe and save several checkpoints during the run. Use the validation views to select the checkpoint and adapter strength. Retain the base model revision, dataset version and training configuration.
4. Load the adapter in a compatible image editing pipeline, initially in Diffusers. Compare it with the original model and its faster equivalent. Use the exact same source views, prompts and dimensions for the comparisons. If a studio host uses another runtime or quantised model, qualify the adapter format and loading behaviour there before offering it to users.
5. Publish the approved representation as a named model configuration on the studio's rendering host. Store the base model once and keep the adapters and representation descriptions separately. Version the configuration so colleagues can recover an older representation for an ongoing project.

For a first training machine, a Linux workstation with an NVIDIA card is a practical choice because the documented recipes use CUDA. BFL's FLUX.2 example reports a style training run on an RTX 4090 with 24 GB of GPU memory. Its FLUX 3 tutorial also calls for at least 24 GB. More memory gives room for higher resolution, additional reference images and larger models. Qwen's documented editing training route uses quantisation to fit smaller devices and recommends more memory. Treat the published figures as examples for their recipes. Peak training memory and render latency for the studio's images need to be measured separately. [FLUX.2 training walkthrough](https://huggingface.co/blog/black-forest-labs/flux-2-klein-lora), [FLUX 3 tutorial](https://docs.us.bfl.ai/flux_3/flux3_image_klein_lora_guide) and [Qwen edit training](https://docs.simpletuner.io/quickstart/QWEN_EDIT/).

## How to find out whether it actually works

Reserve complete projects for evaluation before training. For example, use 12 views from buildings and interiors that never enter the training set, including difficult scenes with glazing, repeated facade elements, clipping planes, interior details and several distinct materials. Include at least one substantially different design. Save the same source captures for every run.

For a controlled comparison, train the style LoRA on the same target images used for the paired edit LoRA. This isolates the effect of having a source view during training. A photographic archive can be evaluated as an additional dataset later. Compare four approaches on the reserved views, using the same base checkpoint, output size and sampling settings where possible.

- The original editor with the office's written representation preset.
- The original editor with the preset and a few representative style images.
- The editor with the style LoRA and the preset.
- The editor with the paired editing LoRA and the preset.

Fix the reference collection and representation preset across the tests. Use the same several random seeds for each approach. If results vary considerably, repeat the training runs to see whether the differences persist. Evaluate alternate models separately so changes in model capability do not get attributed to the adaptation. For each configuration, record how often the office would actually use the result. Check the original image with the source/result comparison, particularly the following qualities.

- Representation — whether the line, colour, light, atmosphere and detail feel consistent with the studio's work.
- Design fidelity — the camera, silhouettes, openings, structural elements, furniture and section cuts correspond to the source view.
- Materials — assigned surfaces, texture scale, glass and material boundaries still read as intended. Where available, compare source material-region masks with the finished image.
- Flexibility — the visual language works across different designs and does not repeatedly reproduce particular buildings, furniture or plants from the training set.
- Practical use — the time to generate an accepted image, peak GPU memory, failed jobs and time spent correcting the images.

Ask several designers to review randomised results with the source view visible and the method concealed. Record failures as well as preferred images. The editing method must earn its place by improving the representation while retaining the source decisions. If a simple reference workflow performs comparably, that is already a useful outcome. A statistical image model can still alter geometry or materials after adaptation, so source comparison remains part of the design workflow.

## How this could work in an office

The proposed VisoLoom Server would make this relatively simple for an office to use. The GPU workstation holds the approved base models and adapters. In Rhino, a designer chooses the studio's competition representation or photographic representation, captures the view and renders it using the server. They can still specify the atmosphere or particular qualities of the image. A separate image client could make the same representations available to other staff for photographs, presentations and design images.

Model training can take place when the office establishes or revises a representation and can be managed separately from day-to-day rendering. Ordinary renders do not update a model. The same approved adapter can then be used by everyone in the office, with the original model and the training collection maintained centrally. A model change is a deliberate release after reviewing the comparison images. See the [office host proposal](your-server.md) for the planned architecture. Import and selection of fine-tuned adapters still need implementation and runtime validation.

My recommendation is to begin with the competition drawing workflow. Its visual language is distinctive, and the same view can be represented in several ways for comparison. Start with FLUX.2 klein 4B Base, a shared preset, a curated visual collection and a paired edit LoRA. Once the office has a reliable way of assessing the results, the method can be repeated for photography, other representations and newer licensed models. The dataset, descriptions and benchmark views remain valuable each time the model changes.

The [editing LoRA pilot](../development/edit-lora-pilot.md) gives a concrete dataset layout and initial training and deployment route.
