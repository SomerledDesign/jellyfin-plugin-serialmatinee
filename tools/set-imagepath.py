#!/usr/bin/env python3
"""Add "imagePath" to meta.json inside a JPRM plugin zip.

JPRM copies the image named by build.yaml "image" into the zip and records it as
"image" in meta.json, which is only used for the plugin catalog. Jellyfin itself
shows a plugin image on Dashboard > Plugins only when the installed meta.json has
"imagePath" pointing at an image file in the plugin folder. Run after
"jprm plugin build":  python3 tools/set-imagepath.py artifacts/serialmatinee_X.zip
"""
import hashlib
import json
import os
import sys
import zipfile


def main(strZip: str) -> int:
    with zipfile.ZipFile(strZip) as z:
        lstEntries = [(i, z.read(i.filename)) for i in z.infolist()]
    dicFiles = {i.filename: b for i, b in lstEntries}
    meta = json.loads(dicFiles["meta.json"])
    strImage = meta.get("image")
    if not strImage or strImage not in dicFiles:
        print("no image in zip; nothing to do", file=sys.stderr)
        return 1
    meta["imagePath"] = strImage
    strTmp = strZip + ".tmp"
    with zipfile.ZipFile(strTmp, "w", zipfile.ZIP_DEFLATED) as z:
        for info, b in lstEntries:
            if info.filename == "meta.json":
                b = json.dumps(meta, sort_keys=True, indent=4).encode()
            z.writestr(info, b)
    os.replace(strTmp, strZip)
    # Keep the md5 checksum file that JPRM writes beside the zip in step.
    strMd5 = hashlib.md5(open(strZip, "rb").read()).hexdigest()
    if os.path.exists(strZip + ".md5sum"):
        with open(strZip + ".md5sum", "w") as fh:
            fh.write(strMd5 + " *" + os.path.basename(strZip) + "\n")
    print(f"imagePath={strImage} set in {strZip}; md5 {strMd5}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
