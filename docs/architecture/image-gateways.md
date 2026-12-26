# Additional image connections

For designers and studio administrators connecting VisoLoom to a cloud gateway or an existing image service.

Open **Settings → Cloud providers → Add connection…**. Choose a connection type, give it a recognisable name and enter the API key. For a custom endpoint, enter the HTTPS API base address, including any path prefix. Connect to discover the image models available to that key. The check reads the model list or, for fal.ai, model pricing. It sends no Rhino view and generates no image.

Return to the Render panel and choose a model under the connection's name. VisoLoom keeps that connection and exact model identifier with the project, even when the same model is offered by another service. Use Settings to refresh the model list, replace the saved key or remove the connection. Keys are saved in the computer's credential store.

## Connection types

| Connection | Setup | Image editing API |
| --- | --- | --- |
| OpenRouter | OpenRouter API key | [Image API](https://openrouter.ai/blog/tutorials/image-generation/) using references and the image model catalogue |
| fal.ai | fal API key | [Seedream 5.5](https://fal.ai/models/bytedance/seedream/v5.5/edit/api), Seedream 5 Pro, Seedream 5 Flash and [FLUX.1 dev image to image](https://fal.ai/models/fal-ai/flux-general/image-to-image/api) |
| Langdock | Personal Model Gateway API key and EU or US region | [OpenAI-style image edits](https://docs.langdock.com/en/developer/completion-api/openai-image-edits) |
| OpenAI-compatible endpoint | HTTPS base address such as `https://studio.example/v1` and a key from the service administrator | `GET models` and `POST images/edits` relative to the base address |

For **fal.ai**, click **Connect** or **Refresh models** on an existing connection. VisoLoom checks pricing at `api.fal.ai` for the editors above and lists those returned. This check runs no inference. Choose an editor in the Render panel. The prepared PNG (up to 8 MiB) and instructions go to `fal.run`. Depth and material maps stay local. Seedream 5.5 accepts a canvas of 921,600 to 8,294,400 pixels. The Pro and Flash profiles cap it at 4,624,220 pixels. FLUX uses up to 1,048,576 pixels.

An OpenAI-compatible image service must implement image editing, accept a PNG reference and prompt, and return an image using the OpenAI image-edit response format. Compatibility with the chat completions API alone is insufficient. VisoLoom gives discovered GPT Image models their compatible size profiles. For a deployment with a custom image model identifier, enter the exact identifier supplied by its administrator. The service must accept the image-edit request and supported frame sizes.

OpenRouter exposes models through a dedicated image catalogue; VisoLoom selects from image editors with reference input and supported frame sizes. The chosen model ID stays explicit in the request. Langdock uses its regional Model Gateway and allows selection from compatible image-edit deployments. Cloud usage is governed by the selected service's account, routes and terms.

The adapters use the existing preview, output sizing, prompt inspection, progress, comparison and image saving workflow. The prepared image, prompt and Rhino scene summary go to the gateway. A gateway may route the request to an upstream model provider. Check the organisation's approved processing regions, retention terms and upstream services before sending confidential designs.

## Technical reference

The adapter implements `IRenderProvider` and returns a validated result with exact connection and model identity. Discovery is separate from generation, and render submission checks that the selected model and size profile remain available. Requests use the selected HTTPS API base; adapter code preserves the path prefix and restricts redirects and external result handling. Model lists are cached independently of credentials.

HTTP fixtures cover the supported request and result contracts. Live account tests require a configured account and an explicit render.

The [fal.ai discovery plan](../development/fal-model-discovery.md) is implemented: **Connect** and **Refresh models** discover compatible editors automatically, and the four listed above remain the reviewed recommendation. A newly released editor that follows a supported contract appears after a refresh without updating VisoLoom.

## Further connections

| Service | API and integration status |
| --- | --- |
| Amber | On hold. The workspace generated an image, but the [public API tests](amber-image-editing.md) returned no usable image. |
| MeinGPT | [Assistant and workflow API](https://meingpt.com/en/docs/api). Investigate availability of image-tool results. |
| nele.ai | [Image generation](https://www.nele.ai/de/funktionen/wissenswertes/ki-modelle/bildgenerierung-mit-ki-von-nele-ai-fuer-unternehmen). Verify a public reference-image edit route. |
| Open WebUI | [Image API](https://docs.openwebui.com/reference/api/audio-and-images/) with its own edit contract. |
| VisoLoom server | [Your server](your-server.md) supports the existing prepared-image job protocol for a studio GPU host or an administrator-managed bridge. |
