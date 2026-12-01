#!/usr/bin/env python3
"""Build a self-contained friend bundle: launcher + public components + offline manifest."""
from __future__ import annotations

import argparse
import json
import shutil
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_MANIFEST = "https://github.com/rimgro/sevo-pack/releases/download/pack/pack.json"
DEFAULT_LAUNCHER = "https://github.com/rimgro/sevo-pack/releases/download/launcher/SevoPack.exe"

README = """SEVO PACK — Starship EVO 26w47a
================================

1. Распакуй ВСЮ папку (не запускай exe прямо из ZIP — Windows распакует его во временную папку).
2. Запусти SevoPack.exe.
3. SmartScreen: «Подробнее» -> «Выполнить в любом случае» (бинарник не подписан).
4. Укажи папку с Starship EVO.exe (обычно ...\\steamapps\\common\\Starship EVO),
   отметь нужные компоненты и нажми «Обновить всё».
5. Дальше запускай игру кнопкой «Играть» или как обычно.

Что ставится:
  * BepInEx 5.4.23.6 — загрузчик модов;
  * Inventory Sync Fix — склады и конвейеры, меньше фризов у хоста;
  * Multiplayer Fix — залипший инвентарь, сейвы при закрытии и при киске;
  * Assembler Tooltip — опционально, по умолчанию выключен.

Важно:
  * Моды собраны под сборку 26w47a. На другой версии игры они сами отключатся
    (в логе BepInEx будет предупреждение) — это защита, а не поломка.
  * Папка pack рядом с exe — оффлайн-копия. Если GitHub недоступен, лаунчер
    поставит компоненты из неё.
  * Сохранения игра не трогает.
  * Steam-фикс в этот архив НЕ входит.
"""


def fetch(url: str, target: Path) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    if not url.startswith(("http://", "https://")):
        shutil.copy(url, target)
        return
    sep = "&" if "?" in url else "?"
    request = urllib.request.Request(f"{url}{sep}cb={__import__('time').time_ns()}",
                                     headers={"User-Agent": "SevoPack-bundler/1.0"})
    with urllib.request.urlopen(request, timeout=120) as response, target.open("wb") as out:
        shutil.copyfileobj(response, out)


def asset_name(component: dict) -> str:
    if component.get("assetName"):
        return component["assetName"]
    name = component["url"].split("?")[0].rstrip("/").split("/")[-1]
    return name or f"{component['id']}.zip"


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--manifest", default=DEFAULT_MANIFEST)
    parser.add_argument("--launcher", default=DEFAULT_LAUNCHER)
    parser.add_argument("--out", default=str(ROOT / "dist" / "SevoPack-friend.zip"))
    parser.add_argument("--work", default="")
    args = parser.parse_args()

    work = Path(args.work) if args.work else Path(tempfile.mkdtemp(prefix="sevo-bundle-"))
    bundle = work / "SevoPack"
    if bundle.exists():
        shutil.rmtree(bundle)
    (bundle / "pack" / "assets").mkdir(parents=True)

    manifest_path = work / "pack.json"
    fetch(args.manifest, manifest_path)
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    manifest.pop("launcher", None)  # offline bundle does not self-update from itself

    for component in manifest["components"]:
        name = asset_name(component)
        target = bundle / "pack" / "assets" / name
        print(f"  {component['id']:<34} {name}")
        fetch(component["url"], target)
        component["url"] = f"assets/{name}"
        component["assetName"] = name
        component["size"] = target.stat().st_size

    (bundle / "pack" / "pack.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    print("  launcher")
    fetch(args.launcher, bundle / "SevoPack.exe")
    (bundle / "README.txt").write_text(README, encoding="utf-8")

    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for path in sorted(bundle.rglob("*")):
            if path.is_file():
                info = zipfile.ZipInfo(f"SevoPack/{path.relative_to(bundle).as_posix()}",
                                       date_time=(1980, 1, 1, 0, 0, 0))
                info.compress_type = zipfile.ZIP_DEFLATED
                info.create_system = 3
                info.external_attr = 0o644 << 16
                archive.writestr(info, path.read_bytes(),
                                 compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)

    size = out.stat().st_size
    print(f"\n{out}  ({size / (1024 * 1024):.1f} MB)")
    if not args.work:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    main()
