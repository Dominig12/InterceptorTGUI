"""Bounded local HTTP integration workload, with the cache source disabled."""
from concurrent.futures import ThreadPoolExecutor
import http.client
import json
import math
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "bin" / "Release" / "net10.0" / "InterceptorTGUI.dll"
STREAMS, UPDATES = 8, 250

def run():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    reader, writer = secrets.token_hex(32), secrets.token_hex(32)
    env = os.environ.copy()
    env.update(Interceptor__Port=str(port), Interceptor__ReadKey=reader,
               Interceptor__IngestKey=writer, Interceptor__AdminKey="",
               Interceptor__ManagedSettings="false", Interceptor__Cache__Enabled="false",
               Interceptor__AllowedInterfaces__0="Gps")
    def connection():
        return http.client.HTTPConnection("127.0.0.1", port, timeout=10)
    def call(conn, method, path, key, payload=None):
        headers = {"Authorization": "Bearer " + key} if key else {}
        body = None
        if payload is not None:
            body = json.dumps(payload).encode()
            headers["Content-Type"] = "application/json"
        conn.request(method, path, body=body, headers=headers)
        with conn.getresponse() as response:
            status = response.status
            raw = response.read()
        return status, json.loads(raw) if raw else None

    def event(index, seq, kind, payload):
        return {"sourceId": "synthetic-http", "sessionId": "test", "streamId": f"w{index}",
                "sequence": seq, "eventType": kind, "payload": payload}
    def send(conn, item):
        status, result = call(conn, "POST", "/api/v1/ingest", writer, item)
        assert status == 200 and result["outcome"] == "accepted", (status, result)
    def get(conn, path):
        status, result = call(conn, "GET", path, reader)
        assert status == 200, (path, status)
        return result

    with tempfile.TemporaryFile(mode="w+b") as log:
        process = subprocess.Popen(["dotnet", str(DLL)], cwd=ROOT, env=env,
                                   stdout=log, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 30
            while True:
                assert process.poll() is None, "Host exited before readiness"
                conn = connection()
                try:
                    health = get(conn, "/api/v1/health")
                    assert health["mode"] == "live"
                    break
                except (OSError, http.client.HTTPException):
                    assert time.monotonic() < deadline, "Host readiness timeout"
                    time.sleep(.1)
                finally:
                    conn.close()
            conn = connection()
            try:
                assert get(conn, "/api/v1/source-health")["discoveryStatus"] == "disabled"
                assert call(conn, "GET", "/api/v1/interfaces", None)[0] == 401
                assert call(conn, "POST", "/api/v1/ingest", reader, {})[0] == 401
                assert call(conn, "GET", "/api/v1/actions/targets", reader)[0] == 404
                spoof = event(0, 1, "reset", {})
                spoof["sourceId"] = "dreamseeker-cache"
                assert call(conn, "POST", "/api/v1/ingest", writer, spoof)[0] == 403
                for index in range(STREAMS):
                    send(conn, event(index, 1, "reset", {
                        "config": {"interface": "Gps", "window": {"key": f"demo-{index}"}},
                        "data": {"tag": f"TEST-{index}", "currentCoords": "0, 1, 1", "power": 1}
                    }))
            finally:
                conn.close()

            def worker(index):
                c = connection()
                samples = []
                try:
                    for n in range(1, UPDATES + 1):
                        start = time.perf_counter()
                        send(c, event(index, n + 1, "update",
                                      {"data": {"currentCoords": f"{n}, 1, 1"}}))
                        samples.append((time.perf_counter() - start) * 1000)
                    return samples
                finally:
                    c.close()

            started = time.perf_counter()
            with ThreadPoolExecutor(max_workers=STREAMS) as pool:
                timings = sorted(t for group in pool.map(worker, range(STREAMS)) for t in group)
            elapsed = time.perf_counter() - started
            conn = connection()
            try:
                records = get(conn, "/api/v1/datasets/navigation/gps")
                assert len(records) == STREAMS
                assert all(r["value"]["position"]["x"] == UPDATES for r in records)
                assert {r["identity"]["streamId"] for r in records} == {f"w{i}" for i in range(STREAMS)}
                # Verify a real live dataset subscription across its baseline boundary.
                feed = connection()
                try:
                    feed.request("GET", "/api/v1/datasets/navigation/gps/feed",
                                 headers={"Authorization": "Bearer " + reader})
                    with feed.getresponse() as response:
                        assert response.status == 200
                        def next_frame():
                            while True:
                                line = response.readline()
                                assert line, "Unexpected end of SSE feed"
                                if line.startswith(b"data: "):
                                    return json.loads(line[6:])
                        assert next_frame()["kind"] == "reset"
                        for _ in range(STREAMS):
                            assert next_frame()["kind"] == "snapshot"
                        assert next_frame()["kind"] == "ready"
                        send(conn, event(0, UPDATES + 2, "close", {}))
                        removal = next_frame()
                        assert removal["kind"] == "remove" and removal["identity"]["streamId"] == "w0"
                finally:
                    feed.close()
                assert len(get(conn, "/api/v1/datasets/navigation/gps")) == STREAMS - 1
                diagnostics = get(conn, "/api/v1/diagnostics")["ingestion"]
                assert diagnostics["faulted"] == diagnostics["busy"] == 0
                expected = STREAMS * (UPDATES + 1) + 1
                assert diagnostics["outcomes"]["accepted"] == expected, diagnostics
            finally:
                conn.close()
            def percentile(p):
                return timings[math.ceil(len(timings) * p) - 1]
            print(json.dumps({"workload": "synthetic loopback HTTP", "streams": STREAMS,
                              "updates": len(timings), "seconds": elapsed,
                              "updatesPerSecond": len(timings) / elapsed,
                              "p50Ms": percentile(.5), "p95Ms": percentile(.95),
                              "p99Ms": percentile(.99), "faulted": 0}, indent=2))
        except Exception:
            log.seek(0)
            print(log.read().decode("utf-8", errors="replace"))
            raise
        finally:
            process.terminate()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()

if __name__ == "__main__":
    run()
