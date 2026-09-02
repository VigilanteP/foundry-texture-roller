// Curation shortlist: ordered slugs in Library~/favorites.txt, mtime-reloaded;
// also the shipped-pack ballot (docs/dives/20-config-formats.md).

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace TextureRoller
{
    public class Favorites
    {
        public static string PathFor(string libDir) => Path.Combine(libDir, "favorites.txt");

        readonly string path;
        readonly List<string> slugs = new List<string>();
        DateTime fileTime;
        bool loaded;

        public Favorites(string path)
        {
            this.path = path;
        }

        public IReadOnlyList<string> Slugs
        {
            get { ReloadIfChanged(); return slugs; }
        }

        public bool Contains(string slug)
        {
            ReloadIfChanged();
            return slugs.Contains(slug);
        }

        // Returns the new state: true = now a favorite.
        public bool Toggle(string slug)
        {
            ReloadIfChanged();
            bool nowFavorite = !slugs.Remove(slug);
            if (nowFavorite) slugs.Add(slug);
            Save();
            return nowFavorite;
        }

        void ReloadIfChanged()
        {
            try
            {
                if (!File.Exists(path))
                {
                    if (!loaded) loaded = true;
                    return;
                }
                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (loaded && stamp == fileTime) return;
                slugs.Clear();
                foreach (string line in File.ReadAllLines(path))
                {
                    string slug = line.Trim();
                    if (slug.Length == 0 || slug.StartsWith("#") || slugs.Contains(slug)) continue;
                    slugs.Add(slug);
                }
                fileTime = stamp;
                loaded = true;
            }
            catch (Exception e) { Debug.LogWarning("[TextureRoller] favorites load: " + e.Message); }
        }

        void Save()
        {
            try
            {
                var sb = new StringBuilder(
                    "# Texture Roller favorites — one texture slug per line, in the order\n" +
                    "# they were starred. Edit freely; applies on the next palette open.\n");
                foreach (string slug in slugs) sb.Append(slug).Append("\n");
                WriteGuard.WriteAllText(path, sb.ToString());
                fileTime = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception e) { Debug.LogWarning("[TextureRoller] favorites save: " + e.Message); }
        }
    }
}
