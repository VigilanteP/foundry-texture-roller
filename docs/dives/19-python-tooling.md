# Item 17 (tier 3): Python tooling inventory — self-review guide

One entry per tool in `tools/`, with the invariant worth knowing before touching it. All are PIL/numpy offline tools; none run in-game.

- **import_3dtextures.py** — imports 3dtextures.me material folders into a Library~ category: renames to standard-dialect naming, picks the right map variants. Review lens: the name-mapping table.
- **derive_pbr.py** — derives PBR companions (normal/height/roughness) for albedo-only textures, Materialize-style: luminance-as-height plus filtering. Known fragilities (dive 7 relevance): baked shadows read as pits at wrap edges; black-on-bright features ring halos. Both have shipped bugs before (Tile1015, the cheesegraters) — treat derived relief as guilty until viewed in-game under POM.
- **downscale_pbr.py** — bundle builder: standard-PBR sets downscaled (nothing repacked) — the pre-shrink shipping path (2.8GB sources → ~700MB at cache caps).
- **extract_meshes.py** — extracts the vanilla decor-shape meshes from `foundry_main_bundle` via UnityPy. Its export conventions (X negation, winding) are *undone* at load in Meshes.cs — the two must stay in agreement.
- **merge_shapes.py** — builds `meshes/<ident>.obj` for the tint-mask era: raw geometry, ORIGINAL atlas UVs, one `g p:<mode>:<GO>#<slot>` group per part. The tag grammar is a contract with `Shapes.ResolveParts`; change either side only with the other open.
- **audit_axis_pick.py** — the 45°-fix regression tool: checks every flat triangle of every extracted mesh for corner-normal pick disagreements under the shader's bias constants (`BIAS = (1.28, 1.08, 1.0)` — must stay in sync with WorldBoxUV). `--search` mode explores the bias space. **Rerun after game updates**; margin is only ~0.4° on the tightest face.
- **fix_tile_seam.py** — seam-transplant repair: copies a clean band over a defect (center/band/feather/axis), composing across axes; backs up originals to `Library-benched~/originals/`; re-derives and re-transplants relief so derivation-scale asymmetries can't survive.
- **make_review.py** — the local PR-style review page generator (pre-GitHub review era; superseded but kept).
- **vendor-bcn/** (`vendor.sh` + `Retarget.cs` + csproj) — the rerunnable BCnEncoder vendoring pipeline (dive 11). The header documents which failed launch taught each surgery; keep them together.

Cross-cutting: tools write into the library/bench directories directly (they're the offline half of the pipeline; WriteGuard governs only in-game writes). Python env per pyenv convention.
