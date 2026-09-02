#!/usr/bin/env python3
"""Import 3dtextures.me material folders into a Library~ category.

Usage: import_3dtextures.py <src_root> <library_category_dir>

<src_root> holds one folder per material (gdown --folder output) plus
manifest.json ({slug: {title, link, drive}}). Each material's known
map files are converted to PNG and renamed to the standard-dialect
convention the scanner auto-detects:

  basecolor/base_color/albedo/diffuse -> _Color
  normal (OpenGL on 3dtextures)       -> _NormalGL
  height/displacement                 -> _Displacement
  roughness                           -> _Roughness
  metallic/metalness                  -> _Metalness
  emissive/emission                   -> _Emission
  ambientocclusion/ao                 -> _AmbientOcclusion

Materials without a basecolor are skipped. Preview renders, .sbsar and
anything unrecognized are ignored. A CREDITS.txt (CC0, with source
links) is written alongside.
"""
import json
import os
import re
import sys

from PIL import Image

SUFFIX_MAP = {
    'basecolor': 'Color', 'base_color': 'Color', 'albedo': 'Color', 'diffuse': 'Color',
    'normal': 'NormalGL', 'normalgl': 'NormalGL', 'normaldx': 'NormalDX',
    'height': 'Displacement', 'displacement': 'Displacement',
    'roughness': 'Roughness',
    'metallic': 'Metalness', 'metalness': 'Metalness',
    'emissive': 'Emission', 'emission': 'Emission',
    'ambientocclusion': 'AmbientOcclusion', 'ambient_occlusion': 'AmbientOcclusion', 'ao': 'AmbientOcclusion',
    # older 3dtextures uploads use abbreviated map names
    'color': 'Color', 'disp': 'Displacement', 'norm': 'NormalGL', 'occ': 'AmbientOcclusion', 'rough': 'Roughness',
}


def classify(filename):
    stem = os.path.splitext(filename)[0].lower()
    for suffix, kind in sorted(SUFFIX_MAP.items(), key=lambda kv: -len(kv[0])):
        if stem.endswith('_' + suffix) or stem.endswith(suffix) and '_' not in stem:
            return kind
    return None


def main():
    src_root, dest = sys.argv[1], sys.argv[2]
    os.makedirs(dest, exist_ok=True)
    manifest = json.load(open(os.path.join(src_root, 'manifest.json')))
    credits = []
    imported = skipped = 0
    for slug in sorted(os.listdir(src_root)):
        mdir = os.path.join(src_root, slug)
        if not os.path.isdir(mdir):
            continue
        title = manifest.get(slug, {}).get('title') or slug.replace('-', ' ').title()
        title = re.sub(r'\s*[–—-]\s*Free Seamless.*$', '', title, flags=re.I)
        name = re.sub(r'\s+', ' ', title).strip()
        maps = {}
        for base, _, files in os.walk(mdir):
            for f in files:
                if not f.lower().endswith(('.jpg', '.jpeg', '.png')):
                    continue
                kind = classify(f)
                if kind and kind not in maps:
                    maps[kind] = os.path.join(base, f)
        if 'Color' not in maps:
            print(f'SKIP {name}: no basecolor ({sorted(maps)})')
            skipped += 1
            continue
        for kind, path in maps.items():
            img = Image.open(path)
            img = img.convert('L' if kind == 'Displacement' else 'RGB')
            img.save(os.path.join(dest, f'{name}_{kind}.png'))
        credits.append((name, manifest.get(slug, {}).get('link', '')))
        imported += 1
        print(f'{name}: {"+".join(sorted(maps))}')
    with open(os.path.join(dest, 'CREDITS.txt'), 'w') as f:
        f.write('Textures from 3dtextures.me (CC0) by Joao Paulo.\n\n')
        for name, link in credits:
            f.write(f'{name}  {link}\n')
    print(f'imported {imported}, skipped {skipped}')


if __name__ == '__main__':
    main()
