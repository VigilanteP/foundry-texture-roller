#!/usr/bin/env python3
"""Extract the 14 vanilla decor-shape meshes from foundry_main_bundle.

Walks each shape prefab's GameObject hierarchy, exports every MeshFilter
mesh as OBJ into out/raw/. Run with the UnityPy venv python.
Companion: box_project.py rewrites the UVs for full-frame tiling textures.
"""
import os, sys

import UnityPy
from UnityPy.export import MeshExporter

BUNDLE = "/games/SteamLibrary/steamapps/common/FOUNDRY/foundry_Data/StreamingAssets/AssetBundles/foundry_main_bundle"
OUT = os.path.join(os.path.dirname(__file__), "out", "raw")

# identifier -> prefab root GameObject name: auto-enumerated from the
# game's BuildableObjectTemplate YAMLs — every _base_decor_* except
# windows (mixed glass+frame meshes; a single-material roll would brick
# the glass — excluded until per-part material handling exists).
import glob as _glob
import re as _re
TEMPL = "/games/SteamLibrary/steamapps/common/FOUNDRY/foundry_Data/StreamingAssets/Templates/BuildableObjectTemplate"
SHAPES = {}
# paintable buildable shapes with prepared meshes: the decor family plus
# the stairs family (_base_stairs_* and _base_walkway_stairs) — both are
# paintable and share the same visualSM/setColor plumbing. Any new
# prefix added here must also be added to the runtime rollable-shape
# gate (Shapes.IsRollableShape).
_PATTERNS = ["_base_decor_*.yaml", "_base_stairs_*.yaml", "_base_walkway_stairs.yaml",
             "_base_office_decor_*.yaml", "_base_railings_*.yaml"]
for _pat in _PATTERNS:
    for _f in sorted(_glob.glob(os.path.join(TEMPL, _pat))):
        _ident = os.path.basename(_f)[:-5]
        _m = _re.search(r"prefabOnDisk: \S+/([^/|]+)\.prefab", open(_f).read())
        if _m:
            SHAPES[_ident] = _m.group(1)
print(f"enumerated {len(SHAPES)} paintable shapes")

def component_objs(go):
    for comp in go.m_Component:
        ref = comp.component if hasattr(comp, "component") else comp[1]
        obj = ref.deref() if hasattr(ref, "deref") else None
        if obj is not None:
            yield obj


import numpy as _np


def trs_matrix(tr):
    p, q, s = tr.m_LocalPosition, tr.m_LocalRotation, tr.m_LocalScale
    x, y, z, w = q.x, q.y, q.z, q.w
    R = _np.array([
        [1 - 2*(y*y + z*z), 2*(x*y - z*w), 2*(x*z + y*w)],
        [2*(x*y + z*w), 1 - 2*(x*x + z*z), 2*(y*z - x*w)],
        [2*(x*z - y*w), 2*(y*z + x*w), 1 - 2*(x*x + y*y)]])
    M = _np.eye(4)
    M[:3, :3] = R @ _np.diag([s.x, s.y, s.z])
    M[:3, 3] = [p.x, p.y, p.z]
    return M


def walk(go, parent_m, found, is_root=True):
    # compose transforms so multi-part prefabs (window frame + glass on
    # child GOs) bake into prefab-root space
    tr = None
    for obj in component_objs(go):
        if obj.type.name == "Transform":
            tr = obj.read()
            break
    local = _np.eye(4) if (is_root or tr is None) else trs_matrix(tr)
    m = parent_m @ local
    mat_pids = []
    for obj in component_objs(go):
        if obj.type.name == "MeshRenderer":
            try:
                mat_pids = [x["m_PathID"] for x in obj.read_typetree()["m_Materials"]]
            except Exception: pass
    for obj in component_objs(go):
        if obj.type.name == "MeshFilter":
            try:
                mesh = obj.read().m_Mesh.deref().read()
                found.append((go.m_Name, mesh, m, mat_pids))
            except Exception as e:
                print(f"  mesh deref failed on {go.m_Name}: {e}")
    if tr is not None:
        for cref in tr.m_Children:
            try:
                child_go = cref.deref().read().m_GameObject.deref().read()
                walk(child_go, m, found, is_root=False)
            except Exception:
                pass


def main():
    os.makedirs(OUT, exist_ok=True)
    env = UnityPy.load(BUNDLE)
    roots, mats, texs, shaders = {}, {}, {}, {}
    for obj in env.objects:
        tn = obj.type.name
        if tn == "GameObject":
            d = obj.read()
            if d.m_Name in SHAPES.values():
                roots.setdefault(d.m_Name, []).append(d)
        elif tn == "Material":
            mats[obj.path_id] = obj
        elif tn == "Texture2D":
            texs[obj.path_id] = obj
        elif tn == "Shader":
            try:
                shaders[obj.path_id] = obj.read_typetree().get("m_ParsedForm", {}).get("m_Name", "?")
            except Exception:
                pass
    MASKS = os.path.join(os.path.dirname(OUT), "masks")
    os.makedirs(MASKS, exist_ok=True)
    _matinfo_cache = {}

    def matinfo(pid):
        if pid in _matinfo_cache: return _matinfo_cache[pid]
        info = {"material": None, "shader": None, "tintMask": None}
        if pid in mats:
            tt = mats[pid].read_typetree()
            info["material"] = tt.get("m_Name")
            info["shader"] = shaders.get(tt["m_Shader"]["m_PathID"], "?")
            texenvs = {k: v["m_Texture"]["m_PathID"] for k, v in tt["m_SavedProperties"]["m_TexEnvs"]}
            mp = texenvs.get("_TintMask", 0)
            if mp and mp in texs:
                td = texs[mp].read()
                info["tintMask"] = td.m_Name
                mpath = os.path.join(MASKS, td.m_Name + ".png")
                if not os.path.exists(mpath):
                    td.image.save(mpath)
        _matinfo_cache[pid] = info
        return info

    missing = [v for v in SHAPES.values() if v not in roots]
    if missing:
        print("MISSING prefab roots:", missing)

    import json as _json
    parts_index = {}
    for ident, prefab in SHAPES.items():
        cands = roots.get(prefab)
        if not cands:
            continue
        found = []
        walk(cands[0], _np.eye(4), found)
        if not found:
            print(f"SKIP {ident}: no meshes")
            continue
        parts_index[ident] = []
        pcount = 0
        for (go_name, mesh, M, mat_pids) in found:
            obj_txt = MeshExporter.export_mesh(mesh)
            if not obj_txt:
                continue
            # bake the part transform (exporter negates X; transform in
            # original space: un-negate, transform, re-negate).
            # Normals take the inverse-transpose (plain M skews them under
            # non-uniform scale); a NEGATIVE-determinant part (mirrored
            # transform) must flip face winding or it bakes inside-out —
            # backface-culled toward the viewer, visible from behind (the
            # 22.5-corner "chunky bit that follows you", 2026-08-23).
            M3 = M[:3, :3]
            mirrored = _np.linalg.det(M3) < 0
            if mirrored:
                print(f"  {ident}/{go_name}: mirrored part -> winding flipped")
            N3 = _np.linalg.inv(M3).T
            head, faces = [], []
            for l in obj_txt.splitlines():
                if l.startswith("v "):
                    tag, xs, ys, zs = l.split()
                    vec = _np.array([-float(xs), float(ys), float(zs), 1.0])
                    r = M @ vec
                    head.append(f"{tag} {-r[0]:.6g} {r[1]:.6g} {r[2]:.6g}")
                elif l.startswith("vn "):
                    tag, xs, ys, zs = l.split()
                    r = N3 @ _np.array([-float(xs), float(ys), float(zs)])
                    n = r / (_np.linalg.norm(r) or 1.0)
                    head.append(f"{tag} {-n[0]:.6g} {n[1]:.6g} {n[2]:.6g}")
                elif l.startswith("f "):
                    if mirrored:
                        c = l.split()[1:]
                        l = "f " + " ".join([c[0], c[2], c[1]])
                    faces.append(l)
                else:
                    head.append(l)
            # one exported part PER SUBMESH: multi-slot renderers (black
            # truss slopes: frame + tintable panel) need each submesh
            # classified under its own material. Exporter emits faces in
            # submesh order, so slice by index counts.
            counts = [sm.indexCount // 3 for sm in mesh.m_SubMeshes]
            if sum(counts) != len(faces):
                print(f"  WARN {ident}/{mesh.m_Name}: face count {len(faces)} != submesh sum {sum(counts)}, treating as one part")
                counts = [len(faces)]
            fo = 0
            for slot, cnt in enumerate(counts):
                run = faces[fo:fo + cnt]; fo += cnt
                if not run:
                    continue
                fn = f"{ident}__part{pcount}.obj"; pcount += 1
                with open(os.path.join(OUT, fn), "w") as f:
                    f.write("\n".join(head + run) + "\n")
                pid = mat_pids[slot] if slot < len(mat_pids) else (mat_pids[-1] if mat_pids else 0)
                entry = {"file": fn, "go": go_name, "mesh": mesh.m_Name, "slot": slot}
                entry.update(matinfo(pid))
                parts_index[ident].append(entry)
        print(f"exported {ident}: {len(parts_index[ident])} part(s)")
    with open(os.path.join(OUT, "parts.json"), "w") as f:
        _json.dump(parts_index, f, indent=1)


if __name__ == "__main__":
    main()
