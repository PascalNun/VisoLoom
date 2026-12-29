# Expand the local model catalogue

Implementation plan for contributors to VisoLoom's Rhino panel, local engine and installer. Baseline [1f50b70](https://github.com/PascalNun/VisoLoom/commit/1f50b70).

**Implementation status (2026-12-29).** Phase A1–A3 are implemented and tested, including unified package recognition, 32 installations, verify-and-register for downloads and linked folders, deregistration, registration locking, gated digest verification, and the refresh/render and receipt-safety fixes. Phase B1/B3 now provide Qwen-Image-2.1 with full engine, protocol and catalogue identity and a reviewed public download; the Qwen Research License and the absence of any rights inference are shown beside the package. B2 (a real reference edit) remains unproven on the 16 GB development Mac; no memory guard is raised to force it. B4 (Turbo) has an engine definition but remains local-files-only pending conversion review and a real fixed-eight-step edit. The vision flag spelling bug (`--llm_vision` underscore, not `--llm-vision` hyphen) was fixed against the staged binary and also covers the existing Qwen-Image-Edit-2511 and LongCat profiles. Phase C has a separately built `75c49f8` candidate and an Ideogram 4.6 Dev engine/protocol profile, but no accepted candidate pin, catalogue card or real Ideogram render. The candidate A/B record and its qualification gaps are in [local-runner-revisions.md](local-runner-revisions.md). Licence acceptance and rights remain between the publisher and user as specified in [ADR 0032](../adr/0032-gated-weights-huggingface-token.md).

A designer should be able to install a complete package through **Browse models** or link a folder through **Use existing files…** in **Settings → Local models**, choose it in **Render → Model → This computer**, and render the same Rhino view with the same representation controls. Switching models must leave the camera, frame, preset, user instructions, project history and saved comparison pair intact.

**First delivery.** Make installed and linked packages reach the running engine reliably. Prove the path with existing FLUX packages, then add Qwen-Image-2.1 through its reviewed download or locally supplied files. A separate runner upgrade enables the next editors only after its own acceptance evidence. Each delivery below can be reviewed and released independently.

## Scope and reading order

1. [Local engine decision](../adr/0022-engine-bundling-and-one-click-model-install.md) and [gated downloads](../adr/0032-gated-weights-huggingface-token.md) define ownership, installation and the runtime boundary.
2. [Local editor research](../providers/local-image-editors.md) covers intended uses, model families and publisher terms. [Existing recipes](local-render-completion-plan.md) describe the first eight native packages.
3. [Engine guide](../../engine/README.md) and [development checks](../../DEVELOPMENT.md) describe the current tools. Follow the code when an older guide disagrees with a live capability.
4. Start with A, then B. Apply D at every stage. Investigation of other families and preparation of runner builds can proceed in parallel. Keep the existing provider protocol, loopback service, subprocess isolation and project selection.

This work covers local image editing of a whole Rhino view. Leave cloud discovery, hosted services, text-only generation, additional guidance maps, layer decomposition, training and website work separate. Keep the capture compulsory. Do not send project data to a remote service when a local model fails.

## Implementation sequence

| Change | Entry point | Evidence to return before moving on |
| --- | --- | --- |
| 1. Recognise files | A1, starting with tests for the existing eight packages | Folder-to-profile matrix, including ambiguity and rejection cases |
| 2. Register and refresh | A2–A3, with temporary configurations | A ninth installation, a failed registration and a running-service refresh all preserve existing models |
| 3. Prove the editor | B1–B2, independent of the UI | Rights decision, verified components, two different reference edits and measured resource use |
| 4. Connect the editor | B3 and D | Rhino install or link, render, compare, reopen and unlink walkthrough |
| 5. Evaluate alternatives | B4 and C, independent decisions per family | Evidence to recommend, support as an alternative, or defer each variant |

If weights, rights or hardware are unavailable, finish the independent fixture tests and record the precise missing check. Do not mark a synthetic run as a working renderer. Keep an unproven recipe out of the default picker. A blocked candidate need not hold up the installation fixes.

## Product decisions

- **Discover releases continuously, curate locally.** Keep a reviewed catalogue shipped with the application. An upstream announcement or a new file in a model folder cannot create an executable profile. Let users bring their own exact compatible files. Never execute publisher scripts or infer a backend from a filename extension.
- **Support a range of machines.** An eligible workstation package remains visible on a compact Mac. Explain the actual constraint when a user cannot run it. Do not filter the catalogue to the development machine or put lab status labels on every card.
- **Separate availability from recommendation.** An editor can appear in **More local models** once its complete package, input contract, rights and runner path are understood. A central recommendation needs evidence that it improves a designer's choice. Do not promote solely on release date or parameter count.
- **Keep one workflow.** Use the existing native panel. Choosing an installed model should start the local service when needed. Load weights only for a job. Keep sampling on the model default unless the user chooses a valid override. Never carry an incompatible step count to another model.
- **Respect existing projects.** Opening a project, registering files or refreshing inventory never changes the chosen model. If the recorded model is missing, show its name and a route to Settings. Only an explicit selection changes the association.

## A. Make every supported installation usable

### A1. Establish one way to recognise a package

At the baseline, [model_install.py](../../engine/model_install.py) has eight native packages. [sdcpp_backend.py](../../engine/sdcpp_backend.py) exposes them through `PACKAGE_BACKENDS`. The two additional managed definitions cover the prepared MFLUX path and the older FLUX 3 CPU profile. They have separate identities.

[model_library.py](../../engine/model_library.py) recognises the legacy FLUX 3 triplet and a specific FLUX.2 4B layout. Its `backend_for` uses display text. A new flat package can appear incomplete or be routed to the prototype. Meanwhile [engine.py](../../engine/engine.py) chooses the first matching backend in `backend_for_directory`.

1. Give inspection and verification the same bounded matcher for native layouts. Derive required names from the existing package and role definitions. Return a stable profile ID and an explicit result for no match, incomplete, exact or ambiguous. Keep layout text for display only. Preserve the existing MFLUX inspection path.
2. Require one complete match. A folder containing two whole packages needs a more specific folder. Preserve the distinction between the legacy FLUX 3 autoencoder `flux2_ae.safetensors` and the managed package's `ae.safetensors`. Do not rename or merge earlier receipts.
3. Keep browsing cheap. Check file types, names, expected sizes and bounded metadata before hashing. Reject links, reparse points, unsupported files and network paths using the existing safeguards. Do not follow links into another application's cache. Show missing components by role.
4. For a registered native package, compare **each** component to its reviewed byte count and SHA-256 before issuing its first verified receipt. A digest calculated from whatever a folder contains cannot establish the expected variant. Reuse download verification where possible. Keep hashing off Rhino's UI thread, report progress and check cancellation. Recheck file identity before publishing.
5. Exercise the scanner, library plan, receipt selection and worker with the same fixture for each package. Validate role-to-file assignments, especially the transformer's first position and the projector versus the VAE. Use tiny test manifests injected in tests. Production pins remain mandatory.

**Done when** all eight layouts, MFLUX and the prototype resolve consistently. A renamed 2511 file, a missing projector, a mixed directory and an altered file all fail before inference. A failed addition leaves the previous selection and verified files usable.

### A2. Connect installation to the running service

[ModelDownloadService](../../src/VisoLoom.Plugin/ModelDownloadService.cs) records a verified download in the library. **Use existing files** in [LocalModelsControl](../../src/VisoLoom.Plugin/LocalModelsControl.cs) also adds a library entry. Neither operation alone guarantees that the runtime's installation list includes this receipt. [LocalEngineHost](../../src/VisoLoom.Providers/LocalEngineHost.cs) and [ManagedEngine](../../server/VisoLoom.ReferenceServer/ManagedEngine.cs) read the private engine configuration. The service builds its entries on startup.

[LocalModelLibrary](../../src/VisoLoom.Providers/LocalModelLibrary.cs) is the bridge to the library helper. Extend the folder report with an optional stable profile ID and preserve compatibility with older reports. Update the helper's list and plan operations to resolve each directory against its own registration. The current single configured path and receipt cannot represent several active copies. Keep passive inspection read-only.

Use the following ownership rules throughout installation and removal.

| Record | Purpose | Removal rule |
| --- | --- | --- |
| Package manifest | Reviewed components, source revisions, bytes, hashes and engine profile | Changes with a reviewed release |
| Installer ledger | Files downloaded and owned by VisoLoom | Only these can be deleted as a managed download |
| Model library | Paths the user chose to link or install | Unlinking never deletes external files |
| Verification receipt | Exact directory, verified contents, profile and first successful edit evidence | Invalidate evidence when the files or inference contract change |
| Runtime installation list | Receipt and directory pairs available to the service | Deregister when removed, preserving unrelated entries |

Proposed implementation for the desktop runtime:

1. Trace one fresh download and one manual link end to end using an isolated state directory. Record any existing configuration writer outside the installer before adding another. Use a single host-side registration operation for both paths. Keep user-owned receipts separate from installer receipt paths. Never put linked files in the deletion ledger.
2. After verification, update the desktop-owned installation list under a lock. Read the latest state, preserve unrelated entries and trusted Python/script paths, validate the prospective record, and replace it atomically with private permissions. Treat a repeated registration of the same copy as success. For a second copy of the same profile, keep the current active copy until the user chooses to replace it. A folder must never supply executable paths, flags or download URLs.
3. Preserve manually configured engines. When the supplied configuration is externally managed, keep it read-only. For a desktop-owned service, compose a private effective configuration from its trusted base and local registrations. Use the same effective path for inventory and service launch. Never rewrite a studio server configuration. Reuse [EngineRuntime](../../src/VisoLoom.Providers/EngineRuntime.cs) for host and Wine path conversions.
4. Resolve the eight-entry ceiling **before adding a ninth model**. Both `engine.py installed_models` and `ManagedEngine.FromConfiguration` can currently lose the entire inventory above eight. Target 32 distinct active entries, matching the current library and installer bounds. Align the 16 KiB configuration checks in Python, EngineRuntime and ManagedEngine, proposing 64 KiB for 32 long paths. Validate the serialized byte size before writing and reject overflow without eviction. Audit helper output, server response and startup time limits at the same time. Keep all other protocol limits scoped to their existing purposes.
5. Refresh file inventory without loading weights. If an owned service has stale capabilities, rebuild them after the current job ends. A controlled restart of the owned idle service is sufficient. Never stop an externally owned process. Coalesce simultaneous refreshes. Avoid probing or hashing the same executable tens of times at startup. Preserve per-job identity checks.
6. If registration fails after download, keep verified bytes and offer retry without another transfer. If a folder is moved, repair the link and verify again. Refuse removal of a busy package. On interrupted uninstall, reconcile missing records on restart and never delete a replacement folder just because it has the same path.

**Done when** installing with the service running makes the new selection usable without editing JSON or restarting Rhino. Close and reopen Rhino, render again, remove the package and verify the other models still work. Test 0, 1, 8, 9, 32 and 33 entries, duplicate IDs, a broken receipt, a missing drive, two concurrent writers, and an unavailable runtime. Use synthetic entries for capacity tests.

### A3. Preserve the first-render contract

Keep these distinctions in the code and use concise feedback in the panel.

| State | User action and outcome |
| --- | --- |
| Listed | **Install model…** for reviewed direct downloads, **Get weights…** for publisher access, **Use existing files…** for an exact local copy |
| Files present | Verify the copy and register its receipt. A linked directory alone cannot be rendered. |
| Verified, runner unavailable | Keep the installation. Explain whether the runner is missing, unsupported or incompatible and offer the appropriate recovery. |
| Runtime check passed | Allow the first render. Requiring a previous render here would block first use. |
| First edit succeeded | Record acceptance only after validating the result, source and model identity. Reuse it for that exact installation and recipe. |
| Memory pressure or cancellation | End the worker tree, preserve the last result and project selection, and make another render possible without restarting Rhino. |

[model_store.py](../../engine/model_store.py) currently records the backend and frame for acceptance. Keep the file digest and profile checks. Tie acceptance to a versioned backend identifier and verified runner build. If the runner, recipe or component set changes, invalidate only the affected acceptance. A legacy receipt can still identify a supported package. A startup check must never write success evidence.

## B. First new editor — Qwen-Image-2.1

Keep [Qwen-Image-Edit-2511](https://huggingface.co/Qwen/Qwen-Image-Edit-2511) intact. The [2.1 model](https://huggingface.co/Qwen/Qwen-Image-2.1) has a different encoder, projector, VAE and sampling recipe. The [pinned runner guide](https://github.com/leejet/stable-diffusion.cpp/blob/80c4707c535f877f1061d212dcf04bcfe41e35d8/docs/qwen_image_2.1.md) already documents reference editing. Try this before changing the runner.

### B1. Establish the package and rights

The [Qwen Research License, sections 2 and 3](https://huggingface.co/Qwen/Qwen-Image-2.1/blob/d26bb61231c349cf6b7896fa83353113880e1ba3/LICENSE) requires separate commercial rights and sets redistribution conditions. The source, conversion, encoder, projector, VAE and complete transfer path have been reviewed for the pinned public package, so **Download** is available; the licence link and research/commercial limitation remain visible. VisoLoom does not collect acceptance or decide rights. A public download, saved token or user-owned file does not establish commercial rights, and weights are not bundled. **Use existing files…** remains available for an exact local copy.

The table lists candidate files in runner role order. The revisions, byte counts and SHA-256 values below are repository metadata. Verify the actual downloaded bytes and the complete edit before treating this as a working package. The text encoder and vision projector share one revision.

| Index and role | Source at immutable revision | Bytes | SHA-256 |
| --- | --- | ---: | --- |
| 0 · Transformer | [qwen_image_2.1-Q4_K.gguf](https://huggingface.co/leejet/Qwen-Image-2.1-GGUF/blob/0bca76da6edd8a18211e9717454615c1bbaaf6ed/qwen_image_2.1-Q4_K.gguf) | 4,197,494,816 | `29f9c83c249ff0292fb2943fceddfa2319b446601866c82a4f8be062abea72c2` |
| 1 · Text encoder | [Qwen3VL-8B-Instruct-Q4_K_M.gguf](https://huggingface.co/Qwen/Qwen3-VL-8B-Instruct-GGUF/blob/f982a07559d4a2f6c8744d840bf6fccab30eea96/Qwen3VL-8B-Instruct-Q4_K_M.gguf) | 5,027,784,800 | `67d1659bfe71b89d50b45a4ad1a9e5b997e5bb16ce5da66a6a6167abd569e9e2` |
| 2 · Vision projector | [mmproj-Qwen3VL-8B-Instruct-F16.gguf](https://huggingface.co/Qwen/Qwen3-VL-8B-Instruct-GGUF/blob/f982a07559d4a2f6c8744d840bf6fccab30eea96/mmproj-Qwen3VL-8B-Instruct-F16.gguf) | 1,159,029,824 | `ca524100ebf825c9a870db1c580d03879e0da0ab2541697e2458e64891cf9d38` |
| 3 · VAE | [qwen_image_2.1_vae_bf16.safetensors](https://huggingface.co/Comfy-Org/Qwen-Image-2.1/blob/aacf31a6d48e707f352ecba714cee0680da3479b/vae/qwen_image_2.1_vae_bf16.safetensors) | 675,509,688 | `bb21f7473051e1ac368515dd3f2e15cd44d7a11748ee8823e1ddca3e4876b7c9` |

Total **11,059,819,128 bytes** before working space. The VAE source lives in a subfolder. Use its basename in the flat package. Check anonymous or gated access at each pinned revision, including redirects, without leaking a credential. Redirects are limited to reviewed HTTPS Hugging Face/CDN hosts and drop the bearer whenever the origin changes. Do not equate 11.06 GB on disk with memory needed to render.

### B2. Prove one reference edit outside Rhino

1. Confirm the staged binary's platform, digest and actual help output. Check the accepted spelling of the vision flag. The current builder uses `--llm-vision` while the pinned guide shows `--llm_vision`. Test with the actual binary before adjusting the shared builder.
2. Use a private job directory with a small synthetic pavilion, a prepared 512 × 384 PNG, the normal composed instructions and one output. Start from the documented Euler sampler, CFG 6, automatic resolution-dependent schedule and CPU offload. Use seed 1 for repeatability. Take the normal step count from the pinned runner, record it explicitly, then compare a shorter run. Do not copy 2511's zero-conditioning or flow-shift flags.
3. Repeat with a deliberately different source and identical text and seed. Both outputs must visibly follow their respective camera and massing. Reject a pipeline that ignores the reference, echoes it unchanged, crops the frame or emits an invalid PNG. Absence of the projector must fail before loading.
4. Keep VisoLoom's 64-pixel grid, compatible with the model's 32-pixel requirement. Start with the existing managed envelope of 128–1536 pixels per side, 1,572,864 pixels maximum, 16 MiB image and 2,048 UTF-8 prompt bytes. Narrow the profile if necessary. Check square, portrait and landscape, plus restoration to a non-grid export. Verify that long input fails visibly without truncation.
5. Measure the complete worker tree and memory pressure beside Rhino before fixing the memory budget. If the machine cannot run it, keep the integration testable with fixtures, record the missing evidence and continue other independent work. Never raise a guard to force the test.

### B3. Wire one complete identity through the product

The following IDs are proposed. Use them consistently in fixtures, receipts and the catalogue. Preserve every existing 2511 ID.

| Boundary | Proposed identity or change |
| --- | --- |
| Catalogue ID | `qwen-image-2-1`, display name **Qwen-Image-2.1** |
| Native package | `qwen-image-2-1-gguf`, four files in the order above |
| Managed model ID | `qwen-image-2-1-native` |
| Receipt profile | `sdcpp-80c4707-qwen-image-2-1` for the specified runner line |
| Backend identifier | `sdcpp-80c4707-qwen-image-2-1-native-1` for the first approved recipe |
| Role indices | Transformer 0, `llm` 1, `llm_vision` 2, `vae` 3 |

Implement in this order.

1. **Package.** Extend the reviewed file definitions used by the installer and matcher. Separate recognition of a known local layout from eligibility for direct download. A local-files-only entry must stay out of the downloadable list, and direct `plan` or `install` calls must also refuse it. A disabled button alone is insufficient. Preserve explicit Hugging Face consent and token handling for gated packages.
2. **Worker.** Add a small `SdcppPackageBackend` subclass and register it in `PACKAGE_BACKENDS`. Reuse `sampling_runner_command`, the shared worker, progress, cancellation and PNG checks. Freeze the measured recipe, step range, resource limits, sampling options and reference preparation in the profile. Keep the actual job settings in provenance. No new Python inference dependency is expected.
3. **Protocol.** Add a definition to [ManagedModels.cs](../../src/VisoLoom.Protocol/ManagedModels.cs) and `All`. Match Python limits, step defaults and bounds exactly. Keep `PassKind.Reference` compulsory and the existing composition and preservation rules. Do not widen the FLUX-specific material-study behaviour. Verify the [client](../../src/VisoLoom.Providers/LocalProviderClient.cs) and service accept only matching capabilities and exact model identity.
4. **Settings.** Add one entry to [ModelCatalogue.cs](../../src/VisoLoom.Providers/ModelCatalogue.cs) and `MoreCatalogueIds` in [LocalModelsControl.cs](../../src/VisoLoom.Plugin/LocalModelsControl.cs). Link the official model and licence. Show the real action for the package, approximate size and plain commercial limitation. Set `DownloadPackageId` only for an approved download; Qwen-Image-2.1 now has one, while Turbo does not. Keep a working route to **Use existing files…** for eligible users.
5. **Render.** Check [VisoLoomPanel](../../src/VisoLoom.Plugin/VisoLoomPanel.cs) and [CaptureCoordinator](../../src/VisoLoom.Plugin/CaptureCoordinator.cs) with 2511 and 2.1 installed together. Show each once, preserve the current choice on refresh, invalidate stale previews after changing models, and verify exact saved identity after reopening the project. Compare the saved source with its own result after changing the live Rhino model.

**Done when** the same reviewed copy works offline after setup, survives a restart and can be unlinked without touching weights. A successful 2511 edit never counts as 2.1 acceptance. Both still render independently. If rights or a runner issue prevents a usable path, keep the decision in research and do not ship a dead action.

### B4. Evaluate the Turbo variant separately

[Qwen-Image-2.1-Turbo](https://huggingface.co/Qwen/Qwen-Image-2.1-Turbo) also describes image editing. Its engine package and fixed eight-step profile (`--sigmas qwen-image-2.1-turbo`, CFG 1 and Euler) are implemented, but the package remains local-files-only while the community GGUF conversion and a real editing run are reviewed. The pinned runner documents that schedule; confirm it works for **editing** in the staged build. A step override on ordinary 2.1 cannot substitute for these weights. Licence information stays with the publisher and user as in ADR 0032.

Use the same fixtures, recording latency, geometry and material retention against ordinary 2.1. If adopted, give Turbo distinct identities, set default/minimum/maximum to eight and omit the meaningless step override. Reuse component bytes only when their digests match and removal cannot break another installation. Defer a general shared-weight store.

## C. Upgrade the runner and qualify the next editors

### Runner change

1. Select the smallest upstream revision supporting the intended edit path. Pin the full source and submodule revisions, local patches, compiler, build flags, runtime libraries, notices and per-platform artifact digests. Check [runtime inventory](../legal/local-engine-runtime.md), [dependency records](../legal/third-party-dependencies.md) and [platform milestones](engine-productization-plan.md). A link to upstream master is a research reference only.
2. Stage the candidate separately. Keep the current executable and its matching configuration recoverable. The current runner path and digest map are shared across native packages. Prove the replacement against the existing profiles before switching the shared pin. Keep the old binary on platforms without an accepted replacement. Do not search PATH for an arbitrary substitute.
3. Check argument spellings, reference handling, sample steps, output size, progress parsing, previews and cancellation. Run the existing FLUX.2 klein 4B and FLUX 3 Image Klein acceptance views on each target with the old and new builds. Run the full available package set on capable hardware. Record gaps by model, device and precision.
4. Change the backend revision for changed inference behaviour. Keep the stable managed model ID for the same model. Migrate or reverify affected receipts explicitly. A changed binary cannot inherit previous first-edit success. Preserve weight files and the ability to reopen existing projects.
5. Roll back the runner and matching profile definitions together if a known model stops editing, child processes survive cancellation, output dimensions change unexpectedly or memory behaviour regresses. Recheck one known FLUX render after rollback. Never silently reroute a job.

### Candidate decisions

| Candidate | Next experiment | Decision rule |
| --- | --- | --- |
| [Ideogram 4.6 Dev](https://ideogram.ai/models/4.6-dev/) | The `75c49f8` engine/protocol profile and three pinned components are implemented. Follow the [4.6 recipe](https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/models/ideogram4.md), including a reference, supported transformer, Qwen3-VL 8B encoder and FLUX.2 autoencoder. Start at 12 steps, Euler, CFG 1 and logit-normal scheduling. Test a signed façade and repeat bays on capable hardware. | Review each component, especially the autoencoder. Show the publisher's Ideogram 4.6 agreement, revenue and hosted-service conditions; VisoLoom does not collect acceptance or decide rights. Reject unsupported NF4 variants. Intersect the runner's 256-pixel minimum and 6:1 limit with local framing. No catalogue card or accepted runner pin until a real reference edit passes; Ideogram 4.0 does not establish 4.6 compatibility. |
| [Krea 2 Turbo](https://www.krea.ai/krea-2-licensing) | Generic edit recipes require a separately selected Ostris-compatible editing LoRA. The [native style reference](https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/models/krea2.md) is style-only; the [Ostris pipeline](https://huggingface.co/ostris/Krea2OstrisEdit) is not a pinned whole-view architectural solution. | Defer until a compatible editing adapter and its weights are pinned and two different cameras pass. Show the community agreement and its annual revenue threshold; the publisher and user handle acceptance and rights. A style-only result does not qualify. |
| [Z-Image Turbo](https://huggingface.co/Tongyi-MAI/Z-Image-Turbo) | Research found a text-to-image native path but no released editing checkpoint or exact native reference-edit recipe. | Deferred: Apache 2.0 on Turbo does not establish the terms or availability of Z-Image-Edit. Keep off the editor list until the prepared view controls the result. |
| [Ming-Image-0.2-Design](https://huggingface.co/inclusionAI/Ming-Image-0.2-Design) | The [native 0.1 guide](https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/models/ming_image.md) covers generation; no demonstrated 0.2 reference edit was found. | Deferred until a compatible reference edit is demonstrated. MIT terms and attractive spatial examples alone do not establish this. |
| [MiniMax H3-Image](https://huggingface.co/MiniMaxAI/MiniMax-H3-Image/blob/main/LICENSE) | The [native reference recipe](https://github.com/leejet/stable-diffusion.cpp/blob/master/docs/models/minimax_h3_image.md) documents up to 16 references, six Euler steps, CFG 1 and `--sigmas minimax-h3-image`. Its approximately 4–20 MP working range does not fit VisoLoom's current 1.5 MP protocol; use its dedicated VAE if a future profile is qualified. | Defer the profile rather than add a dead card. Show the publisher's licence and territory information, including the documented EU/UK/South Korea/US exclusions; the publisher and user handle acceptance and rights. Check hosted use and commercial terms independently. |

For every candidate, record model, version, source, applicable terms, runner build, input mode, tested hardware, outcome and the condition for reconsideration in the [research notes](../providers/local-image-editors.md). A clear reason to defer is a valid result. No placeholder entries.

## D. Reliability and acceptance

### Machines and memory

- **Apple Silicon / Metal.** Use the current accepted binary as the baseline. Record unified memory, Rhino footprint, system pressure and the whole worker tree. Verify the panel stays responsive with a real project open. Test a second job after cancellation and after low memory.
- **Linux x86-64.** Preserve the CPU path. Qualify NVIDIA CUDA separately. The current platform key identifies the OS and architecture, so do not overwrite the CPU pin with an unqualified GPU binary. If both ship, distinguish artifact, device and acceptance explicitly. Exercise the host runtime through Wine, including spaces, non-ASCII paths, drive conversion and cancellation.
- **Native Windows x86-64.** The current Windows runner pin is absent. Qualify an actual CUDA build on Windows. Cover the full process tree with a Windows job object, measure host memory and dedicated GPU usage, check permissions, and verify no worker survives closing Rhino. A successful Wine run covers a different environment.

Reuse the coordinator's exclusive worker lock, preflight pressure check, runtime sampling and recovery. Require enough headroom for Rhino. Measure cold and repeat runs at the small acceptance size and a representative 1024 × 768 canvas. Record seconds, peak worker memory, GPU memory where separate, pressure events and failure reasons. Avoid double-counting unified memory. If no reading is available, record that explicitly. Never infer a safe RAM requirement from a download or a parameter count.

When pressure forces a stop, keep the source and last valid result. For example, show “This computer is low on memory. Close other applications or choose a smaller model, then try again.” Keep raw job IDs and engine codes in diagnostics. Verify shutdown before allowing the next job.

### Test sequence

Run from the repository root. Tests must use isolated state and synthetic files. Never alter the user's installation to create a failure fixture.

```sh
python3 -m unittest discover -s tests/engine -v
dotnet restore VisoLoom.sln --locked-mode
dotnet build VisoLoom.sln --configuration Release --no-restore
dotnet test VisoLoom.sln --configuration Release --no-build
```

| Test location | Required coverage |
| --- | --- |
| [Engine tests](../../tests/engine) | All package layouts, real file-role mapping, independent manifest fixtures, token scope, corrupt component, low space, cancelled staging, stale receipts, profile mismatch, worker exit, output validation and first-edit acceptance |
| [Installer tests](../../tests/VisoLoom.Protocol.Tests/LocalModelInstallerTests.cs) and [catalogue tests](../../tests/VisoLoom.Core.Tests/ModelCatalogueTests.cs) | Package-to-profile parity, byte totals, link-only versus direct access, missing runtime, step bounds, no duplicate IDs, capability mismatch and disabled platform |
| [Service](../../server/VisoLoom.ReferenceServer/ManagedEngine.cs) with a fixture engine | Ninth installation, bounded capacity, long paths, stale service, a broken sibling, safe restart and selection of the exact recipe after reconnect |
| [Native checks](../../tests/native) | Settings, Render panel, cancellation and reopen with both Qwens installed. Check light and dark themes at narrow width. Verify no changed values when another project opens. |

For visual acceptance, save the **same capture** and frame for each comparison. Start with the [pavilion](../../examples/pavilion.md), then use a glazed façade with repeat bays, a clipped stair interior and a textured concrete/timber view. Run Competition Sketch and Photorealistic. Compare against FLUX.2 klein 4B, FLUX 3 Image Klein and the nearest alternative where available. Record exact preset revision, recipe, seed, dimensions and machine. A shared seed across architectures does not guarantee corresponding noise.

Review the original beside the result. Count posts, bays and stair treads. Check slab edges, camera crop, glass, clipping and material boundaries. Repeat a suspected failure with another seed when supported. Distinguish broken input handling from a model that occasionally invents details. A broken input path blocks support. Repeated drift, negligible benefit or excessive cost should keep a profile out of the recommended set. Keep private captures, images, credentials, weights and local paths out of Git.

### Release and maintenance

- Ship A with the existing packages before tying it to a new weight release. Ship B when the install or link path and the first real reference edit are proven for a supported build. C is independent of the first Qwen delivery. Apply D at every stage.
- For each release, record which combinations passed in Rhino, which passed fixture checks only and what remains unknown. Preserve the difference between supported software, available hardware and a particular user's verified installation. Update the engine guide, catalogue copy and runtime notices together.
- Weekly and before a runner update, check publisher releases and licence changes, new edit recipes, component availability and upstream runtime changes. Prioritise a newly usable editor, a lighter package or changed rights. Review existing listings as well as additions. If terms or an artifact change, suspend the affected acquisition route pending review. Keep existing projects identifiable and never delete user files.
- Keep the implementation focused. The immediate work ends with reliable local package registration and one complete new editor. The next editor, packaging for another platform and research-only candidates should remain independently reviewable.
