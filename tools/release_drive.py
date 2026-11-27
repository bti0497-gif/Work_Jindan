"""Publisher-side My Drive operations for the diagnostic desktop client."""
import base64
import hashlib
import http.server
import json
import os
import tempfile
from pathlib import Path
import secrets
import time
import urllib.error
import urllib.parse as url
import urllib.request as transport
import webbrowser

SCOPE = "https://www.googleapis.com/auth/drive.file"
TOKEN = "https://oauth2.googleapis.com/token"
FILES = "https://www.googleapis.com/drive/v3/files"
UPLOAD = "https://www.googleapis.com/upload/drive/v3/files"
FOLDER = "application/vnd.google-apps.folder"
ROOTS = {"diagnosticFolderId": "진단앱로그", "updateFolderId": "진단앱업데이트"}


class NoRedirect(transport.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def request(endpoint, method="GET", body=None, headers=None):
    req = transport.Request(endpoint, data=body, headers=headers or {}, method=method)
    try:
        with transport.build_opener(NoRedirect()).open(req, timeout=120) as response:
            return response.headers, response.read()
    except urllib.error.HTTPError as error:
        raise RuntimeError(f"Google request rejected (HTTP {error.code})") from None
    except urllib.error.URLError:
        raise RuntimeError("Cannot reach Google") from None


def token_request(fields, endpoint=TOKEN):
    _, body = request(endpoint, "POST", url.urlencode(fields).encode(),
                      {"Content-Type": "application/x-www-form-urlencoded"})
    token = json.loads(body)
    if token.get("scope", SCOPE).split() != [SCOPE]:
        raise ValueError("Unexpected OAuth scope; revoke the grant and authorize drive.file only")
    return token


def authorize(client):
    verifier = secrets.token_urlsafe(64)
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    state = secrets.token_urlsafe(32)
    reply = {}

    class Callback(http.server.BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            parsed = url.urlsplit(self.path)
            query = url.parse_qs(parsed.query)
            if parsed.path != "/callback" or not secrets.compare_digest(query.get("state", [""])[0], state):
                self.send_error(400)
                return
            reply["code"] = query.get("code", [""])[0]
            self.send_response(200)
            self.end_headers()
            self.wfile.write(b"Return to the deployment tool.")

    with http.server.HTTPServer(("127.0.0.1", 0), Callback) as server:
        server.timeout = 1
        redirect = f"http://127.0.0.1:{server.server_port}/callback"
        query = dict(client_id=client["client_id"], redirect_uri=redirect, response_type="code",
                     scope=SCOPE, state=state, access_type="offline", prompt="consent",
                     code_challenge=challenge, code_challenge_method="S256")
        if not webbrowser.open("https://accounts.google.com/o/oauth2/v2/auth?" + url.urlencode(query)):
            raise RuntimeError("Could not open the consent browser")
        deadline = time.monotonic() + 300
        while not reply and time.monotonic() < deadline:
            server.handle_request()
    if not reply.get("code"):
        raise ValueError("Consent cancelled or timed out")
    return token_request(dict(grant_type="authorization_code", code=reply["code"], code_verifier=verifier,
                              redirect_uri=redirect, client_id=client["client_id"], client_secret=client["client_secret"]))


class Drive:
    def __init__(self, config, token_url=TOKEN, files=FILES, upload=UPLOAD):
        self.settings = config
        self.token_url, self.files, self.upload = token_url, files, upload
        self.expires = 0

    def call(self, endpoint, method="GET", body=None, headers=None):
        if time.monotonic() >= self.expires:
            c = self.settings
            token = token_request(dict(grant_type="refresh_token", scope=SCOPE, client_id=c["clientId"],
                                       client_secret=c["clientSecret"], refresh_token=c["refreshToken"]), self.token_url)
            self.access = token["access_token"]
            self.expires = time.monotonic() + max(0, token["expires_in"] - 120)
        return request(endpoint, method, body, {**(headers or {}), "Authorization": "Bearer " + self.access})

    def lookup(self, condition):
        query = url.urlencode(dict(q="trashed=false and " + condition, fields="nextPageToken,files(id,size,sha256Checksum)",
                                   pageSize=2))
        result = json.loads(self.call(self.files + "?" + query)[1])
        if result.get("nextPageToken") or len(result["files"]) > 1:
            raise ValueError("Ambiguous Drive objects; check duplicate files before publication")
        return next(iter(result["files"]), None)

    def roots(self):
        for field, name in ROOTS.items():
            existing = self.lookup("mimeType='" + FOLDER + "' and appProperties has { key='jindanRoot' and value='" + field + "' }")
            if existing is None:
                metadata = dict(name=name, mimeType=FOLDER, appProperties={"jindanRoot": field})
                existing = json.loads(self.call(self.files + "?fields=id", "POST", json.dumps(metadata).encode(),
                                                 {"Content-Type": "application/json"})[1])
            self.settings[field] = existing["id"]

    def check(self):
        for field in ROOTS:
            file_id = self.settings[field]
            meta = json.loads(self.call(self.files + "/" + url.quote(file_id, safe="") + "?fields=id,mimeType,trashed")[1])
            if meta["id"] != file_id or meta["mimeType"] != FOLDER or meta.get("trashed"):
                raise ValueError("Configured Drive folder is unavailable")

    def write_file(self, path, parent, existing):
        path = Path(path)
        metadata = {"name": path.name} if existing else {"name": path.name, "parents": [parent]}
        endpoint = self.upload + ("/" + url.quote(existing["id"], safe="") if existing else "")
        size = path.stat().st_size
        headers, _ = self.call(endpoint + "?uploadType=resumable&fields=id,size,sha256Checksum",
                               "PATCH" if existing else "POST", json.dumps(metadata).encode(),
                               {"Content-Type": "application/json", "X-Upload-Content-Length": str(size)})
        session = headers["Location"]
        if url.urlsplit(session)[:2] != url.urlsplit(self.upload)[:2]:
            raise ValueError("Unexpected resumable upload origin")
        with path.open("rb") as stream:
            _, body = self.call(session, "PUT", stream, {"Content-Length": str(size), "Content-Type": "application/octet-stream"})
        return json.loads(body)

    def publish(self, channel):
        import re
        parent = self.settings["updateFolderId"]
        def named(name):
            return self.lookup(f"'{parent}' in parents and name='{name}'")
        envelope = json.loads((channel/"channel.json").read_bytes())
        patches = json.loads(base64.b64decode(envelope["payload"], validate=True))["patches"]
        for patch in patches:
            sha = patch["archiveSha256"]
            if not re.fullmatch("[a-f0-9]{64}", sha):
                raise ValueError("Invalid archive identity")
            name = sha + ".zip"
            previous = named(name)
            if previous and previous.get("sha256Checksum") == sha and int(previous["size"]) == patch["bytes"]:
                continue
            src = channel / name
            if not src.is_file():
                raise ValueError("Missing archive from the release history")
            with src.open("rb") as stream:
                if hashlib.file_digest(stream, "sha256").hexdigest() != sha or src.stat().st_size != patch["bytes"]:
                    raise ValueError("Local archive differs from signed manifest")
            result = self.write_file(src, parent, previous)
            if result.get("sha256Checksum") != sha or int(result["size"]) != patch["bytes"]:
                raise ValueError("Drive archive checksum mismatch")
        index = channel/"channel.json"
        result = self.write_file(index, parent, named(index.name))
        if result.get("sha256Checksum") != hashlib.sha256(index.read_bytes()).hexdigest():
            raise ValueError("Drive index checksum mismatch")


def load(path):
    import re
    c = json.loads(path.read_text("utf-8-sig"))
    if c.get("authMode") != "oauth" or not all(isinstance(c.get(k), str) and c[k] for k in ("clientId", "clientSecret", "refreshToken")):
        raise ValueError("Expected a diagnostic desktop OAuth configuration")
    ids = [c.get(k, "") for k in ROOTS]
    if not all(re.fullmatch(r"[A-Za-z0-9_-]{1,256}", i) for i in ids) or len(set(ids)) != len(ids):
        raise ValueError("Invalid Drive folder IDs")
    return c


def setup(client_path, destination):
    if destination.exists():
        raise ValueError("Configuration already exists")
    client = json.loads(client_path.read_text("utf-8-sig"))["installed"]
    token = authorize(client)
    config = dict(authMode="oauth", clientId=client["client_id"], clientSecret=client["client_secret"],
                  refreshToken=token["refresh_token"])
    Drive(config).roots()
    # A second setup or an interruption must not replace an existing credential file.
    with tempfile.NamedTemporaryFile(dir=destination.parent, delete=False) as tmp:
        staged = Path(tmp.name)
    try:
        staged.write_text(json.dumps(config, indent=2), encoding="utf-8")
        if os.name == "nt":
            staged.rename(destination)  # Windows rename fails if the target exists.
        else:
            os.link(staged, destination)
    finally:
        staged.unlink(missing_ok=True)
