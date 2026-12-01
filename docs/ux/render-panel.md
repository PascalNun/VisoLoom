# Render panel

Accepted design direction, 2026-11-27. This is the implementation target for the Rhino dock. The native implementation covers the setup layout, model and preset choices, result inspection, and a scrollable project render strip. Docked operation on supported hosts remains part of acceptance.

The [render workflow plan](../development/render-workflow-plan.md) records the November 28 follow-up for model selection, automatic local startup, the image toolbar, and durable comparison history. The sections below describe the baseline it builds on.

![Render panel with the grouped model picker open](render-panel-assets/model-picker.png)

[Interactive mockup](render-panel-mockup.html) · [Settings design](settings-mockup.html). GitHub shows the HTML source. Download or clone the repository and open the mockup in a browser to try the controls. It uses authored façade-study images and simulates model choice, settings, preset editing, and rendering without a connection.

## Layout and controls

Use native Rhino/Eto controls and theme colors. Keep the vertical order at narrow and wide widths, with labels stacked where needed. Start with a small logo, **Render**, and a visible **Settings…** action in the header. It opens the existing Settings control and remains available when setup is hidden. When Library is ready, put workspace navigation in the header. An image-focused **Hide setup** / **Show setup** action belongs with the image controls.

| In order | Interaction |
| --- | --- |
| **View** | Choose the current view or a Rhino Named View. Retain the existing Named View browser and explicit **Show named view in Rhino** action. Rhino owns views and cameras. |
| **Representation** | Choose a built-in or personal preset. **Edit…** belongs beside the selector, with stacking at narrow widths. |
| **Model** | Choose one concrete model. The closed control shows its name and where it runs. The selected model becomes the project default when the Rhino file is saved. |
| **Sampling steps** | Show this near Model for a local profile with a documented override. Start with that model's default, then show valid steps. |
| **Prompt** | Optional additions specific to this image. Keep the text when switching model or representation. |
| **Output size** | Keep **Viewport**, **2×**, **4×**, and **Custom** visible. In Custom support direct entry of both dimensions, aspect lock, and the existing safe-frame behavior. Show the requested output size and disclose provider scaling or padding before submission. |
| **Scene guidance** | Collapsed by default and in a stable place. Summarize what the destination uses. Under it, retain **View full prompt…** for the prepared request. |
| **Preview / Render** | One primary action reflecting readiness. Preserve the reviewed capture flow below. |
| **Image and history** | One shared image surface, then Recent renders. Show Source, Result, Compare, and access to opening and exporting a full-resolution file. A separate Prepared input action returns to the exact input for the next render when viewing a previous result. |

**View** and **Sampling steps** use the same closed field as **Representation** and **Model**. They open a native menu with a check beside the current choice. The Named Views window places saved views next to a thumbnail, stacking them when narrow. **Choose view** sets the render source. **Show in Rhino** applies the saved camera to the viewport.

### Choose the exact model

Expand the picker beneath **Model** in the render setup, the same way **Representation** expands. The controls below move down while the picker is open. Keep **This computer**, the cloud providers, and a connected **Your server** visible as compact destinations, with thin rules between groups. Show only the active destination’s models in a bounded list beside the destinations, or beneath them in a narrow dock. Open on the current destination and mark the exact model with a check. Click a model or activate its row with Enter. Escape closes the picker and returns focus to the Model field.

Show the selected model name and its destination together in the Model field. Use readable model names, with exact IDs and versions available in the chooser. For a family with multiple variants, use a distinct model or snapshot label, such as **Nano Banana 2 · Gemini 3.1 Flash Image**. Populate the chooser from installed local capabilities and each provider's currently available, supported image-edit profiles.

Settings handles connection, credential, model discovery, and installation. Opening the picker or selecting a model makes no generation request. Retain the view, representation, prompt, and requested output size on a switch. Revalidate size and expire incompatible previews. Restore the last selected model as the normal Model selection. Keep an unavailable saved choice visible and explain how to reconnect it in Settings or select another model. A choice stores only the provider, model ID, and version. Preview and Render remain explicit actions. Defer other destinations until the production transport supports them. Keep the internal capture test available through diagnostics.

### Representations

Keep built-ins as stable starting points, specify their look in a one-sentence description, and write concrete style instructions about linework, lighting, tonal range, or texture. Keep project-independent geometry and framing instructions in the shared composer. Keep built-in names and contents intact. Personal presets live with user settings and can be named, updated, duplicated, or deleted with confirmation.

In the editor, **Save as new preset…** creates a personal copy of the displayed draft. **New preset** starts with blank fields. **Save preset** updates a personal preset. **Reset changes** reloads the fields as they were when the editor or draft opened. It never writes to storage. Show the compact list beneath **Representation**, with personal choices grouped under **My presets**. Avoid a UI quota and keep bounded storage and clear save errors. Preserve preset identity and revision in render provenance. The editor also keeps the existing copy and confirmed-delete paths. [Preset storage and editing decision](../adr/0029-personal-preset-editor.md)

### Preview and progress

Keep Preview, Render, cancellation and progress in a fixed footer. Place Source, Result, Compare and Open directly above the image. At narrow widths the toolbar flows onto two rows. Keep **Save PNG…** beside the image caption. The **More…** menu includes project render files and setup visibility. Reveal the toolbar and image when a new preview or render is ready.

The full-size image window opens in the selected image mode. Source, Result and Compare share the same toolbar as Fit, 100% and zoom. Keep the image position and scale when switching modes.

The native workflow first prepares the exact model input, then renders that reviewed image with its prepared prompt. Installed local choices appear while the companion is stopped. Choosing one starts the engine. Restoring a project’s local choice also starts the engine. The companion stays available while Rhino is open, and model weights load when Render is requested. If startup fails, the panel shows the reason and how to retry. Use **Preview view** when there is no capture, **Update preview** when inputs change, and **Render view** when the reviewed preview is ready. Selecting an older result does not replace the next render's source. Preserve the last usable image during preparation or provider failure. Show measured step progress when the local runner reports it. For cloud wait states, show the provider with elapsed time or indeterminate progress. Label a local cancellation **Cancel** and a provider wait that cannot cancel generation **Stop waiting**. [Reviewed preview contract](../adr/0015-preview-before-submission.md)

## Recent renders and project history

One horizontal strip shows project renders newest first. The dock width determines how many thumbnails fit. Use the arrows or horizontal scrolling to reach older images, and select one to see it in the shared image surface. Keep Source, Result, Compare and Open above the image. When the exact source is missing, keep the result available and disable comparison.

Under **More…**, **Open render folder** opens the selected render’s folder in Finder or Explorer. **Manage renders** shows project disk usage and lets users keep temporary renders or remove individual entries with confirmation. New renders are saved next to the Rhino model in `<model name> Renders` by default. Choose a different folder under **Settings → Image saving**.


## Acceptance

Validate the layout docked at narrow and wide widths in Rhino on macOS and Windows, in light and dark themes and with keyboard navigation. Confirm that changing models updates the project default and invalidates the prepared input without uploading. Exercise new and copied presets, draft reset, paired Source/Result, inline Compare, full-resolution inspection, and Save PNG. Save and reopen a project with more than one page of records. Verify the existing legacy rows and the missing-file state.

Review [scene-guidance evidence](../architecture/material-appearance.md) before changing what is sent. The panel cleanup can ship independently of the context experiments.
