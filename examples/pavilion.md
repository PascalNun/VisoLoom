# Check geometry and finishes in a pavilion model

For designers trying VisoLoom in Rhino 8. This five-box study gives you three things to check in a generated image. Can you still see through the left bay? Is the right overhang longer? Does the timber stop at the edge of the wall?

![Front elevation and plan of a flat roof with two posts, an offset timber wall and an open left bay. The post axes are 600 and 4,200 mm from the left edge.](pavilion.svg)

## Make the view

Start a blank Rhino model in millimetres. Use `Box` five times in **Top**. Enter the first and opposite base corners, then the height. The front edge runs along X at Y = 0.

| Part | First corner | Opposite corner | Height | Finish |
| --- | --- | --- | ---: | --- |
| Floor | `0,0,-150` | `6000,3000,-150` | 150 | Pale concrete |
| Back wall | `1800,2700,0` | `6000,2880,0` | 2700 | Warm timber |
| Left post | `540,240,0` | `660,360,0` | 2700 | Dark steel |
| Right post | `4140,240,0` | `4260,360,0` | 2700 | Dark steel |
| Roof | `0,0,2700` | `6000,3000,2700` | 180 | Pale concrete |

Assign the finishes with Rhino materials. Plain colours are enough for the first pass. Use a rendered display mode to check that the front posts read distinctly against the back wall.

In **Perspective**, look towards the front from slightly to the right. Leave a margin around the roof. Make sure both posts, the exposed end of the wall and the space to its left are visible. Save a Named View called **Pavilion** and save the document.

## Compare two representations

1. Open `VisoLoom`. Follow [Render and compare a Rhino view](../docs/first-render.md) to connect a model. Choose **Competition Sketch** and **Viewport**. Leave the optional prompt empty.
2. Preview the view, render it and use **Compare** to slide across each post. Where does the drawn line meet the edge in Rhino?
3. Change only **Representation** to **Material Study**. Update the preview and render again. Check where the timber meets the underside of the roof.
4. Use **Recent renders** to revisit each image. Compare each with its own source. Save the Rhino file again to keep the links.

Each render is a separate generation. A cloud provider may charge for both.

## Read the result

| Check | What can vary | What should stay fixed |
| --- | --- | --- |
| Silhouette | Line weight and shadow | Roof thickness, corners and unequal overhangs |
| Open bay | Tone of the background | Clear space to the left of the timber wall |
| Finishes | Grain, texture and reflected light | Timber on the back wall, steel posts and concrete slabs |

If the model closes the bay, check whether you can read the opening in **Source**. Try a clearer view if the wall edge overlaps a post. If the opening is already clear, use the same view to test a different model. Keep the saved comparisons so you can tell which change helped.
