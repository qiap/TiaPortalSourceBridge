"""Both MCP engines observe atomic changes to local defaults within the same client session."""
import json
import pathlib
import subprocess
import sys
import tempfile


def exercise(exe, config, defaults):
    config.parent.mkdir(parents=True, exist_ok=True)
    config.write_text("{}", encoding="utf-8")
    session = subprocess.Popen([str(exe), "mcp", "--config", str(config)], stdin=subprocess.PIPE,
                               stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, encoding="utf-8-sig")
    seq = 0

    def call(method, params):
        nonlocal seq
        seq += 1
        session.stdin.write(json.dumps({"jsonrpc": "2.0", "id": seq, "method": method, "params": params}) + "\n")
        session.stdin.flush()
        msg = json.loads(session.stdout.readline())
        assert msg["id"] == seq and "result" in msg, msg
        return msg["result"]

    try:
        result = call("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                     "clientInfo": {"name": "preferences-test", "version": "1"}})
        assert "tia_get_programming_preferences" in result["instructions"]
        tools = call("tools/list", {})["tools"]
        assert sum(t["name"] == "tia_get_programming_preferences" for t in tools) == 1
        args = {"name": "tia_get_programming_preferences", "arguments": {}}
        assert call("tools/call", args)["structuredContent"]["language"] == "project"
        defaults.write_text(json.dumps({"language": "S7-GRAPH", "placement": "fb_ob", "revision": "1"*32}), encoding="utf-8")
        updated = call("tools/call", args)
        assert updated["structuredContent"]["language"] == "GRAPH" and updated["structuredContent"]["placement"] == "fb_ob"
        message = updated["content"][0]["text"]
        assert "GRAPH" in message and "明确指定" in message
        defaults.unlink()
    finally:
        session.stdin.close()
        try:
            session.wait(timeout=10)
        except subprocess.TimeoutExpired:
            session.kill()
            session.wait()


with tempfile.TemporaryDirectory(prefix="tia-programming-preferences-") as temp:
    root = pathlib.Path(temp)
    defaults = root / "programming-preferences.json"
    for name, config in zip(sys.argv[1:], [root/"config.json", root/"engines"/"v21"/"mcp-config.json"]):
        exercise(pathlib.Path(name).resolve(), config, defaults)
    assert len(sys.argv) == 3, "Supply main and V21 executables"
print("PASS: both MCP engines list and read active programming defaults without reopening a session")
