"""Finds the folders of the mods in a mod list (.rml or ModsConfig.xml), for tools/modinspect.

Usage: python3 -I tools/modinspect/modmap.py LIST [--dlls]
Prints "packageId<TAB>folder" for every mod of the list (MISSING when not installed); with --dlls,
"packageId<TAB>dll" for every assembly the mod loads in RimWorld 1.6 (1.6 / v1.6 folders when the mod has
them, otherwise its root Assemblies folder; Harmony, the Multiplayer API and common libraries are skipped).
A folder is matched by the root <packageId> of About/About.xml, not by a dependency's packageId.
Searched: the Steam Workshop folder and the game's Mods folder (macOS Steam paths).
"""
import os
import re
import sys
import xml.etree.ElementTree as ET

ROOTS = [
    os.path.expanduser("~/Library/Application Support/Steam/steamapps/workshop/content/294100"),
    os.path.expanduser("~/Library/Application Support/Steam/steamapps/common/RimWorld/RimWorldMac.app/Mods"),
]
SKIP = re.compile(r"(0harmony|0multiplayerapi|harmonylib|newtonsoft|unityengine|system\.|meta\.numerics|tomlyn|litenetlib|restsharp|netstandard|colormine|versionfrommanifest|0prepatcher|modrequestapi|hugslogpublisher|lunarframework|lunarloader)", re.I)


def installed():
    found = {}
    for root in ROOTS:
        if not os.path.isdir(root):
            continue
        for d in sorted(os.listdir(root)):
            try:
                pid = (ET.parse(os.path.join(root, d, "About", "About.xml")).getroot().findtext("packageId") or "").strip().lower()
            except Exception:
                continue
            if pid and pid not in found:
                found[pid] = os.path.join(root, d)
    return found


def wanted(path):
    root = ET.parse(path).getroot()
    ids = root.find("modList/ids")
    if ids is None:
        ids = root.find("activeMods")
    return [li.text.strip().lower() for li in ids if li.text]


def dlls(folder):
    out = []
    for root, _, files in os.walk(folder):
        rel = os.path.relpath(root, folder)
        versions = [p for p in rel.split(os.sep) if re.fullmatch(r"v?1\.\d", p)]
        if versions and versions[0].lstrip("v") != "1.6":
            continue
        if not (root.endswith("Assemblies") or "Components" in root):
            continue
        out += [os.path.join(root, f) for f in files if f.endswith(".dll") and not SKIP.match(f)]
    v16 = [x for x in out if re.search(r"/v?1\.6/", x)]
    return v16 or out


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 1
    found = installed()
    for pid in wanted(sys.argv[1]):
        folder = found.get(pid)
        if "--dlls" in sys.argv:
            for d in dlls(folder) if folder else []:
                print(pid + "\t" + d)
        else:
            print(pid + "\t" + (folder or "MISSING"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
