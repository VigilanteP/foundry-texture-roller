#!/usr/bin/env python3
"""Generate a colour spectrum of a smooth material (plaster, concrete) from
one neutral PBR base, so builders never have to ask "can I tint it?".

Tints the albedo by MULTIPLY toward each palette colour — physically what
a pigmented lime/cement surface does (white base * pigment), so the base's
mottling and detail survive proportionally. The normal/roughness/
displacement maps are colour-independent and shared verbatim across every
variant. Base is downscaled to --size first to keep source PNGs sane
(the cache re-downscales at bake time anyway).

  recolor.py <baseColorPng> <outDir> <MaterialName> [--size 1024] [--palette plaster|concrete]
Companion maps are found next to the base by ambientCG suffix.
"""
import colorsys, os, sys
from PIL import Image, ImageFilter
import numpy as np

# tasteful, spectrum-covering palettes (sRGB 0-255). Values kept fairly
# light so the multiply keeps surfaces read-as-that-colour, not muddy.
PALETTES = {
    "plaster": {
        "Warm White": (238, 234, 226), "Cream": (236, 223, 195),
        "Sand": (222, 202, 165), "Ochre": (206, 170, 108),
        "Terracotta": (200, 132, 101), "Clay Rose": (198, 150, 142),
        "Dusty Pink": (211, 178, 178), "Sage": (183, 194, 168),
        "Olive": (156, 158, 118), "Dusty Blue": (168, 190, 200),
        "Slate Blue": (140, 158, 175), "Taupe": (176, 162, 148),
        "Warm Grey": (168, 160, 150), "Charcoal": (96, 96, 100),
    },
    "concrete": {
        "Natural": (200, 198, 194), "Cool Grey": (176, 182, 188),
        "Warm Grey": (192, 182, 168), "Tan": (196, 178, 150),
        "Green Grey": (168, 180, 164), "Blue Grey": (158, 172, 184),
        "Rust": (188, 148, 128), "Charcoal": (104, 104, 108),
        "Graphite": (72, 74, 80),
    },
    # roofing tiles: richer, mid-saturation clay/slate tones (>= one reddish)
    "roof": {
        "Terracotta": (198, 104, 74), "Clay Brown": (166, 120, 92),
        "Slate Grey": (130, 138, 146), "Weathered Green": (146, 166, 138),
        "Sandstone": (212, 184, 142),
    },
    # weathered masonry: mossy / sooty / stained tones for ruined walls
    "weathered": {
        "Moss Grey": (168, 172, 150), "Sooty": (126, 124, 124),
        "Ochre Stain": (196, 170, 128), "Lichen": (154, 172, 146),
        "Rust Stain": (188, 150, 122),
    },
    # science-tier item colours: the EXACT sciencePack_color from the game's
    # item templates (StreamingAssets/Templates/ItemTemplate/_base_science_pack_*),
    # the canonical tier colours (tier I=teal, II=red, III=green, IV=gold,
    # V=magenta), mapped onto Peter's colour names. Supersedes the earlier
    # hand-eyeballed swatches, which ran too bright.
    "science": {
        "Science Red": (165, 38, 24), "Science Yellow": (175, 153, 10),
        "Science Green": (16, 128, 42), "Science Blue": (8, 141, 177),
        "Science Magenta": (216, 8, 215),
    },
    # the science tier HUES pulled down to the roof/weathered palette's
    # saturation and value, so they read as tinted brick/plaster that fits the
    # collection instead of eye-melting a whole matte surface. Magenta becomes a
    # dusty plum, not a laser. Use plain multiply (no --desaturate/--flat): a
    # saturated tint over a matte base amplifies every texture repeat, which is
    # what wrecked the pure-tier plasters; muting removes that.
    "science_muted": {
        "Science Red": (168, 92, 84), "Science Yellow": (188, 156, 58),
        "Science Green": (98, 150, 84), "Science Blue": (84, 144, 170),
        "Science Magenta": (174, 88, 154),
    },
}

SUFFIXES = ["NormalGL", "Normal", "NormalDX", "Roughness", "Displacement",
            "Height", "AmbientOcclusion", "Metalness"]


def find_companions(base_color_path):
    d = os.path.dirname(base_color_path)
    stem = os.path.basename(base_color_path)
    for tag in ("_Color", "_Albedo", "_BaseColor"):
        if stem.endswith(tag + ".png"):
            root = stem[: -len(tag + ".png")]
            break
    else:
        root = os.path.splitext(stem)[0]
    out = {}
    for suf in SUFFIXES:
        p = os.path.join(d, f"{root}_{suf}.png")
        if os.path.exists(p):
            out[suf] = p
    return out


def main():
    base = sys.argv[1]
    out_dir = sys.argv[2]
    name = sys.argv[3]
    size = int(sys.argv[sys.argv.index("--size") + 1]) if "--size" in sys.argv else 1024
    pal_name = sys.argv[sys.argv.index("--palette") + 1] if "--palette" in sys.argv else "plaster"
    # target mean the base normalises to before tinting: ~0.9 keeps a
    # near-white base (plaster) vivid; lower it for a darker base
    # (concrete) so variants stay grounded instead of washing pastel
    brightness = float(sys.argv[sys.argv.index("--brightness") + 1]) if "--brightness" in sys.argv else 0.9
    # --flat: ignore the base albedo entirely and fill each variant with the
    # EXACT palette colour. For near-flat bases (metal, whose detail lives in
    # the normal/roughness/metalness maps) this beats the multiply tint, which
    # a coloured base skews off-hue — the surface detail still comes from the
    # shared companion maps at render time.
    flat = "--flat" in sys.argv
    # --match-sv: keep each palette colour's HUE but remap its saturation and
    # value down to the base albedo's, so a vivid tint stops blasting the
    # surface detail out of a textured/metallic base. Paint stays vivid; the
    # textured variant reads as a muted, detailed version of the same tier hue.
    match_sv = "--match-sv" in sys.argv
    # --desaturate: strip the base albedo to luminance before multiply-tinting,
    # so an off-white/coloured base doesn't skew the pigment. Textured bases
    # (plaster) keep their mottling as luminance and the tint stays true.
    desaturate = "--desaturate" in sys.argv
    # --flatten: divide out the base's low-frequency illumination (a heavy blur
    # of its luminance), leaving only the fine surface detail. Removes a large,
    # non-seamless "cloud" baked into some albedos that otherwise TILES across a
    # surface — invisible on a dull tint, a screaming repeat under a saturated
    # one. Fine streaks/pores survive (they're high-frequency); the big gradient
    # dies. Do this and the whole colour set stays vivid AND tiles clean.
    flatten = "--flatten" in sys.argv
    # --deband: equalise the base's per-column then per-row average brightness,
    # so a faint directional brightness profile can't show up as a bright/dark
    # BAND at every tile edge when the texture repeats. Only the 1-D average
    # profile is divided out; per-pixel detail (which varies within a column)
    # is untouched, so fine grain/brush survives and the surface just stops
    # banding across a tiled wall.
    deband = "--deband" in sys.argv
    palette = PALETTES[pal_name]

    os.makedirs(out_dir, exist_ok=True)
    color = Image.open(base).convert("RGB")
    if max(color.size) > size:
        color = color.resize((size, size), Image.LANCZOS)
    arr = np.asarray(color).astype(np.float32) / 255.0
    if desaturate:
        lum = arr @ np.array([0.299, 0.587, 0.114], np.float32)
        arr = np.repeat(lum[:, :, np.newaxis], 3, axis=2)
    if flatten:
        lum = arr @ np.array([0.299, 0.587, 0.114], np.float32)
        lo = np.asarray(Image.fromarray(np.clip(lum * 255, 0, 255).astype(np.uint8))
                        .filter(ImageFilter.GaussianBlur(radius=max(8, arr.shape[0] // 10))),
                        np.float32) / 255.0
        gain = lo.mean() / np.clip(lo, 1e-3, None)
        arr = np.clip(arr * gain[:, :, np.newaxis], 0, 1)
    if deband:
        for axis in (0, 1):  # 0: kill vertical bands (per-column), 1: horizontal
            lum = arr @ np.array([0.299, 0.587, 0.114], np.float32)
            prof = lum.mean(axis=axis, keepdims=True)         # 1-D average profile
            gain = prof.mean() / np.clip(prof, 1e-3, None)
            arr = np.clip(arr * gain[:, :, np.newaxis], 0, 1)

    # normalise the base so its mean maps to ~0.9 grey: keeps the tint
    # vivid instead of doubling the base's own darkness into the pigment
    base_mean = float(arr.mean())
    if match_sv:
        br, bg, bb = arr.reshape(-1, 3).mean(0)
        _, base_s, base_v = colorsys.rgb_to_hsv(br, bg, bb)
    norm = np.clip(arr * (brightness / max(base_mean, 1e-3)), 0, 1)

    companions = find_companions(base)
    comp_imgs = {suf: Image.open(p).convert("RGB") for suf, p in companions.items()}
    for suf, im in list(comp_imgs.items()):
        if max(im.size) > size:
            comp_imgs[suf] = im.resize((size, size), Image.LANCZOS)

    made = 0
    for cname, rgb in palette.items():
        r, g, b = np.array(rgb, np.float32) / 255.0
        if match_sv:
            h, _, _ = colorsys.rgb_to_hsv(float(r), float(g), float(b))
            r, g, b = colorsys.hsv_to_rgb(h, base_s, base_v)
        tint = np.array([r, g, b], np.float32)
        pigment = tint * np.ones_like(norm) if flat else norm * tint
        out = np.clip(pigment * 255.0, 0, 255).astype(np.uint8)
        vname = f"{name} {cname}"
        Image.fromarray(out).save(os.path.join(out_dir, f"{vname}_Color.png"))
        for suf, im in comp_imgs.items():
            im.save(os.path.join(out_dir, f"{vname}_{suf}.png"))
        made += 1
    print(f"{name}: {made} colour variants -> {out_dir}"
          f" (maps: Color + {', '.join(comp_imgs) or 'none'})")


if __name__ == "__main__":
    main()
