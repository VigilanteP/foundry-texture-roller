#!/usr/bin/env python3
"""Clean the vanilla tint masks our mask-mode parts composite against.

A part in mask mode shows our texture where the vanilla _TintMask is white
and the vanilla atlas where it is black. The masks exist to keep glass and
dark trim vanilla, but they also carry the atlas's painted wear: small black
chips (scratches, chipped paint) scattered through otherwise tintable
panels. Composited, each chip shows a speck of vanilla, orange-edged on the
window set. This tool removes black islands below a size threshold and keeps
everything larger exactly as authored, including its anti-aliased edges.

Scope: only the base building sets (CLEAN_PREFIXES). There every small
island is wear. The office furniture masks also have small islands, but they
are deliberate hardware: screw heads, drawer corners, the plaque mecha's eye.
Size alone can't tell those from scratches, so those masks stay as authored.

For every mask-mode tag in meshes/*.obj ("mask:<GameObject>#<slot>") it
finds the renderer in the game bundle, the material in that slot, and its
_TintMask texture, once per unique texture. Output: meshes/masks/<texture
name>.png, which Shapes loads in place of the vanilla mask when present.

  clean_masks.py [--min-area N] [--report]   (run with the UnityPy python)
--report prints island-size statistics and writes before/after previews to
the scratch dir instead of meshes/masks.
"""
import os, re, sys, glob
import numpy as np
from PIL import Image
from scipy import ndimage
import UnityPy

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BUNDLE = "/games/SteamLibrary/steamapps/common/FOUNDRY/foundry_Data/StreamingAssets/AssetBundles/foundry_main_bundle"
MIN_AREA = int(sys.argv[sys.argv.index("--min-area") + 1]) if "--min-area" in sys.argv else 4000
REPORT = "--report" in sys.argv
OUT = os.path.join(ROOT, "meshes", "masks")
CLEAN_PREFIXES = ("Base_bldg_set_",)

wanted = set()   # (go_name, slot)
for obj in glob.glob(os.path.join(ROOT, "meshes", "*.obj")):
    for line in open(obj):
        m = re.match(r"^g p:mask:(.+)#(\d+)\s*$", line)
        if m: wanted.add((m.group(1), int(m.group(2))))

env = UnityPy.load(BUNDLE)
masks = {}   # texture name -> (texture object, set of parts)
for o in env.objects:
    if o.type.name != "GameObject": continue
    go = o.read()
    slots = [s for (n, s) in wanted if n == go.m_Name]
    if not slots: continue
    for c in go.m_Component:
        comp = c.component.read() if hasattr(c, "component") else c.read()
        if comp.object_reader.type.name != "MeshRenderer": continue
        for slot in slots:
            if slot >= len(comp.m_Materials): continue
            mat = comp.m_Materials[slot].read()
            for k, v in mat.m_SavedProperties.m_TexEnvs:
                if k == "_TintMask" and v.m_Texture and v.m_Texture.path_id:
                    tx = v.m_Texture.read()
                    entry = masks.setdefault(tx.m_Name, [tx, set(), None])
                    entry[1].add(f"{go.m_Name}#{slot}")
                    for k2, v2 in mat.m_SavedProperties.m_TexEnvs:
                        if k2 == "_MainTex" and v2.m_Texture and v2.m_Texture.path_id and entry[2] is None:
                            entry[2] = v2.m_Texture.read()


def clean(m):
    black = m < 0.5
    lab, n = ndimage.label(black, structure=np.ones((3, 3)))
    areas = ndimage.sum(black, lab, range(1, n + 1))
    small = np.where(areas < MIN_AREA)[0] + 1
    removed = np.isin(lab, small)
    kept_black = black & ~removed
    fringe = ndimage.binary_dilation(removed, iterations=3) & ~ndimage.binary_dilation(kept_black, iterations=1)
    out = m.copy(); out[removed | fringe] = 1.0
    return out, areas, small, removed

os.makedirs(OUT, exist_ok=True)
scratch = os.environ.get("SCRATCH", "/tmp")
for name, (tx, parts, atlas) in sorted(masks.items()):
    if not name.startswith(CLEAN_PREFIXES):
        print(f"{name}: kept as authored (out of scope)"); continue
    img = tx.image.convert("RGB")
    m = np.asarray(img, np.float32)[..., 0] / 255
    out, areas, small, removed = clean(m)
    big = np.sort(areas[areas >= MIN_AREA])
    print(f"{name} {img.width}x{img.height} parts={len(parts)}: islands {len(areas)}, "
          f"removed {len(small)} (largest removed {int(areas[small-1].max()) if len(small) else 0} px), "
          f"kept {len(big)} (smallest kept {int(big[0]) if len(big) else 0} px)")
    if REPORT:
        hist = np.histogram(areas, bins=[0, 50, 200, 1000, 4000, 16000, 64000, 1e12])[0]
        print("   area histogram [<50,<200,<1k,<4k,<16k,<64k,>=64k]:", hist.tolist())
        prev = np.stack([out * 255] * 3, -1).astype("uint8"); prev[removed] = (255, 0, 0)
        Image.fromarray(prev).resize((1024, 1024), Image.NEAREST).save(f"{scratch}/mask-{name}.png")
    elif len(small) == 0:
        print("   nothing to remove; vanilla mask used as is")
    else:
        v = (out * 255).round().astype("uint8")
        Image.fromarray(np.stack([v, v, v], -1)).save(os.path.join(OUT, name + ".png"), optimize=True)
print(f"{len(masks)} mask textures for {len(wanted)} mask-mode parts")
