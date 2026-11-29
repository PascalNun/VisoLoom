# ADR 0034 — Project render files and links

Status: Decided 2026-11-24, revised 2026-11-29 for visible project storage.

## Decision

Save each completed render in a dated folder under `<model name> Renders` beside the Rhino document. **Image saving** lets the user choose another project folder. Earlier installations with a preferred folder begin with that preference when it is available. Each dated folder holds the result PNG, the exact Rhino source PNG, and a small record of the image dimensions and content digests. Publish the three files together before recording the link. Confirm both digests before restoring a comparison from disk.

Store one bounded Rhino user-text entry per result in `VisoLoom.RenderHistoryV2`. Use a relative link when the render is beneath the Rhino document’s directory. Saving the Rhino file persists the links. Moving the model together with its render folders keeps relative links usable, including on another computer. Treat folders chosen outside the project as absolute links. A Rhino-only Save As to a different directory needs the corresponding render folders alongside the new file to retain its relative links.

Unsaved and read-only models, or projects whose folder cannot be written, use the local **Temporary renders** folder for 30 days. Cleanup applies only to complete, expired bundles in that folder. **Manage renders** reports disk usage and can keep temporary renders in the project’s render folder. Preserve each temporary original until Rhino saves the new link. If files are missing, retain the history entry until the user removes it.

## Compatibility

Read earlier V1 and V2 history and the earlier private archive by result ID. Open and compare earlier renders when both verified files are available. Earlier archives remain available through **Image saving**. Remove only the files in an explicitly confirmed VisoLoom bundle. Removing an older reference only unlinks it. Deleting a Rhino model never triggers cleanup of its render folder.

## Panel

Recent renders use one horizontal strip with viewport-sized thumbnail loading. The shared image surface keeps Source, Result, Compare and Open together. **Open render folder** and **Manage renders** expose the files and their disk usage.
