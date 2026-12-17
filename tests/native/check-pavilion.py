# Rhino 8 RunPythonScript. Open a copy of the bundled template in a separate
# Mac document so the capture never touches the user's model or camera.
import clr
import os
import shutil
import tempfile
import Rhino
import System
from System.Reflection import Assembly

if not System.OperatingSystem.IsMacOS():
    raise RuntimeError("The material checks require a separate Rhino for Mac document.")

project = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
build = os.path.join(project, "artifacts", "native-inspection")
assembly_name = globals().get("fixture_assembly", "VisoLoom.NativeInspectionCheck.dll")
assembly = Assembly.LoadFrom(os.path.join(build, assembly_name))
check = assembly.GetType("VisoLoom.NativeChecks." + globals().get("fixture_check", "PavilionCheck"), True)
host = os.path.dirname(clr.GetClrType(Rhino.RhinoApp).Assembly.Location)
template = os.path.join(host, "en.lproj", "Template Files", "Small Objects - Millimeters.3dm")
directory = tempfile.mkdtemp(prefix=globals().get("fixture_prefix", "pavilion-"), dir=build)
fixture = os.path.join(directory, "fixture.3dm")
shutil.copyfile(template, fixture)
document, already_open = Rhino.RhinoDoc.Open(fixture)
if document is None or already_open:
    raise RuntimeError("Could not open the material fixture.")
try:
    check.GetMethod("Run").Invoke(None, System.Array[System.Object]([directory]))
except System.Exception as error:
    raise RuntimeError(str(error.GetBaseException().Message))
print("Comparison inputs saved in " + directory)
