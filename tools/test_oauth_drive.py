"""Loopback-only Drive fixture shared by publisher and installed-app regressions."""
import base64
import tempfile
import urllib.request
import webbrowser
import email
import email.policy
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import re
import threading
import urllib.parse as url
from unittest.mock import patch
import release_drive as api


class FakeDrive:
    def __init__(self, disk):
        self.disk = disk
        self.config = dict(authMode="oauth", clientId="fixture-client", clientSecret="fixture-secret", refreshToken="fixture-refresh")
        self.objects = {}
        self.uploads = {}
        self.failure = None
        self.refreshes = 0
        self.requests = []
        drive = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def handle_request(self):
                path = url.urlsplit(self.path)
                query = url.parse_qs(path.query)
                body = self.rfile.read(int(self.headers.get("Content-Length", 0)))
                status, result, headers = drive.response(self.command, path.path, query, self.headers, body)
                data = result if isinstance(result, bytes) else json.dumps(result).encode()
                self.send_response(status)
                for k, v in headers.items():
                    self.send_header(k, v)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            do_POST = do_GET = do_PATCH = do_PUT = handle_request

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.port = self.server.server_port
        self.origin = f"http://127.0.0.1:{self.port}"
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()

    def publisher(self):
        return api.Drive(self.config, self.origin+"/token", self.origin+"/drive/v3/files", self.origin+"/upload/drive/v3/files")

    def close(self):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join()

    def store(self, metadata, data=None, target=None):
        ident = target or "id" + str(len(self.objects)+1)
        obj = self.objects.setdefault(ident, {"id": ident})
        obj.update(metadata)
        if data is not None:
            obj["size"] = str(len(data))
            obj["sha256Checksum"] = hashlib.sha256(data).hexdigest()
            obj["data"] = data
        return {k: v for k, v in obj.items() if k != "data"}

    def response(self, method, path, query, headers, body):
        self.requests.append((method,path))
        if path == "/token":
            fields = url.parse_qs(body.decode())
            if self.failure == "refresh" or fields != dict(grant_type=["refresh_token"], scope=[api.SCOPE],
                    client_id=["fixture-client"], client_secret=["fixture-secret"], refresh_token=["fixture-refresh"]):
                return 400, {}, {}
            self.refreshes += 1
            return 200, dict(access_token="synthetic-access", expires_in=3600, scope=api.SCOPE), {}
        if self.failure == "denied" or headers.get("Authorization") != "Bearer synthetic-access":
            return 403, {}, {}
        files = "/drive/v3/files"
        if path == files and method == "GET":
            q = query["q"][0]
            found = list(self.objects.values())
            parent = re.search(r"'([^']+)' in parents", q)
            if parent:
                found = [f for f in found if parent[1] in f.get("parents", [])]
            for key, val in re.findall(r"(name|mimeType)='([^']*)'", q):
                found = [f for f in found if f.get(key) == val]
            props = re.search(r"key='([^']+)' and value='([^']+)'", q)
            if props:
                found = [f for f in found if f.get("appProperties", {}).get(props[1]) == props[2]]
            return 200, {"files": [{k:f[k] for k in ("id","size","sha256Checksum") if k in f} for f in found]}, {}
        if path.startswith(files+"/") and method == "GET":
            obj = self.objects.get(path.split("/")[-1])
            if not obj:
                return 404, {}, {}
            if "alt" in query:
                return 200, obj["data"], {}
            return 200, {k:v for k,v in obj.items() if k!="data"}, {}
        if path == files and method == "POST":
            return 200, self.store(json.loads(body)), {}
        if path.startswith("/upload/drive/v3/files") and query.get("uploadType") == ["resumable"]:
            target = path.split("/")[-1] if method == "PATCH" else None
            session = "/session/" + str(len(self.uploads)+1)
            self.uploads[session] = (json.loads(body), target)
            return 200, {}, {"Location":self.origin+session}
        if method == "PUT" and path in self.uploads:
            meta, target = self.uploads.pop(path)
            return 200, self.store(meta, body, target), {}
        if query.get("uploadType") == ["multipart"]:
            mime = email.message_from_bytes(b"Content-Type: "+headers["Content-Type"].encode()+b"\r\n\r\n"+body, policy=email.policy.default)
            parts = list(mime.iter_parts())
            meta = json.loads(parts[0].get_payload(decode=True))
            data = parts[1].get_payload(decode=True)
            if hashlib.sha256(data).hexdigest() != meta["appProperties"]["segmentSha256"]:
                return 400, {}, {}
            # Mirror the server-side path into a disposable collector input.
            folder = self.objects[meta["parents"][0]]
            year = self.objects[folder["parents"][0]]
            if year["parents"] != [self.config["diagnosticFolderId"]]:
                return 403, {}, {}
            out = self.disk/"진단앱로그"/year["name"]/folder["name"]
            out.mkdir(parents=True, exist_ok=True)
            (out/meta["name"]).write_bytes(data)
            return 200, self.store(meta, data), {}
        return 404, {}, {}

    def setup(self, work):
        # Exercise setup's config writer through a synthetic desktop-client file.
        client = work/"fixture-client.json"
        client.write_text(json.dumps({"installed":{"client_id":"fixture-client","client_secret":"fixture-secret"}}))
        config = work/"diagnostic-drive.json"
        original = api.Drive
        def local(c):
            return original(c,self.origin+"/token",self.origin+"/drive/v3/files",self.origin+"/upload/drive/v3/files")
        grant = {}
        def browser(location):
            query = url.parse_qs(url.urlsplit(location).query)
            assert query["scope"] == [api.SCOPE] and query["access_type"] == ["offline"]
            assert query["code_challenge_method"] == ["S256"]
            grant.update(query)
            callback = query["redirect_uri"][0] + "?" + url.urlencode(dict(code="fixture-code",state=query["state"][0]))
            def consent():
                rejected = query["redirect_uri"][0] + "?state=unrelated&code=ignored"
                try:
                    urllib.request.urlopen(rejected, timeout=10)
                except urllib.error.HTTPError as error:
                    assert error.code == 400
                else:
                    raise AssertionError("Incorrect OAuth state was accepted")
                with urllib.request.urlopen(callback,timeout=10) as reply:
                    assert reply.status == 200
            threading.Thread(target=consent,daemon=True).start()
            return True
        exchange = api.token_request
        def tokens(fields, endpoint=api.TOKEN):
            if fields["grant_type"] != "authorization_code":
                return exchange(fields, endpoint)
            assert fields["code"] == "fixture-code" and fields["redirect_uri"] == grant["redirect_uri"][0]
            challenge=base64.urlsafe_b64encode(hashlib.sha256(fields["code_verifier"].encode()).digest()).rstrip(b"=").decode()
            assert grant["code_challenge"] == [challenge]
            return {"refresh_token":"fixture-refresh", "scope":api.SCOPE}
        with patch.object(webbrowser,"open",side_effect=browser), patch.object(api,"token_request",side_effect=tokens), patch.object(api,"Drive",side_effect=local):
            api.setup(client,config)
        self.config = api.load(config)
        # A user moves both folders in Drive's UI. A separate app instance can read by ID.
        for field in api.ROOTS:
            self.objects[self.config[field]]["parents"] = ["web-created-Work_Jindan"]
        before = len(self.requests)
        self.publisher().check()
        assert all(method == "GET" or path == "/token" for method,path in self.requests[before:])
        assert self.publisher().lookup("name='Work_Jindan'") is None
        self.publisher().roots()
        assert len(self.objects)==2
        return config

    def file(self, name):
        return next(f for f in self.objects.values() if f.get("name")==name and f.get("parents")==[self.config["updateFolderId"]])


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        service = FakeDrive(root/"remote")
        try:
            config = service.setup(root)
            assert set(api.load(config)) == {"authMode", "clientId", "clientSecret", "refreshToken", *api.ROOTS}
            with patch.object(api,"request",return_value=({},json.dumps({"scope":api.SCOPE+" extra"}).encode())):
                try:
                    api.token_request({})
                except ValueError:
                    pass
                else:
                    raise AssertionError("Broader scope was accepted")
            print("PASS PKCE, state, drive.file-only offline consent, app-created folders, moved folder ID lookup and read-only check")
        finally:
            service.close()
