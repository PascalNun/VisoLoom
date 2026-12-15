# VisoLoom

**Generative Representation for Rhino**

Turn a view you’ve composed in Rhino into a sketch, a material study or a photorealistic image. Send the view straight to the image model you choose and review the result in the VisoLoom panel.

You set the geometry, materials, lighting and camera in Rhino. The image model uses the captured view and your instructions to generate a new image, aiming to carry the design and framing through as closely as possible. Compare the result with the Rhino capture at the same zoom to check proportions, details and material boundaries.

[First render](docs/first-render.md) · [Example study](examples/pavilion.md) · [Build for Rhino 8](DEVELOPMENT.md#requirements) · [Roadmap](docs/roadmap.md)

**Development build.** VisoLoom runs from source. There is no packaged download or Rhino Package Manager release yet.

## How a render works

```mermaid
flowchart LR
    view["Rhino view"] --> preview["Preview the capture"]
    preview --> model["Render with an image model"]
    model --> compare["Compare in Rhino"]
    preview -->|Original view| compare
```

1. **Compose the view in Rhino.** Set the camera, visible layers, materials and display mode. Save a Named View if you want to return to the same composition.
2. **Choose a representation.** In the `VisoLoom` panel, pick a preset, model and output size. Try **Competition Sketch** with the prompt left blank.
3. **Check the frame.** Click **Preview view**. Inspect the prepared image and the instructions under **Scene guidance**, then click **Render view**.
4. **Compare the design.** Drag the **Compare** divider across an opening or a joint. Check where the edges meet and whether the same material continues across the same surfaces.

Try [one pavilion in two representations](examples/pavilion.md). Keep the camera and model fixed, then change just the preset to see what carries through.

## Where the render runs

Choose a destination in **Settings…**, then select a specific model in the Render panel.

| Destination | What you need |
| --- | --- |
| **This computer** | A [prepared local engine](engine/README.md) and compatible model files. On a configured Mac, selecting an installed model starts the engine. |
| **Cloud providers** | An API key for OpenAI, Google, xAI or Black Forest Labs. Available models depend on the provider and account. Rendering may incur charges. |
| **Your server** | The HTTPS address and access token for a [VisoLoom-compatible service](docs/architecture/your-server.md). |

## What the image model receives

The captured view is the visual reference. The representation preset and your optional prompt describe how to draw it. Local FLUX models use short instructions. Cloud requests also include camera, framing, units, clipping and material summaries. OpenAI can also receive layer and material names and material descriptions if you opt in. The Rhino file stays with you.

[Review the input and destination](docs/first-render.md#check-what-leaves-rhino) before rendering confidential work.

## Try it today

Build the plug-in for Rhino 8 using the [macOS instructions](DEVELOPMENT.md#quick-test-on-your-mac) or the [Windows build](DEVELOPMENT.md#requirements) and [loading instructions](DEVELOPMENT.md#load-and-exercise-the-plug-in). Local model setup is separate. Windows GPU rendering still needs native validation.

With the plug-in loaded, follow [Your first render](docs/first-render.md). The guide covers connections, custom framing, comparison and keeping the images with the project.

## Documentation

- **Designers** · [First render](docs/first-render.md) · [Pavilion study](examples/pavilion.md) · [Representation presets](examples/presets)
- **Developers** · [Build and test](DEVELOPMENT.md) · [Contributing](CONTRIBUTING.md) · [Architecture decisions](docs/adr/README.md) · [Scene Package](docs/scene-package/specification.md)
- **Product direction** · [Principles](docs/ux/product-principles.md) · [Roadmap](docs/roadmap.md) · [Planned Library](docs/ux/library.md)

## Licence

VisoLoom's source is licensed under **GPL-3.0-or-later** — see [LICENSE](LICENSE) and the [licence status](docs/legal/licensing-status.md); the analysis behind the choice is in the [decision memo](docs/legal/software-licence-decision.md). The GPL covers the code: anyone may use, study, modify and redistribute it, including commercially, with distributed changes published under the same terms. The **VisoLoom name is not licensed by the GPL** — and neither are the brand identity assets in `assets/brand`, which stay with their creator. Derivative distributions carry their own name and may not imply endorsement. Bundled-library notices will be recorded before any binary distribution.
