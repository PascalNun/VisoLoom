# Render and compare a Rhino view

This guide is for designers using the VisoLoom development build in Rhino 8. Start with one saved view and check the result against the design before trying another representation.

If the `VisoLoom` command is unavailable, follow the [Mac setup](../DEVELOPMENT.md#quick-test-on-your-mac) or [Windows build](../DEVELOPMENT.md#requirements) and [plug-in loading instructions](../DEVELOPMENT.md#load-and-exercise-the-plug-in). Restart Rhino after replacing a loaded build.

## 1. Frame the design

Open a model you can use for a test, or make the [small pavilion](../examples/pavilion.md). Save the Rhino file so the images have a project folder.

Choose a model viewport. Set the display mode, layers and clipping planes in Rhino. If distinguishing timber from concrete matters, make that difference visible in the viewport. A material name alone gives the image model little indication of where the finish belongs.

Run `VisoLoom` and choose **Current view**. For a saved composition, select a Named View and click **Show in Rhino**. Check the visible frame again, especially if the viewport has changed shape.

## 2. Connect one model

Open **Settings…** and choose one route.

- **Cloud providers** — Click **Connect…** beside OpenAI, Google, xAI or Black Forest Labs. Enter your API key and click **Connect**. Look for **Connected · Key saved**. The connection check sends no scene. The key is kept in the operating system’s credential store. **Manage…** lets you refresh models or disconnect and forget the key.
- **Additional cloud connections** — Under Cloud providers, choose **Add connection…** for OpenRouter, fal.ai, Langdock or an OpenAI-compatible image service. Give the connection a name, enter its API key and, for a custom service, its HTTPS API base address. [Connection details](architecture/image-gateways.md) explains the accepted models and endpoint formats.
- **Local models** — On a computer with the [local runtime prepared](../engine/README.md), use **Browse models…** to see available packages and their requirements. Choose **Use existing files…** to link compatible files you already have. On a configured Mac the engine starts when you select an installed model. **Installed** means the files are present. **Ready** means the engine can offer the model.
- **Your server** — Choose **Add server…**, enter the HTTPS address and access token supplied by the person running the VisoLoom service, then select **Check connection**. A general image server needs to support the [VisoLoom protocol](architecture/local-server-protocol.md).

Return to **Model** and select a model under the intended destination. Check the destination under its name. A FLUX model can run locally or through a provider.

## 3. Preview the image

Choose **Competition Sketch**, leave **Prompt** blank and select **Viewport**. For a specific format, choose **Custom**. Keep **Lock** on to follow the viewport proportions. Clear it to enter both dimensions independently. The centered frame shows which edges will fall outside the image.

Click **Preview view**. Inspect the prepared image, including all four edges. If the panel shows a smaller generation size, the result will be resized for export. A larger PNG alone adds no design detail.

### Check what leaves Rhino

Open **Scene guidance → View full prompt…** after previewing. Check the instructions and the destination before you render.

| Route | What to check |
| --- | --- |
| Local FLUX | The engine works on this computer with the prepared image and compact instructions. Model downloads need a connection to the file host. |
| Cloud | The provider receives the prepared image and composed instructions, including a summary of the Rhino view and materials. Only the OpenAI connection offers **Include scene names and descriptions**. This adds layer and material names and material descriptions. Visible lettering and anything you type can still identify a project. A gateway may forward the request to an upstream provider. Check the service’s routing and data policy for confidential work. |
| Your server | The prepared image, instructions and framing information go to [your server](architecture/your-server.md). Check with its operator about storage and access. |

If a drawing contains sensitive labels, hide them in Rhino and update the preview. The cloud adapters do not upload the `.3dm` file.


### Export a render and its Rhino maps

Select a finished image and click **Export…** beside its caption. Choose PNG, Photoshop or OpenRaster in the system Save dialog. PNG is selected by default. The suggested filename uses the saved view name and the export date and time. For a folder of separate files, choose **More… → Export PNG folder…**.

| Format | Output |
| --- | --- |
| PNG image | The finished render as a single PNG. This is the default. |
| Photoshop (.psd) or OpenRaster (.ora) | One editable file with the render visible above the original Rhino view fitted to the same frame. After choosing a filename, use **Include Rhino maps** in Export options to add depth, material IDs and a mask for each visible material assignment. The map layers start hidden. |
| PNG folder | A new folder with **Render.png** and **Source.png**. With **Include Rhino maps**, it also contains **Depth.png**, **Material IDs.png** and a **Masks** folder of numbered black-and-white PNGs. |

Layered files use 8 bits per channel. Select **Save 16-bit depth PNG alongside** to keep a separate grayscale depth file at the render size, even if you leave the maps out of the layered file. Depth uses the automatic range. If a render exceeds the layered format limits, try leaving maps out or use **More… → Export PNG folder…**.

VisoLoom stores captured depth, material IDs and material names alongside the original source and result. Keep the render folder together to export those maps after moving the camera or changing the model. For older renders or failed map captures, turn on map export with the original Rendered view, size and source restored. If the original source is missing, the result can still be exported as a PNG.

All files share the render dimensions. Maps above 8,388,608 pixels are sampled at a lower resolution and enlarged with nearest-neighbour scaling. The maps describe Rhino geometry. Check their edges against the generated image before using them as masks.

### Separate the finished image into layers

Select a render and choose **More… → Separate image into layers…**. Use this for elements visible in the finished image, such as trees or people added during rendering. Choose Google Nano Banana 3 or Seedream 5.5 through OpenRouter, then **Separate and save…**. You can use either connection regardless of which model rendered the image.

Choosing a folder sends the finished image to the selected service for a paid 1K request. The Rhino file and surface maps stay on your computer. Cancelling after submission may still incur a charge.

The new folder contains the original render, aligned PNGs and layered PSD and OpenRaster files. The layers can have a different resolution from the original. Check edges, shadows and stacking order before editing. A model may group objects together or fill in hidden areas.

### Save depth and material maps

Set the view to **Rendered** and open **Scene guidance → Depth and material maps…**. This captures the selected Rhino view again, locally, without running a model. Move the slider to compare the map with the view. **Save PNG…** saves the entire selected map at viewport resolution, regardless of the slider position.

- **Depth** saves a 16-bit grayscale PNG. Near surfaces are white. Black marks background or unresolved areas. Start with **Automatic range**. If distant scenery makes the building look flat, try **Centre of view**. **Full scene** keeps the entire measured range. The preview brightens dark areas slightly.
- **Material IDs** gives each visible material assignment a separate colour. Use a colour selection in your image editor.
- **Material mask** saves the selected finish in white on black. Enable **Match by name** to include other assignments with the same name. Copy the mask into a layer mask in your editor to limit an adjustment to the white areas.

Glass counts as the front surface. Check window frames, cut faces and other edges against the finished image. A custom crop, a resized export or a generated change in geometry can shift the boundaries. For the closest match, choose **Viewport** and keep the view unchanged. See [capture limits](providers/spatial-guidance.md#inspect-a-rhino-view-locally).

### Use visible Rhino materials

For a local **FLUX.2 klein 4B native** render with **Material Study**, open **Scene guidance** and enable **Use visible Rhino materials**. Choose **Rendered** or a custom shaded display style that shows assigned Rhino render materials and update the preview. The capture shows your mapped finishes. The preview can add short notes about where visible finishes belong and their characteristic colour. Open **View full prompt…** to review them before rendering.

Give assigned materials descriptive names such as *Pale concrete*, *Dark steel* or *Oak*. VisoLoom combines recognised finish terms with representative colours sampled inside visible material regions. When the colour or region is ambiguous, it relies on the capture. If it cannot add notes for the view, the preview explains why and still lets you render from the source image and your instructions.

## 4. Render and compare

Click **Render view** when the frame is right. Cloud providers may charge for generation. If the button says **Update preview**, refresh the input first. **Review source** brings the prepared image back into view.

Switch between **Source** and **Result**, then choose **Compare**. Move the divider through the design. Start at the silhouette, cross an opening and finish at a change of material. Use **Open…** for a closer look. Each saved comparison uses the capture from that render, even if you have moved the Rhino camera since.

A sketch can simplify linework. A missing column or a shifted opening changes the design. If that happens, check the source first. Where the source is unclear, change the display mode or material contrast in Rhino. Where the source is clear, keep it fixed and try another representation or model.

## 5. Keep the comparison

By default, renders for `Pavilion.3dm` go into **Pavilion Renders** alongside it. Each dated folder contains the result, its source image and a small record that lets VisoLoom check the pair. Save the Rhino document again to keep the links. When moving the project, take the render folder too.

- **Export… → PNG image** exports a copy of the result. Keep the original folder for comparison.
- **More… → Open render folder** reveals the files. **Settings… → Image saving → Options…** lets you change the destination.
- Unsaved or read-only documents and unwritable project folders can leave images in **Temporary renders**. These are subject to cleanup after 30 days. Save a writable project, choose **More… → Manage renders… → Keep temporary renders…**, then save the document again.
- If the panel reports a save failure, use **Export…** before closing Rhino. If **Compare** is unavailable on an older image, check that the original source and result are still together and unchanged.

Next, try the [same view as a sketch and a material study](../examples/pavilion.md#compare-two-representations).
