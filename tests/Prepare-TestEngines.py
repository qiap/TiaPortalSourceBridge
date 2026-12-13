"""Create a self-contained engine pair for offline tests in the build staging area."""
import json
from pathlib import Path
import shutil
import subprocess
import sys

stage = Path(sys.argv[1]).resolve(strict=True)
target = stage / "engines" / "v21"
binary = target / "src" / "TiaPortalSourceBridge" / "bin" / "Release" / "net48"
binary.mkdir(parents=True, exist_ok=True)
exe = binary / "TiaPortalSourceBridge.exe"
shutil.copy2(stage / "v21" / exe.name, exe)
config = target / "mcp-config.json"
config.write_text(json.dumps(dict(tiaPortalVersion="V21", projectPath=str(target / "Offline.ap21"),
                                  sourceDirectory=str(target / "source"), connectionMode="AttachOnly",
                                  allowProjectUpgrade=False, saveProjectAfterImport=False)), encoding="utf-8")
request = dict(jsonrpc="2.0", id=1, method="tools/list", params={})
response = subprocess.run([str(exe), "mcp", "--config", str(config)],
                          input=json.dumps(request) + "\n", capture_output=True,
                          encoding="utf-8-sig", check=True, timeout=30)
tools = json.loads(response.stdout)["result"]["tools"]
if not tools:
    raise RuntimeError("V21 returned an empty catalog")
(target / "tool-catalog.json").write_text(json.dumps(tools), encoding="utf-8")
print("Prepared V21 catalog for offline checks:", len(tools), "tools")
