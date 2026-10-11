#!/usr/bin/env python3
"""Derive PBR companion maps for albedo-only textures (Materialize-style).

Usage: derive_pbr.py <dir> [--strength 1.0] [--invert]

For every <Name>_Color.png in <dir> lacking companions, writes:
  <Name>_NormalGL.png     Sobel gradients over the derived height
  <Name>_Displacement.png multi-scale luminance height, normalized

Aimed at hand-painted art, where luminance ~ height is usually right
(painted mortar/cracks are dark = deep) and derived maps should stay
SUBTLE — painted highlights already fake the lighting, so strong
derived relief double-lights. Wrapped (tiling) blurs/gradients so
seams stay seamless. The scanner auto-joins the new maps into each
texture's family; the cache bakes normals + POM height from them.
"""
import os
import sys

import numpy as np
from PIL import Image


def wrap_blur(a, radius):
    if radius < 1:
        return a
    out = a
    for axis in (0, 1):
        acc = np.zeros_like(out)
        for off in range(-radius, radius + 1):
            acc += np.roll(out, off, axis=axis)
        out = acc / (2 * radius + 1)
    return out


def main():
    args = [a for a in sys.argv[1:] if not a.startswith('--')]
    strength = 1.0
    if '--strength' in sys.argv:
        strength = float(sys.argv[sys.argv.index('--strength') + 1])
    invert = '--invert' in sys.argv
    root = args[0]
    made = 0
    for f in sorted(os.listdir(root)):
        if not f.endswith('_Color.png'):
            continue
        base = f[:-len('_Color.png')]
        normal_path = os.path.join(root, base + '_NormalGL.png')
        disp_path = os.path.join(root, base + '_Displacement.png')
        # fill only what is MISSING — never overwrite an authored map. A
        # pack that ships a real normal but no displacement must keep its
        # normal (the all-or-nothing skip used to clobber it). Also honour
        # a real normal under the plain _Normal name.
        want_normal = not (os.path.exists(normal_path)
                           or os.path.exists(os.path.join(root, base + '_Normal.png')))
        want_disp = not os.path.exists(disp_path)
        if not want_normal and not want_disp:
            continue
        img = np.array(Image.open(os.path.join(root, f)).convert('RGB')).astype(np.float64)
        lum = (0.299 * img[:, :, 0] + 0.587 * img[:, :, 1] + 0.114 * img[:, :, 2]) / 255.0
        if invert:
            lum = 1.0 - lum
        h, w = lum.shape
        # multi-scale height: fine detail + medium forms, large-scale
        # lighting gradients suppressed (painted vignettes are not geometry)
        fine = lum - wrap_blur(lum, max(1, w // 128))
        medium = wrap_blur(lum, max(1, w // 128)) - wrap_blur(lum, max(2, w // 16))
        height = 0.5 + fine * 0.6 + medium * 0.8
        height = np.clip((height - height.min()) / max(1e-6, height.max() - height.min()), 0, 1)

        # normals: wrapped central differences over the height field
        scale = 2.0 * strength
        dx = (np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)) * scale * w / 512.0
        dy = (np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)) * scale * h / 512.0
        nz = np.ones_like(height)
        length = np.sqrt(dx * dx + dy * dy + nz * nz)
        normal = np.stack([
            (-dx / length * 0.5 + 0.5) * 255,
            (dy / length * 0.5 + 0.5) * 255,   # GL convention: +Y up
            (nz / length * 0.5 + 0.5) * 255,
        ], axis=-1).astype(np.uint8)

        wrote = []
        if want_normal:
            Image.fromarray(normal).save(normal_path)
            wrote.append('normal')
        if want_disp:
            Image.fromarray((height * 255).astype(np.uint8)).convert('L').save(disp_path)
            wrote.append('displacement')
        made += 1
        print(f'{base}: ' + ' + '.join(wrote))
    print(f'derived {made} map pairs')


if __name__ == '__main__':
    main()
