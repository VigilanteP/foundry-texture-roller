using System;
using System.Collections.Generic;
using C3;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // Ctrl + roll = flood the selected roll across the contiguous region of
    // blocks currently sharing the clicked block's color (paint-bucket), capped.
    // Initial test build (Ctrl trigger, CAP blocks). Discovery + the confirmed
    // native primitives are in docs/backlog.md.
    //
    // Neighbor walk uses the game's own coord->buildable path:
    //   getTerrainDataForWorldCoord(cell) -> chunks_getBuildingPartBlock -> entityId
    // A block's footprint comes from its BuildableEntityGeneralData.aabb; a block
    // is painted the same three ways the vanilla ColorToolHH does it.
    public static class FloodFill
    {
        public const int CAP = 1000;
        public const int UNDO_DEPTH = 20;   // Ctrl+Z pops back this many floods
        static bool installed;

        // Undo is cheap: every block a flood paints matched the seed's colour
        // BEFORE the flood (that's the fill predicate), so a whole flood shares
        // one before-colour AND one after-colour. Store the ids + both colours
        // (no per-block buffer). On undo we revert a block ONLY if it still
        // wears the after-colour — anything you've re-painted since is left
        // alone, so the flood lifts out from around your detail work instead of
        // erasing it. LIFO stack of recent floods.
        struct FloodOp { public ulong[] ids; public byte br, bg, bb, ar, ag, ab; }
        static readonly List<FloodOp> _undo = new List<FloodOp>();

        static readonly Vector3Int[] FACE_DIRS =
        {
            new Vector3Int(1, 0, 0), new Vector3Int(-1, 0, 0),
            new Vector3Int(0, 1, 0), new Vector3Int(0, -1, 0),
            new Vector3Int(0, 0, 1), new Vector3Int(0, 0, -1),
        };

        // 12 edge-diagonals (exactly two non-zero axes). Only walked when the
        // expanding block is a slope: a ramp's top edge meets the floor it
        // climbs to one cell over AND one cell up — a diagonal, not a face.
        // Gating this on slope-ness keeps a flat floor face-only, so a floor
        // never bleeds into a same-coloured wall it merely touches at an edge.
        // Pure 3-axis corner diagonals are omitted: never a continuous surface.
        static readonly Vector3Int[] EDGE_DIRS =
        {
            new Vector3Int(1, 1, 0), new Vector3Int(-1, 1, 0),
            new Vector3Int(1, -1, 0), new Vector3Int(-1, -1, 0),
            new Vector3Int(0, 1, 1), new Vector3Int(0, 1, -1),
            new Vector3Int(0, -1, 1), new Vector3Int(0, -1, -1),
            new Vector3Int(1, 0, 1), new Vector3Int(-1, 0, 1),
            new Vector3Int(1, 0, -1), new Vector3Int(-1, 0, -1),
        };

        // face + edge dirs, prebuilt once (slope expansions walk this).
        static readonly Vector3Int[] ALL_DIRS = BuildAllDirs();
        static Vector3Int[] BuildAllDirs()
        {
            var all = new Vector3Int[FACE_DIRS.Length + EDGE_DIRS.Length];
            FACE_DIRS.CopyTo(all, 0);
            EDGE_DIRS.CopyTo(all, FACE_DIRS.Length);
            return all;
        }

        public static void Install()
        {
            var target = AccessTools.Method(typeof(ColorToolHH), "_updateBehavoir");
            if (target == null)
            {
                Debug.LogWarning("[TextureRoller] FloodFill: ColorToolHH._updateBehavoir not found; disabled");
                return;
            }
            new Harmony("peter.textureroller.floodfill").Patch(
                target, prefix: new HarmonyMethod(typeof(FloodFill), nameof(UpdatePrefix)));
            installed = true;
            Debug.Log("[TextureRoller] FloodFill: Ctrl+roll flood installed");
        }

        // One-line control hint the material picker appends to the roller's
        // info text (it's the last writer of that text each frame). Both flood
        // and undo on one line so the panel doesn't grow another row.
        public static string Hint() =>
            installed
                ? "Ctrl+" + GameRoot.getHotkeyStringFromAction("Action") + " to flood fill, Ctrl+Z to undo"
                : "";

        // Runs before the vanilla paint each frame; only acts on the frame the
        // Action button goes down WHILE Ctrl is held. Vanilla still runs after
        // (harmless: it repaints the crosshair block, already in the flood).
        static System.Reflection.MethodInfo _getPlayer, _getBtnDown;

        // The paint click via Rewired (the same GetButtonDown the vanilla tool
        // uses in this method) rather than Unity edge input, which may not land
        // in the handheld update phase. Reflection avoids a Rewired assembly ref.
        static bool ActionDown()
        {
            _getPlayer = _getPlayer ?? AccessTools.Method(typeof(GlobalStateManager), "getRewiredPlayer0");
            object player = _getPlayer?.Invoke(null, null);
            if (player == null) return false;
            _getBtnDown = _getBtnDown ?? AccessTools.Method(player.GetType(), "GetButtonDown", new[] { typeof(string) });
            return _getBtnDown != null && (bool)_getBtnDown.Invoke(player, new object[] { "Action" });
        }

        static void UpdatePrefix(ColorToolHH __instance)
        {
            if (!installed) return;
            if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) return;
            if (Input.GetKeyDown(KeyCode.Z))   // Ctrl+Z: undo the last flood
            {
                try { Undo(__instance); }
                catch (Exception e) { LogOnce.Error("floodfill undo", e); }
                return;
            }
            if (!ActionDown()) return;
            Debug.Log("[TextureRoller] floodfill: Ctrl+click detected");
            try { Flood(__instance); }
            catch (Exception e) { LogOnce.Error("floodfill", e); }
        }

        // Restore the most recent flood: repaint each block to its pre-flood
        // colour, but ONLY where the block still wears the flood's after-colour.
        // Blocks re-painted since the flood are left untouched, so undo lifts
        // the flood out from around your detail work. Drop the op either way (LIFO).
        static void Undo(ColorToolHH tool)
        {
            Character ch = tool.relatedCharacter;
            if (ch == null || !ch.sessionOnly_isClientCharacter) return;
            if (_undo.Count == 0) { GameRoot.setInfoText("Nothing to undo"); return; }
            FloodOp op = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            int reverted = 0, kept = 0;
            foreach (ulong id in op.ids)
            {
                byte r = 0, g = 0, b = 0;
                BuildableEntity.buildableEntity_getObjectColor(id, ref r, ref g, ref b);
                if (r == op.ar && g == op.ag && b == op.ab) { Paint(ch, id, op.br, op.bg, op.bb); reverted++; }
                else kept++;
            }
            Debug.Log("[TextureRoller] floodfill: undo reverted " + reverted + ", kept " + kept + " (edited since)");
            GameRoot.setInfoText("Undid flood: " + reverted + " reverted"
                + (kept > 0 ? ", " + kept + " kept" : ""));
        }

        static void Flood(ColorToolHH tool)
        {
            Character ch = tool.relatedCharacter;
            if (ch == null || !ch.sessionOnly_isClientCharacter) { Debug.Log("[TextureRoller] floodfill: no client character"); return; }

            // seed block: same ray the paint tool casts, at the SAME reach —
            // vanilla paint's 6m, or FarPainter's paintRange when that mod
            // stretches plain-LMB paint (shared with the material picker).
            float reach = PaintReach.Range(6f);
            Camera cam = GameRoot.getMainCamera();
            var hits = new RaycastHit[32];
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            int n = Physics.RaycastNonAlloc(ray, hits, reach,
                GlobalStaticCache.s_LayerMask_BuildableObjectFullSize | GlobalStaticCache.s_LayerMask_BuildableObjectPartialSize);
            if (n <= 0)
            {
                int nAny = Physics.RaycastNonAlloc(ray, hits, reach);   // unmasked probe: is anything there at all?
                Debug.Log("[TextureRoller] floodfill: no masked hit within " + reach.ToString("0.#") + "m (any-layer hits this ray: " + nAny + ")");
                return;
            }
            int best = -1; float bestD = float.MaxValue;
            for (int i = 0; i < n; i++)
                if (hits[i].distance < bestD) { bestD = hits[i].distance; best = i; }
            var seedGO = hits[best].collider.gameObject.GetComponentInParent<BuildableObjectGO>();
            if (seedGO == null) { Debug.Log("[TextureRoller] floodfill: hit is not a BuildableObjectGO"); return; }
            if (!IsRollable(seedGO.relatedEntityId)) { Debug.Log("[TextureRoller] floodfill: seed not a rollable shape"); return; }
            ulong seedId = seedGO.relatedEntityId;

            // source = seed's CURRENT color (read before we paint anything)
            byte sr = 0, sg = 0, sb = 0;
            BuildableEntity.buildableEntity_getObjectColor(seedId, ref sr, ref sg, ref sb);

            // target = the selected roll code
            Color sel = ch.clientData.lastSelectedColor;
            byte tr = Byte(sel.r), tg = Byte(sel.g), tb = Byte(sel.b);
            if (sr == tr && sg == tg && sb == tb) { Debug.Log("[TextureRoller] floodfill: seed already the target colour"); return; }

            var seedData = default(BuildableEntity.BuildableEntityGeneralData);
            BuildingManager.buildingManager_getBuildableEntityGeneralData(seedId, ref seedData);
            AABB3D seedBox = seedData.aabb;
            // map world-grid cells into render space (floating origin) using the
            // seed, whose render transform and grid aabb we both know.
            _gridToRender = seedGO.transform.position - new Vector3(
                seedBox.x0 + seedBox.wx * 0.5f, seedBox.y0 + seedBox.wy * 0.5f, seedBox.z0 + seedBox.wz * 0.5f);

            // PHASE 1 — collect. Walk the region reading colours only; paint
            // NOTHING yet. A roll swaps the block's visual mesh, which can
            // disturb the colliders this walk queries by physics overlap, so
            // painting mid-walk can blink a bridging block out of existence and
            // strand the rest of the region. Gather the full set against a
            // pristine world, then paint it in one pass (phase 2).
            var visited = new HashSet<ulong> { seedId };
            var queue = new Queue<ulong>();
            queue.Enqueue(seedId);
            var toPaint = new List<ulong>();
            int nbFound = 0, nbColorOk = 0, nbEnqueued = 0, slopeExpand = 0;
            while (queue.Count > 0 && toPaint.Count < CAP)
            {
                ulong e = queue.Dequeue();
                toPaint.Add(e);
                bool diagonal = IsSlope(e);
                if (diagonal) slopeExpand++;
                foreach (ulong nb in Neighbors(e, diagonal))
                {
                    nbFound++;
                    if (!visited.Add(nb)) continue;
                    byte r = 0, g = 0, b = 0;
                    BuildableEntity.buildableEntity_getObjectColor(nb, ref r, ref g, ref b);
                    bool colorOk = r == sr && g == sg && b == sb;
                    if (colorOk) nbColorOk++;
                    if (colorOk && IsRollable(nb)) { queue.Enqueue(nb); nbEnqueued++; }
                }
            }

            // PHASE 2 — paint the collected set in one batch, then record it for
            // undo (ids + the one shared before-colour = the source).
            foreach (ulong id in toPaint) Paint(ch, id, tr, tg, tb);
            _undo.Add(new FloodOp { ids = toPaint.ToArray(), br = sr, bg = sg, bb = sb, ar = tr, ag = tg, ab = tb });
            if (_undo.Count > UNDO_DEPTH) _undo.RemoveAt(0);
            int painted = toPaint.Count;
            Debug.Log("[TextureRoller] floodfill: painted " + painted + "; source=(" + sr + "," + sg + "," + sb
                + ") target=(" + tr + "," + tg + "," + tb + "); neighborsFound=" + nbFound
                + " colorMatched=" + nbColorOk + " enqueued=" + nbEnqueued + " slopeExpansions=" + slopeExpand);
            GameRoot.setInfoText("Flood-filled " + painted + " block(s)" + (painted >= CAP ? " (cap reached)" : ""));
        }

        // Buildables adjacent to any cell of this entity's footprint. Face-
        // adjacent always; edge-diagonal too when `diagonal` (a slope block —
        // its ramp surface continues into the floor one over and one up).
        static IEnumerable<ulong> Neighbors(ulong entityId, bool diagonal)
        {
            var data = default(BuildableEntity.BuildableEntityGeneralData);
            bool okN = BuildingManager.buildingManager_getBuildableEntityGeneralData(entityId, ref data) == IOBool.iotrue;
            if (!okN) yield break;
            AABB3D a = data.aabb;
            Vector3Int[] dirs = diagonal ? ALL_DIRS : FACE_DIRS;
            var seen = new HashSet<ulong>();
            for (int x = a.x0; x < a.x0 + a.wx; x++)
                for (int y = a.y0; y < a.y0 + a.wy; y++)
                    for (int z = a.z0; z < a.z0 + a.wz; z++)
                        foreach (Vector3Int d in dirs)
                        {
                            int nx = x + d.x, ny = y + d.y, nz = z + d.z;
                            if (nx >= a.x0 && nx < a.x0 + a.wx && ny >= a.y0 && ny < a.y0 + a.wy
                                && nz >= a.z0 && nz < a.z0 + a.wz) continue;   // still inside self
                            BuildablesAt(nx, ny, nz, _cellHits);
                            for (int k = 0; k < _cellHits.Count; k++)
                            {
                                ulong ne = _cellHits[k];
                                if (ne != entityId && seen.Add(ne)) yield return ne;
                            }
                        }
        }

        static Vector3 _gridToRender;
        static readonly Collider[] _overlap = new Collider[16];
        static readonly List<ulong> _cellHits = new List<ulong>(16);

        // Decor blocks aren't in the native building-part-block map (that's for
        // structural buildables), so find the buildables occupying a cell by
        // physics overlap -- the same colliders the paint raycast hits. Cells
        // are world-grid; _gridToRender shifts them into render/collider space.
        // Returns EVERY distinct buildable in the cell, not just the first: a
        // cell can hold layered/overlapping colliders, and taking only the
        // first-found (undefined order) can hand back the wrong block and
        // strand the flood when a non-matching block sorts ahead of the real
        // same-colour neighbour.
        static void BuildablesAt(int x, int y, int z, List<ulong> outIds)
        {
            outIds.Clear();
            Vector3 center = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) + _gridToRender;
            int n = Physics.OverlapBoxNonAlloc(center, new Vector3(0.45f, 0.45f, 0.45f), _overlap, Quaternion.identity,
                GlobalStaticCache.s_LayerMask_BuildableObjectFullSize | GlobalStaticCache.s_LayerMask_BuildableObjectPartialSize);
            for (int i = 0; i < n; i++)
            {
                var go = _overlap[i].gameObject.GetComponentInParent<BuildableObjectGO>();
                if (go == null) continue;
                ulong id = go.relatedEntityId;
                if (id != 0 && !outIds.Contains(id)) outIds.Add(id);
            }
        }

        static bool IsRollable(ulong entityId)
        {
            var data = default(BuildableEntity.BuildableEntityGeneralData);
            bool okR = BuildingManager.buildingManager_getBuildableEntityGeneralData(entityId, ref data) == IOBool.iotrue;
            if (!okR) return false;
            BuildableObjectTemplate t = ItemTemplateManager.getBuildableObjectTemplate(data.buildableObjectTemplateId);
            return t != null && Shapes.IsRollableShape(t.identifier);
        }

        // Ramp-surfaced shapes: their face continues diagonally into the block
        // they climb to, so these expand over edge-diagonals too. Straight
        // slopes carry "slope" in the identifier (base_slope, support_slope,
        // truss_slope, window_slope); the slope SET's corner pieces
        // (base_inside_corner / base_outside_corner, with _ii/_iii angles) ramp
        // the same way but don't say "slope", so match them explicitly. The
        // "base_" prefix on those tokens keeps the curved base_round_inside_corner
        // and the flat truss_/support_ corners out — those aren't ramps.
        static readonly string[] RAMP_TOKENS = { "slope", "base_inside_corner", "base_outside_corner" };
        static bool IsSlope(ulong entityId)
        {
            var data = default(BuildableEntity.BuildableEntityGeneralData);
            if (BuildingManager.buildingManager_getBuildableEntityGeneralData(entityId, ref data) != IOBool.iotrue) return false;
            BuildableObjectTemplate t = ItemTemplateManager.getBuildableObjectTemplate(data.buildableObjectTemplateId);
            if (t == null || t.identifier == null) return false;
            foreach (string tok in RAMP_TOKENS)
                if (t.identifier.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static void Paint(Character ch, ulong entityId, byte r, byte g, byte b)
        {
            GameRoot.addLockstepEvent(new ColorizeObjectEvent(ch.usernameHash, entityId, r, g, b, false, isTrain: false));
            BuildableObjectGO go = StreamingSystem.getBuildableObjectGOByEntityId(entityId);
            if (go == null) return;
            go.tryGetVisualSMI(out var smi);
            (go as IHasColorManager)?.ColorManager?.updateColor(smi, new Color(r / 255f, g / 255f, b / 255f));
            if (StreamingProxySystem.get().hasProxy<BuildableObjectProxy>(go.Id))
                StreamingProxySystem.get().getProxy<BuildableObjectProxy>(go.Id).setColor(r, g, b);
        }

        static byte Byte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
    }
}
