// Write firewall: ALL System.IO writes in src/ go through here (greppable
// invariant), checked against boot-declared roots. Log-only, and warning
// not error (errors arm the game's boot nag). Policy: docs/dives/20.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TextureRoller
{
    public static class WriteGuard
    {
        static readonly List<string> roots = new List<string>();
        static readonly HashSet<string> flagged = new HashSet<string>();

        // Declared once at boot, from the composition root — the single
        // place that knows the mod's real footprint. Idempotent.
        public static void DeclareRoot(string path)
        {
            string full = Canonical(path);
            if (!roots.Contains(full)) roots.Add(full);
        }

        public static void WriteAllBytes(string path, byte[] data)
        {
            Check(path);
            File.WriteAllBytes(path, data);
        }

        public static void WriteAllText(string path, string text)
        {
            Check(path);
            File.WriteAllText(path, text);
        }

        public static void AppendAllText(string path, string text)
        {
            Check(path);
            File.AppendAllText(path, text);
        }

        public static void Delete(string path)
        {
            Check(path);
            if (File.Exists(path)) File.Delete(path);
        }

        public static void CreateDirectory(string path)
        {
            Check(path);
            Directory.CreateDirectory(path);
        }

        // Log-only boundary check: one warning per offending path per
        // session, then the write proceeds — the guard documents, the
        // caller stays responsible.
        static void Check(string path)
        {
            string full = Canonical(path);
            foreach (string root in roots)
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
            if (flagged.Add(full))
                Debug.LogWarning("[TextureRoller] WRITE OUTSIDE DECLARED BOUNDARY: " + full +
                                 " (declared: " + string.Join(", ", roots) + ")");
        }

        // full path, forward slashes, trailing separator so /foo/bar never
        // matches a /foo/barn root by prefix accident
        static string Canonical(string path)
        {
            string full = Path.GetFullPath(path).Replace('\\', '/');
            return full.EndsWith("/") ? full : full + "/";
        }
    }
}
