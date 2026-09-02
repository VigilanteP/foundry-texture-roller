#!/usr/bin/env python3
"""Build meshes/<ident>.obj for the per-pixel tint-mask era.

Successor to mask_split.py: no triangle classification, no boundary
subdivision — the convergence shader samples each part's _TintMask
per-pixel, so the mesh ships RAW geometry with its ORIGINAL atlas UVs
and per-part submesh groups. Vertex counts return to raw prefab sizes
(pillar_iii: 119k subdivided -> ~1k raw).

Consumes out/raw/parts.json + out/raw/<ident>__part<N>.obj from
extract_meshes.py. Per part:
  - foreign shader (window glass): OMITTED — the game renders glass on
    its own always-on visual; a copy would stack translucent layers
  - tint-masked paint-shader parts: mode 'mask' — per-pixel composite
    (the shader's dark gate keeps near-black texels vanilla there)
  - MASKLESS near-black materials: mode 'atlas' — they must ride the
    composite path (black mask = pure vanilla) because plain paint mode
    never samples the atlas, so the dark gate can't reach them
  - other unmasked paint-shader parts: mode 'paint' — fully ours,
    cheap, instancing-friendly

Groups are emitted as "g p:<mode>:<GO name>#<slot>"; the runtime binds
each submesh to its prefab material's _MainTex/_TintMask via
MaterialPropertyBlock. Shapes with only 'atlas' parts are skipped
(nothing paintable). The wall/AC/chimney exclusions of the subdivision
era are gone — per-pixel masking has no boundary artifacts and no vert
cost.
"""
import json
import os

HERE = os.path.dirname(os.path.abspath(__file__))
RAW = os.path.join(HERE, "out", "raw")
OUT = os.path.join(HERE, "..", "meshes")

PAINT_SHADER = "Custom/DefaultFoundryShader"

# maskless near-black materials: paint mode would texture them fully
# (no atlas sample = no dark gate), so they take the composite path
# with a black mask instead — pure vanilla albedo
DARK_MASKLESS_MATERIALS = {"Base_bldg_set_truss_black_mat"}


def mode_for(part):
    if part["shader"] != PAINT_SHADER:
        return None                      # glass etc: omit entirely
    if part["tintMask"]:
        return "mask"
    return "atlas" if part["material"] in DARK_MASKLESS_MATERIALS else "paint"


def process(ident, parts, out_path):
    verts, uvs, norms = [], [], []
    groups = []          # (tag, [face lines with global indices])
    paintable = False
    for part in parts:
        mode = mode_for(part)
        if mode is None:
            continue
        if mode != "atlas":
            paintable = True
        vbase, tbase, nbase = len(verts), len(uvs), len(norms)
        faces = []
        for line in open(os.path.join(RAW, part["file"])):
            t = line.split()
            if not t:
                continue
            if t[0] == "v":
                verts.append(line.rstrip())
            elif t[0] == "vt":
                uvs.append(line.rstrip())
            elif t[0] == "vn":
                norms.append(line.rstrip())
            elif t[0] == "f":
                corners = []
                for w in t[1:4]:
                    idx = w.split("/")
                    vi = int(idx[0]) + vbase
                    ti = (int(idx[1]) if len(idx) > 1 and idx[1] else int(idx[0])) + tbase
                    ni = (int(idx[2]) if len(idx) > 2 and idx[2] else int(idx[0])) + nbase
                    corners.append(f"{vi}/{ti}/{ni}")
                faces.append("f " + " ".join(corners))
        if faces:
            groups.append((f"p:{mode}:{part['go']}#{part.get('slot', 0)}", faces))

    if not paintable or not groups:
        return None

    with open(out_path, "w") as f:
        f.write(f"# merge-shapes {ident} (raw geometry, atlas UVs)\n")
        f.write("\n".join(verts) + "\n")
        f.write("\n".join(uvs) + "\n")
        f.write("\n".join(norms) + "\n")
        for tag, faces in groups:
            f.write(f"g {tag}\n")
            f.write("\n".join(faces) + "\n")
    return len(verts), len(groups)


def main():
    os.makedirs(OUT, exist_ok=True)
    parts_index = json.load(open(os.path.join(RAW, "parts.json")))
    for ident in sorted(parts_index):
        res = process(ident, parts_index[ident], os.path.join(OUT, ident + ".obj"))
        if res is None:
            print(f"{ident}: nothing paintable (skipped)")
            continue
        nv, ng = res
        print(f"{ident}: {nv} verts / {ng} part(s)")


if __name__ == "__main__":
    main()
