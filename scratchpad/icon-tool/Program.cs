using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

string bgPath = "wisp-icon-bg.png";
string outDir = args.Length > 0 ? args[0] : "out";
Directory.CreateDirectory(outDir);

using var src = To32Bmp(new Bitmap(bgPath));

using (var transparent = BuildTransparent(src))
{
    transparent.Save(Path.Combine(outDir, "wisp-icon-transparent.png"), ImageFormat.Png);
    using var dark = new Bitmap(transparent.Width, transparent.Height, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(dark))
    {
        g.Clear(Color.FromArgb(12, 12, 14));
        g.DrawImage(transparent, 0, 0, transparent.Width, transparent.Height);
    }
    dark.Save(Path.Combine(outDir, "preview-on-dark.png"), ImageFormat.Png);
}

using (var rounded = RoundedTile(src, 512, 0.72f))
    rounded.Save(Path.Combine(outDir, "wisp-tile.png"), ImageFormat.Png);

using (var roundedSmall = RoundedTile(src, 64, 0.72f))
    roundedSmall.Save(Path.Combine(outDir, "wisp-tile-64.png"), ImageFormat.Png);

using (var padded = PaddedSquare(src, 1024, 0.78f))
{
    WriteIco(padded, Path.Combine(outDir, "app-icon.ico"), new[] { 16, 24, 32, 48, 64, 128, 256 });
    WriteIco(padded, Path.Combine(outDir, "tray.ico"), new[] { 16, 20, 24, 32, 48 });
}

WriteIco(src, Path.Combine(outDir, "favicon.ico"), new[] { 16, 32, 48 });

foreach (var (name, w, h) in new[] { ("wizard-image", 164, 314), ("wizard-small", 55, 55) })
    using (var bmp = DrawWizard(src, w, h))
        using (var bmp24 = bmp.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format24bppRgb))
            bmp24.Save(Path.Combine(outDir, name + ".bmp"), ImageFormat.Bmp);

Console.WriteLine("done " + outDir);

static Bitmap To32Bmp(Bitmap b)
{
    var r = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(r);
    g.DrawImage(b, 0, 0, b.Width, b.Height);
    return r;
}

static Bitmap BuildTransparent(Bitmap src)
{
    var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
    var sd = src.LockBits(new Rectangle(0, 0, src.Width, src.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var dd = dst.LockBits(new Rectangle(0, 0, dst.Width, dst.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    int len = sd.Stride * sd.Height;
    var buf = new byte[len];
    Marshal.Copy(sd.Scan0, buf, 0, len);
    for (int i = 0; i < len; i += 4)
    {
        byte b = buf[i], g = buf[i + 1], r = buf[i + 2];
        byte lum = (byte)((r * 299 + g * 587 + b * 114) / 1000);
        buf[i] = 255; buf[i + 1] = 255; buf[i + 2] = 255; buf[i + 3] = lum;
    }
    Marshal.Copy(buf, 0, dd.Scan0, len);
    src.UnlockBits(sd);
    dst.UnlockBits(dd);
    return dst;
}

static Bitmap Resize(Bitmap src, int size)
{
    var dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(dst);
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.SmoothingMode = SmoothingMode.HighQuality;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.DrawImage(src, new Rectangle(0, 0, size, size));
    return dst;
}

// Черный скругленный квадрат с белым W по центру: читается и в трее, и в титлбаре.
static Bitmap RoundedTile(Bitmap src, int size, float logoScale)
{
    var dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(dst);
    g.SmoothingMode = SmoothingMode.HighQuality;
    float radius = size * 0.22f;
    using var path = new GraphicsPath();
    float d = radius * 2;
    path.AddArc(0, 0, d, d, 180, 90);
    path.AddArc(size - d - 1, 0, d, d, 270, 90);
    path.AddArc(size - d - 1, size - d - 1, d, d, 0, 90);
    path.AddArc(0, size - d - 1, d, d, 90, 90);
    path.CloseFigure();
    using var brush = new SolidBrush(Color.FromArgb(16, 16, 18));
    g.FillPath(brush, path);
    int inner = (int)(size * logoScale);
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.DrawImage(src, new Rectangle((size - inner) / 2, (size - inner) / 2, inner, inner));
    return dst;
}

// Логотип с воздухом вокруг на весь квадрат: для ico, чтобы W не слипался в 16px.
static Bitmap PaddedSquare(Bitmap src, int size, float logoScale)
{
    var dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(dst);
    g.Clear(Color.FromArgb(16, 16, 18));
    int inner = (int)(size * logoScale);
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.DrawImage(src, new Rectangle((size - inner) / 2, (size - inner) / 2, inner, inner));
    return dst;
}

static Bitmap DrawWizard(Bitmap src, int w, int h)
{
    var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(dst);
    g.Clear(Color.Black);
    int pad = w >= h ? w / 6 : h / 12;
    int size = Math.Min(w, h) - pad * 2;
    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
    g.DrawImage(src, new Rectangle((w - size) / 2, (h - size) / 2, size, size));
    return dst;
}

static void WriteIco(Bitmap src, string path, int[] sizes)
{
    using var ms = new MemoryStream();
    var entries = new List<byte[]>();
    foreach (var s in sizes)
        using (var r = Resize(src, s))
        {
            using var pm = new MemoryStream();
            r.Save(pm, ImageFormat.Png);
            entries.Add(pm.ToArray());
        }
    ms.Write(BitConverter.GetBytes((short)0));
    ms.Write(BitConverter.GetBytes((short)1));
    ms.Write(BitConverter.GetBytes((short)entries.Count));
    int offset = 6 + 16 * entries.Count;
    for (int i = 0; i < entries.Count; i++)
    {
        int s = sizes[i];
        ms.WriteByte((byte)(s >= 256 ? 0 : s));
        ms.WriteByte((byte)(s >= 256 ? 0 : s));
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.Write(BitConverter.GetBytes((short)1));
        ms.Write(BitConverter.GetBytes((short)32));
        ms.Write(BitConverter.GetBytes(entries[i].Length));
        ms.Write(BitConverter.GetBytes(offset));
        offset += entries[i].Length;
    }
    foreach (var e in entries) ms.Write(e);
    File.WriteAllBytes(path, ms.ToArray());
}
