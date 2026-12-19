# Image editing through amber

For developers evaluating an amber connection for VisoLoom.

The amber workspace offers **Create → Image**. The public API documents model discovery, file upload and OpenAI-compatible chat completions. Chat can accept an image for analysis. Its schema accepts the tool name `imageGeneration` and lists it as unsupported for API use. The tool examples show chat and function calls. The published contract leaves the image edit and image result formats unverified. [amber workspace tools](https://helpcenter.amber.de/help/articles/9983927-chat-with-amber) · [amber chat schema](https://developers.ambersearch.de/api-reference/openai/create-chat-completion) · [OpenAI-compatible chat examples](https://developers.ambersearch.de/api-reference/openai/create-chat-completion-openai-format)

A call that returns a function name and arguments leaves execution with the caller. VisoLoom needs amber to execute the image edit through the work tenant and return the resulting image. Image upload and model discovery can establish that a connection works. The image edit requires its own test. [amber file upload](https://developers.ambersearch.de/api-reference/endpoint/upload-file) · [amber model discovery](https://developers.ambersearch.de/api-reference/openai/list-models)

## Tenant access and cost

amber's public [model catalogue](https://amber.de/modelle/) lists GPT Image 2 and newer image models. Its [pricing information](https://amber.de/preise/) treats API consumption separately from the interactive workspace subscription. Check the tenant's model availability, API credits and administrator permissions before submitting an edit.

amber documents hosted access in Europe and data processing safeguards. A firm's use of VisoLoom should follow the firm's agreement with amber, including the permitted image model routes and the handling of uploaded and generated files. [Product and security overview](https://amber.de/produkt/)

## Verify an image edit

Use an approved test tenant and a synthetic Rhino capture with a distinct crop and visible landmarks. Begin with the documented REST interface. Users with the Developer role can create an API key in amber's technical settings. The alternative is an administrator-registered OAuth client. [Authentication and API key access](https://developers.ambersearch.de/mcp/introduction#authentication)

| Step | Test |
| --- | --- |
| Discover | Use bearer authentication with `GET /api/beta/amberai/models` on the tenant origin. Record exact model identifiers and the available API credit budget. |
| Prepare | Use a small, synthetic PNG with distinctive geometry and material boundaries. Upload it through `POST /api/beta/files/upload?type=image` and retain the returned file ID for the call. |
| Edit | Investigate `POST /api/beta/amberai/chat/completions` with a discovered model, `metadata.files` containing the image ID and the named `imageGeneration` tool. This is an experimental route. Confirm whether amber accepts the invocation and supplies the source image to the editing model. |
| Retrieve | Check whether the documented response contains image bytes or an authenticated download. Validate media type, dimensions and the actual decoded image. |
| Verify | Check that the landmarks survive, which image model processed the request, how credits were applied and how the upload and result can be managed. Save a redacted response fixture. |

See the [model list](https://developers.ambersearch.de/api-reference/openai/list-models), [upload contract](https://developers.ambersearch.de/api-reference/endpoint/upload-file) and [chat contract](https://developers.ambersearch.de/api-reference/openai/create-chat-completion). The documentation index lists a credit endpoint, although the detailed page was unavailable during review. Confirm its current contract with amber.

The public [MCP tool list](https://developers.ambersearch.de/mcp/introduction#tools) covers search and document information. An MCP connection alone cannot establish that the image editor is callable. The documented native chat tool and file reference are the best initial investigation.

A successful chat answer or function invocation is insufficient. VisoLoom requires an edited image with the source composition. If the experiment succeeds, ask amber to confirm the supported invocation and result retrieval contract before shipping. Failed experiments should record the status and response shape without credentials, private file IDs or image payloads.

## Connection in Settings

Once the tenant supports that path, add it as an optional cloud connection using the existing Settings flow. Give the connection a name, store its credential in the existing credential store, and display the destination beside the model name. Offer only image-editing routes verified for the connected tenant in the Render picker. Use the existing source preview, result comparison and history. If the tenant rejects the edit, show that failure in place and keep the selected destination. See [additional image connections](image-gateways.md) for the shared design.
