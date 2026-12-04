"""Inspect one synthetic model request on loopback. Exit 0 only on a tool-free image/schema request."""
import struct
import zlib
import argparse
import http.server
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading

ROOT = Path(__file__).resolve().parents[2]
POLICY = ROOT / "src/Wpf/Jindan.Wpf.Desktop/CodexPolicy.json"
DEVELOPMENT_POLICY = POLICY.with_name("CodexDevelopmentPolicy.json")
DEVELOPMENT_CATALOG = POLICY.with_name("CodexDevelopmentCatalog.json")
def png():
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 8, 8, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(bytes(8 * 25))) + chunk(b"IEND", b""))
observed = []


class Receiver(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        if not self.path.endswith("/responses"):
            self.send_error(404)
            return
        payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        def names(items, prefix=""):
            for tool in items:
                name = prefix + tool.get("name", tool["type"])
                if tool.get("tools"):
                    yield from names(tool["tools"], name + ".")
                else:
                    yield name
        tools = list(names(payload.get("tools", [])))
        images = sum(c.get("type") == "input_image" for m in payload.get("input", [])
                     for c in m.get("content", []) if isinstance(c, dict))
        schema = payload.get("text", {}).get("format", {}).get("type")
        for item in payload.get("input", []):
            if item.get("type") == "additional_tools":
                tools.extend(names(item["tools"]))
        observed.append((tools, images, schema))
        # The outbound request itself is the evidence. Never forward it to inference.
        self.send_error(400, "End of local tool inspection")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--expect-blocked", action="store_true", help="Regression check for the known blocked local build")
    parser.add_argument("--development-exe", type=Path, help="Check the opt-in Debug model and policy with this exact CLI")
    options = parser.parse_args()
    exe = str(options.development_exe.resolve()) if options.development_exe else shutil.which("codex.exe")
    if not exe:
        raise SystemExit("CLI missing")
    with tempfile.TemporaryDirectory() as temp, http.server.ThreadingHTTPServer(("127.0.0.1", 0), Receiver) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        root = Path(temp)
        home = root / "isolated"
        home.mkdir()
        env = {k: os.environ[k] for k in ("PATH", "SystemRoot", "WINDIR", "TEMP", "TMP") if k in os.environ}
        env.update(CODEX_HOME=str(home), USERPROFILE=temp, HOME=temp, LOCALAPPDATA=temp, APPDATA=temp,
                   HTTP_PROXY="http://127.0.0.1:1", HTTPS_PROXY="http://127.0.0.1:1", ALL_PROXY="http://127.0.0.1:1",
                   NO_PROXY="127.0.0.1,localhost", OTEL_SDK_DISABLED="true")
        version = subprocess.check_output([exe, "--version"], env=env, cwd=root, text=True).strip()
        (root / "schema.json").write_text('{"type":"object","properties":{},"additionalProperties":false}', encoding="utf8")
        for name in ("a.png", "b.png"):
            (root / name).write_bytes(png())
        url = f"http://127.0.0.1:{server.server_port}/v1"
        # Only provider/transport are substituted. Both use the same production feature switches.
        policy = json.loads(POLICY.read_text())
        if options.development_exe:
            catalog = root / "catalog.json"
            catalog.write_bytes(DEVELOPMENT_CATALOG.read_bytes())
            policy += json.loads(DEVELOPMENT_POLICY.read_text())
            policy += ["-c", "model_catalog_json=" + json.dumps(catalog.as_posix())]
        args = [exe, *policy, "-c", 'model_provider="fixture"',
                "-c", 'model_providers.fixture.name="fixture"', "-c", f'model_providers.fixture.base_url="{url}"',
                "-c", 'model_providers.fixture.wire_api="responses"', "-a", "never", "exec",
                "--ignore-user-config", "--ignore-rules", "--ephemeral", "--sandbox", "read-only",
                "--skip-git-repo-check", "--json", "--output-schema", "schema.json",
                "--image", "a.png", "--image", "b.png", "-"]
        result = subprocess.run(args, input=b"Classify these synthetic images.", cwd=root, env=env,
                                capture_output=True, timeout=65)
        server.shutdown()
        if not observed:
            print(version, "no inspectable request; unsupported. Exit", result.returncode)
            print(result.stderr.decode("utf-8", errors="replace").strip())
            return 2
        tools, images, schema = observed[0]
        print(version, "tools =", tools, "images =", images, "format =", schema)
        if options.development_exe:
            started = False
            for line in result.stdout.splitlines():
                event = json.loads(line)
                if event.get("type") == "turn.started":
                    started = True
                    break
                if event.get("type") in ("error", "turn.failed") or event.get("item", {}).get("type") == "error":
                    print("Unexpected diagnostic before turn.started")
                    return 1
            if not started:
                print("No turn.started event")
                return 1
        if options.expect_blocked:
            return 0 if (version == "codex-cli 0.171.0-alpha.13.2" and len(observed) == 1
                         and images == 2 and schema == "json_schema" and "functions.exec" in tools) else 1
        return 0 if observed == [([], 2, "json_schema")] else 1


if __name__ == "__main__":
    raise SystemExit(main())
