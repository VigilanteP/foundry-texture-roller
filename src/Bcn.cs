// Block compression + DDS container for the cache. BCnEncoder.NET does the
// block math; formats, rationale, and history: docs/dives/15-bcn-dds.md.
using System.Collections.Generic;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using UnityEngine;

namespace TextureRoller
{
    public static class Bcn
    {
        public enum Format { Bc1, Bc3, Bc3Normal, Bc4, Bc7 }

        const int ClassicHeaderSize = 128;   // "DDS " + 124-byte header
        const int Dx10HeaderSize = 148;      // + 20-byte DX10 extension (BC7)

        // ---------------- public entry points ----------------

        public static byte[] EncodeDds(Color32[] pixels, int width, int height, Format format)
        {
            bool srgb = format == Format.Bc1 || format == Format.Bc7;
            return EncodeDdsFromMips(BuildMipChain(pixels, width, height, srgb), format);
        }

        // For maps whose mip content is adjusted per level before encoding
        // (Toksvig-widened metal-gloss); mips[0] carries the dimensions.
        public static byte[] EncodeDdsFromMips(List<(Color32[] px, int w, int h)> mips, Format format)
        {
            int width = mips[0].w;
            int height = mips[0].h;
            int blockBytes = BytesPerBlock(format);
            int headerSize = format == Format.Bc7 ? Dx10HeaderSize : ClassicHeaderSize;
            int total = headerSize;
            foreach ((Color32[] px, int w, int h) mip in mips)
                total += BlockCount(mip.w, mip.h) * blockBytes;

            var data = new byte[total];
            WriteHeader(data, width, height, mips.Count, format);
            int offset = headerSize;
            foreach ((Color32[] px, int w, int h) mip in mips)
            {
                byte[] blocks = EncodeMipLevel(mip.px, mip.w, mip.h, format);
                System.Array.Copy(blocks, 0, data, offset, blocks.Length);
                offset += BlockCount(mip.w, mip.h) * blockBytes;
            }
            return data;
        }

        // Minimal reader for our own files: dimensions, mip count, the
        // Unity format and where the pixel payload starts, so Materials
        // can construct the Texture2D and feed LoadRawTextureData.
        public static bool ParseDds(byte[] data, out int width, out int height,
                                    out int mipCount, out TextureFormat format, out int dataOffset)
        {
            width = 0; height = 0; mipCount = 1; format = TextureFormat.DXT1; dataOffset = ClassicHeaderSize;
            if (data.Length < ClassicHeaderSize) return false;
            if (ReadInt(data, 0) != 0x20534444) return false;   // "DDS "
            height = ReadInt(data, 12);
            width = ReadInt(data, 16);
            mipCount = Mathf.Max(1, ReadInt(data, 28));
            int fourCC = ReadInt(data, 84);
            switch (fourCC)
            {
                case 0x31545844: format = TextureFormat.DXT1; return true;   // DXT1
                case 0x35545844: format = TextureFormat.DXT5; return true;   // DXT5
                case 0x31495441: format = TextureFormat.BC4; return true;    // ATI1
                case 0x30315844:                                             // DX10 extension
                    if (data.Length < Dx10HeaderSize) return false;
                    dataOffset = Dx10HeaderSize;
                    if (ReadInt(data, 128) != 98) return false;              // DXGI_FORMAT_BC7_UNORM
                    format = TextureFormat.BC7;
                    return true;
                default: return false;
            }
        }

        // ---------------- mip chain ----------------

        // srgbColor: average color channels in linear light (docs/dives/03); data
        // maps average raw bytes. Alpha is always linear.
        public static List<(Color32[] px, int w, int h)> BuildMipChain(Color32[] pixels, int width, int height, bool srgbColor)
        {
            var mips = new List<(Color32[] px, int w, int h)> { (pixels, width, height) };
            Color32[] current = pixels;
            int w = width;
            int h = height;
            while (w > 1 || h > 1)
            {
                int nw = Mathf.Max(1, w / 2);
                int nh = Mathf.Max(1, h / 2);
                var next = new Color32[nw * nh];
                for (int y = 0; y < nh; y++)
                {
                    int y0 = y * 2;
                    int y1 = Mathf.Min(y0 + 1, h - 1);
                    for (int x = 0; x < nw; x++)
                    {
                        int x0 = x * 2;
                        int x1 = Mathf.Min(x0 + 1, w - 1);
                        Color32 p00 = current[y0 * w + x0];
                        Color32 p01 = current[y0 * w + x1];
                        Color32 p10 = current[y1 * w + x0];
                        Color32 p11 = current[y1 * w + x1];
                        byte r, g, b;
                        if (srgbColor)
                        {
                            r = ImageOps.AverageSrgb(p00.r, p01.r, p10.r, p11.r);
                            g = ImageOps.AverageSrgb(p00.g, p01.g, p10.g, p11.g);
                            b = ImageOps.AverageSrgb(p00.b, p01.b, p10.b, p11.b);
                        }
                        else
                        {
                            r = (byte)((p00.r + p01.r + p10.r + p11.r + 2) / 4);
                            g = (byte)((p00.g + p01.g + p10.g + p11.g + 2) / 4);
                            b = (byte)((p00.b + p01.b + p10.b + p11.b + 2) / 4);
                        }
                        next[y * nw + x] = new Color32(r, g, b,
                            (byte)((p00.a + p01.a + p10.a + p11.a + 2) / 4));
                    }
                }
                mips.Add((next, nw, nh));
                current = next;
                w = nw;
                h = nh;
            }
            return mips;
        }

        // ---------------- per-level encode (BCnEncoder.NET) ----------------

        static int BytesPerBlock(Format format) =>
            format == Format.Bc1 || format == Format.Bc4 ? 8 : 16;

        static int BlockCount(int width, int height) =>
            ((width + 3) / 4) * ((height + 3) / 4);

        static byte[] EncodeMipLevel(Color32[] pixels, int width, int height, Format format)
        {
            var rgba = new byte[pixels.Length * 4];
            switch (format)
            {
                case Format.Bc3Normal:
                    // DXT5nm swizzle: X rides the alpha block's full 8
                    // bits, Y stays in green; R/B pinned so the color
                    // endpoints spend their bits on green
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        int o = i * 4;
                        rgba[o] = 255;
                        rgba[o + 1] = pixels[i].g;
                        rgba[o + 2] = 0;
                        rgba[o + 3] = pixels[i].r;
                    }
                    break;
                case Format.Bc4:
                    // single channel from red, replicated so any component
                    // the encoder reads sees the same value
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        int o = i * 4;
                        rgba[o] = pixels[i].r;
                        rgba[o + 1] = pixels[i].r;
                        rgba[o + 2] = pixels[i].r;
                        rgba[o + 3] = 255;
                    }
                    break;
                default:
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        int o = i * 4;
                        rgba[o] = pixels[i].r;
                        rgba[o + 1] = pixels[i].g;
                        rgba[o + 2] = pixels[i].b;
                        rgba[o + 3] = pixels[i].a;
                    }
                    break;
            }

            var encoder = new BcEncoder();
            encoder.Options.IsParallel = true;
            encoder.OutputOptions.GenerateMipMaps = false;
            encoder.OutputOptions.Quality = CompressionQuality.Balanced;
            encoder.OutputOptions.Format = format switch
            {
                Format.Bc1 => CompressionFormat.Bc1,
                Format.Bc4 => CompressionFormat.Bc4,
                Format.Bc7 => CompressionFormat.Bc7,
                _ => CompressionFormat.Bc3,
            };
            return encoder.EncodeToRawBytes(rgba, width, height, PixelFormat.Rgba32)[0];
        }

        // ---------------- DDS container ----------------

        static void WriteHeader(byte[] data, int width, int height, int mipCount, Format format)
        {
            int fourCC;
            switch (format)
            {
                case Format.Bc1: fourCC = 0x31545844; break;                       // DXT1
                case Format.Bc4: fourCC = 0x31495441; break;                       // ATI1
                case Format.Bc7: fourCC = 0x30315844; break;                       // DX10
                default: fourCC = 0x35545844; break;                               // DXT5
            }
            WriteInt(data, 0, 0x20534444);                                         // "DDS "
            WriteInt(data, 4, 124);                                                // header size
            WriteInt(data, 8, 0x000A1007);                                         // caps|h|w|pixelformat|mips|linearsize
            WriteInt(data, 12, height);
            WriteInt(data, 16, width);
            WriteInt(data, 20, BlockCount(width, height) * BytesPerBlock(format)); // mip0 linear size
            WriteInt(data, 28, mipCount);
            WriteInt(data, 76, 32);                                                // pixelformat size
            WriteInt(data, 80, 0x4);                                               // fourcc flag
            WriteInt(data, 84, fourCC);
            WriteInt(data, 108, 0x00401008);                                       // complex|texture|mipmap
            if (format == Format.Bc7)
            {
                WriteInt(data, 128, 98);                                           // DXGI_FORMAT_BC7_UNORM
                WriteInt(data, 132, 3);                                            // D3D10_RESOURCE_DIMENSION_TEXTURE2D
                WriteInt(data, 136, 0);                                            // miscFlag
                WriteInt(data, 140, 1);                                            // arraySize
                WriteInt(data, 144, 0);                                            // miscFlags2
            }
        }

        static int ReadInt(byte[] data, int offset) =>
            data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);

        static void WriteInt(byte[] data, int offset, int value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }
    }
}
