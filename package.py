"""Build and verify the standalone serverfilters mod (server DLL + LECE client DLL)."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parent


def run(cmd, **kwargs):
    print("+", " ".join(str(x) for x in cmd))
    subprocess.run(cmd, check=True, **kwargs)


def find_client_sdk(server: Path, explicit: str | None) -> Path | None:
    candidates: list[Path] = []
    if explicit:
        candidates.append(Path(explicit))
    env = os.environ.get("LOCALEXILE_CLIENT_SDK_DLL", "").strip()
    if env:
        candidates.append(Path(env))
    candidates += [
        server.parent / "WinClient" / "Client" / "nativemods-host" / "LocalExile.Client.Sdk.dll",
        server / "Client" / "nativemods-host" / "LocalExile.Client.Sdk.dll",
    ]
    for path in candidates:
        if path.is_file():
            return path.resolve()
    return None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, default=ROOT.parent / "LocalExile")
    parser.add_argument("--archives", type=Path, default=ROOT.parent / "Archives")
    parser.add_argument("--tag", help="reject a release tag that differs from mod.json")
    parser.add_argument("--client-sdk-dll", help="path to LocalExile.Client.Sdk.dll (hostdll build)")
    parser.add_argument(
        "--native-mods-root",
        type=Path,
        help="LocalExile-ClientExtender source checkout (project build)",
    )
    args = parser.parse_args()

    server = args.server.resolve()
    archives = args.archives.resolve()
    checker = archives / "catalogue" / "discover.py"
    if not checker.is_file():
        parser.error("point --archives at a checkout of LocalExile/Archives")

    check = [sys.executable, str(checker), "check", "--local", str(ROOT)]
    subprocess.run(check, check=True)

    manifest = ROOT / "mod.json"
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    mod_id, version = data["id"], data["version"]
    if mod_id == "replace-me":
        parser.error("personalize the manifest first")
    if args.tag is not None and args.tag != f"{mod_id}-v{version}":
        parser.error(f"expected tag {mod_id}-v{version}")

    root_projects = sorted(p.name for p in ROOT.glob("*.csproj") if p.is_file())
    if root_projects:
        parser.error(f"move {', '.join(root_projects)} into Server/")
    server_dir = ROOT / "Server"
    server_projects = sorted(p for p in server_dir.glob("*.csproj") if p.is_file())
    if len(server_projects) != 1:
        parser.error("put exactly one .csproj in Server/")
    project = server_projects[0]
    if project.name != f"{mod_id}.csproj":
        parser.error(f"rename Server/{project.name} to Server/{mod_id}.csproj")

    run([
        "dotnet", "build", str(project), "-c", "Release", "-nodeReuse:false", "-p:Precompile=false",
        f"-p:LocalExileRoot={server}",
    ])
    server_assembly = data.get("assembly") or f"{mod_id}.dll"
    server_dll = server_dir / "bin" / "Release" / "net10.0" / server_assembly
    if not server_dll.is_file():
        parser.error(f"expected compiled server assembly {server_dll}")

    client_info = data.get("nativeClient") or {}
    client_assembly = client_info.get("assembly")
    client_dll = None
    with TemporaryDirectory(dir=ROOT) as temp:
        temp = Path(temp)
        if client_assembly:
            client_dir = ROOT / "Client"
            clients = sorted(p for p in client_dir.glob("*.csproj") if p.is_file())
            if len(clients) != 1:
                parser.error("nativeClient.assembly is set, so Client/ needs exactly one .csproj")
            client_out = temp / "client"
            build = [
                "dotnet", "build", str(clients[0]), "-c", "Release", "-nodeReuse:false", "-p:Precompile=false",
                f"-p:ModClientOutput={client_out}{os.sep}",
            ]
            if args.native_mods_root:
                build.append(f"-p:NativeModsRoot={args.native_mods_root.resolve()}")
            else:
                sdk = find_client_sdk(server, args.client_sdk_dll)
                if sdk is None:
                    parser.error("no LocalExile.Client.Sdk.dll found; pass --client-sdk-dll or --native-mods-root")
                build.append(f"-p:ClientSdkDll={sdk}")
            run(build)
            client_dll = client_out / client_assembly
            if not client_dll.is_file():
                parser.error(f"expected compiled client assembly {client_dll}")

        files: list[tuple[Path, str]] = [(manifest, manifest.name)]
        settings = ROOT / "settings.json"
        if settings.is_file():
            files.append((settings, settings.name))
        icon = ROOT / "icon.png"
        if icon.is_file():
            files.append((icon, icon.name))
        license_file = ROOT / "LICENSE-NeverSink.txt"
        if license_file.is_file():
            files.append((license_file, license_file.name))
        files.append((server_dll, server_dll.name))
        if client_dll is not None:
            files.append((client_dll, client_assembly))

        output = ROOT / "out"
        output.mkdir(exist_ok=True)
        package = temp / f"{mod_id}-{version}.zip"
        with ZipFile(package, "w", ZIP_DEFLATED) as archive:
            for source, name in files:
                archive.write(source, name)
        subprocess.run([*check, "--zip", str(package)], check=True)

        digest = sha256(package.read_bytes()).hexdigest()
        destination = output / package.name
        checksum = output / (package.name + ".sha256")
        tmp_zip = destination.with_name(destination.name + ".tmp")
        tmp_sha = checksum.with_name(checksum.name + ".tmp")
        old_zip = destination.read_bytes() if destination.is_file() else None
        old_sha = checksum.read_bytes() if checksum.is_file() else None
        try:
            shutil.copyfile(package, tmp_zip)
            tmp_sha.write_text(digest + "\n", encoding="ascii")
            os.replace(tmp_zip, destination)
            os.replace(tmp_sha, checksum)
        except BaseException:
            if old_zip is not None:
                destination.write_bytes(old_zip)
            else:
                destination.unlink(missing_ok=True)
            if old_sha is not None:
                checksum.write_bytes(old_sha)
            else:
                checksum.unlink(missing_ok=True)
            raise
        finally:
            tmp_zip.unlink(missing_ok=True)
            tmp_sha.unlink(missing_ok=True)
        print(f"Verified {destination} and {checksum.name}")


if __name__ == "__main__":
    try:
        main()
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
