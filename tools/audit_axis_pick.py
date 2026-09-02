#!/usr/bin/env python3
"""Audit the shader's box-projection axis pick against every extracted mesh.

The pick compares abs(normal) * BIAS per axis; a triangle whose corner
normals disagree on the winner will band mid-face (interpolated normals
cross the decision boundary inside the triangle). Because interpolation
never leaves the corners' hull and the boundaries are planes in normal
space, ZERO disagreeing flat triangles proves zero banding on these
meshes. Curved regions (corner-normal spread > FLAT_SPREAD_DEG) are
excluded: a hard axis select must place a seam somewhere on a curve,
and any placement is acceptable.

Run after game updates (re-extract meshes first). Keep BIAS in sync
with WorldBoxUV in TrollerConvergence.shader. --search grid-searches
for zero-knife bias candidates instead of auditing the current one.
"""
import glob
import math
import os
import sys

BIAS = (1.28, 1.08, 1.0)   # must match TrollerConvergence.shader
FLAT_SPREAD_DEG = 5.0
MESH_DIR = os.path.join(os.path.dirname(__file__), "..", "meshes")


def pick(normal, biasX, biasY):
    scored = (abs(normal[0]) * biasX, abs(normal[1]) * biasY, abs(normal[2]))
    if scored[0] >= scored[1] and scored[0] >= scored[2]:
        return 0 if normal[0] >= 0 else 3
    if scored[1] >= scored[2]:
        return 1 if normal[1] >= 0 else 4
    return 2 if normal[2] >= 0 else 5


def angle_between(a, b):
    dot = max(-1.0, min(1.0, sum(x * y for x, y in zip(a, b))))
    return math.degrees(math.acos(dot))


def load_flat_triangles():
    """Returns (triangles, unique_normals): triangles reference normals by
    index so a bias search can score picks once per unique normal."""
    triangles = []
    unique_normals = []
    normal_index = {}

    def intern(normal):
        key = (round(normal[0], 4), round(normal[1], 4), round(normal[2], 4))
        if key not in normal_index:
            normal_index[key] = len(unique_normals)
            unique_normals.append(key)
        return normal_index[key]

    for path in sorted(glob.glob(os.path.join(MESH_DIR, "*.obj"))):
        verts = []
        norms = []
        mesh = os.path.basename(path)[:-4]
        for line in open(path):
            parts = line.split()
            if not parts:
                continue
            if parts[0] == "v":
                verts.append(tuple(float(x) for x in parts[1:4]))
            elif parts[0] == "vn":
                norms.append(tuple(float(x) for x in parts[1:4]))
            elif parts[0] == "f":
                refs = [(int(t.split("/")[0]) - 1, int(t.split("/")[2]) - 1) for t in parts[1:]]
                for k in range(1, len(refs) - 1):
                    corners = [refs[0], refs[k], refs[k + 1]]
                    cornerNorms = [norms[ni] for (_, ni) in corners]
                    spread = max(angle_between(cornerNorms[i], cornerNorms[j])
                                 for i in range(3) for j in range(i + 1, 3))
                    if spread > FLAT_SPREAD_DEG:
                        continue
                    a, b, c = (verts[vi] for (vi, _) in corners)
                    u = [b[i] - a[i] for i in range(3)]
                    v = [c[i] - a[i] for i in range(3)]
                    cross = (u[1] * v[2] - u[2] * v[1],
                             u[2] * v[0] - u[0] * v[2],
                             u[0] * v[1] - u[1] * v[0])
                    area = math.sqrt(sum(x * x for x in cross)) / 2
                    if area < 1e-9:
                        continue
                    triangles.append((tuple(intern(n) for n in cornerNorms), area, mesh))
    return triangles, unique_normals


def knife_area_by_mesh(triangles, picks):
    perMesh = {}
    for cornerIds, area, mesh in triangles:
        if len({picks[i] for i in cornerIds}) > 1:
            perMesh[mesh] = perMesh.get(mesh, 0.0) + area
    return perMesh


def audit(triangles, unique_normals):
    picks = [pick(n, BIAS[0], BIAS[1]) for n in unique_normals]
    perMesh = knife_area_by_mesh(triangles, picks)
    if not perMesh:
        print(f"OK: bias {BIAS} has ZERO banding-risk triangles across the mesh set")
        return 0
    print(f"FAIL: bias {BIAS} leaves knife-edge (banding-risk) area:")
    for mesh in sorted(perMesh, key=lambda m: -perMesh[m]):
        print(f"  {mesh}: {perMesh[mesh]:.4f} m2")
    return 1


def search(triangles, unique_normals):
    candidates = []
    for stepX in range(0, 61):
        biasX = 1.0 + stepX * 0.01
        for stepY in range(0, 41):
            biasY = 1.0 + stepY * 0.01
            if biasY > biasX:
                continue
            picks = [pick(n, biasX, biasY) for n in unique_normals]
            if not knife_area_by_mesh(triangles, picks):
                candidates.append((biasX, biasY))
    print(f"{len(candidates)} zero-knife bias candidates; a selection:")
    for biasX, biasY in candidates[:20]:
        print(f"  ({biasX:.2f}, {biasY:.2f}, 1.0)  boundaries "
              f"X/Y {math.degrees(math.atan(biasX / biasY)):.1f}  "
              f"Y/Z {math.degrees(math.atan(biasY)):.1f}  "
              f"X/Z {math.degrees(math.atan(biasX)):.1f}")
    return 0


def main():
    triangles, unique_normals = load_flat_triangles()
    print(f"{len(triangles)} flat triangles, {len(unique_normals)} unique smoothed normals")
    if "--search" in sys.argv:
        return search(triangles, unique_normals)
    return audit(triangles, unique_normals)


if __name__ == "__main__":
    sys.exit(main())
