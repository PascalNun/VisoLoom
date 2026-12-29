# Local stable-diffusion.cpp runner revisions

Reference for contributors staging or qualifying a native runner. Model weights, receipts and acceptance records are separate from the runner artifact. A new line does not replace an accepted line until the existing FLUX acceptance views pass on the same platform.

## Revision identity

| Line | Source revision | ggml | CUTLASS | libwebm | libwebp | Opus |
| --- | --- | --- | --- | --- | --- | --- |
| Accepted `80c4707` (`master-1064-80c4707`) | `80c4707c535f877f1061d212dcf04bcfe41e35d8` | `1e5639ec8f3aa05c17ecddb039b86a09134ff03c` | `ad7b2f5e84fcfa124cb02b91d5bd26d238c0459e` | `5bf12267eea773a32fcf4949de52b0add158a8d5` | `0c9546f7efc61eac7f79ae115c3f99c91c21c443` | Not a submodule at this revision |
| Candidate `75c49f8` (`master-1339-75c49f8`) | `75c49f8551fd1c9fb2b7747a78311a138a7e29e6` | `b9f0f9d86200025a4118a83cf6e8174c7a43b8cf` | `ad7b2f5e84fcfa124cb02b91d5bd26d238c0459e` | `5bf12267eea773a32fcf4949de52b0add158a8d5` | `0c9546f7efc61eac7f79ae115c3f99c91c21c443` | `22244de5a79bd1d6d623c32e72bf1954b56235be` |

The candidate is the smallest release found that contains all of the following:

- Ideogram 4.6 reference editing (`master-1218-1f84309`).
- Krea 2 reference-conditioning fixes and edit templates (`master-1248-c48ce01`). A model profile still requires a qualifying whole-view edit LoRA.
- MiniMax H3 Image reference resizing (`master-1307-0a45f1e`). Its frame and territory constraints remain separate decisions.
- Image-to-image sigma restoration, native INT8 preservation, static codec linking and strict CLI numeric parsing (`master-1338-f59e0ce`).
- The workspace-measurement overlap fix in `master-1339-75c49f8` itself.

Later releases are not needed for the current Metal candidate. In particular, `master-1352-400a530` updates ggml for a CUDA ConvTranspose1D build error; that fix belongs in the future CUDA qualification rather than silently changing this Metal candidate.

## Artifact pins

| Platform | Accepted `80c4707` SHA-256 | Candidate `75c49f8` SHA-256 |
| --- | --- | --- |
| `darwin-arm64` | `3b4d9683b79ca8626288715fc9b7b07c047c4ebcb75a7e7e6cf38403b0a0d345` | Not pinned: build and existing-profile A/B qualification are required first |
| `linux-x86_64` | `3540d278aea9337177b01a9a8f7ae52ce06526000a5536897688cb1435b0cbba` | Not built |
| `windows-x86_64` | No accepted artifact | Not built |

The accepted line keeps `bin/<platform>/sd-cli`. A candidate uses `bin/<platform>/<revision>/sd-cli`; engine profiles name their runner revision and digest independently. An unknown revision or a missing digest fails closed.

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

The build completed and reports `stable-diffusion.cpp version master-1339-75c49f8, commit 75c49f8`. Its SHA-256 is `703ba9ce0eb75cd170490a277c48a9ecdca7f6b5929cf87167fbd62c0269e4ef`. `otool -L` lists only macOS system libraries and frameworks (Accelerate, Foundation, Metal, MetalKit, CoreFoundation, libSystem, libc++ and libobjc); no OpenSSL, WebP, WebM or Opus library is linked. Upstream emitted deprecation warnings in its Metal and third-party headers; there were no build errors and no local patches.

Disabling OpenSSL keeps the runner's network download capability out of this local-only artifact. Disabling WebP, WebM and Opus removes codecs VisoLoom does not use; PNG input, output and previews remain required checks. The parallel job count affects build time, not artifact identity. The digest above identifies the candidate build, not an accepted runner pin.

stable-diffusion.cpp and the pinned ggml tree both carry MIT licence texts. Preserve those notices with any distributed artifact. Metal and the other linked system frameworks come from macOS.

## Qualification record

The candidate binary and digest are not accepted by this document alone. Record the following before changing any existing profile or enabling a candidate profile:

1. Artifact SHA-256, linked runtime libraries, `--help` argument spellings and confirmation that the binary reports the intended source revision.
2. The same frozen FLUX.2 klein 4B and FLUX 3 Image Klein reference views on the accepted and candidate binaries, including dimensions, output validation, cancellation and worker-tree memory behaviour.
3. Any argument, progress-output, preview or inference changes, with affected receipts reverified explicitly. A changed binary never inherits first-edit acceptance.
4. Per-model results for the new editor. Fixture tests and a successful runner build are not evidence of a working model recipe.
