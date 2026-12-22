"""Build the offline comparison and full-size PNGs for one Rhino capture."""
import base64
import json
import math
import struct
import sys
from array import array
from collections import Counter
from pathlib import Path

from PIL import Image


def focus_range(samples, near, far):
    if len(samples) < 50:
        return near, far
    samples.sort()
    trim = len(samples) // 50
    low, high = samples[trim], samples[-1 - trim]
    margin = (high - low) * .05
    if margin <= 0:
        return near, far
    return max(near, low - margin), min(far, high + margin)


def automatic_range(samples, near, far):
    low, high = focus_range(samples, near, far)
    if len(samples) < 50 or far == near:
        return near, far

    # A hillside can cover much more than the upper percentile. Only separate
    # it across a large empty interval with a substantial foreground.
    start = math.ceil(.6 * len(samples))
    split = max(range(start, len(samples)), key=lambda i: samples[i] - samples[i - 1])
    gap = samples[split] - samples[split - 1]
    if gap > .25 * (far - near) and samples[split - 1] > low:
        high = min(high, samples[split - 1] + .05 * (samples[split - 1] - low))
    if far - near <= 1.5 * (high - low):
        return near, far
    return low, high


def export(folder, region=None):
    study = json.loads((folder / "capture.json").read_text())
    size = study["width"], study["height"]
    with Image.open(folder / "reference.png") as reference:
        if reference.size != size:
            raise ValueError("Reference and surface dimensions differ")
    raw = folder / "surfaces.bin"
    if raw.stat().st_size != math.prod(size) * 10:
        raise ValueError("Incomplete surface capture")

    ids = array("H")
    depths = array("d")
    near, far = math.inf, -math.inf
    for index, z in struct.iter_unpack("<Hd", raw.read_bytes()):
        if index:
            if not math.isfinite(z) or index > len(study["materials"]):
                raise ValueError("Invalid surface sample")
            near, far = min(near, z), max(far, z)
        ids.append(index)
        depths.append(z)
    if near > far:
        raise ValueError("No visible surfaces")

    study.update(near=near, far=far)
    counts = Counter(ids)
    palette = [bytes.fromhex("172131")]
    for index, material in enumerate(study["materials"], 1):
        if material["id"] != index:
            raise ValueError("Expected consecutive material IDs")
        # A permutation of 24-bit values keeps adjacent IDs visually distinct.
        color = (index * 0x9E3779 + 0x172131) & 0xFFFFFF
        palette.append(color.to_bytes(3, "big"))
        material.update(color=f"#{color:06x}", pixels=counts[index])

    rgb = bytearray()
    for index in ids:
        rgb.extend(palette[index])
    Image.frombytes("RGB", size, bytes(rgb)).save(folder / "materials.png")

    width, height = size
    left, top, right, bottom = region or (width // 4, height // 4, width * 3 // 4, height * 3 // 4)
    if not (0 <= left < right <= width and 0 <= top < bottom <= height):
        raise ValueError("Focus rectangle must be inside the capture")

    # Bound sorting cost independently of the size of the viewport.
    stride = max(1, math.ceil(len(ids) / 100000))
    visible = [depths[i] for i in range(0, len(ids), stride) if ids[i]]
    focus = [depths[i] for y in range(top, bottom)
             for i in range(y * width + left, y * width + right, stride) if ids[i]]
    auto = automatic_range(visible, near, far)
    study["focus"] = [left, top, right, bottom]
    study["ranges"] = {}
    for mode, (low, high) in {
        "full": (near, far),
        "auto": auto,
        "focus": focus_range(focus, near, far)
    }.items():
        depth = array("H")
        clipped = 0
        for index, z in zip(ids, depths):
            if not index:
                depth.append(0)
                continue
            clipped += z < low or z > high
            value = (high - z) / (high - low) if high > low else 1
            depth.append(1 + round(max(0, min(1, value)) * 65534))
        study["ranges"][mode] = dict(near=low, far=high, clipped=clipped)
        preview = bytes(40 + round(v * 215 / 65535) if v else 0 for v in depth)
        Image.frombytes("L", size, preview).save(folder / f"depth-{mode}.png")
        save16(folder / f"depth-{mode}-16.png", size, depth)
    save16(folder / "ids16.png", size, ids)

    metadata = json.dumps(study, indent=2)
    (folder / "study.json").write_text(metadata, encoding="utf-8")
    page = Path(__file__).with_suffix(".html").read_text(encoding="utf-8")
    encoded = base64.b64encode((folder / "materials.png").read_bytes()).decode()
    page = page.replace("__IDS__", encoded).replace("__STUDY__", metadata.replace("<", r"\u003c"))
    (folder / "index.html").write_text(page, encoding="utf-8")


def save16(path, size, data):
    if sys.byteorder == "big":
        data.byteswap()
    Image.frombytes("I;16", size, data.tobytes()).save(path)


if __name__ == "__main__":
    directory = Path(sys.argv[1])
    export(directory, list(map(int, sys.argv[2:])))
    print((directory / "index.html").resolve())
