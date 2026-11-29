"""Measure repeated HTTP reads of 100 terminal records and a 256 KiB static asset."""
import argparse
from http.client import HTTPConnection
import json
from pathlib import Path
import socket
import statistics
import subprocess
import tempfile
import time

def run(exe, count):
    with tempfile.TemporaryDirectory(prefix='tia-cache-bench-') as tmp:
        base = Path(tmp)
        journal = base / 'logs' / 'execution'
        journal.mkdir(parents=True)
        (base/'logs'/'config.json.mcp-paused').touch()
        (base/'web').mkdir()
        (base/'web'/'sample.js').write_bytes(b'x'*262144)
        config = base/'config.json'
        config.write_text(json.dumps(dict(tiaPortalVersion='V17',projectPath=str(base/'fixture.ap17'),
            sourceDirectory=str(base/'src'),connectionMode='AttachOnly')),encoding='utf-8')
        for idx in range(100):
            item = dict(id='task-'+str(idx),source='dashboard',action='index',target='fixture',status='completed',
                        message='finished '+str(idx),started='2026-01-01T00:00:00Z',updated='2026-01-01T00:01:00Z')
            (journal/(item['id']+'.done')).write_text(json.dumps(item),encoding='utf-8')
        with socket.socket() as sock:
            sock.bind(('127.0.0.1',0))
            port = sock.getsockname()[1]
        web = subprocess.Popen([str(exe.resolve()),'web','--no-browser','--port',str(port),'--config',str(config)],
                               cwd=base,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        conn = HTTPConnection('127.0.0.1', port, timeout=8)
        try:
            for _ in range(100):
                try:
                    conn.request('GET','/api/build')
                    assert Path(json.loads(conn.getresponse().read())['stamp'].split('|')[0]).resolve()==exe.resolve()
                    break
                except OSError:
                    conn.close()
                    time.sleep(.1)
            else:
                raise RuntimeError('benchmark dashboard did not start')
            output = {}
            for path in ['/api/execution-log','/sample.js']:
                conn.request('GET',path)
                response = conn.getresponse()
                data = response.read()
                assert response.status == 200
                if path.startswith('/api/'):
                    assert len(json.loads(data)['tasks']) == 100
                else:
                    assert len(data) == 262144
                validator = response.getheader('ETag')
                durations, total, unchanged = [], 0, 0
                for _ in range(count):
                    start = time.perf_counter()
                    conn.request('GET',path,headers={'If-None-Match':validator} if validator else {})
                    response = conn.getresponse()
                    size = len(response.read())
                    durations.append((time.perf_counter()-start)*1000)
                    assert (response.status,size) == ((304,0) if validator else (200,len(data)))
                    unchanged += response.status==304
                    total += size
                output[path] = dict(requests=count,bytes=total,not_modified=unchanged,
                                    median_ms=round(statistics.median(durations),3))
            print(json.dumps(output))
        finally:
            conn.close()
            if web.poll() is None:
                try:
                    conn.request('POST','/api/shutdown',body=b'')
                    conn.getresponse().read()
                    web.wait(timeout=10)
                finally:
                    if web.poll() is None:
                        web.terminate()
                        web.wait(timeout=5)
            conn.close()

if __name__ == '__main__':
    ap = argparse.ArgumentParser()
    ap.add_argument('executable',type=Path)
    ap.add_argument('--samples',type=int,default=30)
    args = ap.parse_args()
    run(args.executable,args.samples)
