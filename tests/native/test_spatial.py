import json
import struct
import tempfile
import unittest
from pathlib import Path

from PIL import Image

from spatial import automatic_range, export


class SpatialTest(unittest.TestCase):
    def test_depth_range(self):
        building = list(range(100, 200))
        self.assertEqual(automatic_range(building, 100, 199), (100, 199))
        for background in ([5000], list(range(5000, 5040))):
            near, far = automatic_range(building + background, 100, background[-1])
            self.assertEqual(near, 100)
            self.assertTrue(199 <= far < 210)
        self.assertEqual(automatic_range([8] * 100, 8, 8), (8, 8))

    def test_capture(self):
        with tempfile.TemporaryDirectory() as path:
            folder = Path(path)
            materials = [dict(id=i, name="</script>") for i in (1, 2)]
            (folder / "capture.json").write_text(json.dumps(dict(width=2, height=2, materials=materials)))
            Image.new("RGB", (2, 2)).save(folder / "reference.png")
            raw = folder / "surfaces.bin"
            raw.write_bytes(b"".join(struct.pack("<Hd", i, z) for i, z in [(0, 0), (1, 10), (2, 15), (1, 20)]))
            export(folder)
            with Image.open(folder / "depth-full-16.png") as depth:
                self.assertEqual([depth.getpixel(p) for p in [(0,0), (1,0), (0,1), (1,1)]], [0, 65535, 32768, 1])
            with Image.open(folder / "ids16.png") as ids:
                self.assertEqual(ids.getpixel((0, 1)), 2)
            self.assertEqual((folder / "index.html").read_text().count("</script>"), 1)
            raw.write_bytes(b"")
            with self.assertRaises(ValueError):
                export(folder)


if __name__ == "__main__":
    unittest.main()
