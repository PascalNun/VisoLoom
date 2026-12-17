# Rhino 8 RunPythonScript. Build the isolated checks before opening the fixture.
import os
import runpy

launcher = os.path.join(os.path.dirname(os.path.abspath(__file__)), "check-pavilion.py")
runpy.run_path(launcher, init_globals={
    "fixture_assembly": "VisoLoom.MaterialSurfaceCheck.dll",
    "fixture_check": "MaterialSurfaceCheck",
    "fixture_prefix": "materials-"
})
