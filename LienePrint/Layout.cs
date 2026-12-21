// Layout engine: pictures on a 300 dpi page, cut shapes with border offset, and shape-aware nesting.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

static class Units
{
    public const float DPI = 300f;
    public static float MmToPx(double mm) { return (float)(mm * DPI / 25.4); }
    public static double PxToMm(double px) { return px * 25.4 / DPI; }
}

enum CutMode { None, Shape, Box }

// One loaded picture. Shared by all copies of it on the canvas (caches live here).
class Pic
{
    public string Name;
    public Bitmap Src;          // EXIF-corrected, capped in size
    public bool HasAlpha;       // has real transparent areas
    public TextSpec Text;       // set for text labels (re-editable)
    Bitmap[] rot = new Bitmap[4];
    Bitmap[] thumbRot = new Bitmap[4];
    Dictionary<string, Shape> shapes = new Dictionary<string, Shape>();

    const int MaxSide = 2400;   // page is at most 2100 px; no need for more
    const int ThumbSide = 500;

    public static Pic Load(string path)
    {
        Bitmap bmp;
        using (var fs = File.OpenRead(path))
        using (var img = Image.FromStream(fs))
        {
            ApplyExifRotation(img);
            double s = Math.Min(1.0, (double)MaxSide / Math.Max(img.Width, img.Height));
            int w = Math.Max(1, (int)Math.Round(img.Width * s)), h = Math.Max(1, (int)Math.Round(img.Height * s));
            bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, w, h));
            }
        }
        var p = new Pic();
        p.Name = Path.GetFileName(path);
        p.Src = bmp;
        p.HasAlpha = DetectAlpha(bmp);
        return p;
    }

    public static Pic FromBitmap(Bitmap bmp, string name)
    {
        var p = new Pic();
        p.Name = name; p.Src = bmp; p.HasAlpha = DetectAlpha(bmp);
        return p;
    }

    static void ApplyExifRotation(Image img)
    {
        foreach (int id in img.PropertyIdList)
        {
            if (id != 0x0112) continue;
            int o = img.GetPropertyItem(id).Value[0];
            if (o == 3) img.RotateFlip(RotateFlipType.Rotate180FlipNone);
            else if (o == 6) img.RotateFlip(RotateFlipType.Rotate90FlipNone);
            else if (o == 8) img.RotateFlip(RotateFlipType.Rotate270FlipNone);
        }
    }

    static bool DetectAlpha(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int[] px = new int[b.Width * b.Height];
        Marshal.Copy(d.Scan0, px, 0, px.Length);
        b.UnlockBits(d);
        int transparent = 0;
        for (int i = 0; i < px.Length; i++) if (((px[i] >> 24) & 0xff) < 128) transparent++;
        return transparent > px.Length / 200; // at least 0.5% transparent
    }

    static RotateFlipType RT(int r)
    {
        return r == 1 ? RotateFlipType.Rotate90FlipNone : r == 2 ? RotateFlipType.Rotate180FlipNone : RotateFlipType.Rotate270FlipNone;
    }

    public Bitmap Rotated(int r)
    {
        if (r == 0) return Src;
        if (rot[r] == null) { var b = (Bitmap)Src.Clone(); b.RotateFlip(RT(r)); rot[r] = b; }
        return rot[r];
    }

    public Bitmap Thumb(int r)
    {
        if (thumbRot[r] == null)
        {
            if (r == 0)
            {
                double s = Math.Min(1.0, (double)ThumbSide / Math.Max(Src.Width, Src.Height));
                int w = Math.Max(1, (int)(Src.Width * s)), h = Math.Max(1, (int)(Src.Height * s));
                var t = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(t))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(Src, new Rectangle(0, 0, w, h));
                }
                thumbRot[0] = t;
            }
            else { var b = (Bitmap)Thumb(0).Clone(); b.RotateFlip(RT(r)); thumbRot[r] = b; }
        }
        return thumbRot[r];
    }

    // Cut/nest shape of this picture drawn at w x h with rotation r, grown by d px.
    public Shape GetShape(int r, int w, int h, int d, bool box)
    {
        string key = r + "|" + w + "|" + h + "|" + d + "|" + (box || !HasAlpha);
        Shape s;
        if (shapes.TryGetValue(key, out s)) return s;
        if (shapes.Count > 64) shapes.Clear();
        s = Shape.Build(this, r, w, h, d, box || !HasAlpha);
        shapes[key] = s;
        return s;
    }
}

// Binary mask; its top-left sits D px up/left of the picture's top-left.
class Shape
{
    public int W, H, D;
    public byte[] M;
    public int Area;
    Dictionary<int, NestGrid> grids = new Dictionary<int, NestGrid>();

    public static Shape Build(Pic p, int r, int w, int h, int d, bool box)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        var s = new Shape();
        s.D = d; s.W = w + 2 * d; s.H = h + 2 * d;
        s.M = new byte[s.W * s.H];
        if (box)
        {
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) s.M[(y + d) * s.W + x + d] = 1;
        }
        else
        {
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(p.Rotated(r), new Rectangle(0, 0, w, h));
                }
                var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                int[] px = new int[w * h];
                Marshal.Copy(bd.Scan0, px, 0, px.Length);
                bmp.UnlockBits(bd);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (((px[y * w + x] >> 24) & 0xff) >= 64) s.M[(y + d) * s.W + x + d] = 1;
            }
            FillHoles(s.M, s.W, s.H);
        }
        if (d > 0) Dilate(s.M, s.W, s.H, d);
        int a = 0; for (int i = 0; i < s.M.Length; i++) a += s.M[i];
        s.Area = a;
        return s;
    }

    // Anything not reachable from the border is inside the shape: fill it so only outer outlines get cut.
    static void FillHoles(byte[] m, int W, int H)
    {
        byte[] outside = new byte[m.Length];
        int[] stack = new int[m.Length];
        int sp = 0;
        for (int x = 0; x < W; x++) { Push(m, outside, stack, ref sp, x); Push(m, outside, stack, ref sp, (H - 1) * W + x); }
        for (int y = 0; y < H; y++) { Push(m, outside, stack, ref sp, y * W); Push(m, outside, stack, ref sp, y * W + W - 1); }
        while (sp > 0)
        {
            int i = stack[--sp];
            int x = i % W, y = i / W;
            if (x > 0) Push(m, outside, stack, ref sp, i - 1);
            if (x < W - 1) Push(m, outside, stack, ref sp, i + 1);
            if (y > 0) Push(m, outside, stack, ref sp, i - W);
            if (y < H - 1) Push(m, outside, stack, ref sp, i + W);
        }
        for (int i = 0; i < m.Length; i++) if (outside[i] == 0) m[i] = 1;
    }
    static void Push(byte[] m, byte[] o, int[] st, ref int sp, int i)
    {
        if (m[i] == 0 && o[i] == 0) { o[i] = 1; st[sp++] = i; }
    }

    // Grow the mask by d px (chamfer 3-4 distance, close to round).
    static void Dilate(byte[] m, int W, int H, int d)
    {
        const int INF = 1 << 29;
        int[] t = new int[m.Length];
        for (int i = 0; i < m.Length; i++) t[i] = m[i] != 0 ? 0 : INF;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x, v = t[i];
                if (v == 0) continue;
                if (x > 0 && t[i - 1] + 3 < v) v = t[i - 1] + 3;
                if (y > 0)
                {
                    if (t[i - W] + 3 < v) v = t[i - W] + 3;
                    if (x > 0 && t[i - W - 1] + 4 < v) v = t[i - W - 1] + 4;
                    if (x < W - 1 && t[i - W + 1] + 4 < v) v = t[i - W + 1] + 4;
                }
                t[i] = v;
            }
        for (int y = H - 1; y >= 0; y--)
            for (int x = W - 1; x >= 0; x--)
            {
                int i = y * W + x, v = t[i];
                if (v == 0) continue;
                if (x < W - 1 && t[i + 1] + 3 < v) v = t[i + 1] + 3;
                if (y < H - 1)
                {
                    if (t[i + W] + 3 < v) v = t[i + W] + 3;
                    if (x < W - 1 && t[i + W + 1] + 4 < v) v = t[i + W + 1] + 4;
                    if (x > 0 && t[i + W - 1] + 4 < v) v = t[i + W - 1] + 4;
                }
                t[i] = v;
            }
        int thr = 3 * d;
        for (int i = 0; i < m.Length; i++) m[i] = (byte)(t[i] <= thr ? 1 : 0);
    }

    public NestGrid Grid(int cell)
    {
        NestGrid g;
        if (!grids.TryGetValue(cell, out g)) { g = new NestGrid(this, cell); grids[cell] = g; }
        return g;
    }
}

// Shape pooled into coarse cells (a cell is used if any pixel in it is), stored as runs per row.
class NestGrid
{
    public int GW, GH;
    public int[][] Runs; // per row: start,end,start,end,... (inclusive)
    public NestGrid(Shape s, int c)
    {
        GW = (s.W + c - 1) / c; GH = (s.H + c - 1) / c;
        bool[] cells = new bool[GW * GH];
        for (int y = 0; y < s.H; y++)
        {
            int row = (y / c) * GW;
            for (int x = 0; x < s.W; x++) if (s.M[y * s.W + x] != 0) cells[row + x / c] = true;
        }
        Runs = new int[GH][];
        var tmp = new List<int>();
        for (int y = 0; y < GH; y++)
        {
            tmp.Clear();
            int x = 0;
            while (x < GW)
            {
                if (!cells[y * GW + x]) { x++; continue; }
                int a = x; while (x < GW && cells[y * GW + x]) x++;
                tmp.Add(a); tmp.Add(x - 1);
            }
            Runs[y] = tmp.ToArray();
        }
    }
}

// Occupancy of the sheet in coarse cells, with per-row prefix sums for fast overlap tests.
class Nester
{
    public const int Cell = 5; // 5 px = 0.42 mm
    int GW, GH;
    byte[] occ;
    int[] pre;

    public Nester(int pageW, int pageH, int marginPx)
    {
        GW = pageW / Cell; GH = pageH / Cell;
        occ = new byte[GW * GH];
        pre = new int[GH * (GW + 1)];
        for (int y = 0; y < GH; y++)
            for (int x = 0; x < GW; x++)
            {
                bool edge = x * Cell < marginPx || (x + 1) * Cell > pageW - marginPx ||
                            y * Cell < marginPx || (y + 1) * Cell > pageH - marginPx;
                if (edge) occ[y * GW + x] = 1;
            }
        for (int y = 0; y < GH; y++) RebuildRow(y);
    }

    void RebuildRow(int y)
    {
        int b = y * (GW + 1), o = y * GW;
        pre[b] = 0;
        for (int x = 0; x < GW; x++) pre[b + x + 1] = pre[b + x] + occ[o + x];
    }

    public bool Fits(NestGrid g, int cx, int cy)
    {
        if (cx < 0 || cy < 0 || cx + g.GW > GW || cy + g.GH > GH) return false;
        for (int r = 0; r < g.GH; r++)
        {
            int[] runs = g.Runs[r];
            if (runs.Length == 0) continue;
            int b = (cy + r) * (GW + 1) + cx;
            for (int k = 0; k < runs.Length; k += 2)
                if (pre[b + runs[k + 1] + 1] - pre[b + runs[k]] != 0) return false;
        }
        return true;
    }

    // First fit scanning top to bottom, left to right.
    public bool Find(NestGrid g, out int cx, out int cy)
    {
        for (cy = 0; cy + g.GH <= GH; cy++)
            for (cx = 0; cx + g.GW <= GW; cx++)
                if (Fits(g, cx, cy)) return true;
        cx = cy = -1;
        return false;
    }

    public void Place(NestGrid g, int cx, int cy)
    {
        for (int r = 0; r < g.GH; r++)
        {
            int[] runs = g.Runs[r];
            if (runs.Length == 0) continue;
            int o = (cy + r) * GW + cx;
            for (int k = 0; k < runs.Length; k += 2)
                for (int x = runs[k]; x <= runs[k + 1]; x++) occ[o + x] = 1;
            RebuildRow(cy + r);
        }
    }

    // Mark an existing shape at an arbitrary pixel position (conservative).
    public void MarkPixels(Shape s, int ox, int oy)
    {
        var dirty = new bool[GH];
        for (int y = 0; y < s.H; y++)
        {
            int py = oy + y; if (py < 0) continue;
            int cy = py / Cell; if (cy >= GH) break;
            for (int x = 0; x < s.W; x++)
            {
                if (s.M[y * s.W + x] == 0) continue;
                int px = ox + x; if (px < 0) continue;
                int cx = px / Cell; if (cx >= GW) continue;
                occ[cy * GW + cx] = 1; dirty[cy] = true;
            }
        }
        for (int y = 0; y < GH; y++) if (dirty[y]) RebuildRow(y);
    }
}

// One picture placed on the canvas.
class Item
{
    public Pic P;
    public int Rot;           // quarter turns clockwise
    public float X, Y;        // top-left on the page, px
    public float Scale;       // page px per source px

    public int SrcW { get { return Rot % 2 == 0 ? P.Src.Width : P.Src.Height; } }
    public int SrcH { get { return Rot % 2 == 0 ? P.Src.Height : P.Src.Width; } }
    public float W { get { return SrcW * Scale; } }
    public float H { get { return SrcH * Scale; } }
    public RectangleF Bounds { get { return new RectangleF(X, Y, W, H); } }

    public Item Clone() { var c = new Item(); c.P = P; c.Rot = Rot; c.X = X; c.Y = Y; c.Scale = Scale; return c; }

    public Shape ShapeFor(int rot, int d, bool box)
    {
        int sw = rot % 2 == 0 ? P.Src.Width : P.Src.Height, sh = rot % 2 == 0 ? P.Src.Height : P.Src.Width;
        return P.GetShape(rot, (int)Math.Round(sw * Scale), (int)Math.Round(sh * Scale), d, box);
    }
}

class LayoutSettings
{
    public int PageW, PageH;
    public CutMode Cut = CutMode.Shape;
    public double OffsetMm = 2, SpacingMm = 2, MarginMm = 3;
    public bool AllowRotate = true;
    public int OffsetPx { get { return (int)Math.Round(Units.MmToPx(OffsetMm)); } }
    // Nest shapes = cut shape grown by half the spacing, so two neighbours end up "spacing" apart.
    public int NestPx { get { return (int)Math.Round(Units.MmToPx((Cut == CutMode.None ? 0 : OffsetMm) + SpacingMm / 2)); } }
    public int MarginPx { get { return (int)Math.Round(Units.MmToPx(MarginMm)); } }
    public bool Box { get { return Cut == CutMode.Box; } }
}

static class LayoutOps
{
    static Nester NewNester(LayoutSettings s)
    {
        // The nest shape already sticks out spacing/2 past the cut line; keep the cut line "margin" from the edge.
        int m = Math.Max(0, s.MarginPx - (s.NestPx - (s.Cut == CutMode.None ? 0 : s.OffsetPx)));
        return new Nester(s.PageW, s.PageH, m);
    }

    // Try all allowed rotations; pick the highest-up, then left-most position.
    static bool PlaceBest(Nester n, Item it, LayoutSettings s)
    {
        int bestRot = -1, bx = 0, by = 0; NestGrid bestG = null; Shape bestS = null;
        int[] rots = s.AllowRotate ? new[] { 0, 1, 2, 3 } : new[] { it.Rot };
        bool symmetric = s.Box || !it.P.HasAlpha;
        foreach (int r0 in rots)
        {
            int r = s.AllowRotate ? (it.Rot + r0) % 4 : r0;
            if (symmetric && s.AllowRotate && r0 >= 2) continue; // 180 deg looks the same for boxes
            Shape sh = it.ShapeFor(r, s.NestPx, s.Box);
            NestGrid g = sh.Grid(Nester.Cell);
            int cx, cy;
            if (!n.Find(g, out cx, out cy)) continue;
            if (bestRot < 0 || cy < by || (cy == by && cx < bx)) { bestRot = r; bx = cx; by = cy; bestG = g; bestS = sh; }
        }
        if (bestRot < 0) return false;
        n.Place(bestG, bx, by);
        it.Rot = bestRot;
        it.X = bx * Nester.Cell + bestS.D;
        it.Y = by * Nester.Cell + bestS.D;
        return true;
    }

    // Re-arrange every item. Returns how many did not fit (left where they were).
    public static int NestAll(List<Item> items, LayoutSettings s)
    {
        var n = NewNester(s);
        var order = new List<Item>(items);
        order.Sort((a, b) => (b.W * b.H).CompareTo(a.W * a.H));
        int failed = 0;
        foreach (var it in order) if (!PlaceBest(n, it, s)) failed++;
        return failed;
    }

    // Place only the new items into free space, leaving existing ones untouched.
    public static int PlaceNew(List<Item> existing, List<Item> fresh, LayoutSettings s)
    {
        var n = NewNester(s);
        foreach (var it in existing)
        {
            Shape sh = it.ShapeFor(it.Rot, s.NestPx, s.Box);
            n.MarkPixels(sh, (int)Math.Round(it.X) - sh.D, (int)Math.Round(it.Y) - sh.D);
        }
        var order = new List<Item>(fresh);
        order.Sort((a, b) => (b.W * b.H).CompareTo(a.W * a.H));
        int failed = 0;
        foreach (var it in order) if (!PlaceBest(n, it, s)) failed++;
        return failed;
    }

    // Nest everything, then keep adding copies of the templates until nothing else fits.
    public static int FillWithCopies(List<Item> items, List<Item> templates, LayoutSettings s, int max)
    {
        var n = NewNester(s);
        var order = new List<Item>(items);
        order.Sort((a, b) => (b.W * b.H).CompareTo(a.W * a.H));
        foreach (var it in order) PlaceBest(n, it, s);
        var active = new List<Item>(templates);
        int added = 0, k = 0;
        while (active.Count > 0 && added < max)
        {
            var t = active[k % active.Count];
            var c = t.Clone();
            if (PlaceBest(n, c, s)) { items.Add(c); added++; k++; }
            else active.Remove(t);
        }
        return added;
    }

    // Union of all cut shapes on the page. offPage = some cut line runs past the sheet.
    public static byte[] CutMask(List<Item> items, LayoutSettings s, out bool offPage)
    {
        offPage = false;
        int PW = s.PageW, PH = s.PageH;
        byte[] page = new byte[PW * PH];
        foreach (var it in items)
        {
            Shape sh = it.ShapeFor(it.Rot, s.OffsetPx, s.Box);
            int ox = (int)Math.Round(it.X) - sh.D, oy = (int)Math.Round(it.Y) - sh.D;
            for (int y = 0; y < sh.H; y++)
            {
                int py = oy + y;
                int row = y * sh.W;
                for (int x = 0; x < sh.W; x++)
                {
                    if (sh.M[row + x] == 0) continue;
                    int px = ox + x;
                    if (px < 0 || py < 0 || px >= PW || py >= PH) { offPage = true; continue; }
                    page[py * PW + px] = 1;
                }
            }
        }
        // A shape touching the sheet edge also means the cut would run along/off the edge.
        for (int x = 0; x < PW && !offPage; x++) if (page[x] != 0 || page[(PH - 1) * PW + x] != 0) offPage = true;
        for (int y = 0; y < PH && !offPage; y++) if (page[y * PW] != 0 || page[y * PW + PW - 1] != 0) offPage = true;
        return page;
    }

    public static Bitmap MaskToBitmap(byte[] m, int W, int H)
    {
        var b = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        int[] px = new int[W * H];
        for (int i = 0; i < px.Length; i++) px[i] = m[i] != 0 ? unchecked((int)0xFFFFFFFF) : 0;
        var d = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(px, 0, d.Scan0, px.Length);
        b.UnlockBits(d);
        return b;
    }

    // Red outline of the mask, for the on-screen preview.
    public static Bitmap OutlineBitmap(byte[] m, int W, int H, int thick)
    {
        int[] px = new int[W * H];
        int red = unchecked((int)0xFFE02020);
        for (int y = 1; y < H - 1; y++)
            for (int x = 1; x < W - 1; x++)
            {
                int i = y * W + x;
                if (m[i] == 0) continue;
                if (m[i - 1] != 0 && m[i + 1] != 0 && m[i - W] != 0 && m[i + W] != 0) continue;
                for (int dy = -thick; dy <= thick; dy++)
                {
                    int yy = y + dy; if (yy < 0 || yy >= H) continue;
                    for (int dx = -thick; dx <= thick; dx++)
                    {
                        int xx = x + dx; if (xx < 0 || xx >= W) continue;
                        px[yy * W + xx] = red;
                    }
                }
            }
        var b = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        var d = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(px, 0, d.Scan0, px.Length);
        b.UnlockBits(d);
        return b;
    }

    public static Bitmap RenderPage(List<Item> items, int W, int H)
    {
        var page = new Bitmap(W, H, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(page))
        {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            foreach (var it in items)
                g.DrawImage(it.P.Rotated(it.Rot), new RectangleF((float)Math.Round(it.X), (float)Math.Round(it.Y), it.W, it.H));
        }
        return page;
    }

    public static byte[] Jpeg(Bitmap page)
    {
        ImageCodecInfo enc = null;
        foreach (var c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") enc = c;
        var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
        using (var ms = new MemoryStream()) { page.Save(ms, enc, ep); return ms.ToArray(); }
    }

    // Vendor cut-path generator on a transparent PNG mask (opaque = keep).
    public static byte[] Plt(Bitmap mask, int mediaType)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "lieneprint_mask_" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            mask.Save(tmp, ImageFormat.Png);
            // dilation 0: the border offset is already in the mask (the vendor app uses 1.5 mm here as its own border, which would merge close stickers)
            IntPtr p = Native.plt_generate_from_file(tmp, null, 0.0, 0.0, mediaType, 42.0);
            if (p == IntPtr.Zero) throw new Exception("Could not make a cut path (no shapes found?).");
            string s = Marshal.PtrToStringAnsi(p);
            Native.plt_free_string(p);
            return Encoding.ASCII.GetBytes(s);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    // Default size for a newly added picture: fits in about 45% of the sheet.
    public static void DefaultSize(Item it, LayoutSettings s)
    {
        float maxW = s.PageW * 0.45f, maxH = s.PageH * 0.45f;
        it.Scale = Math.Min(maxW / it.SrcW, maxH / it.SrcH);
    }

    public static void FitPage(Item it, LayoutSettings s, bool cover)
    {
        float m = cover ? 0 : s.MarginPx;
        float aw = s.PageW - 2 * m, ah = s.PageH - 2 * m;
        it.Scale = cover ? Math.Max(s.PageW / (float)it.SrcW, s.PageH / (float)it.SrcH)
                         : Math.Min(aw / it.SrcW, ah / it.SrcH);
        it.X = (s.PageW - it.W) / 2; it.Y = (s.PageH - it.H) / 2;
    }
}
