# Image editing through Amber

For developers evaluating Amber as a VisoLoom render destination.

**On hold.** The web workspace produced an image from a supplied reference. None of seven public API requests on the same tenant returned a usable image. Amber stays out of Settings and the Render panel until the public API can complete a reference edit.

## What the tests established

Authentication, credit checks, chat model discovery and PNG upload worked. The tests used `POST /api/beta/amberai/chat/completions` with `azure/gpt-6.1-sol` as the requested chat model. A saved configuration can override that model. The image model that would perform the edit remains unknown.

| Public API request | Calls | Observed result |
| --- | ---: | --- |
| Edit with explicit `imageGeneration` | 2 | Neither returned an image. The repeat reported that editing was unavailable. |
| Edit with image generation enabled in a saved configuration | 1 | Editing reported unavailable. |
| Generate from the reference with the same configuration | 1 | Generation reported unavailable. |
| Generate from text alone with the same configuration | 1 | Same result without a file upload. |
| Generate from the reference with default tools and no saved configuration | 2 | JSON and streaming both returned text reporting generation disabled. The stream completed in six events. Neither reply included an image link. |

The seven requests used about 0.177 API credits in total. This measures unsuccessful requests only. Several replies identified the red square even though the instruction only named a red shape. This suggests the chat model could interpret the attachment. It does not show that an image editor received it.

The browser used a different conversation route, streamed events and fetched a separate PNG preview. The outgoing tools list was empty. These observations describe the web client only. They do not establish which tools ran on the server or whether other tenants have the same limits. VisoLoom should use documented API credentials and routes without depending on browser sessions.

## When to retest

The [chat reference](https://developers.ambersearch.de/api-reference/openai/create-chat-completion) accepts the name `imageGeneration` but says it is not officially supported. The [image download reference](https://developers.ambersearch.de/api-reference/openai/get-generated-image.md) explains how to retrieve a generated image from a Markdown link. A download route alone cannot establish that a tenant can invoke the editor.

Revisit when Amber documents a supported reference edit or a tenant explicitly enables image generation for API clients. Require a returned image that preserves the reference landmarks and changes the intended region. Confirm the image model, credit use and file retention before offering the connection.

## Tenant access and cost

Amber’s public [model catalogue](https://amber.de/modelle/) lists GPT Image 2 and newer image models. Its [pricing information](https://amber.de/preise/) treats API consumption separately from the interactive workspace subscription. Check the tenant's model availability, API credits and administrator permissions before submitting an edit.

Amber documents hosted access in Europe and data processing safeguards. A firm's use of VisoLoom should follow the firm's agreement with Amber, including the permitted image model routes and the handling of uploaded and generated files. [Product and security overview](https://amber.de/produkt/)

## Verify an image edit

Run [the test](../../examples/amber/check_edit.py) from the repository root with Python 3 and Pillow 9.1 or later. Replace the example address with your approved Amber tenant. Enter the key at the hidden terminal prompt or use `AMBER_API_KEY`. Users with the Developer role can create a key in [technical settings](https://developers.ambersearch.de/mcp/introduction#authentication).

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

The instruction asks for the red shape to turn blue. It leaves the other shapes and their locations unspecified so that a model needs the reference to reproduce them.

- **Exit 0 after an edit** means the returned image passed five colour samples. Compare `source.png` and `result.png` in the printed temporary folder. Check the edges, spacing and framing as well as the green circle, orange triangle and purple bar.
- **Exit 2** means the samples failed or no supported image was found. The test reads static PNG, JPEG, GIF and WebP images. It ignores tool arguments. For a Markdown image on the exact tenant’s HTTPS image route, it requests one file with the same credentials. It rejects redirects and other links.
- **Exit 1** indicates an access, request, response or local file error. An error after submission can still cost credits.

When no image is available, check the finish reason, text length, link indicator and media fields. A missing tool call in the reply does not establish whether amber ran a tool internally. To inspect the first 600 characters of a text reply in a private terminal, include `--show-text` on the edit request. Keep the excerpt private. Each new edit request can use credits.

Record only the response structure, status and credit use. Keep credentials, image data and private identifiers out of reports.

Run the offline checks with `python3 -B -m unittest discover -s examples/amber -v`.

## Connection in Settings

Once the tenant supports that path, add it as an optional cloud connection using the existing Settings flow. Give the connection a name, store its credential in the existing credential store, and display the destination beside the model name. Offer only image-editing routes verified for the connected tenant in the Render picker. Use the existing source preview, result comparison and history. If the tenant rejects the edit, show that failure in place and keep the selected destination. See [additional image connections](image-gateways.md) for the shared design.
