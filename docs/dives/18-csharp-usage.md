# Item 16 (tier 3): C# usage inventory — self-review guide

No dive; a map of which language features the codebase leans on and where to see each used, for targeted self-review.

- **LINQ** — Library.cs is the showcase: `Directory.GetDirectories(...).OrderBy(..., StringComparer.OrdinalIgnoreCase)`, `.Select(CleanStdBase)`, `.ToList()`, `times.Max()`. Used for scan-time shaping only, never on hot paths.
- **Tuples** — `TextureCache.LoadPng` returns `(Color32[] px, int w, int h)`; deconstructed at every call site. Bcn's mip chain is a `List<(Color32[] px, int w, int h)>`.
- **Switch expressions + pattern matching** — `Library.ClassifyStandardMap`'s suffix classifier (`"color" or "albedo" or "basecolor" => ...`); nullable-enum result signals "not standard naming."
- **Local functions** — `Shapes.ResolveParts` declares `float SpecFloat(string prop, float def)` inline, capturing `source`.
- **Expression-bodied members** — pervasive for one-liners: `CacheRes`, `KeyFor`, `PathFor`, `Slugs` property bodies.
- **readonly struct** — `Library.StandardMap` (Kind + Stem): value semantics for a classifier result.
- **Nullable value types as lazy caches** — `TextureCache.bcnSupported` (`bool?`), `BrushPreview.LastTint` (`Color32?`).
- **MemberwiseClone** — `Settings.Clone()` powers the config cascade's copy-then-override layering.
- **Reflection** — two deliberate uses only: `AccessTools.Field(typeof(VisualSMI), "matrix")` in Roller (private game field, no public accessor) and MaterialPicker's FarPainter probe (`MemberInfo` cached after one probe; cross-mod soft dependency). Reflection is treated as a smell elsewhere — review round 1 killed a third use.
- **Harmony idioms** — `[HarmonyPatch]` classes with static Prefix/Postfix, `ref` injected `__instance`, bool-prefix skip semantics (dive 10).
- **Null-conditional trampolines** — `Mod.Instance?.Tracker.OnStreamIn(...)` pattern in every patch.
- **Parallelism** — none hand-rolled in src/: BCnEncoder's `IsParallel` owns encode-time threading. (The old hand-rolled encoder's `Parallel.For` left with it.)
- **String interpolation vs concatenation** — mixed: interpolation in scan diagnostics, concatenation in hot-ish log paths. Cosmetic inconsistency; unify if it grates.
- **Collections discipline** — `Dictionary` + `HashSet` everywhere; membership sets derived where the need lives (`new HashSet<int>(slugToCode.Values)`) rather than maintained in parallel.
