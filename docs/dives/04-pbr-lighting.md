# Dive 4: PBR lighting theory — what the numbers in your maps actually do

## The question being answered, eight million times a frame

Dive 1 ended with "hand everything to the lighting calculation." Here's what that calculation is: given a surface point (its color, orientation, and material numbers), a light (direction, color, intensity), and a viewer direction, **how much light of what color leaves this point toward the camera?** The function answering that is called a BRDF, and "physically based rendering" just means: use a BRDF built from how light actually behaves, so materials look right under *any* lighting instead of being hand-tuned for one scene.

Everything reduces to one physical event: light hits a boundary between air and stuff. Two things can happen, and the entire PBR parameter set is just budgeting between them.

## The two paths: reflection and the body

**Path one — specular**: some light bounces *off the surface* like a ball off pavement, never entering the material. It keeps the light's own color (sun-white stays sun-white), and it leaves near the mirror direction. This is sheen, glare, highlights.

**Path two — diffuse**: the rest *enters the material*, ricochets among its molecules, gets partially absorbed — the absorption is what colors it — and exits in a random direction. This is the "body color" of things: a red brick is red because its interior eats non-red light and spits red back out in all directions. That's **albedo**: the diffuse survival rate per color channel.

Every material is a mix of the two paths, and the split is governed by one quantity with a name you know from the workflow war:

## F0 and Fresnel: everything is a mirror at the right angle

**F0** is the fraction of light taking the specular path when it arrives *head-on*. For water, plastic, brick, wood, skin — all non-metals ("dielectrics") — F0 is remarkably uniform: **about 4%**, nearly colorless. That's the `0.04` constant in our marshaling code. It's why physics says a dielectric can never be specular-free: 4% always bounces.

But F0 is only the head-on story. As the light-to-surface angle gets shallower, reflectance climbs — for *every* material — reaching essentially **100% at grazing**. That's the Fresnel effect, and you've seen it your whole life: a lake is transparent at your feet and a mirror toward the horizon; a wooden floor glares toward a window. It's also why the "matte" black beam still bloomed at grazing sun angles — matte controls the *spread* of that reflection, not Fresnel's *existence*.

## Metals: the other kind of matter

Metals break the pattern in two ways. First, their interiors are electron seas that absorb entering light almost instantly — **metals have no diffuse path**. No body color. Second, their specular reflection is both huge (F0 from 60% to 100%) and **tinted**: gold reflects gold-colored light, copper reflects copper. A metal *is* its reflection.

This is why accent metals only come alive with environment to reflect, and why the metallic cap exists: a full metal with nothing but skybox to mirror becomes a sky-and-ground smear — no diffuse to fall back on.

## Energy conservation: the bookkeeping rule

Light out can't exceed light in, which produces the two budget rules the code enforces:

1. **Specular and diffuse share one budget.** Whatever F0 takes off the top, diffuse can only work with the remainder — that's the `EnergyConservationBetweenDiffuseAndSpecular` call Unity applies, and the thing our marshaling *pre-divides* against so the conversion lands exactly.
2. **Roughness spreads energy; it doesn't spend it.** A rough surface reflects the *same total* specular light as a polished one — smeared over a wide dull lobe instead of a tight bright spot. Roughness is the microfacet disagreement from the Toksvig dive: perfectly aligned micro-mirrors give you one intense highlight; scattered ones divide it into a broad glow. Same photons, different distribution.

## Now the workflows make sense

Both workflows are just *parameterizations* of the same physics — (diffuse color, F0, roughness) — differing in what they let you say:

**Metallic workflow** (our textures): you supply `albedo`, `metallic`, `smoothness`, and the renderer derives the physical trio: for a dielectric (metallic 0), diffuse = albedo and F0 = 0.04; for a metal (metallic 1), diffuse = 0 and F0 = albedo. `Metallic` interpolates between those two readings — one color map cleverly doing double duty. Its virtue is that **you can't express impossible materials**: every reachable combination is physical. Its limitation is the same sentence: you can't express *impossible materials*.

**Specular workflow** (the game's shader): you supply diffuse color and specular color as *independent* maps. Full freedom — including non-physical freedom. And FOUNDRY uses that freedom on purpose: a **glossy black** with diffuse ≈ 0 and specular ≈ 0.22 is five times any dielectric's F0 with none of a metal's tint — physically dubious, artistically exactly what a toon-industrial I-beam should look like. That's why every metallic-workflow approximation of the beam failed: matte constants, albedo-derived matte, metal emulation — each was the *closest physical material* to a deliberately unphysical one, and each was visibly wrong in a different direction. The endgame — run the specular workflow ourselves, convert our painted maps through the exact identity, pass vanilla's raw numbers straight through — stops translating between dialects and just speaks both.

(`ComputeFoundrySpecular`, the game's albedo-derived branch, is the same freedom used the other way: *deriving* specular from albedo with artist-tuned factors — a stylistic law, not physics, which is why parity meant replicating its quirks rather than correcting them.)

## The second light source: everything else

Direct sun is half the picture. The other half is **ambient/indirect** light — the sky, the ground bounce, the environment — and PBR handles it with the same split: ambient diffuse (an averaged environment color modulated by albedo) and ambient *specular* — reflections of the environment itself, sampled from a cubemap (the skybox, or a local reflection probe if the game placed one; for player structures FOUNDRY doesn't, hence the cap).

One detail ties this to dive 2 beautifully: how do you make a *rough* surface reflect the environment blurrily? You blur the cubemap — at many strengths — and store them as its **mip levels**. Roughness selects the mip. The same pyramid machinery, reused as a physics approximation: sharp chrome samples mip 0, dull plastic samples a deep blurry level. A matte-ish surface's soft sky bloom is a high mip of the skybox cubemap arriving via Fresnel.

## The mental model to keep

1. **Two paths**: bounce off (specular — light's color, F0-sized, angle-boosted by Fresnel) or enter-and-scatter (diffuse — material's color). Metal = specular only, tinted. Dielectric = 4% specular plus colored diffuse.
2. **Three real quantities** — diffuse color, F0, roughness — and both workflows are just different UIs over them: metallic can't lie, specular may.
3. **Conservation twice**: specular and diffuse split one budget; roughness redistributes, never adds.
4. The parameter-to-map decoder ring for the cache: albedo feeds diffuse (or F0 when metallic), metal-gloss feeds the interpolator and roughness, the normal map steers *where* the mirror direction points per pixel.
