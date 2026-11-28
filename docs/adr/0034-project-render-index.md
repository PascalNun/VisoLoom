# ADR 0034 — The Rhino file carries the project render index

Status: Decided 2026-11-24, revised 2026-11-28 for durable comparison sources.

## Decision

Record one bounded Rhino document user-text entry for each successfully saved output. Use the section `VisoLoom.RenderHistoryV2` and the result ID as the entry name. Each entry records the saved PNG location, model, view, display style, output size, completion time and whether it was a capture test. Saving the Rhino file persists the references. The PNG files remain on disk. New entries also record the automatic copy when available so it can be used if the preferred export has moved.

Read the previous `VisoLoom\RenderIndexV1` records alongside the individual entries. Deduplicate by result ID and use the newer format when both contain the same render. The former index retained twelve references. Result files that had already fallen out of that list are not automatically associated with the project. A read-only or closed document can still leave the saved image on disk.

Keep the original Rhino capture in the private render archive, keyed by the result ID. A small record holds the image sizes, source and result digests, and the model canvas size. The verified source and its record are published together before the project index is updated. The result PNG still uses the existing image-saving flow. If saving the source fails, keep the result and report that comparison could not be saved.

When opening a result, verify its digest before offering its saved source. Verify the source again when comparison is requested. Older results can recover a source from retained rolling history if the exact result and capture match. Lookup checks up to 128 capture folders. Rolling history cleanup archives a verified source before removing its capture folder.

## Consequences

The dock presents up to three recent thumbnails and expands a bounded, scrollable thumbnail gallery of project renders. PNGs are loaded only for recent thumbnails or a selected result. A missing or moved file retains its list entry and shows a clear message. Compare can reopen after a Rhino restart using the private archive. If the source is missing, the result remains available on its own. Cross-machine comparison requires access to both the saved result and the corresponding private archive.
