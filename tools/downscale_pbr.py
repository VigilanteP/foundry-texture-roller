#!/usr/bin/env python3
"""Bundle builder: standard-PBR sets, downscaled, nothing repacked.

Usage: downscale_pbr.py <src_root> <out_root> [size]

Copies each material's Color/Normal/Roughness/Metalness/Displacement/
Emission maps (GL normal preferred, DX only as fallback) into
<out>/<Category>/<Pretty Name>_<Map>.png at <= size px (Lanczos).
Output is exactly what a user would drop into Library~ themselves —
the bundle doubles as format documentation. Preview images are skipped
(unused by the mod).
"""
import os
import re
import sys

from PIL import Image

SIZE = int(sys.argv[3]) if len(sys.argv) > 3 else 512
KEEP = ("Color", "NormalGL", "Roughness", "Metalness", "Displacement", "Emission",
        "AmbientOcclusion")   # AO multiplies into the albedo bake at cache time


def pretty(asset_id):
    s = re.sub(r"(?<=[a-z])(?=[A-Z])", " ", asset_id)
    return re.sub(r"(?<=[A-Za-z])(?=[0-9])", " ", s)


def slugify(s):
    s = "".join(c if c.isalnum() else "_" for c in s.lower())
    return re.sub("_+", "_", s).strip("_")


def main():
    src_root, out_root = sys.argv[1], sys.argv[2]
    # ambientCG publishes physical dimensions per asset (sizes.json,
    # centimeters [X, Y]; [0, 0] = unknown). Known sizes become per-slug
    # `span` config entries so world-anchored sampling uses each scan's
    # REAL size; unknowns fall back to whatever category/root span the
    # library sets. Cap 4m: the density floor at 2K sources.
    sizes_path = os.path.join(src_root, "sizes.json")
    sizes = {}
    if os.path.exists(sizes_path):
        import json
        sizes = json.load(open(sizes_path))
    done = 0
    for cat in sorted(os.listdir(src_root)):
        cdir = os.path.join(src_root, cat)
        if not os.path.isdir(cdir):
            continue
        out_cat = os.path.join(out_root, cat.replace("-", " ").title())
        spans = []
        for asset in sorted(os.listdir(cdir)):
            adir = os.path.join(cdir, asset)
            if not os.path.isdir(adir):
                continue
            files = os.listdir(adir)
            name = pretty(asset)
            os.makedirs(out_cat, exist_ok=True)
            size_cm = sizes.get(asset, [0, 0])
            if size_cm[0] > 0:
                spans.append((slugify(name), min(4.0, size_cm[0] / 100.0)))
            wrote = False
            have_gl = any("_normalgl." in f.lower() for f in files)
            for f in files:
                low = f.lower()
                kind = next((k for k in KEEP if "_" + k.lower() + "." in low), None)
                if kind is None:
                    continue
                if kind == "NormalGL" and not have_gl:
                    continue
                if "_normaldx." in low and have_gl:
                    continue
                img = Image.open(os.path.join(adir, f))
                if max(img.size) > SIZE:
                    sc = SIZE / max(img.size)
                    img = img.resize((max(1, round(img.size[0] * sc)),
                                      max(1, round(img.size[1] * sc))), Image.LANCZOS)
                suffix = "NormalDX" if "_normaldx." in low else kind
                img.save(os.path.join(out_cat, f"{name}_{suffix}.png"))
                wrote = True
            if wrote:
                done += 1
        if spans:
            with open(os.path.join(out_cat, "config.ini"), "w") as cfg:
                cfg.write("# per-texture world-anchored spans from ambientCG's published\n"
                          "# physical dimensions (meters, horizontal size)\n")
                for slug, span in spans:
                    cfg.write(f"\n[{slug}]\nspan = {span:g}\n")
    print(f"DONE: {done} materials")


if __name__ == "__main__":
    main()

