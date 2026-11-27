"""Offline release qualification. The test publisher key lives only in this process and the signer pipe."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import time
import tempfile
import xml.etree.ElementTree as ET

from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives import serialization
import release as r
from test_oauth_drive import FakeDrive
import atexit
import socket

def collect_update_logs(work, collector, drive, installation):
    # Repack the synthetic run's closed JSONL segments into one batch for the fake Drive.
    logs = sorted((work / "logs").glob("????-??-??_host_*.jsonl"))
    if not logs:
        raise RuntimeError("No test diagnostic segments")
    spool = work / "upload-spool"
    spool.mkdir()
    with (spool / logs[0].name).open("wb") as target:
        for segment in logs:
            target.write(segment.read_bytes().rstrip() + b"\n")
    remote = work / "fake-log-drive"
    r.sdk(r.HOST, "build", "tests/DeliveryLogUpload", "-c", "Release")
    sender = ["dotnet", r.HOST/"tests/DeliveryLogUpload/bin/Release/net10.0/DeliveryLogUpload.dll", spool, installation]
    for failure in ("refresh", "denied"):
        drive.failure = failure
        r.run([*sender, "pending"])
        assert not list(spool.glob("*.sent")) and not remote.exists()
    drive.failure = None
    with socket.socket() as offline:
        offline.bind(("127.0.0.1", 0))
        r.run([*sender, "pending"], env={**os.environ, "JINDAN_TEST_DRIVE_PORT": str(offline.getsockname()[1])})
    assert spool.joinpath(logs[0].name).is_file() and not remote.exists()
    r.run([*sender, "sent"])
    r.run([*sender, "sent"])
    assert len(list(remote.rglob("*.jsonl"))) == 1
    proc = r.run(["node", "--experimental-sqlite", collector / "test-jindan.cjs", remote],
                 stdout=subprocess.PIPE)
    (work / "collector.json").write_bytes(proc.stdout)
    return json.loads(proc.stdout)

def main():
    cli=argparse.ArgumentParser()
    cli.add_argument("out",type=Path)
    cli.add_argument("--studio",type=Path,default=r.HOST.parent/"jindan-report-studio")
    cli.add_argument("--verified-export",type=Path)
    cli.add_argument("--built-image",type=Path,help="Reuse a fresh baseline build in a new isolated install")
    cli.add_argument("--collector", type=Path, default=r.HOST.parent/"Wastewater Treatment Plant/tools/diagnostic-archive")
    args=cli.parse_args()
    work=args.out.resolve();work.mkdir(parents=True,exist_ok=False)
    diag=work/"logs";diag.mkdir()
    witness=work/"write-witness"
    os.environ["JINDAN_TEST_WRITE_WITNESS"]=str(witness)
    os.environ["JINDAN_TEST_DIAGNOSTICS"]=str(diag)
    versions={node.tag[7:]:node.text for node in ET.parse(r.HOST/"release/versions.props").findall(".//PropertyGroup/*")}
    if args.built_image:
        original=args.built_image.resolve()
        payload=work/"build/image"
        for name in ("launcher","modules"):
            shutil.copytree(original/name,payload/name)
        r.copy_one(original/"baseline-trust.json",payload/"baseline-trust.json")
        records={name:r.digest(payload/"modules"/name/"module.json") for name in r.ENTRIES}
        assert set(records.values()) == set(r.read(payload/"baseline-trust.json"))
    else:
        payload,records=r.build_image(work/"build",args.studio.resolve(),versions,args.verified_export)
    key=ec.generate_private_key(ec.SECP256R1())
    (payload/"publisher.pem").write_bytes(key.public_key().public_bytes(serialization.Encoding.PEM,serialization.PublicFormat.SubjectPublicKeyInfo))
    cmd=["dotnet",str(payload/"launcher/Jindan.Update.Tool.dll")]
    def tool(*argv, ok=True, **kwargs):
        result=subprocess.run([*cmd,*map(str,argv)],**kwargs)
        assert (result.returncode==0)==ok, (argv,result.returncode)
    def sign(plan,folder):
        folder.mkdir(exist_ok=True)
        listing=work/"listing.json"
        r.write(listing,{"schema":"jindan-release/1","patches":plan})
        secret=key.private_bytes(serialization.Encoding.PEM,serialization.PrivateFormat.PKCS8,serialization.NoEncryption())
        tool("sign-channel",listing,"-",folder/"channel.json",input=secret)
        tool("verify-channel",payload,folder/"channel.json")
    def record(message):
        checks.append(message)
        print("PASS",message,flush=True)
        r.write(work/"RESULT.json",{"checks":checks,**r.QA})
    checks=[]
    tool("verify-image",payload)
    host=payload/"modules/host/Jindan.Wpf.Desktop.dll"
    r.run(["dotnet",host,"--release-health"],timeout=60)
    record("Actual installed WPF, both startup modules, studio entry and bundled Node libraries pass health")
    r.installer(payload,work/"Jindan-QA-Setup.exe")
    record("Per-user NSIS installer compiled, QA public key only, never run")
    r.run([*r.PW, r.HOST/"tools/test-installed-login.ps1", "-Installation", payload])
    record("Unmodified v1 login window was visible before the offline fixture was substituted")

    # Only the login dialog's view is swapped for an offline dialog with a controlled close.
    # Executable, supervisor, update lease, dispatcher, module loader and health process stay real.
    login=payload/"modules/login"
    def make_login(version,dest, *, broken=False):
        r.sdk(r.HOST,"build","tests/DeliveryFixture/LoginFixture.csproj","-c","Release","-o",dest,
              "-p:FixtureVersion="+version,"-p:BrokenModuleHealth="+str(broken).lower())
        return dest/"Jindan.Wpf.Login.dll"
    def replace_entry(module,directory,file,version):
        original=r.read(payload/"modules"/module/"module.json")
        entry=original["entryAssembly"]
        if directory!=payload/"modules"/module:
            shutil.copytree(payload/"modules"/module,directory)
        r.copy_one(file,directory/entry)
        original["version"]=version
        original["files"]=[dict(path=p.relative_to(directory).as_posix(),size=p.stat().st_size,sha256=r.digest(p))
                           for p in sorted(directory.rglob("*")) if p.is_file() and p.name!="module.json"]
        r.write(directory/"module.json",original)
    initial=versions["login"]; newer=r.bumped(initial)
    replace_entry("login",login,make_login(initial,work/"login-v1"),initial)
    records["login"]=r.digest(login/"module.json")
    r.write(payload/"baseline-trust.json",list(records.values()))
    tool("verify-image",payload)
    user=work/"user-data";user.mkdir();(user/"synthetic.txt").write_text("synthetic")
    def untouched():
        return {p.relative_to(payload).as_posix():r.digest(p) for p in (payload/"modules").rglob("*")
                if p.is_file() and not p.is_relative_to(login)} | {"user":r.digest(user/"synthetic.txt")}
    before=untouched()
    candidate=work/"candidate/modules/login"
    replace_entry("login",candidate,make_login(newer,work/"login-v2"),newer)
    staged=work/"release";staged.mkdir()
    drive=FakeDrive(work/"fake-log-drive")
    atexit.register(drive.close)
    os.environ["JINDAN_TEST_DRIVE_PORT"]=str(drive.port)
    config=drive.setup(work)
    (payload/"config").mkdir(exist_ok=True)
    r.copy_one(config,payload/"config/diagnostic-drive.json")
    record("Moved app-created folders remain readable with drive.file, without a Drive write during drive-check")
    publish=drive.publisher().publish
    def add(module,directory,old,new):
        return r.package_transition(directory.parent.parent,module,old,new,staged,versions["contracts"])
    candidate_records = {**records, "login": r.digest(candidate/"module.json")}
    assert r.changed_payloads(records,records)==set()
    assert r.changed_payloads(records,candidate_records)=={"login"}
    patch=add("login",candidate,initial,newer)
    sign([{**patch,"minimumHostContract":"1.99.0.0"}],staged)
    publish(staged);tool("stage",payload);tool("activate",payload,ok=False)
    assert r.read(login/"module.json")["version"]==initial
    record("Refused a signed module requiring an unavailable host contract")
    sign([patch],staged)
    publish(staged)
    def wait_for(path,proc,seconds=300):
        end=time.monotonic()+seconds
        while time.monotonic()<end and proc.poll() is None:
            if path.exists(): return
            time.sleep(.15)
        raise RuntimeError("Timed out waiting for "+path.name)
    def check_failures():
        count = 0
        for path in diag.glob("*.jsonl"):
            for line in path.read_text(encoding="utf-8").splitlines():
                try:
                    event = json.loads(line)
                except json.JSONDecodeError:  # writer may still have a partial line
                    continue
                if event["event"] == "update.check" and event["phase"] == "failure":
                    count += 1
        return count

    def normal_run(version,expect_pending,expected_failure=False,port=None):
        failures = check_failures() if expected_failure else 0
        env = {**os.environ, "JINDAN_TEST_DRIVE_PORT": str(port or drive.port)}
        (diag/"fixture-close").unlink(missing_ok=True)
        opened=diag/"fixture-open";opened.unlink(missing_ok=True)
        proc=subprocess.Popen([str(payload/"launcher/Jindan.Update.Tool.exe"),"installed",str(payload)], env=env)
        try:
            wait_for(opened,proc)
            assert opened.read_text()==version
            if expected_failure:
                deadline = time.monotonic()+45
                while check_failures() == failures:
                    if time.monotonic() >= deadline or proc.poll() is not None:
                        raise RuntimeError("Missing background update failure while shell is open")
                    time.sleep(.15)
                assert not (payload/".delivery/pending.json").exists()
            if expect_pending:
                wait_for(payload/".delivery/pending.json",proc)
                assert r.read(login/"module.json")["version"]==initial
            (diag/"fixture-close").touch()
            assert proc.wait(timeout=180)==0
        finally:
            (diag/"fixture-close").touch()
            if proc.poll() is None:
                # Stop only the supervisor and descendants spawned by this disposable QA run.
                subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True)
                proc.wait(timeout=30)
    for failure in ("refresh", "denied"):
        drive.failure = failure
        normal_run(initial,False,expected_failure=True)
    drive.failure = None
    with socket.socket() as offline:
        offline.bind(("127.0.0.1", 0))
        normal_run(initial,False,expected_failure=True,port=offline.getsockname()[1])
    record("Login UI remained usable and closed normally during refresh rejection, access denial and offline update checks")
    normal_run(initial,True)
    assert r.read(login/"module.json")["version"]==newer
    normal_run(newer,False)
    assert before==untouched()
    record("Running real shell staged one login DLL, applied on close, reopened v2; all unrelated payload and user hashes identical")

    later=r.bumped(newer)
    second=work/"next/modules/login"
    replace_entry("login",second,make_login(later,work/"login-v3"),later)
    patch3=add("login",second,newer,later)
    sign([patch3],staged);publish(staged)
    index=drive.file("channel.json")
    signed=json.loads(index["data"]);sig=signed["signature"]
    signed["signature"]=("A" if sig[0]!="A" else "B")+sig[1:]
    drive.store({},json.dumps(signed).encode(),index["id"]);tool("stage",payload,ok=False)
    record("Rejected a corrupted signature before download")
    publish(staged)
    target=drive.file(patch3["archiveSha256"]+".zip")
    drive.store({}, b"BAD"+target["data"][3:],target["id"])
    tool("stage",payload,ok=False)
    assert r.read(login/"module.json")["version"]==newer
    record("Rejected corrupted ZIP and preserved active DLL")
    publish(staged);tool("stage",payload);tool("activate",payload)
    sign([patch],staged);publish(staged);tool("stage",payload,ok=False)
    assert r.read(login/"module.json")["version"]==later
    record("Rejected signed v2 on v3")

    broken=work/"broken/modules/login"
    unhealthy=make_login(r.bumped(later),work/"login-unhealthy",broken=True)
    replace_entry("login",broken,unhealthy,r.bumped(later))
    bad=add("login",broken,later,r.bumped(later));sign([bad],staged);publish(staged)
    tool("stage",payload);tool("activate",payload,ok=False)
    assert r.digest(login/"module.json")==patch3["manifestSha256"]
    r.run(["dotnet",host,"--release-health"],timeout=60)
    record("Failed real WPF module health triggered coordinator rollback and old health passed")

    full=work/"full/modules/host"; newhost=r.bumped(versions["host"])
    props=work/"host-version.props";r.version_file(props,{**versions,"host":newhost})
    output=work/"fullpublish"
    r.sdk(r.HOST,"publish","src/Wpf/Jindan.Wpf.Desktop","-c","Release","-o",output,
          "-p:ReleaseVersionFile="+str(props),"-p:BuildInstalledLayout=true",
          "-p:StudioPackageRoot="+str(args.verified_export or (r.HOST/"artifacts/report-studio-package")))
    shutil.copytree(output,full)
    data=r.read(host.parent/"module.json");data["version"]=newhost
    data["files"]=[dict(path=p.relative_to(full).as_posix(),size=p.stat().st_size,sha256=r.digest(p))
                   for p in sorted(full.rglob("*")) if p.is_file()]
    for file in data["files"]:
        declared=r.component_versions("host",versions).get(file["path"])
        if declared: file["assemblyVersion"]=declared
    r.write(full/"module.json",data)
    old_hash=r.digest(host);host_update=add("host",full,versions["host"],newhost)
    sign([host_update],staged);publish(staged);tool("stage",payload);tool("activate",payload)
    assert r.digest(host)!=old_hash and r.read(host.parent/"module.json")["version"]==newhost
    tool("verify-image",payload)
    record("Full host update changed the actual managed entry, passed health and image verification")
    rows=[]
    for f in diag.glob("*.jsonl"):
        rows+= [json.loads(line) for line in f.read_text(encoding="utf-8").splitlines()]
    phases={e["event"] for e in rows}
    assert {"update.check","update.download","update.verify","update.apply","update.rollback"}<=phases
    record("Update phases, failure and rollback present in isolated schema logs")
    summary = collect_update_logs(work,args.collector,drive,payload)
    assert summary["failures"] > 0 and summary["events"] >= len(rows)
    record("Refresh rejection, access denial and offline kept logs pending; retry through OAuth fake Drive and archive collector produced a monthly report in a temporary DB")
    assert not any(work.glob(witness.name+".*")), "Delivery test process attempted an operational log write"
    record("The delivery test and its children made no operational diagnostic writes")
    print("RESULT",work/"RESULT.json")

if __name__=="__main__":main()
