# Image editing through amber

For developers evaluating an amber connection for VisoLoom.

The amber workspace offers **Create → Image**. The public API documents model discovery, file upload and OpenAI-compatible chat completions. Chat can accept an image for analysis. Its schema accepts the tool name `imageGeneration` and lists it as unsupported for API use. The tool examples show chat and function calls. Amber documents [image downloads](https://developers.ambersearch.de/api-reference/openai/get-generated-image.md) from Markdown links in chat replies. Whether a given tenant can generate an image from a supplied reference still needs verification. [amber workspace tools](https://helpcenter.amber.de/help/articles/9983927-chat-with-amber) · [amber chat schema](https://developers.ambersearch.de/api-reference/openai/create-chat-completion) · [OpenAI-compatible chat examples](https://developers.ambersearch.de/api-reference/openai/create-chat-completion-openai-format)

A call that returns a function name and arguments leaves execution with the caller. VisoLoom needs amber to execute the image edit through the work tenant and return the resulting image. Image upload and model discovery can establish that a connection works. The image edit requires its own test. [amber file upload](https://developers.ambersearch.de/api-reference/endpoint/upload-file) · [amber model discovery](https://developers.ambersearch.de/api-reference/openai/list-models)

## Tenant access and cost

amber's public [model catalogue](https://amber.de/modelle/) lists GPT Image 2 and newer image models. Its [pricing information](https://amber.de/preise/) treats API consumption separately from the interactive workspace subscription. Check the tenant's model availability, API credits and administrator permissions before submitting an edit.

amber documents hosted access in Europe and data processing safeguards. A firm's use of VisoLoom should follow the firm's agreement with amber, including the permitted image model routes and the handling of uploaded and generated files. [Product and security overview](https://amber.de/produkt/)

## Verify an image edit

Run [the test](../../examples/amber/check_edit.py) from the repository root with Python 3 and Pillow 9.1 or later. Replace the example address with your approved amber tenant. Enter the key at the hidden terminal prompt or use `AMBER_API_KEY`. Users with the Developer role can create a key in [technical settings](https://developers.ambersearch.de/mcp/introduction#authentication).

First check [API access and remaining credits](https://developers.ambersearch.de/api-reference/openai/get-credits) and list the available chat models. This step uploads nothing.

```sh
python3 examples/amber/check_edit.py https://studio.ambersearch.de
```

With approval to spend API credits, replace `CHAT_MODEL_ID` with an exact ID from the list. This selects the chat model. The image model that performs the edit may be different.

```sh
python3 examples/amber/check_edit.py https://studio.ambersearch.de --edit 'CHAT_MODEL_ID'
```

The test uploads a synthetic PNG, passes its ID in `metadata.files` and requests one edit using `imageGeneration`. The upload may remain on the tenant. The script makes no retries. Check usage before repeating an interrupted request.

## Test a saved Amber configuration

In [Amber’s editor](https://helpcenter.amber.de/de/articles/3705205-agenten-erstellen), enable **KI Bildgenerierung** and leave Deep Research off. Keep the configuration private, with no company data sources. Use its UUID for a separate, potentially billable test.

```sh
python3 examples/amber/check_edit.py https://studio.ambersearch.de --edit 'CHAT_MODEL_ID' --agent 'UUID'
```

The [chat API](https://developers.ambersearch.de/api-reference/openai/create-chat-completion) validates the supplied chat model ID and then uses the saved model and tools. The test sends the same synthetic image and instruction through this route. Image editing through the API remains unverified.

To distinguish basic generation from reference handling, keep the same saved configuration and replace `--edit` with one of these options. Each command makes a separate potentially billable request.

- `--generate` asks for a blue square on white without uploading anything. Exit 0 means an image decoded. Check the composition in `result.png`.
- `--reference` asks for a new image based on the same synthetic PNG used for editing. Compare the returned image with the source and check the same landmarks as for an edit.

## Compare default tool selection and streaming

Run these separately with the same available chat model. Both omit the tools field and saved configuration. This tests Amber’s defaults without assuming it will enable image generation. Each request uploads a fresh copy of the same PNG and can consume credits.

```sh
python3 examples/amber/check_edit.py https://studio.ambersearch.de --reference 'CHAT_MODEL_ID' --omit-tools
python3 examples/amber/check_edit.py https://studio.ambersearch.de --reference 'CHAT_MODEL_ID' --omit-tools --stream
```

Check the actual response format. The streaming test assembles text fragments through the final completion event. If the server returns JSON for both, the comparison cannot establish how streaming behaves.

## Read the result

The instruction asks for a red square to turn blue. It leaves the other shapes and their locations unspecified so that a model needs the reference to reproduce them.

- **Exit 0 after an edit** means the returned image passed five colour samples. Compare `source.png` and `result.png` in the printed temporary folder. Check the edges, spacing and framing as well as the green circle, orange triangle and purple bar.
- **Exit 2** means the samples failed or no supported image was found. The test reads static PNG, JPEG, GIF and WebP images. It ignores tool arguments. For a Markdown image on the exact tenant’s HTTPS image route, it requests one file with the same credentials. It rejects redirects and other links.
- **Exit 1** indicates an access, request, response or local file error. An error after submission can still cost credits.

When no image is available, check the finish reason, text length, link indicator and media fields. A missing tool call in the reply does not establish whether amber ran a tool internally. To inspect the first 600 characters of a text reply in a private terminal, include `--show-text` on the edit request. Keep the excerpt private. Each new edit request can use credits.

Before adding a provider, confirm with amber that the tenant can pass the actual reference to the editor, retrieve the result, identify the image model and manage retained files. Record only the response structure, status and credit use. Keep credentials, image data and private identifiers out of reports.

Run the offline checks with `python3 -B -m unittest discover -s examples/amber -v`.

## Connection in Settings

Once the tenant supports that path, add it as an optional cloud connection using the existing Settings flow. Give the connection a name, store its credential in the existing credential store, and display the destination beside the model name. Offer only image-editing routes verified for the connected tenant in the Render picker. Use the existing source preview, result comparison and history. If the tenant rejects the edit, show that failure in place and keep the selected destination. See [additional image connections](image-gateways.md) for the shared design.
