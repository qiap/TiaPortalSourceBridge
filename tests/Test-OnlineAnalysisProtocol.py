"""End-to-end MCP diagnostic reads against a local, read-only in-memory PLC fixture."""
import hashlib
import json
from pathlib import Path
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading


def read_exact(conn, n):
    buf = b""
    while len(buf) < n:
        part = conn.recv(n - len(buf))
        if not part:
            raise EOFError("MCP client disconnected")
        buf += part
    return buf


def receive(conn):
    _, _, size = struct.unpack(">BBH", read_exact(conn, 4))
    return read_exact(conn, size - 4)


def reply(conn, payload):
    conn.sendall(struct.pack(">BBH", 3, 0, len(payload) + 4) + payload)


def fake_plc(listener, requests, errors):
    try:
        with listener.accept()[0] as conn:
            conn.settimeout(10)
            assert receive(conn)[1] == 0xE0
            reply(conn, b"\x06\xd0" + bytes(5))
            for op in (0xF0, 4, 4, 4, 4):
                pdu = receive(conn)[3:]
                assert pdu[10] == op, "only connection negotiation and reads are permitted"
                header = b"\x32\x03\x00\x00" + pdu[4:6]
                if op == 0xF0:
                    payload = b"\xf0\x00\x00\x01\x00\x01\x01\xe0"
                    response = header + struct.pack(">HHH", 8, 0, 0) + payload
                else:
                    length, db = struct.unpack_from(">HH", pdu, 16)
                    area = pdu[20]
                    offset = int.from_bytes(pdu[21:24], "big") // 8
                    requests.append((area, db, offset, length))
                    assert length <= 2
                    data = bytes([255, 4, 0, length * 8]) + b"\x12\x37"[:length]
                    response = header + struct.pack(">HHH", 2, len(data), 0) + b"\x04\x01" + data
                reply(conn, b"\x02\xf0\x80" + response)
    except Exception as e:
        errors.append(e)


def fixture(root, version):
    proj = root / ("Demo.ap" + version[1:])
    proj.touch()
    cfg = root / "mcp-config.json"
    cfg.write_text(json.dumps(dict(tiaPortalVersion=version, projectPath=str(proj),
                                   plcName="PLC", sourceDirectory=str(root / "export"),
                                   connectionMode="AttachOnly", allowProjectUpgrade=False)))
    folder = root / ".tia-source-index" / proj.name
    (folder / "source").mkdir(parents=True)
    (folder / "content").mkdir()
    body = ('<SW.Blocks.FB ID="0"><AttributeList><Name>Unit</Name><ProgrammingLanguage>LAD</ProgrammingLanguage>'
            '</AttributeList><ObjectList><SW.Blocks.CompileUnit ID="1"><AttributeList><NetworkSource>'
            '<FlgNet><Parts><Part Name="Coil" UId="2"></Part></Parts><Wires><Wire UId="3"><Powerrail></Powerrail>'
            '<NameCon UId="2" Name="in"></NameCon></Wire></Wires></FlgNet></NetworkSource></AttributeList>'
            '</SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB>')
    digest = hashlib.sha256(body.encode()).hexdigest()
    (folder / "source" / (digest + ".xml")).write_text(
        '<Document><Engineering version="' + version + '"></Engineering>' + body + '</Document>')
    (folder / "content" / (digest + ".json")).write_text("{}")
    entry = dict(id="object1", kind="plc.block", owner="PLC", group="Group", unit_name="",
                 name="Unit", language="LAD", state="ready", content_hash=digest,
                 indexed_utc="2026-01-01T00:00:00Z")
    catalog = dict(schema=1, project_file=proj.name, portal_version=version, objects=[entry], warnings=[],
                   project_path_hash=hashlib.sha256(str(proj).upper().encode()).hexdigest())
    (folder / "catalog.json").write_text(json.dumps(catalog))
    return proj, cfg


def run(exe, cfg, version, project):
    requests, errors = [], []
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        listener.settimeout(10)
        listener.listen(1)
        worker = threading.Thread(target=fake_plc, args=(listener, requests, errors), daemon=True)
        worker.start()
        with subprocess.Popen([str(exe), "mcp", "--config", str(cfg)], stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, encoding="utf-8-sig", text=True) as proc:
            watchdog = threading.Timer(30, proc.kill)
            watchdog.start()
            try:
                def rpc(name, **args):
                    method = "tools/call" if name else "tools/list"
                    req = dict(jsonrpc="2.0", id=1, method=method, params=dict(name=name, arguments=args))
                    proc.stdin.write(json.dumps(req) + "\n")
                    proc.stdin.flush()
                    return json.loads(proc.stdout.readline())["result"]

                tools = rpc(None)["tools"]
                assert next(t for t in tools if t["name"] == "tia_online_diagnose")["annotations"]["readOnlyHint"]
                status = rpc("tia_online_connect", transport="s7tcp", target_mode="hardware",
                             ip="127.0.0.1", port=listener.getsockname()[1], rack=0, slot=1)
                assert not status.get("isError"), status
                info = status["structuredContent"]
                assert info["connected"] and not info["simulation_writes_enabled"]
                for invalid in (dict(slot=1.5), dict(rack=True), dict(timeout_ms=999), dict(port=65536),
                                dict(target_mode="other"), dict(transport="invalid"), dict(enable_simulation_writes=True)):
                    settings = dict(ip="127.0.0.1", port=listener.getsockname()[1], transport="s7tcp")
                    settings.update(invalid)
                    assert rpc("tia_online_connect", **settings)["isError"]
                    current = rpc("tia_online_status")["structuredContent"]
                    assert current["connected"] and current["session_id"] == info["session_id"]
                args = dict(session_id=info["session_id"], expected_target="127.0.0.1",
                            project_path=str(project), plc_name="PLC", group_path="Group",
                            block_names=["Unit"], names=["%IW44", "I45.1", "Q44.0", "MB44", "DB1.DBW44"])
                result = rpc("tia_online_diagnose", **args)
                assert not result.get("isError"), result
                data = result["structuredContent"]
                assert not data["source_verified_against_cpu"] and data["portal_version"] == version
                assert data["source"]["items"][0]["source_kind"] == "index_cache"
                vals = data["sample"]["values"]
                assert vals["%IW44"]["hex"] == "16#1237" and vals["I45.1"]["value"] is True
                assert vals["Q44.0"]["value"] is False and vals["MB44"]["value"] == 18
                disconnected = rpc("tia_online_disconnect")["structuredContent"]
                assert not disconnected["connected"] and disconnected["session_id"] is None
            finally:
                proc.stdin.close()
                proc.wait(timeout=5)
                watchdog.cancel()
        worker.join(5)
    assert not errors and not worker.is_alive(), errors
    assert requests == [(129, 0, 44, 2), (130, 0, 44, 1), (131, 0, 44, 1), (132, 1, 44, 2)]
    print("PASS:", version, "MCP tools/list, cache + loopback samples, no PLC or TIA connection")
    return tools


with tempfile.TemporaryDirectory(prefix="online-mcp-") as tmp:
    root = Path(tmp).resolve()
    v21 = root / "engines" / "v21"
    binary = v21 / "src" / "TiaPortalSourceBridge" / "bin" / "Release" / "net48"
    binary.mkdir(parents=True)
    main = root / "TiaPortalSourceBridge.exe"
    secondary = binary / main.name
    shutil.copy2(sys.argv[1], main)
    shutil.copy2(sys.argv[2], secondary)
    a, cfg_a = fixture(root, "V17")
    b, cfg_b = fixture(v21, "V21")
    catalog = run(secondary, cfg_b, "V21", b)
    (v21 / "tool-catalog.json").write_text(json.dumps(catalog))
    run(main, cfg_a, "V17", a)
    run(main, cfg_a, "V21", b)
