using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

string outDir = args.Length > 0 ? args[0] : "out";
Directory.CreateDirectory(outDir);
int W = 1600, H = 400;

DrawMorning();
DrawDay();
DrawEvening();
DrawNight();
Console.WriteLine("done");

static Bitmap Canvas(int w, int h) => new(w, h, PixelFormat.Format32bppArgb);

static void SoftGlow(Graphics g, PointF c, float radius, Color color)
{
    using var path = new GraphicsPath();
    path.AddEllipse(c.X - radius, c.Y - radius, radius * 2, radius * 2);
    using var pgb = new PathGradientBrush(path);
    pgb.CenterColor = color;
    pgb.SurroundColors = new[] { Color.FromArgb(0, color) };
    g.FillPath(pgb, path);
}

static void DrawMorning()
{
    using var bmp = Canvas(1600, 400);
    using (var g = Graphics.FromImage(bmp))
    {
        using var sky = new LinearGradientBrush(new Rectangle(0, 0, 1600, 400),
            Color.FromArgb(255, 174, 156, 218), Color.FromArgb(255, 255, 214, 178), LinearGradientMode.Vertical);
        g.FillRectangle(sky, 0, 0, 1600, 400);
        SoftGlow(g, new PointF(1600 * 0.24f, 400 * 0.86f), 340, Color.FromArgb(150, 255, 236, 190));
        SoftGlow(g, new PointF(1600 * 0.8f, 400 * 0.2f), 420, Color.FromArgb(90, 255, 190, 210));
        for (int i = 0; i < 9; i++)
        {
            int y = 40 + i * 38 + (i * 37 % 23);
            int x = (i * 617) % 1600;
            int w = 220 + (i * 97 % 260);
            using var cloud = new LinearGradientBrush(new Rectangle(x, y, w, 22),
                Color.FromArgb(46, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Horizontal);
            g.FillRectangle(cloud, x, y, w, 22);
        }
        bmp.Save(Path.Combine("out", "hero-morning.png"), ImageFormat.Png);
    }
}

static void DrawDay()
{
    using var bmp = Canvas(1600, 400);
    using (var g = Graphics.FromImage(bmp))
    {
        using var sky = new LinearGradientBrush(new Rectangle(0, 0, 1600, 400),
            Color.FromArgb(255, 68, 138, 232), Color.FromArgb(255, 168, 216, 250), LinearGradientMode.Vertical);
        g.FillRectangle(sky, 0, 0, 1600, 400);
        SoftGlow(g, new PointF(1600 * 0.78f, 400 * 0.18f), 300, Color.FromArgb(170, 255, 250, 225));
        for (int i = 0; i < 7; i++)
        {
            int x = (i * 733 + 120) % 1300;
            int y = 50 + (i * 149 % 200);
            int w = 180 + (i * 131 % 240);
            using var cloud = new LinearGradientBrush(new Rectangle(x, y, w, 30),
                Color.FromArgb(90, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Horizontal);
            g.FillEllipse(cloud, x, y, w, 30);
        }
        bmp.Save(Path.Combine("out", "hero-day.png"), ImageFormat.Png);
    }
}

static void DrawEvening()
{
    using var bmp = Canvas(1600, 400);
    using (var g = Graphics.FromImage(bmp))
    {
        using var sky = new LinearGradientBrush(new Rectangle(0, 0, 1600, 400),
            Color.FromArgb(255, 38, 32, 88), Color.FromArgb(255, 236, 110, 74), LinearGradientMode.Vertical);
        g.FillRectangle(sky, 0, 0, 1600, 400);
        SoftGlow(g, new PointF(1600 * 0.62f, 400 * 0.94f), 380, Color.FromArgb(160, 255, 168, 92));
        SoftGlow(g, new PointF(1600 * 0.2f, 400 * 0.3f), 360, Color.FromArgb(70, 120, 70, 180));
        for (int i = 0; i < 8; i++)
        {
            int y = 60 + i * 40;
            int x = (i * 811 + 200) % 1600;
            int w = 240 + (i * 89 % 300);
            using var cloud = new LinearGradientBrush(new Rectangle(x, y, w, 20),
                Color.FromArgb(40, 255, 210, 170), Color.FromArgb(0, 255, 210, 170), LinearGradientMode.Horizontal);
            g.FillRectangle(cloud, x, y, w, 20);
        }
        bmp.Save(Path.Combine("out", "hero-evening.png"), ImageFormat.Png);
    }
}

static void DrawNight()
{
    using var bmp = Canvas(1600, 400);
    using (var g = Graphics.FromImage(bmp))
    {
        using var sky = new LinearGradientBrush(new Rectangle(0, 0, 1600, 400),
            Color.FromArgb(255, 8, 10, 26), Color.FromArgb(255, 24, 34, 74), LinearGradientMode.Vertical);
        g.FillRectangle(sky, 0, 0, 1600, 400);
        var rand = new Random(42);
        for (int i = 0; i < 220; i++)
        {
            float x = rand.Next(1600);
            float y = rand.Next(340);
            float size = (float)rand.NextDouble() * 2.2f + 0.6f;
            int alpha = 90 + rand.Next(150);
            using var b = new SolidBrush(Color.FromArgb(alpha, 235, 240, 255));
            g.FillEllipse(b, x, y, size, size);
        }
        using var milky = new LinearGradientBrush(new Rectangle(0, 0, 1600, 400),
            Color.FromArgb(0, 120, 140, 220), Color.FromArgb(46, 130, 150, 230), LinearGradientMode.Vertical);
        g.RotateTransform(-14);
        g.FillRectangle(milky, -200, 60, 2000, 90);
        g.ResetTransform();
        SoftGlow(g, new PointF(1600 * 0.8f, 400 * 0.3f), 190, Color.FromArgb(120, 200, 215, 255));
        using var moon = new SolidBrush(Color.FromArgb(235, 228, 236, 252));
        g.FillEllipse(moon, 1600 * 0.8f - 26, 400 * 0.3f - 26, 52, 52);
        using var crater = new SolidBrush(Color.FromArgb(40, 150, 160, 200));
        g.FillEllipse(crater, 1600 * 0.8f - 10, 400 * 0.3f - 12, 14, 14);
        g.FillEllipse(crater, 1600 * 0.8f + 2, 400 * 0.3f + 2, 10, 10);
        using var horizon = new LinearGradientBrush(new Rectangle(0, 290, 1600, 110),
            Color.FromArgb(0, 40, 60, 120), Color.FromArgb(90, 46, 68, 140), LinearGradientMode.Vertical);
        g.FillRectangle(horizon, 0, 290, 1600, 110);
        bmp.Save(Path.Combine("out", "hero-night.png"), ImageFormat.Png);
    }
}
