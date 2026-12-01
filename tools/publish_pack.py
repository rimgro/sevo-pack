#!/usr/bin/env python3
"""Build component archives and publish pack.json + ZIPs to a GitHub release.

Examples:
  python3 tools/publish_pack.py --repo rimgro/sevo-pack --pack-dir pack
  python3 tools/publish_pack.py --repo rimgro/sevo-pack-private --pack-dir pack --private
  python3 tools/publish_pack.py --repo rimgro/sevo-pack --pack-dir pack --dry-run
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import urllib.request
import zipfile
from pathlib import Path


def run(cmd: list[str], check: bool = True) -> str:
    result = subprocess.run(cmd, capture_output=True, text=True)
    if check and result.returncode != 0:
        sys.stderr.write(result.stdout + result.stderr)
        raise SystemExit(f"command failed: {' '.join(cmd)}")
    return result.stdout.strip()


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def zip_dir(source: Path, target: Path) -> None:
    """Deterministic archive: fixed timestamps and order, so equal content = equal SHA-256."""
    target.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for path in sorted(source.rglob("*")):
            if not path.is_file():
                continue
            info = zipfile.ZipInfo(path.relative_to(source).as_posix(), date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.create_system = 3
            info.external_attr = 0o644 << 16
            archive.writestr(info, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)


def head_size(url: str) -> int:
    try:
        request = urllib.request.Request(url, method="HEAD")
        with urllib.request.urlopen(request, timeout=30) as response:
            return int(response.headers.get("Content-Length") or 0)
    except Exception:
        return 0


def release_assets(repo: str, tag: str) -> dict[str, int]:
    raw = run(["gh", "api", f"repos/{repo}/releases/tags/{tag}"])
    data = json.loads(raw)
    return {asset["name"]: asset["id"] for asset in data.get("assets", [])}


def ensure_release(repo: str, tag: str) -> None:
    exists = subprocess.run(
        ["gh", "release", "view", tag, "-R", repo],
        capture_output=True, text=True)
    if exists.returncode != 0:
        run(["gh", "release", "create", tag, "-R", repo,
             "--title", "Pack", "--notes", "Rolling pack release (assets are rebuilt on every publish)."])


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", required=True, help="owner/repo")
    parser.add_argument("--pack-dir", default="pack")
    parser.add_argument("--tag", default="pack")
    parser.add_argument("--private", action="store_true")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--launcher-repo", default="", help="owner/repo that hosts the launcher release")
    parser.add_argument("--launcher-tag", default="launcher")
    parser.add_argument("--launcher-sha", default="", help="SHA-256 of the published SevoPack.exe")
    parser.add_argument("--launcher-version", default="", help="Launcher version to advertise")
    args = parser.parse_args()

    pack_dir = Path(args.pack_dir).resolve()
    config = json.loads((pack_dir / "components.json").read_text(encoding="utf-8"))
    dist = pack_dir / "dist"
    if dist.exists():
        shutil.rmtree(dist)
    dist.mkdir(parents=True)

    built: list[dict] = []
    for component in config["components"]:
        entry = dict(component)
        entry.pop("dir", None)
        if "dir" in component:
            source = pack_dir / component["dir"]
            if not source.is_dir():
                raise SystemExit(f"missing component dir: {source}")
            name = f"{component['id'].replace('.', '-')}-{component['version']}.zip"
            archive = dist / name
            zip_dir(source, archive)
            entry["sha256"] = sha256(archive)
            entry["size"] = archive.stat().st_size
            entry["_asset"] = name
        else:
            entry.setdefault("sha256", component.get("externalSha256", ""))
            entry.setdefault("size", head_size(component.get("externalUrl", "")))
            entry["url"] = component["externalUrl"]
            entry.pop("externalUrl", None)
            entry.pop("externalSha256", None)
        built.append(entry)

    manifest_name = "pack.private.json" if args.private else "pack.json"
    asset_ids: dict[str, int] = {}

    if not args.dry_run:
        ensure_release(args.repo, args.tag)
        uploads = [str(dist / entry["_asset"]) for entry in built if "_asset" in entry]
        if uploads:
            run(["gh", "release", "upload", args.tag, *uploads, "--clobber", "-R", args.repo])
        asset_ids = release_assets(args.repo, args.tag)

        if args.launcher_repo:
            try:
                launcher_assets = release_assets(args.launcher_repo, args.launcher_tag)
                launcher_id = launcher_assets.get("SevoPack.exe")
                if launcher_id:
                    version = args.launcher_version or run(
                        ["gh", "release", "view", args.launcher_tag, "-R", args.launcher_repo,
                         "--json", "tagName", "--jq", ".tagName"]).lstrip("v")
                    url = (f"https://api.github.com/repos/{args.launcher_repo}/releases/assets/{launcher_id}"
                           if args.private else
                           f"https://github.com/{args.launcher_repo}/releases/download/{args.launcher_tag}/SevoPack.exe")
                    config["launcher"] = {"version": version, "url": url,
                                          "sha256": args.launcher_sha}
            except Exception as exc:  # noqa: BLE001
                print(f"launcher block skipped: {exc}", file=sys.stderr)

    for entry in built:
        asset = entry.pop("_asset", None)
        if asset:
            entry["assetName"] = asset
            if args.private:
                asset_id = asset_ids.get(asset, "DRY")
                entry["url"] = f"https://api.github.com/repos/{args.repo}/releases/assets/{asset_id}"
            else:
                entry["url"] = f"https://github.com/{args.repo}/releases/download/{args.tag}/{asset}"
        entry.setdefault("package", "zip")
        entry.setdefault("target", ".")
        entry.setdefault("default", True)
        entry["private"] = bool(args.private)

    manifest = {
        "schema": 1,
        "name": config["name"],
        "launcher": config.get("launcher"),
        "components": built,
    }
    manifest_path = dist / manifest_name
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    if not args.dry_run:
        run(["gh", "release", "upload", args.tag, str(manifest_path), "--clobber", "-R", args.repo])

    print(f"built {len(built)} components -> {manifest_path}")
    for entry in built:
        print(f"  {entry['id']:<34} {entry['version']:<14} {entry.get('size', 0):>10}  {entry['url']}")


if __name__ == "__main__":
    main()
