"""Build a per-user install image or a signed incremental channel. Run from a Windows publisher workstation."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import uuid
import release_drive
import xml.etree.ElementTree as ET
import zipfile

HOST = Path(__file__).resolve().parents[1]
ENTRIES = {"host": "Jindan.Wpf.Desktop.dll", "login": "Jindan.Wpf.Login.dll",
           "projects": "Jindan.Wpf.Projects.dll", "report-studio": "ReportStudio.App.dll",
           "engine-worker": "ReportStudio.Worker.Version.dll"}
VERSION_KEYS = {"host":"host","login":"login","projects":"projects","report-studio":"studio","engine-worker":"worker"}
TYPES = {"login":"Jindan.Fluent.Login.LoginModule","projects":"Jindan.Fluent.Projects.ProjectsModule"}
PW = ["powershell.exe","-NoProfile","-NonInteractive","-File"]
QA = {"reportReady": False, "supervisorAccepted": False}

def run(args, root=HOST, **kwargs):
    return subprocess.run([str(x) for x in args],cwd=root,check=True,**kwargs)

def sdk(root, *args):
    run([*PW,root/"tools/dotnet.ps1",*args],root)

def write(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")

def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))

def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()

def version_file(out, versions):
    project=ET.Element("Project")
    group=ET.SubElement(project,"PropertyGroup")
    for key,value in sorted(versions.items()):
        ET.SubElement(group,"Release"+key).text=value
    ET.ElementTree(project).write(out,encoding="utf-8",xml_declaration=True)

def changed_payloads(previous, current):
    return {name for name in ENTRIES if previous[name] != current[name]}

def bumped(value):
    pieces=list(map(int,value.split(".")))
    pieces[-1]+=1
    return ".".join(map(str,pieces))

def copy_one(src,dest):
    dest.parent.mkdir(parents=True,exist_ok=True)
    shutil.copy2(src,dest)

def export_studio(studio, props):
    result=run([*PW,studio/"tools/export-integration.ps1","-Configuration","Release","-ReleaseVersionFile",props],studio,
               stdout=subprocess.PIPE,stderr=subprocess.STDOUT)
    lines=result.stdout.decode("utf-8","replace").splitlines()
    return Path(next(line.split("=",1)[1] for line in lines if line.startswith("STUDIO_PACKAGE=")))

def build_image(out,studio,versions,export=None):
    out.mkdir(parents=True,exist_ok=False)
    props=out/"build-versions.props"
    version_file(props,versions)
    package=export or export_studio(studio,props)
    # Import into a new, verified scratch slot, leaving the developer's pinned copy intact.
    slot="release-import-"+uuid.uuid4().hex
    run([*PW,HOST/"tools/import-report-studio.ps1","-PackagePath",package,"-ArtifactName",slot])
    verified=HOST/"artifacts"/slot
    try:
        manifest=read(verified/"studio-package.json")
        if manifest["version"]!=versions["studio"] or manifest["workerVersion"]!=versions["worker"]:
            raise ValueError("Exported component version differs from the build contract")
        payload=out/"image"
        modules=payload/"modules"
        native=HOST/"src/Wpf/Jindan.Wpf.Desktop/Jindan.Wpf.Desktop.csproj"
        sdk(HOST,"publish",native,"-c","Release","-o",modules/"host",
            "-p:StudioPackageRoot="+str(verified),"-p:BuildInstalledLayout=true","-p:ReleaseVersionFile="+str(props))
        sdk(HOST,"publish",HOST/"src/Jindan.Update.Tool","-c","Release","-o",payload/"launcher",
            "-p:BuildDeliveryLauncher=true","-p:ReleaseVersionFile="+str(props))
        for module in ("login","projects"):
            project=ENTRIES[module][:-4]
            copy_one(HOST/"src/Wpf"/project/"bin/Release/net10.0-windows"/ENTRIES[module],modules/module/ENTRIES[module])
        for item in manifest["files"]:
            name=item["path"]
            if name.startswith("app/"):
                dest=modules/"report-studio"/name[4:]
            else:
                dest=modules/"engine-worker"/name
            copy_one(verified/name,dest)
        records={}
        for module,entry in ENTRIES.items():
            location=modules/module
            files=[{"path":p.relative_to(location).as_posix(),"size":p.stat().st_size,"sha256":digest(p)}
                   for p in sorted(location.rglob("*")) if p.is_file()]
            if any(f["path"].lower().endswith((".pem",".pfx",".key")) or Path(f["path"]).name.lower()=="diagnostic-drive.json" for f in files):
                raise ValueError("Unexpected private configuration in payload")
            contract_files=component_versions(module,versions)
            for file in files:
                if file["path"] in contract_files:
                    file["assemblyVersion"]=contract_files[file["path"]]
            manifest_path=location/"module.json"
            write(manifest_path,dict(schemaVersion=1,moduleId=module,version=versions[VERSION_KEYS[module]],entryAssembly=entry,
                entryType=TYPES.get(module,"Application"),minimumHostContractMajor=1,maximumHostContractMajor=1,
                dataSchemaVersion=1,dependencies=[],files=files))
            records[module]=digest(manifest_path)
        write(payload/"baseline-trust.json",list(records.values()))
        return payload,records
    finally:
        # This call owns only the fresh import slot it allocated above.
        if verified.parent.resolve()==(HOST/"artifacts").resolve() and verified.name==slot:
            shutil.rmtree(verified)

def component_versions(module,versions):
    if module=="host":
        return {"Jindan.Contracts.dll":versions["contracts"], "Jindan.Wpf.Shared.dll":versions["contracts"],
                "ReportStudio.Launch.dll":versions["studioContracts"]}
    if module=="report-studio":
        return {name:versions["studioContracts"] for name in
                ("ReportStudio.Contracts.dll","ReportStudio.Editor.Contracts.dll","ReportStudio.Launch.dll")}
    return {}

def contract_hashes(payload):
    return {name: digest(payload/"modules/host"/name) for name in ("Jindan.Contracts.dll", "Jindan.Wpf.Shared.dll")}

def studio_contract_hashes(payload):
    root = payload/"modules/report-studio"
    return {name: digest(root/name) for name in ("ReportStudio.Contracts.dll", "ReportStudio.Editor.Contracts.dll", "ReportStudio.Launch.dll")}

def make_archive(payload,module,dest):
    name=dest/(module+".zip")
    root=payload/"modules"/module
    with zipfile.ZipFile(name,"x",zipfile.ZIP_DEFLATED,compresslevel=4) as z:
        for f in sorted(root.rglob("*")):
            if f.is_file(): z.write(f,f.relative_to(root).as_posix())
    sha=digest(name)
    final=dest/(sha+".zip")
    name.rename(final)
    return sha,final.stat().st_size

def package_transition(image, module, previous, version, channel, minimum_contract):
    sha, size = make_archive(image, module, channel)
    return dict(module=module, previous=previous, version=version,
                kind="full" if module=="host" else "module", contractMajor=int(minimum_contract.split(".")[0]), minimumHostContract=minimum_contract,
                archiveSha256=sha, bytes=size, manifestSha256=digest(image/"modules"/module/"module.json"))

def compiler():
    exe=shutil.which("makensis.exe")
    if exe: return Path(exe)
    options=[Path(os.environ["ProgramFiles(x86)"])/"NSIS/makensis.exe",
             *(Path(os.environ["LOCALAPPDATA"])/"electron-builder/Cache/nsis").glob("*/makensis.exe")]
    for executable in options:
        if executable.is_file():
            return executable
    raise FileNotFoundError("Install NSIS and add makensis.exe to PATH (see docs/first-deployment.md).")

def project_client(source, destination):
    client = read(source)["installed"]
    desktop = {key: client[key] for key in ("client_id", "client_secret")}
    if not all(isinstance(v, str) and v for v in desktop.values()) or not desktop["client_id"].endswith(".apps.googleusercontent.com"):
        raise ValueError("Expected a desktop OAuth client")
    destination.parent.mkdir(parents=True, exist_ok=True)
    write(destination, desktop)

def installer(payload,outfile):
    run([compiler(),"/INPUTCHARSET","UTF8","/V2","/DPAYLOAD="+str(payload),"/DINSTALLER="+str(outfile),HOST/"release/Jindan.nsi"])

def installer_with_project_client(payload, outfile, source):
    config = payload / "config/project-drive.json"
    if config.exists():
        raise ValueError("Expected a clean installation image")
    try:
        project_client(source, config)
        installer(payload, outfile)
    finally:
        config.unlink(missing_ok=True)


def publish(channel,remote):
    for src in sorted(channel.glob("*.zip")):
        target=remote/src.name
        if target.exists() and digest(target)==src.stem: continue
        tmp=remote/(src.name+"."+uuid.uuid4().hex+".tmp")
        copy_one(src,tmp)
        if digest(tmp)!=src.stem: raise ValueError("Destination integrity check failed")
        os.replace(tmp,target)
    # Offline clients may still need an older transition in the cumulative index.
    envelope=read(channel/"channel.json")
    index=json.loads(base64.b64decode(envelope["payload"],validate=True))
    for record in index["patches"]:
        sha=record["archiveSha256"]
        if len(sha)!=64 or any(char not in "0123456789abcdef" for char in sha):
            raise ValueError("Invalid archive identity")
        archive=remote/(sha+".zip")
        if not archive.is_file() or archive.stat().st_size!=record["bytes"]:
            raise ValueError("The publication folder lacks a required archive: "+sha)
    # Readers see the signed index only after its immutable packages are readable.
    tmp=remote/("channel."+uuid.uuid4().hex+".tmp")
    copy_one(channel/"channel.json",tmp)
    os.replace(tmp,remote/"channel.json")

def test_gate(studio, exported):
    with tempfile.TemporaryDirectory(prefix="jindan-release-tests-") as diag:
        witness = Path(diag)/"write-witness"
        env={**os.environ,"JINDAN_TEST_DIAGNOSTICS":diag,"JINDAN_TEST_WRITE_WITNESS":str(witness)}
        run(["npm.cmd","test"],studio,env=env)
        sdk(studio,"build","ReportStudio.slnx","-c","Debug")
        fixture=Path(diag)/"synthetic-editor.hwpx"
        run(["node", "tools/create-editor-test-document.mjs", fixture], studio, env=env)
        for suite in ["ReportStudio.Tests","ReportStudio.Editor.Tests"]:
            run([*PW,studio/"tools/dotnet.ps1",studio/"tests"/suite/"bin/Debug/net10.0-windows"/(suite+".dll"),
                 fixture if suite.endswith("Editor.Tests") else studio],studio,env=env)
        run(["node","tools/run-checks66.mjs"],env=env)
        sdk(HOST,"build","Jindan.Wpf.slnx","-c","Release","-p:StudioPackageRoot="+str(exported))
        for suite in ["Jindan.Cloud.Tests","Jindan.Wpf.Startup.Tests"]:
            run([*PW,HOST/"tools/dotnet.ps1","run","--project","tests/"+suite,"-c","Release","-p:StudioPackageRoot="+str(exported)],env=env)

        if any(witness.parent.glob(witness.name+".*")): raise RuntimeError("Release test process attempted an operational log write")

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    import sys
    if sys.argv[1:2] == ["drive-client-config"]:
        parser.add_argument("mode")
        parser.add_argument("--client-json", type=Path, required=True)
        options = parser.parse_args()
        project_client(options.client_json, Path(os.environ["LOCALAPPDATA"])/"Deojon/Jindan/config/project-drive.json")
        return
    if sys.argv[1:2] in (["drive-setup"], ["drive-check"]):
        mode = sys.argv[1]
        secret_dir = Path.home() / "JindanSecrets"
        parser.add_argument("mode", choices=[mode])
        parser.add_argument("--drive-config", type=Path, default=secret_dir / "diagnostic-drive.json")
        if mode == "drive-setup":
            parser.add_argument("--client-json", type=Path, required=True)
        options = parser.parse_args()
        if mode == "drive-setup":
            if options.drive_config.resolve().parent != secret_dir.resolve():
                parser.error("Keep the operational configuration in the user's JindanSecrets directory")
            release_drive.setup(options.client_json, options.drive_config)
            print("설정을 저장했습니다. 두 폴더를 옮긴 뒤 drive-check를 실행하세요.")
        else:
            release_drive.Drive(release_drive.load(options.drive_config)).check()
            print("로그 및 업데이트 폴더 읽기 확인 완료")
        return
    parser.add_argument("mode",choices=["installer","patch"])
    parser.add_argument("--drive-config",type=Path,help="desktop OAuth configuration, never included in the payload")
    parser.add_argument("--project-drive-client",type=Path,help="desktop client JSON for interactive project file access")
    parser.add_argument("--studio",type=Path,default=HOST.parent/"jindan-report-studio")
    parser.add_argument("--out",type=Path,required=True)
    parser.add_argument("--public",type=Path,required=True)
    parser.add_argument("--private",type=Path)
    parser.add_argument("--previous",type=Path,help="release-state.json of the preceding published version")
    parser.add_argument("--publish-directory",type=Path,help="publisher's mounted 진단앱업데이트 directory")
    args=parser.parse_args()
    out=args.out.resolve(); studio=args.studio.resolve()
    if args.mode=="installer" and not args.project_drive_client: parser.error("installer requires --project-drive-client")
    if args.drive_config and args.publish_directory:
        parser.error("Choose OAuth publication or the shared-drive mount")
    drive = release_drive.Drive(release_drive.load(args.drive_config)) if args.drive_config else None
    if drive:
        drive.check()
    if out.exists(): parser.error("--out must be new")
    if args.mode=="patch" and (not args.private or not args.previous): parser.error("patch requires --previous and --private")
    if args.private:
        key=args.private.resolve()
        if any(key.is_relative_to(p) for p in (HOST,studio,out)) or (args.publish_directory and key.is_relative_to(args.publish_directory.resolve())):
            parser.error("Keep the private key outside both repos, output and publication folders")
    pub=args.public.read_text()
    if "PRIVATE" in pub or not pub.startswith("-----BEGIN PUBLIC KEY-----"): parser.error("A public key is required")
    os.environ["JINDAN_TEST_DIAGNOSTICS"] = tempfile.mkdtemp(prefix="jindan-publisher-")
    base=read(args.previous) if args.previous else None
    if base and base["publicSha256"]!=digest(args.public): raise ValueError("Publisher key changed")
    versions=base["versions"].copy() if base else {node.tag[7:]:node.text for node in ET.parse(HOST/"release/versions.props").findall(".//PropertyGroup/*")}
    out.mkdir(parents=True)
    starting_props=out/"starting-versions.props"
    version_file(starting_props,versions)
    if not (studio/"node_modules/@rhwp/core/rhwp_bg.wasm").is_file():
        run(["npm.cmd","ci","--prefer-offline","--no-audit","--no-fund"],studio)
    exported=export_studio(studio,starting_props)
    test_gate(studio,exported)
    payload,records=build_image(out/"build-0",studio,versions,exported)
    changed=set()
    if base:
        while True:
            fresh=changed_payloads(base["manifests"],records)-changed
            if not fresh: break
            if "host" in fresh and contract_hashes(payload) != base["contractHashes"]:
                versions["contracts"]=bumped(versions["contracts"])
            if "report-studio" in fresh and studio_contract_hashes(payload) != base["studioContractHashes"]:
                versions["studioContracts"] = bumped(versions["studioContracts"])
            for k in fresh: versions[VERSION_KEYS[k]]=bumped(versions[VERSION_KEYS[k]])
            changed.update(fresh)
            payload,records=build_image(out/("build-"+str(len(changed))),studio,versions)
    copy_one(args.public,payload/"publisher.pem")
    run(["dotnet",payload/"launcher/Jindan.Update.Tool.dll","verify-image",payload])
    patches=list(base.get("patches",[])) if base else []
    if args.mode=="installer":
        installer_with_project_client(payload,out/"Jindan-Setup.exe",args.project_drive_client)
    else:
        if not changed: raise ValueError("No changed modules")
        channel=out/"channel";channel.mkdir()
        for module in sorted(changed):
            record=package_transition(payload,module,base["versions"][VERSION_KEYS[module]],versions[VERSION_KEYS[module]],channel,versions["contracts"])
            patches.append(record)
            print(module,record["previous"],"->",record["version"],record["bytes"],"bytes")
        unsigned=out/"listing.json";write(unsigned,dict(schema="jindan-release/1",patches=patches))
        cli=payload/"launcher/Jindan.Update.Tool.dll"
        run(["dotnet",cli,"sign-channel",unsigned,args.private,channel/"channel.json"])
        run(["dotnet",cli,"verify-channel",payload,channel/"channel.json"])
        if args.publish_directory or drive:
            if args.publish_directory and not args.publish_directory.is_dir(): raise ValueError("Publication directory must already exist")
            if input("표시한 패치를 게시하려면 게시 를 입력하세요: ").strip()!="게시": raise SystemExit("게시 취소")
            if drive:
                drive.publish(channel)
            else:
                publish(channel,args.publish_directory)
    write(out/"release-state.json",dict(versions=versions,manifests=records,patches=patches,publicSha256=digest(args.public),
                                       contractHashes=contract_hashes(payload),studioContractHashes=studio_contract_hashes(payload),**QA))

if __name__=="__main__": main()
