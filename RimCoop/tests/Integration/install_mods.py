"""Clones mods into the QA test game (used by tests/Integration/run.sh for QA_MODS).

Usage: install_mods.py DEST_MODS_DIR WORKSHOP_DIR GAME_MODS_DIR PACKAGE_ID...
Each mod folder is found by the root <packageId> of its About/About.xml (not a dependency's) and
cloned with APFS copy-on-write (cp -c); folders already present are kept.
"""
import os
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET


def main() -> int:
    dest, roots, wanted = sys.argv[1], sys.argv[2:4], [w.lower() for w in sys.argv[4:]]
    found = {}
    for root in roots:
        if not os.path.isdir(root):
            continue
        for d in sorted(os.listdir(root)):
            try:
                pid = (ET.parse(os.path.join(root, d, "About", "About.xml")).getroot().findtext("packageId") or "").strip().lower()
            except Exception:
                continue
            if pid and pid not in found:
                found[pid] = os.path.join(root, d)
    missing = [w for w in wanted if w not in found]
    if missing:
        print("QA_MODS not found: " + " ".join(missing))
        return 1
    os.makedirs(dest, exist_ok=True)
    for w in wanted:
        target = os.path.join(dest, os.path.basename(found[w]))
        if not os.path.isdir(target):
            if subprocess.call(["cp", "-cR", found[w], target]) != 0:
                shutil.copytree(found[w], target)
    return 0


if __name__ == "__main__":
    sys.exit(main())
