using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using C3;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace TextureRoller
{
    public static class Meshes
    {
        public static string MESH_DIR => Paths.MeshDir;

        // Reads merge_shapes.py OBJs: original atlas UVs, one "g p:<tag>" group
        // per part -> submesh (tag grammar shared with Shapes.ResolveParts).
        // Undoes UnityPy export conventions: X negated, winding reversed.
        public static Mesh LoadObjMesh(string path, string name, List<string> partTags = null)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var submeshes = new List<List<int>>();
            if (partTags == null) partTags = new List<string>();
            List<int> current = null;
            foreach (string line in File.ReadLines(path))
            {
                string[] t = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length == 0) continue;
                switch (t[0])
                {
                    case "g":
                        if (t.Length > 1 && t[1].StartsWith("p:"))
                        {
                            current = new List<int>();
                            submeshes.Add(current);
                            partTags.Add(t[1].Substring(2));
                        }
                        break;
                    case "v":
                        verts.Add(new Vector3(-float.Parse(t[1], ci), float.Parse(t[2], ci), float.Parse(t[3], ci)));
                        break;
                    case "vn":
                        norms.Add(new Vector3(-float.Parse(t[1], ci), float.Parse(t[2], ci), float.Parse(t[3], ci)));
                        break;
                    case "vt":
                        uvs.Add(new Vector2(float.Parse(t[1], ci), float.Parse(t[2], ci)));
                        break;
                    case "f":
                        if (current == null) return null;   // malformed: faces before any group
                        int a = int.Parse(t[1].Split('/')[0]) - 1;
                        int b = int.Parse(t[2].Split('/')[0]) - 1;
                        int c = int.Parse(t[3].Split('/')[0]) - 1;
                        current.Add(c);
                        current.Add(b);
                        current.Add(a);
                        break;
                }
            }
            if (submeshes.Count == 0) return null;   // nothing rollable
            var mesh = new Mesh { name = name };
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = submeshes.Count;
            for (int i = 0; i < submeshes.Count; i++) mesh.SetTriangles(submeshes[i], i);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }
    }
}
