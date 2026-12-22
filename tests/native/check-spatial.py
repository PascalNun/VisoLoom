# Rhino 8 RunPythonScript, active model view. No document or camera edits.
import os
import tempfile
import System
from System.Reflection import Assembly

project = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
build = os.path.join(project, "artifacts", "native-inspection")
assembly = Assembly.LoadFrom(os.path.join(build, "VisoLoom.SpatialCheck.dll"))
check = assembly.GetType("VisoLoom.NativeChecks.SpatialCheck", True)
directory = tempfile.mkdtemp(prefix="spatial-", dir=build)
try:
    check.GetMethod("Run").Invoke(None, System.Array[System.Object]([directory]))
except System.Exception as error:
    with open(os.path.join(directory, "error.txt"), "w") as log:
        log.write(str(error.GetBaseException().Message))
    raise RuntimeError(str(error.GetBaseException().Message))
print("Spatial capture saved in " + directory)
