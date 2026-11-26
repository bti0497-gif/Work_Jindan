"""Read closed diagnostic segments or a manual ZIP. Never print source documents or exception messages."""
import argparse
from collections import Counter, defaultdict
import json
import re
from datetime import datetime
from uuid import UUID
from pathlib import Path
import zipfile


def rows(path):
    if path.is_dir():
        for segment in sorted(path.glob("*.jsonl")):
            yield from rows(segment)
    elif path.suffix.lower() == ".zip":
        with zipfile.ZipFile(path) as archive:
            for entry in archive.infolist():
                if entry.filename.endswith(".jsonl"):
                    with archive.open(entry) as stream:
                        yield from read_lines(stream)
    else:
        with path.open("rb") as stream:
            yield from read_lines(stream)


MODULES = set("host studio projects processes photos files tasks board members dashboard report-studio editor worker updater cloud login runtime".split())
EVENTS = set("app.start app.exit app.failure module.version environment exception process.exit document.open document.save document.import document.export cloud.call page.select item.select editor.command worker.run project.file.export project.file.import project.window project.list project.create project.selected login.window login.submit login.success modules.loaded module.load module.open drive.connect drive.list drive.download board.connect board.list board.comments cloud.disconnect studio.open update.check update.download update.apply update.verify update.rollback upload recovery".split())
PHASES = {"start", "success", "failure", "cancelled", "info", "other"}
VERSION = re.compile(r"\d+(?:\.\d+){1,3}")
CODES = set("IO_FAILURE INVALID_DATA ACCESS_DENIED CANCELLED EXCEPTION TIMEOUT WEBVIEW_PROCESS_EXIT EMPTY_CELL_PATH WEBVIEW_RUNTIME SVG_IMAGE_DECODE EDITOR_RENDER EDITOR_OPEN EDITOR_COMMAND ENGINE_ERROR WORKER_CRASH INVALID_PROTOCOL INVALID_RESULT_FILE BINDING_MISMATCH REANALYSIS_REQUIRED OCR_FAILED OCR_UNAVAILABLE PREVIEW_LIMIT FILE_SIZE_LIMIT FILE_HASH_MISMATCH INVALID_PATH UNSUPPORTED_FORMAT ACKNOWLEDGEMENT_REQUIRED STALE_RESULT LOCAL_OPERATION_FAILED CLOUD_SIGN_IN_REQUIRED CLOUD_ACCESS_DENIED CLOUD_RETRY_LATER CLOUD_REQUEST_REJECTED CLOUD_SIZE_LIMIT CLOUD_LIST_LIMIT CLOUD_PAGE_INVALID CLOUD_REQUEST_FAILED FIREBASE_SIGN_IN_REQUIRED FIREBASE_MEMBER_DISABLED FIREBASE_PROJECT_REQUIRED FIREBASE_LOGIN_REQUIRED FIREBASE_RESPONSE_INVALID BOARD_MENU_INVALID BOARD_SCHEMA_INVALID BOARD_SELECTION_REQUIRED GOOGLE_DESKTOP_CLIENT_REQUIRED GOOGLE_AUTH_CANCELLED GOOGLE_SIGN_IN_REQUIRED CLOUD_TOKEN_INVALID DRIVE_ROOT_INVALID DRIVE_FOLDER_SCOPE DRIVE_INCOMPLETE_SEARCH DRIVE_SELECTION_REQUIRED DRIVE_EXPORT_NOT_SUPPORTED DRIVE_DOWNLOAD_DENIED DOCUMENT_VERSION_MISMATCH other".split())
SYMBOL = re.compile(r"[\w.+<>|`-]{1,256}")
NUMBERS = set("page pages items bytes zoom processExitCode memoryBytes availableBytes totalMemoryBytes dpi revision httpStatus".split())
LABELS = set("BrowserProcessExited RenderProcessExited RenderProcessUnresponsive FrameRenderProcessExited UtilityProcessExited SandboxHelperProcessExited GpuProcessExited PpapiPluginProcessExited PpapiBrokerProcessExited UnknownProcessExited Unexpected Unresponsive Terminated Crashed LaunchFailed OutOfMemory ProfileDeleted Unknown Normal Worker Studio paragraph table picture Application Dispatcher AppDomain TaskScheduler installed development analyze restore recover preview specification locate inspectMaterial edit convert Editing Comparison Analysis Work Worker EditorInitialization EditorOpen EditorRender EditorCommand EditorSave applyAiDraft fillTableData replacePicture applyRoleStylePortfolio highlight focus focusPicture history replaceTextByAddress formatText table image aiDraft select report render command save verify store export activeSegment".split())


def safe_context(raw):
    ctx = {}
    for key, value in raw.items():
        if key in NUMBERS and type(value) is int:
            ctx[key] = value
        elif key in {"operation", "reason", "kind", "install", "stage"}:
            ctx[key] = value if isinstance(value, str) and value in LABELS else "other"
        elif key in {"sourceSha256", "draftSha256"} and isinstance(value, str) and re.fullmatch("[a-f0-9]{64}", value):
            ctx[key] = value
        elif key in {"windows", "dotnet", "webview", "beforeVersion", "afterVersion"} and isinstance(value, str) and VERSION.fullmatch(value):
            ctx[key] = value
    return ctx


def event_fields(row):
    return {"time": datetime.fromisoformat(row["time"]).isoformat(), "seq": int(row["seq"]),
            "module": row["module"] if row["module"] in MODULES else "other",
            "event": row["event"] if row["event"] in EVENTS else "other", "phase": row["phase"] if row["phase"] in PHASES else "other",
            "code": row.get("code") if row.get("code") is None or row["code"] in CODES else "other",
            "ctx": safe_context(row.get("ctx", {}))}


def read_lines(stream):
    for line in stream:
        try:
            raw = json.loads(line)
            if raw.get("schema") != "jindan-diag/1" or raw.get("app") not in ("host", "studio"):
                continue
            row = event_fields(raw)
            row.update(app=raw["app"], runId=str(UUID(raw["runId"])),
                       appVersion=raw["appVersion"] if VERSION.fullmatch(raw["appVersion"]) else "unknown",
                       moduleVersion=raw["moduleVersion"] if VERSION.fullmatch(raw["moduleVersion"]) else "unknown")
            row["flow"] = [event_fields(item) for item in (raw.get("flow") or [])[-200:]]
            error = raw.get("error")
            if error:
                row["error"] = {"type": error["type"] if SYMBOL.fullmatch(error["type"]) else "other",
                                "hresult": int(error["hresult"]),
                                "site": [{"method": site["method"] if SYMBOL.fullmatch(site["method"]) else "other",
                                          "line": int(site["line"])} for site in error.get("site", [])[:5]]}
            yield row
        except (ValueError, KeyError, TypeError, AttributeError, OverflowError):
            continue


def analyze(events):
    runs = defaultdict(list)
    codes = Counter()
    rates = defaultdict(Counter)
    failures = []
    for e in sorted(events, key=lambda r: (r["time"], r["app"], r["seq"])):
        runs[e["runId"]].append([e["seq"], e["app"], e["module"], e["event"], e["phase"]])
        bucket = rates[(e["app"], e["appVersion"], e["module"], e["moduleVersion"])]
        bucket[e["phase"]] += 1
        if e["phase"] == "failure":
            codes[e.get("code") or "other"] += 1
            failures.append({k: e.get(k) for k in ("time", "app", "runId", "seq", "event", "code", "ctx", "error", "flow")})
    return {"runs": dict(runs), "failureCodes": dict(codes), "failures": failures,
            "moduleRates": [{"app": k[0], "appVersion": k[1], "module": k[2], "version": k[3], "failed": v["failure"],
                             "outcomes": v["success"] + v["failure"],
                             "failureRate": v["failure"] / (v["success"] + v["failure"]) if v["success"] + v["failure"] else None}
                            for k, v in sorted(rates.items())]}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    output = json.dumps(analyze(rows(args.source)), ensure_ascii=False, indent=2)
    if args.out:
        args.out.write_text(output, encoding="utf-8")
    else:
        print(output)
