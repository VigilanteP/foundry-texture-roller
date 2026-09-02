// Pure pixel transformations: loops over pixels, never touches IO
// (TextureCache owns IO). Bulk Color32[] ops only — per-pixel GetPixel
// crosses the interop boundary per call.
using UnityEngine;

namespace TextureRoller
{
    public static class ImageOps
    {
        // Area-average downscale to max longest edge, in place; 0 disables. Skips
        // reductions under 2x (soft box blur, little memory won). sRGB channels
        // average in linear light via the LUTs below (docs/dives/03).
        static readonly float[] srgbToLinear = BuildSrgbToLinear();
        static readonly byte[] linearToSrgb = BuildLinearToSrgb();

        static float[] BuildSrgbToLinear()
        {
            var table = new float[256];
            for (int i = 0; i < 256; i++)
            {
                float c = i / 255f;
                table[i] = c <= 0.04045f ? c / 12.92f : Mathf.Pow((c + 0.055f) / 1.055f, 2.4f);
            }
            return table;
        }

        static byte[] BuildLinearToSrgb()
        {
            var table = new byte[4096];
            for (int i = 0; i < 4096; i++)
            {
                float l = i / 4095f;
                float c = l <= 0.0031308f ? l * 12.92f : 1.055f * Mathf.Pow(l, 1f / 2.4f) - 0.055f;
                table[i] = (byte)Mathf.Clamp(Mathf.RoundToInt(c * 255f), 0, 255);
            }
            return table;
        }

        public static byte AverageSrgb(byte a, byte b, byte c, byte d)
        {
            float linear = (srgbToLinear[a] + srgbToLinear[b] + srgbToLinear[c] + srgbToLinear[d]) * 0.25f;
            return linearToSrgb[Mathf.Clamp(Mathf.RoundToInt(linear * 4095f), 0, 4095)];
        }

        static byte AverageSrgbSum(float linearSum, int count)
        {
            return linearToSrgb[Mathf.Clamp(Mathf.RoundToInt(linearSum / count * 4095f), 0, 4095)];
        }

        // srgbColor: average red/green/blue in linear light (albedo,
        // emission); data maps pass false and average raw bytes.
        public static void Downscale(ref Color32[] px, ref int w, ref int h, int max, bool srgbColor)
        {
            if (max <= 0 || Mathf.Max(w, h) < max * 2) return;
            float scale = max / (float)Mathf.Max(w, h);
            int nw = Mathf.Max(1, Mathf.RoundToInt(w * scale));
            int nh = Mathf.Max(1, Mathf.RoundToInt(h * scale));
            var np = new Color32[nw * nh];
            for (int y = 0; y < nh; y++)
            {
                int y0 = y * h / nh, y1 = Mathf.Max(y0 + 1, (y + 1) * h / nh);
                for (int x = 0; x < nw; x++)
                {
                    int x0 = x * w / nw, x1 = Mathf.Max(x0 + 1, (x + 1) * w / nw);
                    float lr = 0f, lg = 0f, lb = 0f;
                    int r = 0, g = 0, b = 0, a = 0, n = 0;
                    for (int sy = y0; sy < y1; sy++)
                        for (int sx = x0; sx < x1; sx++)
                        {
                            Color32 p = px[sy * w + sx];
                            if (srgbColor)
                            {
                                lr += srgbToLinear[p.r]; lg += srgbToLinear[p.g]; lb += srgbToLinear[p.b];
                            }
                            else
                            {
                                r += p.r; g += p.g; b += p.b;
                            }
                            a += p.a; n++;
                        }
                    np[y * nw + x] = srgbColor
                        ? new Color32(AverageSrgbSum(lr, n), AverageSrgbSum(lg, n), AverageSrgbSum(lb, n), (byte)(a / n))
                        : new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
                }
            }
            px = np; w = nw; h = nh;
        }

        // normal-map prep, both dialects (they differ only by the flip):
        // alpha stripped to opaque, optional DirectX -> OpenGL green flip
        public static void PrepareNormal(Color32[] px, bool flipGreen)
        {
            for (int i = 0; i < px.Length; i++)
            {
                if (flipGreen) px[i].g = (byte)(255 - px[i].g);
                px[i].a = 255;
            }
        }

        // Minecraft labpbr _s -> MG in place: smoothness lives in R, metals
        // flagged per pixel with G >= 230; output packs metal in RGB,
        // gloss in A
        public static void MetalGlossFromMinecraftSpec(Color32[] px, byte metalDefault)
        {
            for (int i = 0; i < px.Length; i++)
            {
                byte metal = px[i].g >= 230 ? (byte)255 : metalDefault;
                px[i] = new Color32(metal, metal, metal, px[i].r);
            }
        }

        // Standard MG: gloss = inverted roughness, metalness CONTINUOUS. Null maps
        // fall back (gloss 60 / metalDefault); metal nearest-sampled so mismatched
        // sizes degrade gracefully. w/h: output dims; mw/mh: metalness map dims.
        public static Color32[] ComposeMetalGloss(Color32[] rough, Color32[] metal, int w, int h, int mw, int mh, byte metalDefault)
        {
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    byte gloss = 60;
                    if (rough != null) gloss = (byte)(255 - rough[i].r);
                    byte metalness = metalDefault;
                    if (metal != null) metalness = metal[(y * mh / h) * mw + (x * mw / w)].r;
                    px[i] = new Color32(metalness, metalness, metalness, gloss);
                }
            return px;
        }

        // channel extraction for the height bake: 0-255 floats
        public static float[] ChannelR(Color32[] px)
        {
            float[] channel = new float[px.Length];
            for (int i = 0; i < px.Length; i++) channel[i] = px[i].r;
            return channel;
        }

        public static float[] ChannelA(Color32[] px)
        {
            float[] channel = new float[px.Length];
            for (int i = 0; i < px.Length; i++) channel[i] = px[i].a;
            return channel;
        }

        // height bake: min-max normalize to full range + triple box blur
        // (box^3 approximates gaussian; sharp height cliffs streak under
        // single-tap parallax). In place. Returns false when the channel is
        // constant — no height data packed in this map, nothing to bake.
        public static bool NormalizeHeight(float[] height, int w, int h)
        {
            float lo = 255f, hi = 0f;
            for (int i = 0; i < height.Length; i++)
            {
                if (height[i] < lo) lo = height[i];
                if (height[i] > hi) hi = height[i];
            }
            if (hi - lo <= 1f) return false;
            float scale = 255f / (hi - lo);
            for (int i = 0; i < height.Length; i++) height[i] = (height[i] - lo) * scale;
            int radius = Mathf.Max(1, w * 3 / 1024);
            BoxBlur(height, w, h, radius);
            BoxBlur(height, w, h, radius);
            BoxBlur(height, w, h, radius);
            return true;
        }

        // gray Color32[] from a 0-255 float field (height bake output)
        public static Color32[] GrayFromField(float[] field)
        {
            var px = new Color32[field.Length];
            for (int i = 0; i < field.Length; i++)
            {
                byte gray = (byte)Mathf.Clamp(Mathf.RoundToInt(field[i]), 0, 255);
                px[i] = new Color32(gray, gray, gray, 255);
            }
            return px;
        }

        // labpbr emission mask from _s alpha: 255 = none, 0-254 = strength.
        // Returns null when NO pixel carries emission (nothing authored).
        public static float[] EmissionMaskFromSpecAlpha(Color32[] spec)
        {
            bool any = false;
            float[] mask = new float[spec.Length];
            for (int i = 0; i < spec.Length; i++)
            {
                byte a = spec[i].a;
                if (a != 255) { mask[i] = a / 254f; any = true; }
            }
            return any ? mask : null;
        }

        // fallback mask: smoothstep over albedo luminance — on light-source
        // textures the glowing region is the bright region
        public static float[] EmissionMaskFromLuminance(Color32[] albedo)
        {
            const float lo = 0.45f, hi = 0.75f;
            float[] mask = new float[albedo.Length];
            for (int i = 0; i < albedo.Length; i++)
            {
                float lum = (0.299f * albedo[i].r + 0.587f * albedo[i].g + 0.114f * albedo[i].b) / 255f;
                float t = Mathf.Clamp01((lum - lo) / (hi - lo));
                mask[i] = t * t * (3f - 2f * t);
            }
            return mask;
        }

        // albedo x mask in place, alpha forced opaque — the emission map is
        // the lit regions of the albedo at mask strength
        public static void ApplyEmissionMask(Color32[] albedo, float[] mask)
        {
            for (int i = 0; i < albedo.Length; i++)
            {
                float m = mask[i];
                albedo[i] = new Color32(
                    (byte)Mathf.RoundToInt(albedo[i].r * m),
                    (byte)Mathf.RoundToInt(albedo[i].g * m),
                    (byte)Mathf.RoundToInt(albedo[i].b * m), 255);
            }
        }

        // multiply ambient occlusion into the albedo, strength-lerped
        // (1 = full crevice shading, 0 = untouched). Photoscan albedos are
        // de-lit — the shading a viewer expects in mortar joints and seams
        // lives in the AO map. Nearest-sample so mismatched map sizes
        // degrade gracefully.
        public static void ApplyAO(Color32[] albedo, int w, int h, Color32[] ao, int aw, int ah, float strength)
        {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float occlusion = ao[(y * ah / h) * aw + (x * aw / w)].r / 255f;
                    float factor = 1f + (occlusion - 1f) * strength;
                    albedo[i] = new Color32(
                        (byte)Mathf.RoundToInt(albedo[i].r * factor),
                        (byte)Mathf.RoundToInt(albedo[i].g * factor),
                        (byte)Mathf.RoundToInt(albedo[i].b * factor), albedo[i].a);
                }
        }

        // constant-color fill (the tiny MG stub when only a scalar metallic
        // is configured)
        // Toksvig: shortened averaged normals ARE microfacet variance the
        // smoothness channel must absorb (docs/dives/02). normals: same mip size.
        public static void ApplyToksvig(Color32[] mg, Color32[] normals, int count)
        {
            for (int i = 0; i < count; i++)
            {
                float x = normals[i].r / 127.5f - 1f;
                float y = normals[i].g / 127.5f - 1f;
                float z = normals[i].b / 127.5f - 1f;
                float len = Mathf.Sqrt(x * x + y * y + z * z);
                if (len >= 0.999f || len < 1e-3f) continue;
                float variance = (1f - len) / len;
                float smoothness = mg[i].a / 255f;
                float roughness = 1f - smoothness;
                float widened = Mathf.Sqrt(Mathf.Min(1f, roughness * roughness + variance));
                mg[i].a = (byte)Mathf.RoundToInt(Mathf.Clamp01(1f - widened) * 255f);
            }
        }

        // Variance-preserving roughness mip (RMS): box-averaging smoothness
        // underestimates roughness — docs/dives/02 (Toksvig section).
        public static void RmsRoughnessDownsample(Color32[] parent, int parentW, int parentH,
                                                  Color32[] child, int childW, int childH)
        {
            for (int y = 0; y < childH; y++)
            {
                int y0 = y * 2;
                int y1 = Mathf.Min(y0 + 1, parentH - 1);
                for (int x = 0; x < childW; x++)
                {
                    int x0 = x * 2;
                    int x1 = Mathf.Min(x0 + 1, parentW - 1);
                    float sum = 0f;
                    sum += Sq(1f - parent[y0 * parentW + x0].a / 255f);
                    sum += Sq(1f - parent[y0 * parentW + x1].a / 255f);
                    sum += Sq(1f - parent[y1 * parentW + x0].a / 255f);
                    sum += Sq(1f - parent[y1 * parentW + x1].a / 255f);
                    float rms = Mathf.Sqrt(sum / 4f);
                    child[y * childW + x].a = (byte)Mathf.RoundToInt(Mathf.Clamp01(1f - rms) * 255f);
                }
            }
        }

        static float Sq(float v) => v * v;

        public static Color32[] Fill(int w, int h, Color32 color)
        {
            var px = new Color32[w * h];
            for (int i = 0; i < px.Length; i++) px[i] = color;
            return px;
        }

        // separable box blur, in place
        // r: blur radius in PIXELS (kernel = 2r+1 wide); NormalizeHeight
        // runs three passes because box^3 approximates a gaussian
        static void BoxBlur(float[] data, int w, int h, int r)
        {
            float[] tmp = new float[data.Length];
            float norm = 1f / (2 * r + 1);
            for (int y = 0; y < h; y++)          // horizontal
            {
                int row = y * w;
                float acc = 0;
                for (int x = -r; x <= r; x++) acc += data[row + Wrap(x, w)];
                for (int x = 0; x < w; x++)
                {
                    tmp[row + x] = acc * norm;
                    acc += data[row + Wrap(x + r + 1, w)] - data[row + Wrap(x - r, w)];
                }
            }
            for (int x = 0; x < w; x++)          // vertical
            {
                float acc = 0;
                for (int y = -r; y <= r; y++) acc += tmp[Wrap(y, h) * w + x];
                for (int y = 0; y < h; y++)
                {
                    data[y * w + x] = acc * norm;
                    acc += tmp[Wrap(y + r + 1, h) * w + x] - tmp[Wrap(y - r, h) * w + x];
                }
            }
        }

        // wrap (not clamp): height maps tile, so the blur must see wrapped
        // neighbors or edge bias creates parallax seams at block boundaries
        static int Wrap(int i, int max) => ((i % max) + max) % max;
    }
}
