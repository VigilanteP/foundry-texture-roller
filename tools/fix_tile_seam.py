#!/usr/bin/env python3
"""Repair a texture whose tiling seam differs from its interior pattern.

The disease (Tile1015, Steelfloor7, ...): the source has a baked shadow
or lighting bias at one wrap edge, so the tiled seam renders heavier
than the texture's own interior lines — an obvious repeat pattern at
distance, tripled by the derive_pbr pipeline (albedo + height + normal
all inherit it).

The cure: transplant a band of INTERIOR content (centered on a
reference feature that looks correct, e.g. an interior grout line)
over the seam, feathered, in the color map — then re-derive relief and
transplant the SAME band in the derived maps, which kills any
wide-neighborhood asymmetry the derivation reintroduces.

Usage:
  fix_tile_seam.py "<dir>/<Name>" <interior_center_row> [--band 150]
                   [--feather 20] [--axis y]
The original color map is backed up to Library-benched~/originals/
before the first modification. Rerunnable (works from the backup).
"""
import os
import shutil
import subprocess
import sys

import numpy as np
from PIL import Image


def transplant(array, center, band, feather, axis):
    if axis == 'x':
        array = array.transpose(1, 0, 2)
    length = array.shape[0]
    out = array.copy()
    for off in range(-band, band):
        row = off % length
        src = center + off
        edge = min(off + band, band - 1 - off)
        alpha = min(1.0, edge / feather)
        out[row] = out[row] * (1 - alpha) + array[src] * alpha
    if axis == 'x':
        out = out.transpose(1, 0, 2)
    return out


def main():
    base = sys.argv[1]
    center = int(sys.argv[2])
    band = int(get_flag('--band', 150))
    feather = int(get_flag('--feather', 20))
    axis = get_flag('--axis', 'y')
    directory, name = os.path.split(base)

    backup_dir = os.path.join(os.path.dirname(directory), 'Library-benched~', 'originals')
    if not os.path.isdir(backup_dir):
        backup_dir = 'Library-benched~/originals'
    os.makedirs(backup_dir, exist_ok=True)
    color = f'{base}_Color.png'
    backup = os.path.join(backup_dir, f'{name}_Color.png')
    if not os.path.exists(backup):
        shutil.copy2(color, backup)

    source = np.asarray(Image.open(color).convert('RGB')).astype(np.float32)
    fixed = transplant(source, center, band, feather, axis)
    Image.fromarray(np.clip(fixed, 0, 255).astype(np.uint8)).save(color)

    # relief regenerates from the repaired color, then gets the same
    # transplant so derivation-scale asymmetries can't survive either
    for kind in ('NormalGL', 'Displacement'):
        path = f'{base}_{kind}.png'
        if os.path.exists(path):
            os.remove(path)
    subprocess.run([sys.executable, os.path.join(os.path.dirname(__file__), 'derive_pbr.py'), directory], check=True)
    for kind in ('NormalGL', 'Displacement'):
        path = f'{base}_{kind}.png'
        arr = np.asarray(Image.open(path).convert('RGB')).astype(np.float32)
        Image.fromarray(np.clip(transplant(arr, center, band, feather, axis), 0, 255)
                        .astype(np.uint8)).save(path)
    print(f'{name}: seam <- interior rows {center - band}..{center + band} (axis {axis})')


def get_flag(flag, default):
    if flag in sys.argv:
        return sys.argv[sys.argv.index(flag) + 1]
    return default


if __name__ == '__main__':
    main()
