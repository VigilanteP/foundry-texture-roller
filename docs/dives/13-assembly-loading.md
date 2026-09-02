# Dive 11 (tier 2): .NET assembly loading in Mono/Unity — the vendoring story

Why `tools/vendor-bcn/vendor.sh` performs each of its three surgeries. Every rule below was learned from a failed launch (2026-08-26, five launches total).

## The rules of the arena

**Binding is by simple name, and first load wins.** Mono's shared AppDomain resolves assembly references by simple name ("System.Runtime.CompilerServices.Unsafe"), largely ignoring version. Whoever loads a name first owns it for the process — and the *game* loads first. FOUNDRY ships an old `Unsafe`; any of our code referencing the new one gets handed the old one, and methods that don't exist there throw `MissingMethodException` at JIT time. You cannot ship a newer copy of an assembly the game already ships and expect to receive it.

**Facades and type forwards.** `netstandard.dll` is not an implementation — it's a *facade*: a table of type-forwards saying "System.Numerics.Vector4 actually lives in System.Numerics.Vectors." A facade is only as good as its forward table and the target's presence. The game's netstandard facade has **zero Vector4 forwards**, and the game ships no `System.Numerics.Vectors.dll` at all — so BCnEncoder's SIMD paths, compiled against netstandard, hit a `TypeLoadException` wall with no vanilla-side fix. (Mono's own GAC copy of System.Numerics.Vectors is *itself* a facade — shipping the real NuGet netstandard2.0 build, which contains actual IL, is required.)

**Byte-loads are invisible to native typeref resolution.** The game's mod loader uses `Assembly.Load(byte[])`. Assemblies loaded that way have no *codebase* — when the runtime resolves a typeref from another assembly's metadata, it probes by name through registered locations and never finds them. Listing a DLL in modInfo is therefore NOT enough to satisfy another DLL's compile-time reference to it (verified in-game). `Assembly.LoadFrom(path)` registers a codebase resolution *does* see; an `AppDomain.AssemblyResolve` hook is the belt-and-suspenders for any Mono version where it doesn't.

## The three surgeries

1. **ILRepack-merge** CommunityToolkit.HighPerformance + the new Unsafe *into* BCnEncoder.dll with `/internalize`: the merged types become internal to our assembly, so no cross-assembly reference to "Unsafe" exists for the game's old copy to hijack. First-load-wins is defused by not playing.
2. **Cecil-retarget** (Retarget.cs): rewrite BCnEncoder's `System.Numerics` typerefs to point at `System.Numerics.Vectors` directly, bypassing the game's forward-less netstandard facade. The merged DLL ends up referencing only `netstandard` (for what the game *can* serve) and `System.Numerics.Vectors` (for what it can't).
3. **Ship the real implementation + load it visibly**: the NuGet 4.5.0 netstandard2.0 `System.Numerics.Vectors.dll` (actual IL) deploys beside the mod, and `Boot.EnsureNumericsVectors` calls `Assembly.LoadFrom` on it eagerly plus registers an `AssemblyResolve` hook — because the modInfo byte-load route cannot make it resolvable (rule 3 above).

## Operational notes

- `vendor.sh` is **rerunnable** — the upgrade path for a new BCnEncoder version is: bump the version in the script, rerun, redeploy, launch-test. The one-time dependency toll, amortized.
- The script's header documents which failed launch taught each surgery; keep it with the script.
- `libs/upstream/` holds the unmodified originals for diffing/provenance.
- The merged BCnEncoder.dll (~363KB) is listed in modInfo *before* TextureRoller.dll (dependencies first), and `build.sh` deploys both plus the Vectors DLL.
- `VECTORS_DLL` in Boot.cs is a Wine path (`Z:\...`) — dev-only, like LIB_DIR/CACHE_DIR; packaging replaces these with runtime-resolved paths.

## The general lesson

A Unity player is a *pruned* .NET: old copies of some assemblies, missing implementations of others, facades with incomplete forward tables, and a mod loader whose loading context is weaker than it looks. Any managed dependency must be audited against all four hazards — and the audit is empirical (launch and read the exception), because the pruning is per-game and undocumented. The three surgeries generalize: internalize what the game duplicates, retarget around facade gaps, LoadFrom what the game omits.
