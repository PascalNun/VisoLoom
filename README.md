# VisoLoom

**Generative Representation for Rhino**

VisoLoom lets you use an image model as your renderer in Rhino. You can run the model locally on your computer, on your own server or through a cloud provider.

Set the camera and materials in Rhino. Choose how you want to show the view, from a sketch to a photorealistic image. The model generates the image from what’s visible in the viewport and your instructions. Use **Compare** to check the result against the original view, down to the edge of an opening or a change of finish.

[Render and compare](docs/first-render.md) · [Example study](examples/pavilion.md) · [Build for Rhino 8](DEVELOPMENT.md#requirements) · [Roadmap](docs/roadmap.md)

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

[Build the pavilion in Rhino](examples/pavilion.md) or read [how the model interprets the view](docs/architecture/material-appearance.md).

## Where the render runs

Choose a destination in **Settings…**, then select a specific model in the Render panel.

| Destination | What you need |
| --- | --- |
| **This computer** | A [prepared local engine](engine/README.md) and compatible model files. On a configured Mac, selecting an installed model starts the engine. |
| **Cloud providers** | An API key for OpenAI, Google, xAI or Black Forest Labs. **Add connection…** also supports OpenRouter, Langdock and [OpenAI-compatible image endpoints](docs/architecture/image-gateways.md). Available models depend on the account. Rendering may incur charges. |
| **Your server** | The HTTPS address and access token for a [VisoLoom-compatible service](docs/architecture/your-server.md). |

## What the image model receives

The captured view is the visual reference. The representation preset and your optional prompt describe how to draw it. Local FLUX models use short instructions. Cloud requests also include camera, framing, units, clipping and material summaries. OpenAI can also receive layer and material names and material descriptions if you opt in. The Rhino file stays with you.

[Review the input and destination](docs/first-render.md#check-what-leaves-rhino) before rendering confidential work.

## Try it today

Build the plug-in for Rhino 8 using the [macOS instructions](DEVELOPMENT.md#quick-test-on-your-mac) or the [Windows build](DEVELOPMENT.md#requirements) and [loading instructions](DEVELOPMENT.md#load-and-exercise-the-plug-in). Local model setup is separate. Windows GPU rendering still needs native validation.

With the plug-in loaded, follow [Render and compare a Rhino view](docs/first-render.md). The guide covers connections, custom framing, comparison and keeping the images with the project.

## Documentation

- **Designers** · [Render and compare](docs/first-render.md) · [Pavilion study](examples/pavilion.md) · [Representation presets](examples/presets)
- **Developers** · [Build and test](DEVELOPMENT.md) · [Contributing](CONTRIBUTING.md) · [Architecture decisions](docs/adr/README.md) · [Scene Package](docs/scene-package/specification.md)
- **Product direction** · [Principles](docs/ux/product-principles.md) · [Roadmap](docs/roadmap.md) · [Planned Library](docs/ux/library.md)

## Licence

VisoLoom's source is licensed under **GPL-3.0-or-later** — see [LICENSE](LICENSE) and the [licence status](docs/legal/licensing-status.md); the analysis behind the choice is in the [decision memo](docs/legal/software-licence-decision.md). The GPL covers the code: anyone may use, study, modify and redistribute it, including commercially, with distributed changes published under the same terms. The **VisoLoom name is not licensed by the GPL** — and neither are the brand identity assets in `assets/brand`, which stay with their creator. Derivative distributions carry their own name and may not imply endorsement. Bundled-library notices will be recorded before any binary distribution.
