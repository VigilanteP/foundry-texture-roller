# Dive 10 (tier 2): Harmony patching and the mod-loading architecture

## What Harmony is

Harmony rewrites compiled game methods **in memory at runtime**: it detours a target method through a generated replacement that calls your *prefix*, then (conditionally) the original body, then your *postfix*. No game files change; patches apply on load and vanish with the process. A `[HarmonyPatch(typeof(X), "method")]` class with static `Prefix`/`Postfix` methods is the declaration; the game's loader (or an explicit `PatchAll`) applies them.

The one semantic that carries the whole mod: **a `bool`-returning prefix can skip the original**. Return `false` and the vanilla body never runs. That's the roll mechanism — `Patch_SetColor` returns `Roller.OnSetColor`'s verdict, so a registered roll code swallows the vanilla tint entirely while any other color falls through untouched.

## The trampoline pattern

Every patch body is one line through the composition root:

```
static bool Prefix(ref BuildableObjectProxy __instance, byte red, byte green, byte blue)
{
    try
    {
        Mod mod = Mod.Instance;
        return mod == null || mod.Roller.OnSetColor(ref __instance, red, green, blue);
    }
    catch (Exception e) { LogOnce.Error("roll", e); return true; }
}
```

Three properties, all load-bearing:

1. **Null-guard on `Mod.Instance`**: the mod is fully inert until boot completes, and forever after a failed boot — vanilla behavior applies unconditionally. `Mod.Instance` is the *one* mutable static; everything else is constructor-wired instances it owns.
2. **try/catch with fail-open**: an exception inside mod logic returns the vanilla verdict (`true` = let vanilla proceed), never breaks the game's call.
3. **LogOnce**: per-site rate-limited error logging, because a broken patch on a hot path (setColor fires for every streamed building) would otherwise flood Player.log — and any logged *error* arms the game's "disable your mods" boot nag, so even the guard rails are chosen to warn, not error, where possible.

## The boot-ordering trick

Timing is the classic modding hazard: register too early and the game's managers don't exist; too late and templates are baked. The mod's answer is *self-ordering*: instead of hooking some init method and hoping about sequence, `Boot.RegisterNow` runs as a prefix on **`TextureStreamingProcessor.OnAddedToManager`** — immediately before the streaming gather body that our registration must precede. The ordering is guaranteed by construction, not by knowledge of the init sequence.

One wrinkle inside: the gather's own `AssetManager.initialize()` is what ingests mod *bundle* assets into the pool (vanilla assets were ingested earlier, at the preload), and our prefix runs before it — so `Register` calls `initialize()` itself first (it's idempotent; the gather's call is a harmless repeat) or the donor lookup would come up empty.

Boot order within `Register`: numerics-assembly insurance (dive 11) → donor gather → loud-fail donor check → WriteGuard root declarations (before anything writes) → library registration → **publish `Mod.Instance`** → optional features (picker badge, camera fix, flood fill), each in its own try. Publishing the instance is the commit point; everything before it can fail without side effects beyond a log line.

## The patch inventory

| Target | Type | Purpose |
|---|---|---|
| `TextureStreamingProcessor.OnAddedToManager` | prefix | THE registration trigger (self-ordering boot) |
| `BuildableObjectProxy.setColor` | bool prefix | the roll seam: swallow tint or pass through |
| `StreamingBuildingProxySystem.StreamIn` | prefix | record entity→key→identifier for the tracker |
| `StreamingBuildingProxySystem.StreamOut` | prefix | forget tracking, take the block out of its batch (fires on visibility loss AND demolition) |
| `ColorManager.updateColor` | bool prefix | the roll seam for plaque and nameplate (GoRoller) |
| `GameRoot.LateUpdate` | postfix | draw the rolled batches (RollBatcher) |
| `GameRoot.Awake` | postfix | world-scoped state reset (load side) |
| `GameRoot.OnDestroy` | prefix | world-scoped state reset (teardown side) |
| `ColorToolHH.updateSelectedColorTint` | patch | brush-preview composite on the roller head |
| `ColorToolHH._updateBehavoir` | postfix | material picker (X = copy target material) |
| `ColorToolHH._updateBehavoir` | prefix (FloodFill.Install) | Ctrl+click flood fill, Ctrl+Z undo |
| `CameraFrustumSystem.Handle`, `ShadowFrustum.updateShadowFrustumPlanes` | prefix (CameraFix.Install) | opt-in fly-camera culling fix |
| `ColorToolFrame.showFrame` | postfix | palette UI build/refresh on frame open |

**Game updates.** Compiling against a new game version does not prove the built DLL loads on it: a field changing from int to an enum compiles fine and throws `MissingFieldException` at runtime (experimental_update5, 2026-12). The exception surfaces in the *caller*, before the callee's own try block starts, which is why the optional features are wrapped from outside. `tools/check-refs` checks every reference in the built DLL; names reached by reflection still need checking by hand.

Both world patches exist so a crashed or skipped teardown can't leak one world's state into the next; `Mod.ResetWorldState` destroys the batches, clears tracking, invalidates the shape map (rebuilt lazily from the next world's templates), and tears down palette UI objects. Process-correct state (codes, preview capture, picker probe) survives by design.

## What the game's loader does with modInfo

The modInfo asset names the mod's assemblies (`["BCnEncoder.dll", "TextureRoller.dll"]` — order matters, dependencies first) and its asset bundle. The loader reads each DLL and loads it via `Assembly.Load(byte[])` — a *byte-load*, which works for straightforward managed references but leaves the assembly invisible to native typeref resolution (the fact that forced the Boot-side LoadFrom for System.Numerics.Vectors — dive 11's subject). The bundle is memory-mapped once listed, which is why `fmk-build.sh` warns against copying a rebuilt bundle over a running game's file.
