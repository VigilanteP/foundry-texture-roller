# Dive 3: Color management — sRGB, linear light, and maps that lie about being colors

## Why there are two number systems for brightness

Physical light is linear: two photons are twice one photon. If lighting math is to mean anything — adding two lamps, halving intensity with distance — it has to run on numbers proportional to *actual light energy*. Call that **linear space**.

Human eyes are not linear. We're exquisitely sensitive to differences between dark shades and nearly blind to equal-sized differences between bright ones — a survival-tuned logarithm. So if you store brightness in 8 bits *linearly*, you waste half your 256 values on bright distinctions nobody can see while starving the darks, which visibly band. The fix, standardized as **sRGB**, is to store not energy but roughly its square root-ish (a curve close to raising to 1/2.2): the encoding spends its precision where perception lives. Every PNG, JPEG, photograph, and monitor signal you've ever touched is sRGB. It's a *compression scheme for perception*, and it's so universal it feels like "just what color is."

The catch: sRGB numbers are **wrong to do math on**. sRGB 128 ("middle gray") is not half the light energy of white — it's about 21%. Add, average, or multiply sRGB values and you're doing physics on square roots: the answers come out dark and muddy. This single confusion is the most common rendering bug in history.

## The two-space contract

Modern renderers therefore run a strict contract: **store in sRGB, compute in linear**. Textures holding *color* are tagged sRGB; when the shader samples one, the GPU hardware decodes each texel to linear *before* filtering and hands the shader honest energy values. All lighting math happens linear. At the very end, the finished frame is encoded back to sRGB for the monitor. The shader author mostly never sees any of this — it's declared per-texture and handled in silicon — which is exactly what makes it dangerous: the only visible artifact of getting the tag wrong is that everything looks subtly, unfixably off.

## The distinction that actually matters: color maps versus data maps

Here's the load-bearing question for every texture in our cache: **do these bytes represent light, or numbers?**

- **Albedo, emission**: light. What color does this surface reflect or emit. These are true colors, tagged sRGB, hardware-decoded on sample.
- **Normal maps**: numbers. Each texel is a *direction vector* with x, y packed into byte ranges. Push those through the sRGB decode and you'd bend every stored vector — geometry corrupted by a photography curve.
- **Metal-gloss**: numbers. Metallic is a 0–1 parameter, smoothness is a 0–1 parameter. Not light.
- **Height**: a number. Meters of relief, scaled.

That's what the `linear: kind != "albedo" && kind != "emission"` line in `Materials.LoadMapFile` decides — it's the entire color-management policy of the mod in one expression, choosing which textures get the hardware decode and which are read raw. Tag a normal map as sRGB and your relief lighting skews everywhere; tag albedo as linear and every texture renders washed-out and pale. Both are silent, whole-scene, "something's wrong but nothing's *broken*" bugs.

## Where the project already lived this

The gamma-naive mip bug was exactly this contract violated on the bake side. Our CPU code averaged albedo *bytes* — sRGB values — when building mips and downscales. Averaging square-roots isn't averaging: a texel pair of dark grout and bright brick averaged in sRGB comes out darker than the true mixed energy, so every albedo mip drifted dark exactly where contrast lived. The fix mirrored what GPU hardware does: decode to linear (`srgbToLinear` LUT), average energies, re-encode (`linearToSrgb`). And the same classifier appears again in `Bcn.BuildMipChain`'s `srgbColor` flag — color maps take the LUT path, data maps average raw bytes, because *their* bytes are already in the right domain for arithmetic.

Note the pleasing symmetry: the sample-time decision (LoadMapFile's `linear:`) and the bake-time decision (Bcn's `srgbColor`) are the same classification enforced at two ends of the pipeline. If they ever disagree about a map kind, that's a bug with no error message — just a slightly wrong world.

## The mental model to keep

1. **sRGB is storage, linear is math.** Any arithmetic on color — lighting, averaging, mip-building, blending — belongs in linear light; sRGB exists only at rest and at the monitor.
2. **Ask of every texture: light or numbers?** Colors get the sRGB treatment; data maps must never touch the curve in either direction.
3. **These bugs don't crash — they discolor.** Too-dark mips, washed-out surfaces, warped relief. When a scene is wrong *everywhere gently*, audit the color tags before anything else.

That closes the cache's entire subject matter — what's stored, at what scales, in which number system.

## Addendum: where BCn sits in the two-space contract

**Compression happens in sRGB space, and that's a feature.** Our albedo pipeline is: linear-space mip averaging → re-encode to sRGB bytes → *those* sRGB bytes go to the BC1 encoder. The endpoints stored in every block are sRGB values, and the encoder's error metric ("how far is this reconstructed texel from the original") is measured in sRGB byte distance. That's accidentally the right metric: because sRGB is perceptually spaced, one unit of byte error costs roughly the same *visual* error whether it's in shadow or highlight. If we compressed linear-light values instead, the encoder would split its tiny palette budget evenly across energy — which perception doesn't do — spending precision on bright distinctions no one sees while letting the darks band. Perceptual encoding and lossy compression are natural allies; it's the same reason JPEG works in a gamma space.

**Decode order in hardware**: when the shader samples, the GPU decompresses the BC block first (producing sRGB bytes), *then* applies the sRGB-to-linear decode, then filters. All silicon, all per-fetch. The per-texture tag controlling that second step is set where we create the `Texture2D` — the same `linear` flag from `LoadMapFile`, applied now to a compressed format. So one flag governs the contract regardless of whether the bytes underneath are raw PNG pixels or BC blocks.

**The data maps compress in their native domain**, consistent with everything above: the DXT5nm normal blocks, the BC3 metal-gloss, the BC4 height all hold linear numbers, get no decode at sample time, and their encoders' error metrics are honestly numeric rather than perceptual — which is fine, because their consumers are equations, not eyes.

So the full albedo pipeline, end to end, reads: PNG (sRGB) → decode to linear for any resizing/averaging → back to sRGB → BC1-encode in perceptual space → sample-time block decode → hardware sRGB-to-linear → lighting math in linear → frame encoded back to sRGB for your monitor. Six domain transitions, every one deliberate — and the only bug ever shipped in that chain was the one place a transition was skipped (the naive mips).
