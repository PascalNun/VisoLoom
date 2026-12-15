# Developing VisoLoom

## Repository layout

| Folder | What lives here |
| --- | --- |
| `src/VisoLoom.Plugin` | Rhino capture, the native panel and local image history |
| `src/VisoLoom.Core` | Scene information, framing, representation intent and provider capabilities |
| `src/VisoLoom.Providers` | Local image editing, capture testing and the wired cloud adapters |
| `src/VisoLoom.Protocol` | Messages and validation for the local service |
| `server/VisoLoom.ReferenceServer` | Authenticated local jobs for capture testing and a prepared editing engine |
| `engine` | Separate local model worker, reviewed-package installer and verified weight preparation |
| `tests` | Checks for framing, scene data, local transport, installers and provider handling |
| `examples` | Editable representation presets and an authored sample Scene Package |
| `assets/brand` | Original logo sources and the supplied brand reference board |
| `docs` | Architecture decisions, UX, implementation notes and dependency records |

To change a workflow, start with the panel and capture coordinator. To change framing or scene rules, start in Core. Preset text is ordinary JSON in `examples/presets`. Keep changes near their purpose; new folders or frameworks should earn their place.

## Completed images and comparison

The panel shows the prepared input or a selected recent image in one preview area. **Open…** inspects the full-resolution image and **Save PNG…** exports the selected result. **Compare…** opens a viewer with a source/result toggle and a movable **Wipe** divider. Both images share zoom and position, and 100% uses the display scale. The panel retains up to three recent thumbnails per document session, within a 128 MiB image-pair budget for older entries. A list replaces the strip in a very narrow dock. Automatic PNG copies remain available on disk after the session closes.

Every completed PNG is copied to the local VisoLoom `renders` folder before publishing the result to the panel. An explicitly selected additional folder receives a PNG for future jobs; its setting is frozen at job start. This is separate from bounded scene/prompt history. The private archive keeps the verified original capture and comparison framing under the result ID. Rolling history eviction preserves the output and its source first, and retains incomplete or unreadable records. A saved result with a verified pair can be compared after reopening the Rhino document. A write failure is reported without discarding the returned result or rerunning generation. Open the automatic folder from **Settings → Image saving**. Disk cleanup and a history/gallery UI remain future work.

The isolated native fixture can run without restarting or replacing the loaded plug-in. It links the current sources into a uniquely named net7 test assembly, using the original Rhino 8.0 SDK and its Eto reference. It opens authored images and records UI checks and document/view state. This is not registered-panel or Windows-native acceptance.

```sh
dotnet build tests/native/ImageInspectionCheck.csproj --configuration Release \
  -p:RhinoSdkDirectory=/absolute/path/to/rhinocommon/8.0.23304.9001/lib/net48 \
  -p:AssemblyName=VisoLoom.NativeInspectionCheck_unique1 \
  --output artifacts/native-inspection
```

Write `artifacts/native-inspection/assembly.json` with `{"path":"/absolute/path/to/the/generated.dll"}` using a JSON serializer (Windows backslashes must be escaped). Then run [check-image-inspection.py](tests/native/check-image-inspection.py) in Rhino. Click **100%**, **Show source**, **+** and **Show result**. With focus on the image, press **T**. Enable **Wipe**, move the divider, then click **Fit** and **Close**. The script reports a private temporary `report.json`. All viewer checks and `documentUnchanged` must pass. Use a new assembly name after changing linked code in the same Rhino session, because .NET cannot replace a loaded assembly. The fixture uses authored images and keeps its report on this computer. CI compiles the fixture on Mac and Windows for manual execution.

Use `"check":"sizes"` to run capture/export regressions without opening a dialog. It exercises typed custom width/height, invalid input and recovery, local preview, 2× and 4× bounds, authored landmark round trips, comparison alignment and a saved 5000 × 3661 export. It makes no provider requests or original-document edits. Separately test actual keyboard editing in the panel fixture: type a width slowly, pause across timer ticks, then press Enter or Tab. The typed dimension must remain intact and its companion must update on commit.

To check the panel, use a blank Rhino document and add `"check":"panel"` to the same manifest. The fixture shows the actual panel with authored images and automatic discovery disabled. Check **430 pt** and **260 pt**, scroll to the bottom and select an older thumbnail. Click **Review source** to return to the prepared image. **Render view** should remain disabled without a connection. Choose **Custom** to expire the input. Click **Check error feedback** and confirm the failure message remains visible, then click **Done** and read the report. Inspect the registered panel after a normal restart for dock-specific behaviour and test both appearance modes on each platform.

To check the native Settings layout, add `"check":"settings"` to the manifest. Click **Check layout** at the default width and again after switching to **360 pt**. The fixture opens and collapses the catalogue, existing files, provider forms and image-saving options. Its sample OpenAI connection lives only in the fixture. Close with **Done** to record overflow, preferences and document state. Connection checks, downloads and folder changes are outside this walkthrough.

For the saving workflow, use `"check":"saving"`. It creates authored pixels and temporary automatic/chosen folders, then checks all four save outcomes without a provider. On Result, cancel **Save PNG…** once, then export to the fixture's displayed `exports` folder and repeat to exercise native overwrite confirmation. On Image saving, open **Options…**, choose only the fixture's `chosen` folder, then click **Use default folder**. The fixture writes to an injected callback. Close with **Done**. The report checks byte-identical PNGs, per-result warnings, unsaved images, cancellation, overwrite, folder changes and document state.

Use `"check":"project-history"` to verify that the thumbnail strip reaches older renders, that earlier comparisons still reopen, and that moving a fixture Rhino file and its render folder together preserves the exact source and result. The fixture uses authored pixels and temporary files.

Use `"check":"model-pins"` to verify that the model choice survives saving and reopening a disposable headless Rhino file, that clearing it removes the stored value, and that a retired pin prevents substitution. The fixture makes no provider calls and leaves the open Rhino document unchanged.

Use `"check":"instances"` to verify the block-metadata contract on disposable headless documents: definition and placement Attribute User Text stay separate, copies inherit the definition but only their own values, a definition edit keeps identity and metadata, and save/reopen resolves the same placements through the real extraction path, nested placements composed to document space.

## Managed local engine

Under **Settings → Local models**, use **Browse models…** to see the recorded catalogue: reviewed downloads with their hardware and storage requirements, and licensed models as **Get weights…** rows linking the publisher's files and the licence to review. **Download** checks the destination and shows the size before copying verified files. Choose a default destination under **Download folder**. Models with gated files ask for a **Hugging Face token**: it is stored in the operating system's credential store and sent only to huggingface.co as the download's authorization header ([ADR 0032](docs/adr/0032-gated-weights-huggingface-token.md)); accepting the licence itself stays on the publisher's page. A download runs with the Rhino session: it keeps going when Settings closes, Settings reopened mid-download shows its progress again, and cancelling it — or quitting Rhino — removes its own staging, so no partial files are ever left on the disk and a partial download never registers as installed. Use **Use existing files… → Choose folder…** to check and link a folder you already have. **Check setup** reports the next step for that folder. Use **Refresh model files** after reconnecting an external drive. **Forget location** removes the saved link. [Local engine setup](engine/README.md)

To check the catalogue independently, use `"check":"catalogue"` in the assembly manifest. Open **Browse models…**, switch to **Use existing files…**, click **360 pt**, and close with **Done**. The report checks the two inline views and horizontal overflow. Folder linking, downloading and deletion are separate checks.

The [local engine](engine/README.md) now reuses a verified 4-bit installation and connects through the authenticated development service. Real 512 × 448 edits, job recovery, process-exit cancellation and a separate 1152 × 896 benchmark have passed on this Mac. Automatic installation and Windows GPU inference remain open.

With a private prepared-engine connection configured, load the updated plug-in and select **FLUX.2 klein 4B · this computer** in the panel. The companion starts automatically. **Check engine** in Settings is available for troubleshooting. Preview before Render; the local path uses only the reviewed image and short prompt. No Draw Things installation or cloud key is needed for this path. Preparation remains an explicit developer step; see the engine instructions for the private connection-file format.

The loaded local panel flow and fractional drawing path still need native acceptance. Run [tests/native/check-local-framing.py](tests/native/check-local-framing.py) through Rhino's RunPythonScript after loading the new build. It uses a synthetic image, checks six landmark mappings, and compares original document state without opening/closing fixture windows or sending an image. The [implementation review](docs/development/phase-4-review.md#prepared-local-connection--2026-10-15) distinguishes service evidence from those remaining checks.

## Local FLUX experiment

The [local model check](examples/LocalModelCheck/README.md) tests one reference-image edit with an existing Draw Things installation and FLUX.2 klein 4B. It uses a concise prompt and never sends the full scene JSON. It is a development calibration, not a ready Rhino model-menu integration or a required end-user installation. The planned managed engine and authenticated home/office connections are described in [ADR 0017](docs/adr/0017-local-inference-and-model-prompts.md).

## Quick test on your Mac

Double-click **Test VisoLoom.command** in this checkout. It builds the current code, installs a local development copy for Rhino 8, starts the authenticated reference service and opens Rhino. The plug-in connects automatically through a local handoff restricted to your OS user. No token is copied, displayed or saved in a file.

1. If Rhino was already open, save your work and restart it to load the new build. Rhino cannot replace a loaded .NET plug-in in the same session.
2. Run `VisoLoom` and wait for the automatic local connection, then select **This computer · capture test** in Model. This check sends no scene; the launcher hands the session token to the plug-in automatically.
3. Choose a supported model view and click **Preview view**. Review the locally prepared image; **Open…** opens a larger view. Then click **Test capture**. Source and result should match. Try **Save PNG…**.
4. Keep the launcher window open while testing. Press **Control-C** there when finished. It stops only its own local service and closes the automatic handoff.

After a code change, stop the service and run the launcher again, then restart Rhino. Each launcher session has a new token; the plug-in obtains it automatically. Restarting just the service, without changing plug-in code, does not require a Rhino restart or token paste. It rebuilds automatically. The local capture-test choice returns the image unchanged. OpenAI is a separate, explicitly configured choice.

The launcher uses the existing isolated development SDK when available, then the SDK on your path. `VISOLOOM_DOTNET` can select a different `dotnet` executable deliberately. It never downloads tools or changes Rhino's application/runtime. If another service occupies the port, it stops with a message instead of replacing that process.

For an installed local model, run `./"Test VisoLoom.command" --install`, then open Rhino normally. Choose an installed local model in the Render panel. VisoLoom starts the engine automatically. Restoring a document’s local choice starts the engine when the panel opens. Use the engine check in **Settings → Local models** for setup and troubleshooting. The development install includes the small loopback service. It uses the prepared local runtime and model configuration, checks the installed files, and exits when Rhino closes. No image is sent during startup. On Windows, use the existing separately launched local service until a Windows companion package is available.

The local development copy lives in `~/Library/Application Support/McNeel/Rhinoceros/8.0/MacPlugIns/VisoLoom-dev/VisoLoom.rhp/`, following [McNeel's Mac plug-in discovery layout](https://developer.rhino3d.com/guides/rhinocommon/plugin-installers-mac/). The launcher refreshes the plug-in files and its companion host there; an existing folder without its development marker is left alone. To remove this development installation, quit Rhino and remove only the `VisoLoom-dev` folder. This is a local development setup, not a public installer or Yak package.

Test-service captures use `~/Library/Application Support/VisoLoom/development-server`, with the service's usual 24-hour retention. Rhino history remains in its existing per-user history location. Neither is saved in Git or `.3dm`; exported PNGs stay wherever you choose to save them.

For automated checks without installing or opening Rhino:

```sh
./"Test VisoLoom.command" --check
```

For service-startup checks without opening Rhino, `--headless` builds and installs the development copy, verifies authenticated readiness and waits until stopped. Native panel/capture acceptance is a separate step; a ready local service does not prove it.

Use `./"Test VisoLoom.command" --install` to build and install the plug-in while leaving the current local service running. Relaunch Rhino if it already loaded an earlier build.

## First OpenAI render

Save your Rhino work, stop the old launcher with Control-C, run **Test VisoLoom.command** again and restart Rhino to load the new assembly. The launcher does not replace an already running service or a loaded plug-in.

1. Open **VisoLoom → Settings…**, or the **VisoLoom** page in Rhino Options/Preferences.
2. Under **Cloud providers**, click **Connect…** beside OpenAI, enter your API key in the password field and click **Connect**. Do not paste the key into chat or project files. Connecting is the consent to render ([ADR 0031](docs/adr/0031-consent-on-connect.md)). The optional Include scene names and descriptions tick is off by default.
3. The key is kept in this computer's credential store. The check lists your account’s image models and sends no capture. **Disconnect and forget key** removes the stored entry; forgetting the key after use is the session-only path.
4. Choose **OpenAI · cloud** in the panel's **Model** menu, then a preset such as **Photorealistic** or **Competition Sketch**. Use **Prompt · optional** for additional instructions. Changing these selections sends nothing.
5. Use a non-confidential, simple architectural fixture in a supported display mode, inspect the dimensions/destination, then click **Preview view**. Review the image and the prepared prompt under **Scene guidance** before clicking **Render view**. API image generation is separately billed. Compare the result with the captured geometry and save it.

One request sends one PNG plus the composed preset/prompt and bounded camera, frame, units, clipping and material context. The full `.3dm`, object geometry, GUIDs, texture files and local paths are not sent. Optional names can still identify a project; text typed into the prompt and visible lettering in the image are also disclosed. **View full prompt…** shows the frozen request text before submission. Preview is local, needs no key/service and writes no history. Render uses the reviewed PNG and prompt without recapturing. View, scene, size or intent changes require **Update preview**; another render also requires a refreshed preview. Inspecting a preview creates no billable request. See [ADR 0015](docs/adr/0015-preview-before-submission.md).

The first model is pinned to `gpt-image-2.5-sunburst-2026-09-08`, one output at medium quality. Unsupported sizes fail preflight. When required, the image codec fits the complete frame into a supported canvas, then removes only recorded surrounding padding and restores the requested size. The model canvas size appears in the panel; its tooltip explains padding, resizing and experimental resolutions. Both the native result and normalized PNG remain in private local history with hashes and processing provenance.

Use **View → Browse named views…** to recognise a saved composition by its local thumbnail. **Choose view** selects it in VisoLoom; **Show named view in Rhino** explicitly restores its camera. The thumbnail is a navigation aid, not the final upload. Review the exact image with Preview view. Saved view editing stays in Rhino's Named Views panel. Custom width/height controls appear under Output size only when Custom is selected.

**Stop waiting** ends local waiting; OpenAI may still finish and charge the request. There is no automatic retry or cloud reconnect that would submit another image. If completion is unconfirmed, check the account before deliberately trying again.

Connecting saves the key to macOS Keychain or Windows Credential Manager; there is no plaintext fallback, and a store failure stops the connection with an error instead. **Disconnect and forget key** removes the saved entry; a removal failure is reported and the entry can be removed through the OS credential manager. Nonsecret preferences live in Rhino's user settings, never the model file.

**Current evidence:** 80 automated tests pass locally; OpenAI tests use simulated responses, with no paid requests. Screenshots confirm the Mac Settings flow, model discovery and remembered key. The first odd-size render exposed `ImageAttributes.SetWrapMode`, which Rhino's Mac drawing library does not implement. An isolated probe reproduced that missing method before submission; the corrected processor compiles directly against the installed Mac library. A real edit and its PNG export were completed afterwards. Matching local provenance confirms a 2358 × 1810 capture, a 2368 × 1824 native OpenAI output, removal of only 5-pixel side and 7-pixel top/bottom padding, scale 1, and a 2358 × 1810 export identical to the saved result. This validates the Mac padding path; resampling and Windows credential persistence remain acceptance checks. Codec failures now distinguish preparation before upload from normalization after a potentially billed result.

OpenAI now documents account-based [Sign in with ChatGPT](https://developers.openai.com/siwc/quickstart), but its current plan-usage route explicitly [excludes image generation](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations). It cannot replace the API key for this render adapter yet. Reassess supported login if image editing becomes eligible; do not reuse consumer browser sessions.

## Test action in the desktop app

In the app's **Settings → Local environments**, select VisoLoom and add an action named **Test VisoLoom** with this macOS script:

```sh
./"Test VisoLoom.command"
```

Use the action's script field, not the worktree setup script. Leave setup empty for this workflow: the launcher already builds when you deliberately run it. Do not copy the launcher's contents into settings. Calling the checked-in file keeps the shortcut current as the code changes. The action appears in the project top bar and runs in the integrated terminal; keep that terminal open during testing and press Control-C there to stop the service. Restart Rhino after a changed plug-in build; the local connection is automatic. See [OpenAI's local-environment documentation](https://learn.chatgpt.com/docs/environments/local-environment).

For an optional **Check VisoLoom** action that builds and runs automated checks without opening Rhino, use `./"Test VisoLoom.command" --check`.

## Requirements

- .NET SDK **10.0.201** (pinned in `global.json`) and a serviced **.NET 8 runtime** for Core tests. The server targets .NET 10; plug-in and shared libraries target .NET 7 for Rhino's .NET 7 and .NET 8 hosts.
- **Rhino 8**, using its default .NET runtime, for host testing. RhinoCommon **8.0.23304.9001**, the earliest stable Rhino 8 SDK, is the pinned build reference. Windows' optional legacy .NET Framework mode is outside this build. An SDK compile is not evidence of graphics/capture compatibility.
- Mac Apple Silicon is the primary development target; Windows CI builds and runs the independent tests as well.

This workstation has Rhino 8.16, with native capture, automatic connection and PNG saving confirmed in use. It has not been updated or modified by this task. An isolated development toolchain with SDK 10.0.201 and runtime 8.0.31 was installed under `~/.local/share/visoloom-dev/dotnet`; invoke its `dotnet` when the system installation lacks .NET 8. It does not change Rhino's runtime.

```sh
dotnet restore VisoLoom.sln --locked-mode
dotnet build VisoLoom.sln --configuration Release --no-restore
dotnet test VisoLoom.sln --configuration Release --no-build
```

On this workstation substitute `~/.local/share/visoloom-dev/dotnet/dotnet` for `dotnet`. NuGet sources, package versions, transitive hashes, compiler settings and workflow action commits are pinned. Review the SDK/runtime servicing baseline before distribution, especially the .NET 8 support horizon. Do not copy host assemblies or a standalone drawing runtime into the plug-in folder.

## Start the reference server

The development service listens only on `http://127.0.0.1:5179`. It requires a fresh, random session token. It does not run an image model. It rejects browser Origin requests, unexpected Host headers and unauthenticated requests. Logging deliberately excludes credentials, payloads and filesystem paths.

In a local macOS terminal:

```sh
export VISOLOOM_REFERENCE_TOKEN="$(openssl rand -hex 32)"
umask 077
export VISOLOOM_REFERENCE_AUTOCONNECT=1
dotnet run --project server/VisoLoom.ReferenceServer --configuration Release --no-build
```

The updated plug-in connects automatically. Stop the server with Ctrl-C, then `unset VISOLOOM_REFERENCE_TOKEN VISOLOOM_REFERENCE_AUTOCONNECT` in that terminal. A new token is picked up on the next capture. Omit `VISOLOOM_REFERENCE_AUTOCONNECT` to keep the handoff disabled; the panel then reports the reference service as not set up until the handoff returns.

PowerShell 7 on Windows:

```powershell
$env:VISOLOOM_REFERENCE_TOKEN = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:VISOLOOM_REFERENCE_AUTOCONNECT = "1"
dotnet run --project server/VisoLoom.ReferenceServer --configuration Release --no-build
```

The token lives in process memory and the parent terminal environment, not a config file, clipboard, Scene Package or `.3dm`. Automatic development connections use a bounded named-pipe handoff with same-OS-user checks at both ends; HTTP authentication remains mandatory. See [ADR 0011](docs/adr/0011-automatic-local-development-connection.md). The temporary local token is never persisted. OpenAI has a separate optional OS credential store; see the setup below. The default server store is `Environment.SpecialFolder.LocalApplicationData/VisoLoom/reference-server`; `VISOLOOM_REFERENCE_STORAGE` can specify a deliberate absolute development directory. One process holds an exclusive storage lock. The server keeps jobs for 24 hours and expired-ID tombstones for another 24 hours. Do not expose this service as an office inference server.

## Load and exercise the plug-in

On Mac, use the launcher above to create the required `.rhp` folder and restart Rhino. On Windows, build Release and load `src/VisoLoom.Plugin/bin/Release/net7.0/VisoLoom.rhp` using Rhino's PlugInManager install/load UI. Keep the adjacent `VisoLoom.Core.dll`, `VisoLoom.Protocol.dll`, `VisoLoom.Providers.dll`, dependency manifest and runtime configuration with it. The folder must not contain RhinoCommon, Eto, Rhino.UI or System.Drawing.Common assemblies. No public installer or Yak package has been released.

Run `VisoLoom` to open the native panel. Choose a saved **Named view** and click **Show named view in Rhino**, or use the active/open model viewport. Use its intended native display style, wait for the automatic local connection, select a resolution, **Preview view**, inspect it, then **Test capture**. Source and result should show the same image, with a successful hash check. **Save PNG…** exports it using the ordinary save dialog. `VisoLoomRender` submits the current preview with the document session's panel settings; it asks for a fresh preview if none is current.

Capture supports viewport, 2×, 4× and custom sizes within 16,777,216 pixels. Custom width and height stay linked and round to the nearest whole-pixel pair with the view's exact proportions. For example, a 2358 × 1810 view can capture at 1179 × 905 or 2358 × 1810; entering 1920 as its width resolves visibly to 2358. No cropping or stretching occurs.

Named Views remain Rhino's saved compositions. Selection sends nothing and changes nothing. **Show named view in Rhino** explicitly restores the selected view into the active model viewport. Capture uses that visible viewport's current frame/aspect, display style and clipping, rather than an independent offscreen saved render size. Moving the camera, resizing its viewport or replacing/renaming/deleting the saved view requires showing it again or choosing Active viewport. Display-style changes are allowed. A pinned open viewport can also be captured without activating it.

Native custom display styles are enabled; the custom Rendered_LN_PN AO/edge style has authored-fixture evidence on this Mac. Two-point perspective capture is enabled after a native current-view framing check. Page/detail views, Raytraced and other live render engines remain unsupported. Wider texture, transparency and lighting checks are still required. The panel shows capture/export size, model canvas and any resized model content before Render; unsupported plans disable the action.

**Reconnect** is offered after an ambiguous connection loss. It reuses the saved capture and its idempotency key; a changed request is rejected instead of silently creating another job. This recovery lasts for the current Rhino session. Reopening persisted history after restarting Rhino is deferred.

Local history is stored outside `.3dm` in `LocalApplicationData/VisoLoom/history`, retaining the latest 20 captures. It includes source PNG, the exact prepared model-reference PNG and its hash, scene manifest, intent/plan and completed result/provenance. By default, preview alone stays in memory. [Diagnostic image export](#rhino-and-wine-diagnostics) is a separate opt-in. Exported PNGs are never cleanup targets. The full scene manifest stays in local history. OpenAI receives the smaller recorded prompt context and reference image only for a cloud render; names/descriptions are optional. These fields and the visible image can still be confidential. macOS directories/files use owner-only modes; Windows uses the user's profile ACL inheritance, pending deployment-level ACL validation.

## Rhino and Wine diagnostics

Developers can run `VisoLoomSelfTest` in a model viewport or start Rhino with `VISOLOOM_SELFTEST=1` to run it once after the plug-in loads. The check captures the current view in memory, prepares the image, tests the comparison divider with synthetic pixels, inspects the local service and catalogue, and submits an unknown package to verify installer error handling. It leaves geometry, camera and the project's model choice unchanged. It does not submit a render or download weights.

The command reports the path to `selftest.log` in the user's local application data under `VisoLoom/diagnostics`. Each run replaces that report. Set these environment variables before launching Rhino and unset them after testing.

- `VISOLOOM_TRACE=1` records panel actions and failures. Automatic self-test also enables tracing. The log rotates at 256 KiB and keeps one previous file.
- `VISOLOOM_DIAGNOSTIC_IMAGES=1` saves the latest capture and prepared input as `preview-captured.png` and `preview-prepared.png`. These can contain confidential work. Delete both after testing. Text tracing alone never enables them.
- `VISOLOOM_SELFTEST_HTTPS=1` adds unauthenticated reachability checks for OpenAI and Black Forest Labs during self-test. A response only confirms connectivity.

Wine launches the host Python helper through a temporary shell script. For a gated download, the helper proves it can read and write the private engine directory using a one-time random value, then receives the token on standard input over a single loopback connection. The token stays out of scripts, files and arguments. Host-side tests cover the handoff, error reporting and cancellation. Verify the Windows-to-Unix launch separately in Wine with a gated download and a cancellation.

## Verification and release gates

Tests use authored synthetic RGB fixtures, no confidential models or provider credentials. The integration suite also checks automatic credential handoff, token rotation, malformed/truncated handoffs, timeout and cancellation. The HTTP suite starts real ephemeral loopback services and checks round trip, idempotency/reconnect, auth/origin/Host rejection, queue limits, cancellation, restart, expiry and malformed uploads. CI builds the plug-in and runs tests on macOS and Windows with read-only repository permissions.

The compatibility correction also passed an isolated client round trip and idempotent replay under Rhino 8.16's bundled .NET 7.0.0 runtime. This exercises the shared client libraries, not Rhino's panel, capture or drawing codec. The plug-in source compiles against both the original 8.0 SDK and the installed 8.16 SDK. See [ADR 0010](docs/adr/0010-rhino-8-series-compatibility.md) for the support target and remaining matrix.

Follow the [host smoke-test checklist](docs/development/plugin-smoke-test.md) before claiming capture or UX acceptance. Screenshots confirm Mac Wireframe and standard Rendered perspective round trips at 2358 × 1810 pixels, with both previews and reported byte equality. Automatic connection without token entry is confirmed in the same evidence, and the latest screenshot shows corrected label/button layout at its panel width. Normal PNG saving is confirmed the same way. Authored native checks now cover perspective/parallel capture at viewport and 2×, standard Rendered and custom Rendered_LN_PN, inactive-view capture, view-specific hidden clipping metadata, explicit Named View restore, stale source rejection and selected state/undo invariants. Still needed: service-only restart with Rhino kept open, save cancellation/overwrite/error cases, the revised panel at narrow widths, broader Mac/Windows host behavior, full appearance/material coverage and slow/disk-full/closed-document UX. A compiled panel is not a usability review. See the [implementation review](docs/development/phase-4-review.md) for current evidence and the next milestone.


### Repeatable native capture check on Mac

After loading the latest build, run Rhino's **RunPythonScript** with [tests/native/check-capture.py](tests/native/check-capture.py). It opens its own small authored fixture in a separate document window and makes no provider request. It checks active/inactive perspective and Top captures at viewport and 2×, a hidden clipping plane, the custom style when available, two-point capture, Named View selection/explicit restore and stale sources. It compares camera/frame, selection, table counts, modified state and undo counters around capture.

The script prints a temporary folder containing PNGs and a report. Use **File → Close Tab** for only the **VisoLoom-capture-fixture.3dm** fixture, reverting its test changes when prompted. **Close Window** can close a group containing the original model as well. Do not run the fixture-opening workflow on Windows: Rhino's file-open behavior there would replace the current document. This check is separate from automated build tests and from a full appearance/fidelity benchmark.

### Two-point framing check

Two-point capture uses the existing native projection. To check the intended view without converting it, use Rhino's `RunPythonScript` with `tests/native/check-two-point.py`. It captures the current two-point model view locally at viewport size and another exact-aspect size within the capture limits. It reads native pipeline camera/frustum and projected landmarks, checks PNG dimensions and compares source camera, selection, table counts, modified state and undo counters before/after. It does not open a fixture, change the view, read credentials or call a provider. PNGs and the report stay in a private temporary folder, outside Git.

The native check passed in a real two-point working view at 2358 × 1810 and 1179 × 905 on Rhino 8.16 / .NET 7. Source state was unchanged; 25 projected landmarks matched capture pixels within 7e-12 pixels. Numerical frustum rounding uses a strict tolerance rather than exact floating-point equality. The revised source harness passed all 14 authored captures, including restoration of a saved two-point view from ordinary perspective and rejection of a later projection change. Native Windows acceptance and full revised panel interaction after restart remain pending. See [ADR 0014](docs/adr/0014-two-point-perspective-capture.md).

### Preview check

Run [tests/native/check-preview.py](tests/native/check-preview.py) with RunPythonScript after loading the latest build. This Mac-only authored fixture checks local and OpenAI preparation without network/key access or history writes, unchanged fixture state, and expiration after prompt, camera, geometry, display-style and Named View changes. It reports original-window state separately around fixture opening and around the preview checks, since opening a Mac document can initialize other window frames. Close only its fixture tab afterwards using **File → Close Tab**, reverting test changes. Avoid Close Window when model tabs share a window. Full loaded-panel interaction remains a separate acceptance check.

Preview/context source commit `f95435c` also passed [macOS and Windows CI](https://github.com/PascalNun/VisoLoom/actions/runs/38307820610), including all 80 tests and deployment checks. The development copy is installed; save your work and restart Rhino to load it. The source-panel preview/inspection controls have native Mac fixture evidence; full registered/docked-panel interaction remains a separate acceptance check.
