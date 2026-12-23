"""Check NuGet credential handling against a synthetic loopback feed."""
import base64
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
from zipfile import ZipFile

MARKER = "local-feed-test-value"
EXPECTED = "Basic " + base64.b64encode(f"sample:{MARKER}".encode()).decode()


def package():
    content = io.BytesIO()
    with ZipFile(content, "w") as archive:
        archive.writestr("Orders.nuspec", """
<package><metadata>
  <id>Orders</id><version>1.0.0</version><authors>Test</authors>
  <description>Sample</description><license type="expression">MIT</license>
</metadata></package>""")
        archive.writestr("tools/Orders.dll", "order-library")
    return content.getvalue()


class Feed(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_GET(self):
        if self.headers.get("Authorization") != EXPECTED:
            self.send_response(401)
            self.send_header("WWW-Authenticate", 'Basic realm="Test"')
            self.end_headers()
            return
        data = self.server.files.get(self.path)
        if data is None:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Type", "application/json" if self.path.endswith(".json") else "application/octet-stream")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)


def check(tool, root, endpoint, mode):
    credentials = ""
    environment = dict(os.environ, NUGET_HTTP_CACHE_PATH=str(root / mode))
    if mode == "config":
        credentials = f"""<packageSourceCredentials><TestOrders>
  <add key="Username" value="sample"/><add key="ClearTextPassword" value="{MARKER}"/>
</TestOrders></packageSourceCredentials>"""
    else:
        suffix = "-wrong" if mode == "invalid" else ""
        environment["NuGetPackageSourceCredentials_TestOrders"] = f"Username=sample;Password={MARKER}{suffix}"
    config = root / "test.config"
    config.write_text(f"""<configuration>
  <packageSources><clear/>
    <add key="TestOrders" value="{endpoint}/index.json" allowInsecureConnections="true"/>
  </packageSources>{credentials}
</configuration>""", encoding="utf-8")
    result = subprocess.run([tool, "sbom", root, "--configfile", config], env=environment,
                            capture_output=True, timeout=90)
    if MARKER.encode() in result.stdout + result.stderr:
        raise ValueError("Unexpected credential in tool output.")
    if mode == "invalid":
        if result.returncode != 2 or result.stdout:
            raise ValueError("Unsuccessful authentication should fail without a partial inventory.")
    elif result.returncode != 0 or b"pkg:nuget/Orders@1.0.0" not in result.stdout:
        raise ValueError(f"Failed to restore with {mode} credentials.")
    print(f"Checked feed authentication ({mode})")


def main():
    with tempfile.TemporaryDirectory() as work, ThreadingHTTPServer(("127.0.0.1", 0), Feed) as server:
        root = Path(work)
        endpoint = f"http://127.0.0.1:{server.server_port}"
        server.files = {
            "/index.json": json.dumps({"version": "3.0.0", "resources": [
                {"@id": endpoint + "/flat/", "@type": "PackageBaseAddress/3.0.0"}
            ]}).encode(),
            "/flat/orders/index.json": b'{"versions":["1.0.0"]}',
            "/flat/orders/1.0.0/orders.1.0.0.nupkg": package()
        }
        (root / "project.json").write_text(json.dumps({
            "name": "Sample", "dependencies": {"Orders": "[1.0.0]"},
            "targetFramework": "Portable", "dotNetVersion": "net10.0"
        }), encoding="utf-8")
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            for mode in ("config", "environment", "invalid"):
                check(sys.argv[1], root, endpoint, mode)
            # An inherited MSBuild feed must never satisfy --offline.
            empty = root / "empty"
            empty.mkdir()
            (root / "Orders.1.0.0.nupkg").write_bytes(package())
            for variable in ("RestoreSources", "restoreadditionalprojectsources"):
                result = subprocess.run([sys.argv[1], "sbom", root, "--offline", empty], capture_output=True,
                                        env={**os.environ, variable: str(root)}, timeout=90)
                if result.returncode != 2 or result.stdout:
                    raise ValueError(f"{variable} overrode the selected offline feed")
        finally:
            server.shutdown()


if __name__ == "__main__":
    main()
