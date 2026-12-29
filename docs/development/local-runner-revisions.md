Reference for contributors staging or qualifying a native runner. Model weights, receipts and acceptance records are separate from the runner artifact. A new line does not replace an accepted line until the existing FLUX acceptance views pass on the same platform.

## Revision identity

| Line | Source revision | ggml | CUTLASS | libwebm | libwebp | Opus |
| --- | --- | --- | --- | --- | --- | --- |
| Accepted `80c4707` (`master-1064-80c4707`) | `80c4707c535f877f1061d212dcf04bcfe41e35d8` | `1e5639ec8f3aa05c17ecddb039b86a09134ff03c` | `ad7b2f5e84fcfa124cb02b91d5bd26d238c0459e` | `5bf12267eea773a32fcf4949de52b0add158a8d5` | `0c9546f7efc61eac7f79ae115c3f99c91c21c443` | Not a submodule at this revision |
| Candidate `75c49f8` (`master-1339-75c49f8`) | `75c49f8551fd1c9fb2b7747a78311a138a7e29e6` | `b9f0f9d86200025a4118a83cf6e8174c7a43b8cf` | `ad7b2f5e84fcfa124cb02b91d5bd26d238c0459e` | `5bf12267eea773a32fcf4949de52b0add158a8d5` | `0c9546f7efc61eac7f79ae115c3f99c91c21c443` | `22244de5a79bd1d6d623c32e72bf1954b56235be` |

The candidate was selected for Ideogram 4.6 evaluation. Its upstream history includes Ideogram 4.6 reference editing (`master-1218-1f84309`), Krea 2 reference-conditioning fixes and edit templates (`master-1248-c48ce01`), MiniMax H3 Image reference resizing (`master-1307-0a45f1e`), image-to-image sigma restoration, native INT8 preservation, static codec linking and strict CLI numeric parsing (`master-1338-f59e0ce`), and the workspace-measurement overlap fix in `master-1339-75c49f8` itself. Code presence is not whole-view editor qualification: no smallest revision satisfying Ideogram, Krea and MiniMax together was established, and Krea still needs a qualifying edit adapter.

Later releases are not needed for the current Metal candidate. In particular, `master-1352-400a530` updates ggml to `1b15aef807daf06dd5b1818970f53a1f1855fc73` for a CUDA ConvTranspose1D build error; that fix belongs in future CUDA qualification rather than silently changing this Metal candidate.

## Artifact pins

| Platform | Accepted `80c4707` SHA-256 | Candidate `75c49f8` SHA-256 / state |
| --- | --- | --- |
| `darwin-arm64` | `3b4d9683b79ca8626288715fc9b7b07c047c4ebcb75a7e7e6cf38403b0a0d345` | `703ba9ce0eb75cd170490a277c48a9ecdca7f6b5929cf87167fbd62c0269e4ef` — built artifact, not an accepted pin |
| `linux-x86_64` | `3540d278aea9337177b01a9a8f7ae52ce06526000a5536897688cb1435b0cbba` | Not built |
| `windows-x86_64` | No accepted artifact | Not built |

`RUNNER_LINE_SHA256["75c49f8"]` remains `None` on every platform. Existing profiles stay on `80c4707`; only the new Ideogram profile names `75c49f8`. The accepted line keeps `bin/<platform>/sd-cli`, while a candidate uses `bin/<platform>/<revision>/sd-cli`. An unknown revision or a missing digest fails closed. `scripts/build-mac-yak.sh` intentionally packages the accepted `80c4707` artifact.

## Candidate Metal build recipe

Built on 2026-12-29 with Apple clang 21.0.0 (`clang-2100.3.34.2`), CMake 4.4.3 and the exact revisions above. There are no local source patches. The build uses the default Unix Makefiles generator and these explicit options:

```sh
git -C <checkout> rev-parse HEAD
git -C <checkout>/ggml rev-parse HEAD
cmake -S <checkout> -B <build> \
  -DCMAKE_BUILD_TYPE=Release \
  -DSD_METAL=ON \
  -DSD_OPENSSL=OFF \
  -DSD_WEBP=OFF \
  -DSD_WEBM=OFF \
  -DSD_OPUS=OFF
cmake --build <build> --config Release --target sd-cli --parallel 8
shasum -a 256 <build>/bin/sd-cli
otool -L <build>/bin/sd-cli
<build>/bin/sd-cli --help
```

The build completed and reports `stable-diffusion.cpp version master-1339-75c49f8, commit 75c49f8`. Its artifact is 62,551,592 bytes with SHA-256 `703ba9ce0eb75cd170490a277c48a9ecdca7f6b5929cf87167fbd62c0269e4ef`. `otool -L` lists only macOS system libraries and frameworks (Accelerate, Foundation, Metal, MetalKit, CoreFoundation, libSystem, libc++ and libobjc); no OpenSSL, WebP, WebM or Opus library is linked. Upstream emitted deprecation warnings in its Metal and third-party headers; there were no build errors and no local patches.

Disabling OpenSSL keeps the runner's network download capability out of this local-only artifact. Disabling WebP, WebM and Opus removes codecs VisoLoom does not use; PNG input, output and previews remain required checks. The parallel job count affects build time, not artifact identity. The digest identifies this build, not an accepted runner pin.

stable-diffusion.cpp and the pinned ggml tree both carry MIT licence texts. Preserve those notices with any distributed artifact. Metal and the other linked system frameworks come from macOS.

## Qualification record

The following paired runs used the same 512 × 448 input. Reference SHA-256: `aeccfc0d51e0269a57ccc789cfb07e0bf8456832aa435f3f798ea14010d589bc`. Prompt SHA-256: `95d898f17379d75a9589d2a53abea16a209651f2a876249ce7e4ad4b3c0f4722`.

| Case | State | Seconds | Output SHA-256 | Peak worker-tree bytes |
| --- | --- | ---: | --- | ---: |
| `flux2-80c4707` | completed | 86.06 | `e72079406bdf69e72a093d41361dd8a9e4c1ab28511c7c69368c4021f0f2e4a8` | 2,840,543,232 |
| `flux2-75c49f8` | completed | 53.447 | `33ad65981514df3d032f096551dfceeb2f52d0815bac12d517674b4f1b2d3697` | 3,141,812,224 |
| `flux3-80c4707` | completed | 229.595 | `64a09c25eb5bf2203acd387a88de1c9ced1bb10fab895c67c91928adbbd48072` | 4,656,463,872 |
| `flux3-75c49f8` | completed | 137.039 | `e19cd1dfed58b582a27d77f379aafde9536d217af63e67ed611380d69d47cb9f` | 4,081,926,144 |

- The accepted FLUX.2 run reproduced its preserved output hash exactly. Candidate outputs were valid 512 × 448 PNGs with previews and progress, but were not byte-identical to the accepted outputs.
- Visual inspection found camera, roofline, glazing, furniture and path geometry preserved in the inspected view only. This is not universal visual acceptance or a passing acceptance record for either candidate profile.
- No saved historical FLUX.3 job existed. FLUX.3 therefore used a new paired view, so the table does not provide a historical FLUX.3 comparison.
- Cancellation rerun job `591dcc77-fdc7-4c0c-a5a5-130f53765887` reached `cancelled`, retained no result or output, and showed a preview. The harness treated `?E`/`?Z` process states as terminated, but no delayed PID-absence check was recorded. Delayed process-tree cleanup remains unqualified.
- No real Ideogram weights have been downloaded or rendered, and no real Qwen-Image-2.1 or Turbo reference edit has passed. Fixture tests and a successful runner build are not model acceptance.

Before changing an existing profile or enabling a candidate catalogue choice, qualify the exact artifact's argument spellings, reference handling, output dimensions, progress, previews, cancellation and worker-tree cleanup; run the existing FLUX acceptance views on the same platform; and pass a real reference edit for the target editor. A changed binary never inherits first-edit acceptance. Linux and Windows candidate artifacts remain unbuilt.
