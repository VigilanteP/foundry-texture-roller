using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace TextureRoller
{
    // Draws every rolled block the proxy path owns, instanced. A decorated
    // base is ~50k blocks but only ~165 shape+texture combinations; one
    // GameObject per block cost 14 ms of CPU per frame in culling and
    // submission (measured 2026-12-27: 30 FPS, 51 with the blocks hidden).
    //
    // One Batch = one shape + one texture within one CELL-sized cube of
    // space. Unity culls each batch by its worldBounds, separately for the
    // camera and for every shadow cascade, so the cell size trades batch
    // count against how much off-screen geometry rides along.
    //
    // Composite parts batch too: the atlas/mask/spec in their property block
    // belong to the shape, not to the block, so one property block serves the
    // whole batch.
    //
    // Instancing re-sends every block's matrix every frame, so a batch nobody
    // has touched for SETTLE_SECONDS is merged into one static mesh on its own
    // renderer, which costs nothing to resubmit. Any edit drops the batch back
    // to instanced drawing at once and it merges again when things go quiet;
    // edits and streaming therefore never wait on a mesh build.
    //
    // Needs INSTANCING_ON variants in the shader bundle; Unity strips them
    // unless the donor material has instancing on (TrollerShaderBatch), and
    // without them this draws garbage. tools/check_bundle.py guards the build.
    public class RollBatcher
    {
        const float CELL = 32f;
        // per-call ceiling: object-to-world and its inverse for each instance
        // have to fit one 64 KB constant buffer
        const int MAX_PER_CALL = 511;
        const float SETTLE_SECONDS = 1.5f;
        const double MERGE_BUDGET_MS = 3.0;   // per frame; at least one batch goes through

        struct BatchId : IEquatable<BatchId>
        {
            public Shapes.ShapeInfo shape;
            public int code;
            public Vector3Int cell;
            public bool Equals(BatchId other) =>
                ReferenceEquals(shape, other.shape) && code == other.code && cell == other.cell;
            public override bool Equals(object obj) => obj is BatchId other && Equals(other);
            public override int GetHashCode() => (shape.GetHashCode() * 397 ^ code) * 397 ^ cell.GetHashCode();
        }

        class Batch
        {
            public BatchId id;
            public Mesh mesh;
            public RenderParams[] parts;   // one per submesh
            // parallel lists; removal swaps the last block into the hole
            public readonly List<Matrix4x4> matrices = new List<Matrix4x4>();
            public readonly List<Vector3Int> keys = new List<Vector3Int>();
            public Bounds bounds;
            public float changedAt;
            public GameObject merged;      // null = drawn instanced
            public Mesh mergedMesh;

            public void Unmerge()
            {
                changedAt = Time.realtimeSinceStartup;
                if (merged != null) UnityEngine.Object.Destroy(merged);
                if (mergedMesh != null) UnityEngine.Object.Destroy(mergedMesh);
                merged = null;
                mergedMesh = null;
            }
        }

        struct Slot
        {
            public Batch batch;
            public int index;
        }

        readonly Dictionary<BatchId, Batch> batches = new Dictionary<BatchId, Batch>();
        readonly Dictionary<Vector3Int, Slot> slots = new Dictionary<Vector3Int, Slot>();

        readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();

        // Puts a block at key, replacing whatever was rolled there. False =
        // it already wears exactly this shape and texture.
        public bool Set(Vector3Int key, Shapes.ShapeInfo shape, int code, RollCodes.Entry entry,
                        Vector3 position, Quaternion rotation)
        {
            var id = new BatchId
            {
                shape = shape,
                code = code,
                cell = new Vector3Int(Mathf.FloorToInt(position.x / CELL),
                                      Mathf.FloorToInt(position.y / CELL),
                                      Mathf.FloorToInt(position.z / CELL)),
            };
            Slot existing;
            if (slots.TryGetValue(key, out existing))
            {
                if (existing.batch.id.Equals(id)) return false;
                Remove(key);
            }
            Batch batch;
            if (!batches.TryGetValue(id, out batch))
                batches[id] = batch = CreateBatch(id, entry);

            batch.Unmerge();
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotation, Vector3.one);
            // rotation-proof box around this block; bounds only ever grow
            // (a batch stays inside its cell, so slack is bounded)
            Bounds meshBounds = batch.mesh.bounds;
            var blockBounds = new Bounds(matrix.MultiplyPoint3x4(meshBounds.center),
                                         Vector3.one * (2f * meshBounds.extents.magnitude));
            if (batch.matrices.Count == 0) batch.bounds = blockBounds;
            else batch.bounds.Encapsulate(blockBounds);
            for (int i = 0; i < batch.parts.Length; i++) batch.parts[i].worldBounds = batch.bounds;

            slots[key] = new Slot { batch = batch, index = batch.matrices.Count };
            batch.matrices.Add(matrix);
            batch.keys.Add(key);
            return true;
        }

        static Batch CreateBatch(BatchId id, RollCodes.Entry entry)
        {
            var batch = new Batch { id = id, mesh = id.shape.Mesh, parts = new RenderParams[id.shape.parts.Length] };
            for (int i = 0; i < batch.parts.Length; i++)
            {
                Material material = id.shape.parts[i].composite ? entry.MaskedMat : entry.mat;
                material.enableInstancing = true;   // RenderMeshInstanced throws without it
                batch.parts[i] = new RenderParams(material)
                {
                    matProps = id.shape.BlockFor(i),
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true,
                    lightProbeUsage = LightProbeUsage.BlendProbes,
                    reflectionProbeUsage = ReflectionProbeUsage.BlendProbes,
                };
            }
            return batch;
        }

        public bool Remove(Vector3Int key)
        {
            Slot slot;
            if (!slots.TryGetValue(key, out slot)) return false;
            slots.Remove(key);
            Batch batch = slot.batch;
            batch.Unmerge();
            int last = batch.matrices.Count - 1;
            if (slot.index != last)
            {
                batch.matrices[slot.index] = batch.matrices[last];
                batch.keys[slot.index] = batch.keys[last];
                slots[batch.keys[slot.index]] = slot;   // same batch, the vacated index
            }
            batch.matrices.RemoveAt(last);
            batch.keys.RemoveAt(last);
            if (last == 0) batches.Remove(batch.id);
            return true;
        }

        public void Clear()
        {
            foreach (Batch batch in batches.Values) batch.Unmerge();
            batches.Clear();
            slots.Clear();
        }

        // One static mesh for the whole batch, one submesh per part. Vertices
        // are relative to the cell corner to keep float precision.
        static void Merge(Batch batch)
        {
            Vector3 origin = (Vector3)batch.id.cell * CELL;
            Matrix4x4 toLocal = Matrix4x4.Translate(-origin);
            int blocks = batch.matrices.Count;
            var partMeshes = new CombineInstance[batch.parts.Length];
            for (int part = 0; part < batch.parts.Length; part++)
            {
                var pieces = new CombineInstance[blocks];
                for (int i = 0; i < blocks; i++)
                    pieces[i] = new CombineInstance
                    {
                        mesh = batch.mesh, subMeshIndex = part, transform = toLocal * batch.matrices[i],
                    };
                var partMesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                partMesh.CombineMeshes(pieces, mergeSubMeshes: true, useMatrices: true);
                partMeshes[part] = new CombineInstance { mesh = partMesh, transform = Matrix4x4.identity };
            }
            Mesh mesh = partMeshes[0].mesh;
            if (partMeshes.Length > 1)
            {
                mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                mesh.CombineMeshes(partMeshes, mergeSubMeshes: false, useMatrices: false);
                foreach (CombineInstance partMesh in partMeshes) UnityEngine.Object.Destroy(partMesh.mesh);
            }
            mesh.name = "troller_merged";
            mesh.RecalculateBounds();
            mesh.UploadMeshData(markNoLongerReadable: true);

            var go = new GameObject("troller_merged");
            go.transform.position = origin;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            var materials = new Material[batch.parts.Length];
            for (int i = 0; i < materials.Length; i++) materials[i] = batch.parts[i].material;
            renderer.sharedMaterials = materials;   // before the blocks, see Roller.ApplyRoll
            for (int i = 0; i < materials.Length; i++) renderer.SetPropertyBlock(batch.id.shape.BlockFor(i), i);
            batch.merged = go;
            batch.mergedMesh = mesh;
        }

        // Runs every frame from GameRoot.LateUpdate: instanced draws last one
        // frame, merged batches draw themselves.
        public void Draw()
        {
            clock.Restart();
            float now = Time.realtimeSinceStartup;
            bool budgetLeft = true;
            foreach (Batch batch in batches.Values)
            {
                if (batch.merged == null && budgetLeft && now - batch.changedAt > SETTLE_SECONDS)
                {
                    Merge(batch);
                    budgetLeft = clock.Elapsed.TotalMilliseconds < MERGE_BUDGET_MS;
                }
                if (batch.merged != null) continue;
                for (int part = 0; part < batch.parts.Length; part++)
                    for (int start = 0; start < batch.matrices.Count; start += MAX_PER_CALL)
                    {
                        int count = Mathf.Min(MAX_PER_CALL, batch.matrices.Count - start);
                        Graphics.RenderMeshInstanced(batch.parts[part], batch.mesh, part, batch.matrices, count, start);
                    }
            }
        }
    }

    [HarmonyPatch(typeof(GameRoot), "LateUpdate")]
    static class Patch_DrawRolls
    {
        static void Postfix()
        {
            try { Mod.Instance?.Roller.DrawFrame(); }
            catch (Exception e) { LogOnce.Error("roll-draw", e); }
        }
    }
}
