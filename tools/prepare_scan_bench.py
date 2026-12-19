#!/usr/bin/env python3
"""Copies a client build and fits the copy for the scan benchmark (`make bench-scans`).

The Surveyor, the example ship of parts a module run flies, carries every scanner. The copy shortens each
scanner's scan and cooldown, block and part alike (the Prospector's block scanners are left in step for captures), so a short run
completes many scans instead of one. The build the copy was made from is never written to.

Usage: prepare_scan_bench.py <client build folder> <folder for the copy>
"""
import json
import shutil
import sys
from pathlib import Path

SCANNERS = ["gasScanner", "asteroidScanner", "asteroidLocator"]
SCAN_SECONDS = 0.5
COOLDOWN_SECONDS = 1


def main() -> None:
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    source, target = Path(sys.argv[1]), Path(sys.argv[2])
    if not (source / "content").is_dir():
        raise SystemExit(f"{source} is not a client build: it has no content folder")
    if target.exists():
        shutil.rmtree(target)
    shutil.copytree(source, target)

    blocks_path = target / "content" / "blocks" / "blocks.json"
    catalogue = json.loads(blocks_path.read_text())
    for scanner in SCANNERS:
        module = catalogue["blocks"][scanner]["module"]
        module["scanSeconds"] = SCAN_SECONDS
        module["cooldownSeconds"] = COOLDOWN_SECONDS
    blocks_path.write_text(json.dumps(catalogue, indent=2) + "\n")

    # A scanner part names its own figures: every part that has them, of every size.
    parts_path = target / "content" / "parts" / "industrial.json"
    parts = json.loads(parts_path.read_text())
    fitted = 0
    for part in parts["parts"]:
        if "scanner" in part:
            part["scanner"]["scanSeconds"] = SCAN_SECONDS
            part["scanner"]["cooldownSeconds"] = COOLDOWN_SECONDS
            fitted += 1
    if fitted == 0:
        raise SystemExit(f"{parts_path} has no scanner part")
    parts_path.write_text(json.dumps(parts, indent=2) + "\n")
    print(f"scan benchmark build: {target}")


if __name__ == "__main__":
    main()
