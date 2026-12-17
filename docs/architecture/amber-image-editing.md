# Image editing through amber

For developers evaluating an amber connection for VisoLoom.

The amber workspace offers **Create → Image**. The public API documents model discovery, file upload and OpenAI-compatible chat completions. Chat can accept an image for analysis. Its schema accepts the tool name `imageGeneration` and lists it as unsupported for API use. The tool examples show chat and function calls. The published contract leaves the image edit and image result formats unverified. [amber workspace tools](https://helpcenter.amber.de/help/articles/9983927-chat-with-amber) · [amber chat schema](https://developers.ambersearch.de/api-reference/openai/create-chat-completion) · [OpenAI-compatible chat examples](https://developers.ambersearch.de/api-reference/openai/create-chat-completion-openai-format)

A call that returns a function name and arguments leaves execution with the caller. VisoLoom needs amber to execute the image edit through the work tenant and return the resulting image. Image upload and model discovery can establish that a connection works. The image edit requires its own test. [amber file upload](https://developers.ambersearch.de/api-reference/endpoint/upload-file) · [amber model discovery](https://developers.ambersearch.de/api-reference/openai/list-models)

## Verify an image edit

Use an approved test tenant and a synthetic Rhino capture with a distinct crop and visible landmarks. Use the tenant's documented credential and only the authorization scope needed for the test. Send the prepared image and instructions for a recognisable change of representation with the landmarks held in place.

Record the request and response shape with credentials and document data removed. Confirm which tenant and model performed the edit, whether the source image was used, and whether the result arrives as bytes or through an authenticated download. Check image format, maximum frame size, failure and timeout behaviour, and whether a disconnected job can be retrieved. Confirm the tenant's handling of uploads and outputs with the organisation that runs it. Consult amber's supported API contract before relying on an experimental tool name for a shipped feature.

## Connection in Settings

Once the tenant supports that path, add it as an optional cloud connection using the existing Settings flow. Give the connection a name, store its credential in the existing credential store, and display the destination beside the model name. Offer only image-editing routes verified for the connected tenant in the Render picker. Use the existing source preview, result comparison and history. If the tenant rejects the edit, show that failure in place and keep the selected destination.
