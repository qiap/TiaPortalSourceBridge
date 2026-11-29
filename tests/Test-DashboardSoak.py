"""Offline Windows dashboard soak. Uses a new port and throwaway configuration, no Openness calls."""
import argparse
import concurrent.futures
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import socket
import statistics
import subprocess
import tempfile
import time
import urllib.request

class Memory(ctypes.Structure):
    _fields_ = [('cb',wintypes.DWORD),('faults',wintypes.DWORD)] + [(n,ctypes.c_size_t) for n in
        ('peak_ws','ws','peak_page','page','peak_nonpaged','nonpaged','pagefile','peak_pagefile','private')]

def sample(process):
    memory = Memory()
    memory.cb = ctypes.sizeof(memory)
    handle = wintypes.HANDLE(int(process._handle))
    handles = wintypes.DWORD()
    if not ctypes.windll.psapi.GetProcessMemoryInfo(handle,ctypes.byref(memory),memory.cb) or not ctypes.windll.kernel32.GetProcessHandleCount(handle,ctypes.byref(handles)):
        raise ctypes.WinError()
    return [round(memory.private/1048576,1),handles.value]

def main():
    args=argparse.ArgumentParser()
    args.add_argument('executable',type=Path)
    args.add_argument('--seconds',type=int,default=30)
    args=args.parse_args()
    exe=args.executable.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix='TIA-stability-') as temp:
        root=Path(temp)
        config=root/'config.json'
        for file in (config,root/'mcp-config.json'):
            file.write_text(json.dumps(dict(tiaPortalVersion='V17',projectPath=str(root/'fixture.ap17'),connectionMode='AttachOnly',sourceDirectory=str(root/'src'))),encoding='utf-8')
        (root/'last-compile.log').write_bytes(('检查完成\r\n'*60000).encode())
        with socket.socket() as s:
            s.bind(('127.0.0.1',0))
            port=s.getsockname()[1]
        def request(path,post=False):
            req=urllib.request.Request('http://127.0.0.1:%d/api/%s'%(port,path),data=b'' if post else None)
            with urllib.request.urlopen(req,timeout=10) as response:
                return json.load(response)
        with (root/'web-output.txt').open('wb') as log,subprocess.Popen([str(exe),'web','--no-browser','--port',str(port),'--config',str(config)],cwd=root,stdout=log,stderr=log,creationflags=subprocess.CREATE_NO_WINDOW) as process:
            ready=False
            try:
                for _ in range(100):
                    if process.poll() is not None:raise RuntimeError((root/'web-output.txt').read_bytes()[-1500:])
                    try:
                        identity=request('build')
                        ready=Path(identity['stamp'].split('|')[0]).resolve()==exe
                        if ready:break
                    except OSError:pass
                    time.sleep(.1)
                assert ready,'isolated dashboard did not start'
                other = root/'other-config.json'
                other.write_bytes(config.read_bytes())
                mismatch = subprocess.run([str(exe),'web','--no-browser','--port',str(port),'--config',str(other)],
                    cwd=root,capture_output=True,timeout=15,creationflags=subprocess.CREATE_NO_WINDOW)
                assert mismatch.returncode == 1 and request('build') == identity, 'conflicting launcher changed the active dashboard'
                start=time.monotonic();measurements=[];latencies=[];count=0
                def run(i):
                    t=time.monotonic()
                    if i%2:
                        assert request('logs')['compile_log'].count('检查完成')==100
                    else:assert request('build')['stamp']==identity['stamp']
                    return 1000*(time.monotonic()-t)
                with concurrent.futures.ThreadPoolExecutor(max_workers=8) as workers:
                    while time.monotonic()-start < args.seconds:
                        latencies.extend(workers.map(run,range(8)));count+=8
                        if not measurements or time.monotonic()-start>=5*len(measurements):measurements.append(sample(process))
                        time.sleep(.2)
                print(json.dumps(dict(seconds=round(time.monotonic()-start,1),requests=count,readers=8,median_ms=round(statistics.median(latencies),2),
                        p95_ms=round(sorted(latencies)[int(.95*(len(latencies)-1))],2),private_MiB_and_handles_every_5s=measurements)),flush=True)
            finally:
                if ready:
                    assert request('shutdown',True)['success'] is True
                    process.wait(12)
                elif process.poll() is None:
                    process.terminate();process.wait(5)
        # An MCP host created by this test must release its owned PID record before the fixture is removed.
        for _ in range(120):
            if not (root/'logs/mcp-host.pid').exists():
                # On Windows a child can still hold the redirected log handle after releasing its PID file.
                try:
                    (root/'web-output.txt').unlink()
                    break
                except PermissionError:
                    pass
            time.sleep(.1)
        else:
            raise AssertionError('test-owned service failed to release its PID or output handle')

if __name__=='__main__':main()
