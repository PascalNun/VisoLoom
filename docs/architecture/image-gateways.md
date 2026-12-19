# Additional image connections

For contributors integrating company-managed AI services and image model gateways. A designer should be able to use an existing organisational account directly from the Render panel.

## Provider routes

A destination is the service that receives the prepared Rhino capture. A model is the image editor available through that destination. A connection can expose several editors, using their exact identifiers.

| Candidate | Published image route | Implementation decision |
| --- | --- | --- |
| amber | Native chat tool `imageGeneration`, with uploaded files passed by ID. Tool support through the API is experimental. | [Verify the tenant](amber-image-editing.md) before choosing an adapter. |
| LiteLLM Proxy | OpenAI-shaped `POST /v1/images/edits` | First candidate for a configurable edit endpoint. Use a configured image-editing deployment and test its request constraints. [API reference](https://docs.litellm.ai/api-reference) |
| OpenRouter | `POST /api/v1/images` with reference images in `input_references` | A dedicated JSON image request covers compatible models across several providers. Discover image endpoints and check reference-image support. [Image API guide](https://openrouter.ai/blog/tutorials/image-generation/) |
| Open WebUI | `POST /api/v1/images/edit` | Relevant for studios operating their own AI infrastructure. Its image catalogue reports editing capability. [Image API reference](https://docs.openwebui.com/reference/api/audio-and-images/) |
| VisoLoom server | Existing prepared-image job protocol | Use the current server connection for a studio GPU host or an administrator-managed adapter. [Your server](your-server.md) |

These are integration candidates. The public contracts and model listings are useful for choosing tests. Actual image editing, supported sizes, credentials and result retrieval need separate verification. Chat and image routes can have different capabilities and billing.

## Settings and Render panel

Add an **Add connection…** action under Cloud providers once the first additional adapter is working. It opens a small form.

| Field | Purpose |
| --- | --- |
| Name | Identifies the organisation or service, for example Studio AI. |
| Connection type | Selects a supported API contract, such as OpenAI-compatible image editing. |
| Base URL | The administrator-supplied HTTPS API address. Preserve required path prefixes for compatible gateways. |
| API key | Stored with the existing credential store, scoped to this connection. |
| Refresh models | Discovers the exact identifiers exposed to the account, then shows compatible image editors. |
| Test image edit | An explicit small synthetic edit that verifies the connection and response format. Show the outcome and model used. |

A connected destination appears with its name in the Render model picker. Models retain their exact connection identity and identifier in the project preference and render history. A disconnected destination stays out of the available models. Reuse the source preview, output sizing, prompt inspection, progress, comparison and image saving already in VisoLoom.

## Implementation boundary

The current `IRenderProvider` interface accepts the scene, prepared assets, instructions and frame plan, and returns a validated image. Keep the existing provider boundary. Add a configurable endpoint for the verified OpenAI-shaped edit contract first. Keep other request and response shapes in their respective adapters. A studio with an unusual backend can implement the existing VisoLoom server protocol in an external bridge.

Discovery and preparation need a model-specific profile with confirmed reference input and image output, accepted image size and format, and supported parameters. Avoid inferring editing support from a text model's name or a generic image-input flag. A model with no verified size profile needs a limited acceptance fixture before it is offered for everyday rendering.

Keep credentials within the selected connection's approved origin. Validate redirects and result locations, bound response sizes and decoded pixels, and handle cancellation and timeouts using the existing provider failure flow. Record the actual route and model, and the reported charge where available. Respect the firm's allowed processing regions, retention terms and upstream provider policy. Gateways may route to another host for inference. An organisation's gateway should only use routes its administrators have approved.

## Development order

1. Investigate amber with a small synthetic reference using the approved tenant account. If successful, pin the supported edit contract.
2. Build the first reusable configurable image-edit connection against a documented compatible endpoint and an HTTP fixture. Test model discovery, actual reference delivery, output decoding, failure and cancellation.
3. Add named connections to Settings and the existing model picker. Verify persistence, credential separation and switching destinations in Rhino.
4. Add another gateway only when its verified editing contract and a useful target deployment justify it.
