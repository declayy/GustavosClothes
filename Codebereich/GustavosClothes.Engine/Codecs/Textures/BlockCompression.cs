namespace GustavosClothes.Engine.Codecs.Textures;

/// <summary>
/// Native decoder for the block-compressed texture formats GTA V uses (BC1–BC5).
///
/// Written from the format specifications rather than adapted from an existing implementation, so
/// the engine owns its texture path outright. Every decoder writes straight into a caller-supplied
/// RGBA buffer — no per-block allocation, because a single archive scan decodes tens of thousands
/// of blocks and allocation would dominate the cost.
///
/// Layout rules shared by all BC formats: the image is a grid of 4×4 pixel blocks in row-major
/// order; images whose dimensions are not multiples of four still store whole blocks, and the
/// out-of-bounds pixels are simply skipped on write.
/// </summary>
public static class BlockCompression
{
    /// <summary>Bytes one 4×4 block occupies in the given format. 0 = not block compressed.</summary>
    public static int BlockBytes(TextureCompression c) => c switch
    {
        TextureCompression.Bc1 or TextureCompression.Bc4 => 8,
        TextureCompression.Bc2 or TextureCompression.Bc3 or TextureCompression.Bc5 => 16,
        _ => 0,
    };

    /// <summary>Exact byte size of one mip level in the given format.</summary>
    public static int LevelSize(TextureCompression c, int width, int height)
    {
        int bb = BlockBytes(c);
        if (bb == 0) return width * height * 4;              // uncompressed RGBA
        int bx = Math.Max(1, (width + 3) / 4);
        int by = Math.Max(1, (height + 3) / 4);
        return bx * by * bb;
    }

    /// <summary>
    /// Decode one mip level into a tightly packed RGBA byte buffer (4 bytes per pixel, top-down).
    /// Returns false when the source is too small for the requested dimensions, rather than
    /// reading past the end — a truncated file must degrade, not crash a bulk scan.
    /// </summary>
    public static bool Decode(TextureCompression format, ReadOnlySpan<byte> src,
                              int width, int height, Span<byte> dstRgba)
    {
        if (width <= 0 || height <= 0) return false;
        if (dstRgba.Length < width * height * 4) return false;
        if (src.Length < LevelSize(format, width, height)) return false;

        switch (format)
        {
            case TextureCompression.None:
                src[..(width * height * 4)].CopyTo(dstRgba);
                return true;
            case TextureCompression.Bc1: DecodeBc1(src, width, height, dstRgba); return true;
            case TextureCompression.Bc2: DecodeBc2(src, width, height, dstRgba); return true;
            case TextureCompression.Bc3: DecodeBc3(src, width, height, dstRgba); return true;
            case TextureCompression.Bc4: DecodeBc4(src, width, height, dstRgba); return true;
            case TextureCompression.Bc5: DecodeBc5(src, width, height, dstRgba); return true;
            default: return false;
        }
    }

    // ── colour block (shared by BC1/BC2/BC3) ────────────────────────────────────
    // 8 bytes: two RGB565 endpoints, then sixteen 2-bit indices.
    // When c0 > c1 the block has four opaque colours; otherwise the fourth index means
    // "fully transparent" and the third colour is the midpoint — that is how BC1 encodes 1-bit alpha.
    private static void DecodeColorBlock(ReadOnlySpan<byte> block, Span<byte> dst, int dstStride,
                                         int px, int py, int width, int height, bool forceOpaque)
    {
        ushort c0 = (ushort)(block[0] | (block[1] << 8));
        ushort c1 = (ushort)(block[2] | (block[3] << 8));

        Span<byte> r = stackalloc byte[4];
        Span<byte> g = stackalloc byte[4];
        Span<byte> b = stackalloc byte[4];
        Span<byte> a = stackalloc byte[4];

        Unpack565(c0, out r[0], out g[0], out b[0]);
        Unpack565(c1, out r[1], out g[1], out b[1]);
        a[0] = a[1] = a[2] = a[3] = 255;

        if (c0 > c1 || forceOpaque)
        {
            // 2/3 and 1/3 blends between the endpoints.
            r[2] = (byte)((2 * r[0] + r[1]) / 3); g[2] = (byte)((2 * g[0] + g[1]) / 3); b[2] = (byte)((2 * b[0] + b[1]) / 3);
            r[3] = (byte)((r[0] + 2 * r[1]) / 3); g[3] = (byte)((g[0] + 2 * g[1]) / 3); b[3] = (byte)((b[0] + 2 * b[1]) / 3);
        }
        else
        {
            // Midpoint + a transparent slot.
            r[2] = (byte)((r[0] + r[1]) / 2); g[2] = (byte)((g[0] + g[1]) / 2); b[2] = (byte)((b[0] + b[1]) / 2);
            r[3] = g[3] = b[3] = 0;
            a[3] = 0;
        }

        uint bits = (uint)(block[4] | (block[5] << 8) | (block[6] << 16) | (block[7] << 24));
        for (int y = 0; y < 4; y++)
        {
            int oy = py + y;
            if (oy >= height) break;
            for (int x = 0; x < 4; x++)
            {
                int ox = px + x;
                if (ox >= width) continue;
                int idx = (int)((bits >> (2 * (4 * y + x))) & 0x3);
                int o = oy * dstStride + ox * 4;
                dst[o] = r[idx]; dst[o + 1] = g[idx]; dst[o + 2] = b[idx]; dst[o + 3] = a[idx];
            }
        }
    }

    // ── encoding (BC1 / BC3) ─────────────────────────────────────────────────────
    // Range-fit encoder: endpoints are the block's RGB bounding-box corners. Fast, allocation-free,
    // and good enough for re-compressing already-authored game textures. It is deliberately paired
    // with the decoder above — the palette is rebuilt from the SAME rounded endpoints the decoder
    // will see, so decode(encode(x)) is stable rather than drifting.

    public static byte[] Encode(TextureCompression format, ReadOnlySpan<byte> srcRgba, int width, int height)
    {
        if (format is not (TextureCompression.Bc1 or TextureCompression.Bc3))
            throw new NotSupportedException($"Encode not implemented for {format} (only BC1/BC3).");
        var dst = new byte[LevelSize(format, width, height)];
        int bb = BlockBytes(format), di = 0;
        Span<byte> pr = stackalloc byte[16], pg = stackalloc byte[16], pbb = stackalloc byte[16], pa = stackalloc byte[16];
        for (int by = 0; by < height; by += 4)
            for (int bx = 0; bx < width; bx += 4, di += bb)
            {
                Gather(srcRgba, width, height, bx, by, pr, pg, pbb, pa);
                if (format == TextureCompression.Bc3)
                {
                    EncodeAlphaBlock(pa, dst.AsSpan(di, 8));
                    EncodeColorBlock(pr, pg, pbb, dst.AsSpan(di + 8, 8));
                }
                else
                {
                    EncodeColorBlock(pr, pg, pbb, dst.AsSpan(di, 8));
                }
            }
        return dst;
    }

    // Copy a 4x4 block into channel spans, clamping reads at the image edge (partial blocks repeat
    // the last in-bounds pixel so the endpoints aren't skewed by zeros).
    private static void Gather(ReadOnlySpan<byte> src, int w, int h, int bx, int by,
                               Span<byte> pr, Span<byte> pg, Span<byte> pb, Span<byte> pa)
    {
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                int sx = Math.Min(bx + x, w - 1), sy = Math.Min(by + y, h - 1);
                int o = (sy * w + sx) * 4, n = y * 4 + x;
                pr[n] = src[o]; pg[n] = src[o + 1]; pb[n] = src[o + 2]; pa[n] = src[o + 3];
            }
    }

    private static ushort Pack565(int r, int g, int b)
        => (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));

    private static void EncodeColorBlock(ReadOnlySpan<byte> pr, ReadOnlySpan<byte> pg, ReadOnlySpan<byte> pb, Span<byte> dst)
    {
        byte rMin = 255, gMin = 255, bMin = 255, rMax = 0, gMax = 0, bMax = 0;
        for (int i = 0; i < 16; i++)
        {
            rMin = Math.Min(rMin, pr[i]); rMax = Math.Max(rMax, pr[i]);
            gMin = Math.Min(gMin, pg[i]); gMax = Math.Max(gMax, pg[i]);
            bMin = Math.Min(bMin, pb[i]); bMax = Math.Max(bMax, pb[i]);
        }
        ushort e0 = Pack565(rMax, gMax, bMax);
        ushort e1 = Pack565(rMin, gMin, bMin);
        // 4-colour (opaque) mode requires e0 > e1. Equal endpoints (flat block) are fine.
        if (e0 < e1) (e0, e1) = (e1, e0);

        Span<byte> cr = stackalloc byte[4]; Span<byte> cg = stackalloc byte[4]; Span<byte> cb = stackalloc byte[4];
        Unpack565(e0, out cr[0], out cg[0], out cb[0]);
        Unpack565(e1, out cr[1], out cg[1], out cb[1]);
        cr[2] = (byte)((2 * cr[0] + cr[1]) / 3); cg[2] = (byte)((2 * cg[0] + cg[1]) / 3); cb[2] = (byte)((2 * cb[0] + cb[1]) / 3);
        cr[3] = (byte)((cr[0] + 2 * cr[1]) / 3); cg[3] = (byte)((cg[0] + 2 * cg[1]) / 3); cb[3] = (byte)((cb[0] + 2 * cb[1]) / 3);

        uint bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestD = int.MaxValue;
            for (int c = 0; c < 4; c++)
            {
                int dr = pr[i] - cr[c], dg = pg[i] - cg[c], db = pb[i] - cb[c];
                int d = dr * dr + dg * dg + db * db;
                if (d < bestD) { bestD = d; best = c; }
            }
            bits |= (uint)best << (2 * i);
        }
        dst[0] = (byte)(e0 & 0xFF); dst[1] = (byte)(e0 >> 8);
        dst[2] = (byte)(e1 & 0xFF); dst[3] = (byte)(e1 >> 8);
        dst[4] = (byte)(bits & 0xFF); dst[5] = (byte)((bits >> 8) & 0xFF);
        dst[6] = (byte)((bits >> 16) & 0xFF); dst[7] = (byte)((bits >> 24) & 0xFF);
    }

    private static void EncodeAlphaBlock(ReadOnlySpan<byte> pa, Span<byte> dst)
    {
        byte aMin = 255, aMax = 0;
        for (int i = 0; i < 16; i++) { aMin = Math.Min(aMin, pa[i]); aMax = Math.Max(aMax, pa[i]); }

        // 8-value interpolation mode (a0 > a1). Matches the decoder's a0>a1 branch exactly.
        byte a0 = aMax, a1 = aMin;
        Span<byte> lv = stackalloc byte[8];
        lv[0] = a0; lv[1] = a1;
        if (a0 > a1) for (int i = 1; i <= 6; i++) lv[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
        else for (int i = 2; i < 8; i++) lv[i] = a0;   // flat block

        ulong bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestD = int.MaxValue;
            for (int l = 0; l < 8; l++)
            {
                int d = Math.Abs(pa[i] - lv[l]);
                if (d < bestD) { bestD = d; best = l; }
            }
            bits |= (ulong)best << (3 * i);
        }
        dst[0] = a0; dst[1] = a1;
        for (int i = 0; i < 6; i++) dst[2 + i] = (byte)((bits >> (8 * i)) & 0xFF);
    }

    /// <summary>Box-filter downscale of a tightly packed RGBA image to half size (min 1px). For mips.</summary>
    public static byte[] Downscale2(ReadOnlySpan<byte> src, int w, int h, out int nw, out int nh)
    {
        nw = Math.Max(1, w / 2); nh = Math.Max(1, h / 2);
        var dst = new byte[nw * nh * 4];
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
            {
                int x0 = x * 2, y0 = y * 2, x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
                for (int c = 0; c < 4; c++)
                {
                    int s = src[(y0 * w + x0) * 4 + c] + src[(y0 * w + x1) * 4 + c]
                          + src[(y1 * w + x0) * 4 + c] + src[(y1 * w + x1) * 4 + c];
                    dst[(y * nw + x) * 4 + c] = (byte)(s / 4);
                }
            }
        return dst;
    }

    private static void Unpack565(ushort c, out byte r, out byte g, out byte b)
    {
        // Replicate the high bits into the low ones so 31 maps to 255, not 248.
        int r5 = (c >> 11) & 0x1F, g6 = (c >> 5) & 0x3F, b5 = c & 0x1F;
        r = (byte)((r5 << 3) | (r5 >> 2));
        g = (byte)((g6 << 2) | (g6 >> 4));
        b = (byte)((b5 << 3) | (b5 >> 2));
    }

    // ── interpolated alpha block (BC3 alpha, BC4/BC5 channel) ───────────────────
    // 8 bytes: two endpoints then sixteen 3-bit indices packed into 48 bits.
    private static void DecodeAlphaBlock(ReadOnlySpan<byte> block, Span<byte> outAlpha)
    {
        Span<byte> a = stackalloc byte[8];
        a[0] = block[0];
        a[1] = block[1];
        if (a[0] > a[1])
        {
            for (int i = 1; i <= 6; i++) a[i + 1] = (byte)(((7 - i) * a[0] + i * a[1]) / 7);
        }
        else
        {
            for (int i = 1; i <= 4; i++) a[i + 1] = (byte)(((5 - i) * a[0] + i * a[1]) / 5);
            a[6] = 0; a[7] = 255;
        }

        ulong bits = 0;
        for (int i = 0; i < 6; i++) bits |= (ulong)block[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) outAlpha[i] = a[(int)((bits >> (3 * i)) & 0x7)];
    }

    private static void DecodeBc1(ReadOnlySpan<byte> src, int w, int h, Span<byte> dst)
    {
        int stride = w * 4, bi = 0;
        for (int by = 0; by < h; by += 4)
            for (int bx = 0; bx < w; bx += 4, bi += 8)
                DecodeColorBlock(src.Slice(bi, 8), dst, stride, bx, by, w, h, forceOpaque: false);
    }

    private static void DecodeBc2(ReadOnlySpan<byte> src, int w, int h, Span<byte> dst)
    {
        int stride = w * 4, bi = 0;
        for (int by = 0; by < h; by += 4)
            for (int bx = 0; bx < w; bx += 4, bi += 16)
            {
                // Colour first (opaque — BC2 carries alpha explicitly), then overwrite alpha.
                DecodeColorBlock(src.Slice(bi + 8, 8), dst, stride, bx, by, w, h, forceOpaque: true);
                var ablock = src.Slice(bi, 8);
                for (int y = 0; y < 4; y++)
                {
                    int oy = by + y; if (oy >= h) break;
                    for (int x = 0; x < 4; x++)
                    {
                        int ox = bx + x; if (ox >= w) continue;
                        int n = 4 * y + x;
                        int nib = (ablock[n >> 1] >> ((n & 1) * 4)) & 0xF;
                        dst[oy * stride + ox * 4 + 3] = (byte)((nib << 4) | nib);
                    }
                }
            }
    }

    private static void DecodeBc3(ReadOnlySpan<byte> src, int w, int h, Span<byte> dst)
    {
        int stride = w * 4, bi = 0;
        Span<byte> alpha = stackalloc byte[16];
        for (int by = 0; by < h; by += 4)
            for (int bx = 0; bx < w; bx += 4, bi += 16)
            {
                DecodeColorBlock(src.Slice(bi + 8, 8), dst, stride, bx, by, w, h, forceOpaque: true);
                DecodeAlphaBlock(src.Slice(bi, 8), alpha);
                for (int y = 0; y < 4; y++)
                {
                    int oy = by + y; if (oy >= h) break;
                    for (int x = 0; x < 4; x++)
                    {
                        int ox = bx + x; if (ox >= w) continue;
                        dst[oy * stride + ox * 4 + 3] = alpha[4 * y + x];
                    }
                }
            }
    }

    // Single channel → written to R, G and B so the result is a readable greyscale image.
    private static void DecodeBc4(ReadOnlySpan<byte> src, int w, int h, Span<byte> dst)
    {
        int stride = w * 4, bi = 0;
        Span<byte> vals = stackalloc byte[16];
        for (int by = 0; by < h; by += 4)
            for (int bx = 0; bx < w; bx += 4, bi += 8)
            {
                DecodeAlphaBlock(src.Slice(bi, 8), vals);
                for (int y = 0; y < 4; y++)
                {
                    int oy = by + y; if (oy >= h) break;
                    for (int x = 0; x < 4; x++)
                    {
                        int ox = bx + x; if (ox >= w) continue;
                        byte v = vals[4 * y + x];
                        int o = oy * stride + ox * 4;
                        dst[o] = dst[o + 1] = dst[o + 2] = v; dst[o + 3] = 255;
                    }
                }
            }
    }

    // Two channels (normal maps): R and G stored as separate BC4 blocks. Blue is reconstructed
    // from them, since a tangent-space normal is unit length and z is therefore implied.
    private static void DecodeBc5(ReadOnlySpan<byte> src, int w, int h, Span<byte> dst)
    {
        int stride = w * 4, bi = 0;
        Span<byte> rv = stackalloc byte[16];
        Span<byte> gv = stackalloc byte[16];
        for (int by = 0; by < h; by += 4)
            for (int bx = 0; bx < w; bx += 4, bi += 16)
            {
                DecodeAlphaBlock(src.Slice(bi, 8), rv);
                DecodeAlphaBlock(src.Slice(bi + 8, 8), gv);
                for (int y = 0; y < 4; y++)
                {
                    int oy = by + y; if (oy >= h) break;
                    for (int x = 0; x < 4; x++)
                    {
                        int ox = bx + x; if (ox >= w) continue;
                        int n = 4 * y + x;
                        double nx = rv[n] / 127.5 - 1.0, ny = gv[n] / 127.5 - 1.0;
                        double nz = Math.Sqrt(Math.Max(0.0, 1.0 - nx * nx - ny * ny));
                        int o = oy * stride + ox * 4;
                        dst[o] = rv[n];
                        dst[o + 1] = gv[n];
                        dst[o + 2] = (byte)Math.Clamp((nz + 1.0) * 127.5, 0, 255);
                        dst[o + 3] = 255;
                    }
                }
            }
    }
}

/// <summary>Block-compression scheme of a stored texture level.</summary>
public enum TextureCompression { None = 0, Bc1, Bc2, Bc3, Bc4, Bc5, Bc7 }
