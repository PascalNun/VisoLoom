# ADR 0032 — Gated weights download with the user's Hugging Face token

Status: Decided by the owner on 2026-11-23. Amended by the owner on 2026-12-29 to clarify that licence information and acceptance remain with the publisher and user, including for research and non-commercial packages.

## Decision

Reviewed model packages may become in-app downloads. Licence acceptance never moves into the app: acceptance stays on the publisher's page, in the user's name, and VisoLoom never presents, collects, records or stands in for it. When a publisher gates files, the download uses the user's own Hugging Face access token. The token is entered in Settings, stored in the OS credential store, and sent only as the authorization header on requests to the pinned huggingface.co publisher endpoints. Forgetting the token removes it; if the OS credential store refuses deletion, VisoLoom keeps the session state unchanged and reports that the saved credential still exists.

Catalogue rows show concise licence and territory information with publisher and licence links. VisoLoom does not determine legal rights. A successful download, whether public or authenticated, is not proof of acceptance, commercial rights or permission to redistribute weights.

Download eligibility remains a technical review decision: the source, complete transfer path and recipe must be reviewed. An unproven recipe stays out of the default picker, and a package without a reviewed acquisition path keeps **Get weights…** and **Use existing files…** where a matcher exists.

## Rationale

The owner asked for the easiest flow a user can honestly get, while keeping the legal relationship with the publisher. Showing terms and fetching files are separate from collecting acceptance. A publisher 403 means the user has not been granted access there yet; the row links the publisher page. A public download does not establish the user's rights, and the product does not claim otherwise.

## Consequences

- Settings keeps one Hugging Face token field under Local models, stored beside the provider keys, with a forget action and a hint linking the token page. Saving the token authorizes use of the credential only; it is not licence acceptance.
- Reviewed packages may mark individual files as needing the token. Those pins carry public facts only: repository, revision, file name and size. The digest of a gated file is never shipped — the installer reads it from the publisher's file listing with the downloading user's own token at download time. A masked digest means the account was not granted access; the engine reports the accept-on-the-publisher's-page message and downloads nothing.
- Before staging or transferring any file, the installer authorizes every gated component and reads every required live digest. One token read covers a multi-file package. Metadata and file 401/403 responses use the same publisher-acceptance error, and a public file earlier in the manifest is not transferred before a later gate fails.
- **Get weights…** remains for models without a reviewed source, complete transfer path or recipe. Licence and territory notes stay visible on both download and publisher rows; no acceptance checkbox or acceptance record is added.
- The engine download path sends the token as a header without writing it to logs, progress events, receipts, ledgers or state; the CLI carries it in memory from the settings layer.
- Every redirect is checked before the next request. Public downloads follow HTTPS only to the exact reviewed Hugging Face and CDN hosts (`huggingface.co`, `cdn-lfs.huggingface.co`, and the regional `us.aws.cdn.hf.co`, `eu.aws.cdn.hf.co`, `asia.aws.cdn.hf.co` endpoints). Public/loopback transitions and unreviewed hosts are refused. Changing scheme, host or port removes `Authorization`; signed CDN URLs therefore receive no publisher bearer. Signed URLs and tokens are not logged.
- Publisher metadata is treated as untrusted input and capped at 1 MiB. Malformed JSON, malformed listing entries and invalid OIDs produce a bounded source error rather than a traceback or a partial installation; truncated HTTP reads produce a network error. Only the publisher's exact 64-asterisk masked OID is treated as a licence refusal. File progress never reports a complete file before its SHA-256 verification succeeds.
- The flow behaves identically on macOS and Windows: the existing credential store covers Keychain and Credential Manager, the token travels in memory, and no component takes a platform-specific path.
