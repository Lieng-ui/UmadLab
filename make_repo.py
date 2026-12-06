"""Rebuild pluginmaster.json + UmadLab/latest.zip from a packaged plugin zip.

Usage:
    python make_repo.py --base-url https://cdn.jsdelivr.net/gh/<user>/<repo>@v1.2.3.4 \
                        --zip D:\\download\\UmadLab-1.2.3.4-local-YYYYMMDD.zip

The base URL is where the repo is served from; downloads are expected at
<base-url>/UmadLab/latest.zip.

AssemblyVersion is NOT hardcoded here: it is read from the source project's
<Version> and cross-checked against the manifest inside the zip, so the manifest,
the download tag and the packaged binary cannot silently drift apart.
"""

import argparse
import hashlib
import io
import json
import os
import re
import shutil
import time
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
SRC_CSPROJ = r"D:\DSH-Workspace\UmadLab\AnoMech\AnoMech.csproj"

PLUGIN = {
    "Author": "Lieng-ui",
    "Name": "UmadLab",
    "Punchline": "绝妖星练习实验室：P1–P5 完整串联、国服野队打法。",
    "Description": (
        "AnoMech 的分支版本（AGPL-3.0，原作者 Anomek）。针对绝妖星做了 P1–P5 场景串联，"
        "补充 AnoMech 所有未收录的机制，使 AI 队友采取国服野队走位，可在串联器配置倒计时，自动存档/读档。"
        " Spawns fake party members and bosses client-side so you can practice raid mechanics without a full party."
    ),
    "InternalName": "UmadLab",
    "RepoUrl": "https://github.com/Lieng-ui/UmadLab",
    "ApplicableVersion": "any",
    "Tags": ["umad", "ultimate", "practice", "simulator", "kefka"],
    "DalamudApiLevel": 15,
    "IsHide": False,
    "IsTestingExclusive": False,
    "DownloadCount": 0,
}


def source_version() -> str:
    text = io.open(SRC_CSPROJ, encoding="utf-8-sig").read()
    m = re.search(r"<Version>\s*([0-9]+(?:\.[0-9]+)+)\s*</Version>", text)
    if not m:
        raise SystemExit(f"<Version> not found in {SRC_CSPROJ}")
    return m.group(1)


def zip_manifest_version(zip_path: str) -> str:
    with zipfile.ZipFile(zip_path) as f:
        data = json.loads(f.read("UmadLab.json").decode("utf-8"))
    return str(data.get("AssemblyVersion", ""))


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base-url", required=True, help="https URL that serves the repo directory")
    ap.add_argument("--zip", required=True, help="packaged plugin zip to publish as latest.zip (must be explicit - the old DEFAULT_ZIP was a stale 0.1.0.0 package)")
    ap.add_argument("--version", default=None, help="override version; defaults to the source <Version>")
    ap.add_argument("--min-dalamud", default="15.0.3.4")
    args = ap.parse_args()

    version = args.version or source_version()
    inside = zip_manifest_version(args.zip)
    if inside != version:
        raise SystemExit(
            f"version mismatch: pluginmaster would say {version} but the zip's "
            f"UmadLab.json says {inside}. Rebuild the package."
        )

    payload_dir = os.path.join(HERE, "UmadLab")
    os.makedirs(payload_dir, exist_ok=True)
    latest = os.path.join(payload_dir, "latest.zip")
    shutil.copy2(args.zip, latest)

    with open(latest, "rb") as fh:
        digest = hashlib.sha256(fh.read()).hexdigest().upper()

    download = args.base_url.rstrip("/") + "/UmadLab/latest.zip"

    entry = dict(PLUGIN)
    entry["AssemblyVersion"] = version
    entry["MinimumDalamudVersion"] = args.min_dalamud
    entry["DownloadLinkInstall"] = download
    entry["DownloadLinkUpdate"] = download
    entry["DownloadLinkTesting"] = download
    entry["LastUpdate"] = int(time.time())

    master = os.path.join(HERE, "pluginmaster.json")
    io.open(master, "w", encoding="utf-8").write(
        json.dumps([entry], ensure_ascii=False, indent=2) + "\n"
    )

    print("version    :", version, "(zip manifest matches)")
    print("latest.zip :", latest, "{:,} B".format(os.path.getsize(latest)))
    print("sha256     :", digest)
    print("download   :", download)
    print("pluginmaster.json written:", master)
    print()
    print("仓库地址（交给用户填进 /xlsettings → 第三方仓库）:")
    print("   ", args.base_url.rstrip("/") + "/pluginmaster.json")


if __name__ == "__main__":
    main()
