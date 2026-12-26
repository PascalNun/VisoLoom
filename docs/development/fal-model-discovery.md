# Automatic model discovery for fal.ai

Implementation plan for contributors working on the cloud model picker. The [current connection](../architecture/image-gateways.md) checks pricing for three Seedream editors and one FLUX editor. This proposal replaces the fixed list with discovery of compatible editors. It changes neither the local model library nor other gateway integrations.

A designer should be able to refresh fal.ai, find a newly released editor and render the current Rhino view without updating VisoLoom when the editor follows a supported contract. Opening the picker must work from cache. Only an explicit render may send the design or incur inference costs.

**Implementation status (2026-11-26):** the schema matcher (`FalModelMatcher`), catalogue reader (`FalCatalogue`), full discovery and single-endpoint render preflight are implemented with HTTP-fixture tests, including the reviewed-exception seam, contract-derived versions and the recommended-first ordering. The Render picker groups remaining matches under a searchable “More models” heading, connection caches carry a refresh timestamp, and a stale connection schedules one coalesced background refresh on its next use. Live account validation (delivery step 4: a read-only catalogue scan and deliberate renders) still requires a configured fal.ai key and remains open, as do native macOS/Windows UI checks of the picker.

## What qualifies for the picker

Answer three questions separately.

1. **Is the endpoint listed?** The public catalogue reports active endpoints. A successful authenticated pricing lookup confirms the key works for that lookup. Neither guarantees permission, credits or a successful render.
2. **Can VisoLoom use it?** A reviewed adapter must support the task, request, framing and result. A new endpoint can qualify without a new line of code. An unfamiliar contract needs review.
3. **Should we recommend it?** Maintain a short, ordered list of exact IDs with evidence from Rhino views. Evaluate camera and geometry fidelity, material placement, representation, latency and cost. A new release never inherits a recommendation by name.

A matching set of JSON fields alone cannot distinguish a whole-view edit from a style transfer or a cutout tool. Use known editing families and explicit task metadata as positive evidence. Hold ambiguous tasks for review. Keep a small, tested exception table for exact IDs with misleading metadata, narrower limits or known problems. Exclusions win. Exceptions cannot bypass input or result validation.

## Data flow and ownership

| Existing location | Proposed change |
| --- | --- |
| [FalImageProvider](../../src/VisoLoom.Providers/FalImageProvider.cs) | Use full discovery when constructed for Settings. With a selected ID, resolve just that endpoint and retain the validated binding for submission. Replace the constructor's four-ID lookup with syntax validation. |
| VisoLoom.Providers | Add a fal catalogue reader for HTTP and a pure matcher for recorded schemas. Keep request builders and result readers beside the provider. Introduce no cross-provider framework yet. |
| [GatewayConnections](../../src/VisoLoom.Plugin/GatewayConnections.cs) and [Settings](../../src/VisoLoom.Plugin/GatewayConnectionsView.cs) | Reuse Prepare, RefreshModelsAsync, Save and PublishIfCurrent. Publish complete snapshots only. Guard edits and background refreshes against a stale connection. |
| [Render panel](../../src/VisoLoom.Plugin/VisoLoomPanel.cs) | Derive the two picker groups from cached capabilities. Keep the existing inline picker and exact project selection. |
| [CaptureCoordinator](../../src/VisoLoom.Plugin/CaptureCoordinator.cs) | Preserve the selected-ID, version, frame-plan and preview checks. Never publish a single-model preflight as the connection's full list. |
| [GatewayImageEdit](../../src/VisoLoom.Providers/GatewayImageEdit.cs) | Keep the existing reference validation, frame preparation, output checks and restoration. |

The matcher returns either a rejection reason or a binding containing the public endpoint ID, display name, adapter and revision, effective limits, fixed request options and response decoder. Derive ModelCapabilities from this binding. Persist only the existing capabilities, a compact contract revision and refresh time. Never execute instructions or code from a schema.

## Connect and refresh

1. Query [fal model search](https://fal.ai/docs/platform-apis/v1/models) at `https://api.fal.ai/v1/models?category=image-to-image&status=active&limit=50&sort=recent`. Use public requests without credentials. Keep filters, order and limit fixed while following the encoded `next_cursor`. Deduplicate exact case-sensitive endpoint IDs. A cursor can span a changing catalogue. Reject repeated cursors, contradictory pagination and conflicting duplicates.
2. Also look up the four existing IDs and any reviewed category exceptions directly. This handles categorisation changes. Require active status and the same checks as search results. A missing saved selection remains visible as unavailable.
3. Fetch candidate definitions using repeated URL-encoded `endpoint_id` parameters and `expand=openapi-3.0`. Use batches of ten within fal's 50-ID find limit. Associate results by ID, never array position. Ignore unrequested IDs. Reject missing or ambiguous definitions for that model. A failed batch transport invalidates the refresh.
4. Match each definition locally. Query [authenticated pricing](https://fal.ai/docs/platform-apis/v1/models/pricing) at `https://api.fal.ai/v1/models/pricing` for matching IDs in small batches using the existing Key header. Retain the current policy of requiring an exact entry in `prices`. Record missing pricing separately from an unsupported schema. Do not rank unlike billing units by price.
5. Build a deterministic snapshot off the UI thread. Save only after successful validation and a final connection identity check. Key replacement invalidates pending work. Never retain the previous key's catalogue under a new key after a failed connection check.

Start with two concurrent metadata requests, 20 pages, 8 MiB per decoded response, 64 MiB total and 90 seconds per full refresh. These are proposed application limits. Measure them against a complete catalogue before release. Propagate cancellation from Settings. For metadata only, retry once on 429 or transient 5xx within the deadline, respecting Retry-After. If the delay exceeds the deadline, defer the refresh. Never retry an inference POST automatically.

## Match the actual image operation

Resolve the single generation POST's JSON request body. For queue-shaped definitions, inspect the matching result GET at the operation's `/requests/{request_id}` path. Its successful result describes the generated images. The submission response may describe only queue status. The Seedream 5.5 schema also uses an internal path different from its public endpoint ID. Use those paths solely to interpret the schema. Keep the current synchronous transport.

Follow only local component references. Limit resolution depth, detect cycles and reject external references. Accept a union only when one supported choice can be selected unambiguously, such as a custom width and height object alongside named presets. Reject unresolved requirements, conflicting bounds and unknown mandatory fields. Ignore optional fields only when their defaults are compatible.

| Adapter | Required behaviour | Starting fixtures |
| --- | --- | --- |
| Single reference | Send the prepared PNG as `image_url`. Use strength 0.60 only for the existing reviewed FLUX recipe. | [FLUX.1 dev](https://fal.ai/models/fal-ai/flux-general/image-to-image/api) |
| Reference list | Send the same PNG as the sole item in `image_urls`. One item must be valid. Omit FLUX-specific options. | [Seedream 5.5](https://fal.ai/models/bytedance/seedream/v5.5/edit/api), 5 Pro and 5 Flash |

Both adapters require a string prompt, a supported inline PNG input, exactly one output, an explicit PNG format or guaranteed equivalent, synchronous inline delivery and a supported result shape. Require documented data-URI semantics for the route or reviewed family. A URL field typed as a string is insufficient evidence. Reject ambiguous image inputs, mandatory masks, multiple required references, style-only controls, upscaling, background removal, video and training. A different aspect-ratio API, required control or result decoder needs its own tested mapping.

Read width, height, area, aspect bounds, dimension multiples and relevant fal extensions from the chosen size variant. Intersect them with VisoLoom's limits. Preserve today's reviewed limits for the four existing profiles. Reject impossible or unknown framing rules. Use ResolutionPlanner for linked and free frames. Keep the 8 MiB upload cap and the current result byte, PNG and canvas validation. Never infer support for extra passes from optional fields.

## Cache, selection and rendering

- Use the existing per-connection cache. Respect the 512-model limit per connection and the combined four-million-character settings limit enforced in code (4 × 1024 × 1024). Store no schemas, response bodies, signed URLs or keys there. If limits are exceeded, preserve the previous snapshot and report incomplete discovery. Never silently truncate.
- Refresh on Connect, key replacement and **Refresh models**. After 24 hours, schedule one background refresh on the next use of the connection. Coalesce concurrent refreshes. Manual refresh bypasses freshness. On transport failure, retain the previous list and show its last successful refresh time. On failed authentication, require reconnection before rendering. Distinguish a valid empty catalogue from a failed scan.
- Keep the connection ID and exact endpoint ID as project identity. Use a stable, identifier-safe contract revision in ModelCapabilities.Version derived from adapter revision, request semantics, effective limits and decoder. Exclude display names, pricing and ordering. Preserve existing ID-based versions for unchanged legacy contracts. For changed contracts, refresh the cached profile and require a new preview without changing the model. Never claim that a contract revision pins the provider's underlying weights.
- Show **Recommended** first and the remaining matches under searchable **More models**. Search display name, family and endpoint ID. Show the ID when names collide. Sort newer releases first within each family, with a stable ID tie-breaker. Keep the current selection visible even if it is outside Recommended. Browsing, refreshing or removing an endpoint must never select a replacement.
- Before a render, repeat the schema and pricing checks only for the selected public ID. Compare the binding against the preview, including its effective size plan. If unavailable, changed or unverifiable, stop before upload and give the user the appropriate refresh, preview or reconnect action. Recheck the connection and document after awaiting network calls.
- Send only the prepared image and approved render fields to `https://fal.run/{endpoint_id}`. Validate every ID segment against the gateway rules and reject dot segments, escaped separators, queries, fragments and absolute URLs. Build requests only at the two fixed HTTPS origins with redirects disabled. Keep the existing storage and fallback headers. Accept only the expected single inline PNG. Never fetch an arbitrary result URL. On uncertain submission, tell the user to check usage before retrying.

## Delivery and acceptance

1. **Extract the matcher.** Add small sanitised fixtures to [provider tests](../../tests/VisoLoom.Protocol.Tests/FalImageProviderTests.cs). Reproduce all four current requests and size plans. A fictitious new compatible Seedream version must pass without editing an ID list. Reject a lookalike with a required mask, style-only input, URL-only result or incompatible framing.
2. **Wire discovery and preflight.** Exercise pagination, reordered batches, duplicates, malformed references, alias paths, queue status versus image results, stale cache, cancellation, key changes, throttling and partial failures. Assert that discovery never posts, exposes a credential to another origin or includes Rhino data. Verify one-model preflight leaves the full list intact and a changed contract blocks upload.
3. **Connect the picker.** Test search, model removal, offline reopening, same-name models across connections, legacy project recovery and refresh during selection on macOS and Windows. Verify a new connection can discover models without a sample render. Check that opening a saved project never changes its chosen provider.
4. **Validate with real views.** Start with a read-only catalogue scan. Inspect exclusions and compare the four legacy profiles. Separately run deliberate renders for each supported adapter with the same Rhino view. Check saved model identity, framing, PNG restoration and handling of an interrupted submission. Keep live requests out of automated tests.

Run the solution tests and Rhino plug-in build before shipping. Keep rejection counts by reason in bounded diagnostics. If a family proves unreliable, disable its matcher while retaining the four reviewed routes and saved selections.
