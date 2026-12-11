"""End-to-end replay-only smoke test. All input is synthetic; no game client required."""
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "bin" / "Release" / "net10.0" / "InterceptorTGUI.dll"
FIXTURE = ROOT / "fixtures" / "replay-gps.json"

def run():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    read, ingest = secrets.token_hex(32), secrets.token_hex(32)
    env = os.environ.copy()
    env.update(Interceptor__Port=str(port), Interceptor__ReadKey=read,
               Interceptor__IngestKey=ingest, Interceptor__AdminKey="",
               Interceptor__ManagedSettings="false", Interceptor__Cache__Enabled="false")
    base = f"http://127.0.0.1:{port}"
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    def request(path, key=read, data=None):
        headers = {} if key is None else {"Authorization": "Bearer " + key}
        if data is not None:
            headers["Content-Type"] = "application/json"
        return opener.open(urllib.request.Request(base + path, headers=headers, data=data), timeout=5)

    def get(path):
        with request(path) as response:
            return json.load(response)

    def expect_status(path, status, key=None, data=None):
        try:
            with request(path, key, data) as response:
                actual = response.status
        except urllib.error.HTTPError as error:
            actual = error.code
        assert actual == status, (path, actual, status)

    with tempfile.TemporaryFile(mode="w+b") as log:
        process = subprocess.Popen(["dotnet", str(DLL), "--replay", str(FIXTURE), "100"],
                                   cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 30
            while True:
                assert process.poll() is None, "Replay host exited during startup"
                try:
                    health = get("/api/v1/health")
                    break
                except (OSError, urllib.error.URLError):
                    if time.monotonic() >= deadline:
                        raise AssertionError("Replay host did not start")
                    time.sleep(0.1)
            assert health["mode"] == "replay"
            expect_status("/api/v1/health", 401)
            expect_status("/api/v1/ingest", 403, ingest, b"{}")
            expect_status("/api/v1/capture", 403, ingest, b"{}")
            assert get("/api/v1/source-health")["discoveryStatus"] == "disabled"
            with request("/", None) as response:
                assert b"REPLAY MODE" in response.read()
            deadline = time.monotonic() + 10
            while True:
                status = get("/api/v1/replay-status")
                if status["state"] == "completed":
                    break
                assert status["state"] != "failed", status
                assert time.monotonic() < deadline, "Replay did not complete"
                time.sleep(0.1)
            assert status["applied"] == status["total"] == 2, status
            records = get("/api/v1/datasets/navigation/gps")
            assert len(records) == 1, records
            record = records[0]
            assert record["identity"]["sourceId"] == "session-replay"
            assert record["identity"]["streamId"] == "w1"
            assert record["generation"] == 1
            assert record["value"]["position"] == {"x": 2, "y": 2, "z": 1}
            with request("/api/v1/datasets/navigation/gps/feed") as response:
                assert response.headers["Content-Type"].startswith("text/event-stream")
                frames = []
                while len(frames) < 3:
                    line = response.readline()
                    assert line, "SSE ended before baseline"
                    if line.startswith(b"data: "):
                        frames.append(json.loads(line[6:]))
                assert [frame["kind"] for frame in frames] == ["reset", "snapshot", "ready"]
                assert frames[1]["dataset"]["value"]["position"]["x"] == 2
            print("PASS replay-only host: isolation, auth, progress, normalized REST and SSE baseline")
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
