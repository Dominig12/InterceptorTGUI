"""End-to-end replay-only smoke test. All input is synthetic; no game client required."""
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "bin" / "Release" / "net10.0" / "InterceptorTGUI.dll"
RESEARCH = "--research" in sys.argv
FIXTURE = ROOT / "fixtures" / ("replay-research.json" if RESEARCH else "replay-gps.json")
PUBLISHED = os.environ.get("INTERCEPTOR_TEST_EXE")

def validate_schema_refs(document):
    """Check all local JSON pointers after embedding generated DTO schemas."""
    def walk(node):
        if isinstance(node, dict):
            if "$ref" in node:
                reference = node["$ref"]
                assert reference.startswith("#/"), reference
                target = document
                for segment in reference[2:].split("/"):
                    part = segment.replace("~1", "/").replace("~0", "~")
                    target = target[int(part)] if isinstance(target, list) else target[part]
                assert isinstance(target, (dict, bool)), reference
            for value in node.values():
                walk(value)
        elif isinstance(node, list):
            for value in node:
                walk(value)
    walk(document)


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
        command = [str(Path(PUBLISHED).resolve())] if PUBLISHED else ["dotnet", str(DLL)]
        working_directory = Path(command[0]).parent if PUBLISHED else ROOT
        process = subprocess.Popen(command + ["--replay", str(FIXTURE), "100"],
                                   cwd=working_directory, env=env, stdout=log, stderr=subprocess.STDOUT)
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
            if expected_version := os.environ.get("INTERCEPTOR_EXPECT_VERSION"):
                assert health["version"] == expected_version, health
            modules = get("/api/v1/module-catalog")
            assert {m["id"] for m in modules} == {"navigation", "personnel", "engineering", "atmospherics", "research", "games", "chemistry"}
            definitions = get("/api/v1/datasets")
            registered = {(d["module"], d["name"], d["schemaVersion"], d["model"])
                          for module in modules for d in module["datasets"]}
            assert registered == {(d["module"], d["name"], d["schemaVersion"], d["model"])
                                  for d in definitions}
            assert len(registered) == 13
            expect_status("/api/v1/module-catalog", 401)
            expect_status("/api/v1/openapi.json", 401)
            document = get("/api/v1/openapi.json")
            assert document["openapi"] == "3.1.0"
            validate_schema_refs(document)
            schemas = document["components"]["schemas"]
            for module, name, version, model in registered:
                assert model in schemas
                props = schemas[model + "Record"]["properties"]
                assert props["module"]["const"] == module
                assert props["name"]["const"] == name
                assert props["schemaVersion"]["const"] == version
            print("PASS module registry and generated OpenAPI references")
            expect_status("/api/v1/health", 401)
            expect_status("/api/v1/ingest", 403, ingest, b"{}")
            expect_status("/api/v1/capture", 403, ingest, b"{}")
            expect_status("/api/v1/actions/targets", 403)
            expect_status("/api/v1/admin/profile?actions=false&replace=false", 404, read, b"")
            expect_status("/api/v1/capture/actions/poll", 403, ingest, b"{}")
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
            if RESEARCH:
                assert status["applied"] == status["total"] == 4, status
                tech = get("/api/v1/datasets/research/techweb")
                assert len(tech) == 1
                value = tech[0]["value"]
                assert value["organization"] == "Demo Research"
                assert value["locked"] is False
                assert {p["type"]: p["points"] for p in value["points"]} == {"General Research": 1040, "Nanite Research": 0}
                assert value["nodes"][0]["id"] == "demo_research"
                assert value["nodes"][0]["canAffordCost"] is True
                servers = get("/api/v1/datasets/research/servers")
                assert len(servers) == 1
                assert servers[0]["value"]["servers"][0]["temperatureCelsius"] == 22
                assert servers[0]["value"]["totalIncomePointsPerTick"] == 12.5
                experimentor = get("/api/v1/datasets/research/experimentor")
                assert len(experimentor) == 1
                assert experimentor[0]["value"]["loadedItem"] == "Demo specimen"
                assert experimentor[0]["value"]["boosts"][0]["points"] == 100
                with request("/api/v1/datasets/research/techweb/feed") as response:
                    frames = []
                    while len(frames) < 3:
                        line = response.readline()
                        assert line, "SSE ended before baseline"
                        if line.startswith(b"data: "):
                            frames.append(json.loads(line[6:]))
                    assert [frame["kind"] for frame in frames] == ["reset", "snapshot", "ready"]
                    assert frames[1]["dataset"]["value"] == value
                print("PASS research replay: Techweb, RDServerControl and Experimentor REST/SSE")
            else:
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
