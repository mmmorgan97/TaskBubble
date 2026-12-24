using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WF = System.Windows.Forms;

namespace TaskBubble
{
    // Everything that changes how one bubble looks in one frame.
    public class FilmState
    {
        public float Cx, Cy, R;                 // centre and radius, pixels inside the box
        public float C2, S2, C3, S3, C4, S4;    // outline wobble (cos/sin of 2,3,4 lobes)
        public float Flat;                      // >0 wider and lower, <0 narrower and taller
        public double Time;
        public float Seed, Burst, Opacity = 1, Alert;
    }

    // Soap film: colour comes from light interference in a film whose thickness swirls and sinks.
    public static class Film
    {
        const int N = 256, L = 700, Step = 3, MaxNodes = 340;      // enough for a 1000 px box
        static readonly float[] gridSwirl = new float[MaxNodes * MaxNodes], gridPatch = new float[MaxNodes * MaxNodes], gridOpd = new float[MaxNodes * MaxNodes], gridInv = new float[MaxNodes * MaxNodes];
        const float OpdStep = 3f;               // nm per table entry
        static readonly float[] tex = MakeNoise();
        static readonly float[] lut = MakeColours();

        static float[] MakeNoise()
        {
            var rnd = new Random(7);
            var sum = new float[N * N];
            float amp = 1;
            for (int p = 4; p <= 64; p *= 2, amp *= 0.5f)
            {
                var g = new float[p * p];
                for (int i = 0; i < g.Length; i++) g[i] = (float)rnd.NextDouble();
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float fx = (float)x * p / N, fy = (float)y * p / N;
                        int x0 = (int)fx, y0 = (int)fy, x1 = (x0 + 1) % p, y1 = (y0 + 1) % p;
                        float tx = fx - x0, ty = fy - y0;
                        tx = tx * tx * (3 - 2 * tx); ty = ty * ty * (3 - 2 * ty);
                        float a = g[y0 * p + x0] + (g[y0 * p + x1] - g[y0 * p + x0]) * tx;
                        float b = g[y1 * p + x0] + (g[y1 * p + x1] - g[y1 * p + x0]) * tx;
                        sum[y * N + x] += (a + (b - a) * ty) * amp;
                    }
            }
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (float v in sum) { if (v < lo) lo = v; if (v > hi) hi = v; }
            for (int i = 0; i < sum.Length; i++) sum[i] = (sum[i] - lo) / (hi - lo);
            return sum;
        }

        static float[] MakeColours()
        {
            var t = new float[L * 3];
            double[] centre = { 635, 535, 450 };
            for (int i = 0; i < L; i++)
            {
                var c = new double[3];
                for (int k = 0; k < 3; k++)
                {
                    for (int j = -2; j <= 2; j++)
                    {
                        double s = Math.Sin(Math.PI * i * OpdStep / (centre[k] + j * 13));
                        c[k] += s * s / 5;
                    }
                }
                double lum = 0.3 * c[0] + 0.55 * c[1] + 0.15 * c[2];
                for (int k = 0; k < 3; k++) t[i * 3 + k] = (float)Math.Max(0, Math.Min(1, 0.80 * (lum + (c[k] - lum) * 0.95) + 0.20));
            }
            return t;
        }

        static float Samp(float x, float y)
        {
            x = x * N + 1024f; y = y * N + 1024f;
            int xi = (int)x, yi = (int)y;
            float fx = x - xi, fy = y - yi;
            int x0 = xi & 255, x1 = (xi + 1) & 255, y0 = (yi & 255) << 8, y1 = ((yi + 1) & 255) << 8;
            float a = tex[y0 + x0], b = tex[y1 + x0];
            a += (tex[y0 + x1] - a) * fx;
            b += (tex[y1 + x1] - b) * fx;
            return a + (b - a) * fy;
        }

        // the noise tile repeats every 1.0, so drifting offsets can wrap without a seam
        static float Wrap(double v) { return (float)(v - Math.Floor(v)); }

        static float Smooth(float a, float b, float x)
        {
            x = (x - a) / (b - a);
            if (x <= 0) return 0;
            if (x >= 1) return 1;
            return x * x * (3 - 2 * x);
        }

        // Writes box*box premultiplied BGRA pixels.
        public static void Render(int[] buf, int box, FilmState f)
        {
            double t = f.Time;
            float inv = 1f / f.R, sd = f.Seed, ix = inv / (1 + f.Flat), iy = inv / (1 - f.Flat);
            float ax = Wrap(sd + t * 0.012), ay = Wrap(sd * 1.7 - t * 0.017);
            float bx = Wrap(sd * 2.3 - t * 0.014), by = Wrap(sd * 0.6 + t * 0.010);
            float mx = Wrap(sd * 3.1 + t * 0.009), my = Wrap(sd * 0.9 - t * 0.013);
            float thick = 650f + 60f * (float)Math.Sin(sd * 40);
            float detail = Math.Max(0.5f, Math.Min(1f, f.R / 85f));    // small bubbles get broader, calmer bands
            float eat = f.Burst * 1.15f;

            // The swirls are soft, so they are worked out on every third pixel and blended in between.
            int nodes = box / Step + 2;
            for (int gy = 0; gy < nodes; gy++)
                for (int gx = 0; gx < nodes; gx++)
                {
                    float dx = (gx * Step + 0.5f - f.Cx) * ix, dy = (gy * Step + 0.5f - f.Cy) * iy;
                    float r = (float)Math.Sqrt(dx * dx + dy * dy) + 1e-6f, c = dx / r, s = dy / r;
                    float c2 = c * c - s * s, s2 = 2 * c * s, c3 = c2 * c - s2 * s, s3 = s2 * c + c2 * s;
                    float def = 1 + f.C2 * c2 + f.S2 * s2 + f.C3 * c3 + f.S3 * s3 + f.C4 * (c2 * c2 - s2 * s2) + f.S4 * 2 * c2 * s2;
                    float u = dx / def, v = dy / def, q = Math.Min(1, u * u + v * v);
                    float k = (1 + 0.7f * (1 - (float)Math.Sqrt(1 - q))) * detail, pu = u * k, pv = v * k;   // texture bends around the ball
                    float a = Samp(pu * 0.16f + ax, pv * 0.16f + ay);
                    float b = Samp(pu * 0.16f + bx, pv * 0.16f + by);
                    int n = gy * MaxNodes + gx;
                    float sw = Samp(pu * 0.10f + a * 0.26f + by, pv * 0.19f + b * 0.26f + ax);
                    gridSwirl[n] = sw;
                    gridOpd[n] = (thick + 150f * v + 400f * (sw - 0.5f)) * (float)Math.Sqrt(1 - q * 0.5653f);
                    gridInv[n] = 1 / def;
                    gridPatch[n] = Samp(pu * 0.17f + b * 0.24f + mx, pv * 0.17f + a * 0.24f + my);
                }

            for (int y = 0; y < box; y++)
            {
                int ny = y / Step * MaxNodes;
                float ty = (y % Step) / (float)Step;
                float dy = (y + 0.5f - f.Cy) * iy;
                int row = y * box;
                for (int x = 0; x < box; x++)
                {
                    float dx = (x + 0.5f - f.Cx) * ix;
                    float r2 = dx * dx + dy * dy;
                    if (r2 > 2.0f) { buf[row + x] = 0; continue; }
                    int n0 = ny + x / Step, n1 = n0 + MaxNodes;
                    float tx = (x % Step) / (float)Step;
                    float a = gridInv[n0] + (gridInv[n0 + 1] - gridInv[n0]) * tx, b = gridInv[n1] + (gridInv[n1 + 1] - gridInv[n1]) * tx;
                    float shape = a + (b - a) * ty, r = (float)Math.Sqrt(r2), rho = r * shape;
                    float cov = (1 - rho) * f.R + 0.5f;
                    if (cov <= 0) { buf[row + x] = 0; continue; }
                    if (cov > 1) cov = 1;
                    float v = dy * shape, q = rho > 1 ? 1 : rho * rho, z = (float)Math.Sqrt(1 - q);
                    a = gridPatch[n0] + (gridPatch[n0 + 1] - gridPatch[n0]) * tx; b = gridPatch[n1] + (gridPatch[n1 + 1] - gridPatch[n1]) * tx;
                    float patch = a + (b - a) * ty;

                    float m = Smooth(0.47f, 0.60f, patch);              // lit parts of the near side
                    float back = Smooth(0.50f, 0.75f, 1 - patch) * 0.12f; // faint far side seen through the gaps

                    a = gridOpd[n0] + (gridOpd[n0 + 1] - gridOpd[n0]) * tx; b = gridOpd[n1] + (gridOpd[n1 + 1] - gridOpd[n1]) * tx;
                    float opd = a + (b - a) * ty;
                    if (m < 0.5f) opd += 160f * (0.5f - m);
                    int i = (int)(opd / OpdStep);
                    if (i < 30) i = 30; else if (i >= L) i = L - 1;
                    i *= 3;
                    float cr = lut[i], cg = lut[i + 1], cb = lut[i + 2];

                    float edge = 1 - z, fres = edge * edge * 0.62f;
                    float al = 0.05f + 0.27f * m + back * 0.6f;
                    al = al + (1 - al) * fres;
                    if (rho > 0.93f) al += (0.72f - al) * Smooth(0.93f, 0.985f, rho) * 0.62f;

                    // pale thick liquid gathered at the bottom
                    float w = Smooth(0.60f, 1.0f, v) * 0.42f;
                    // sky reflections: a curved window up left, its upside down twin low right
                    float h = 0;
                    if (rho > 0.70f && rho < 0.93f)
                    {
                        float d1 = (-dx * 0.66f - dy * 0.75f) / r;
                        if (d1 > 0.86f) h = Smooth(0.86f, 0.985f, d1) * Smooth(0.70f, 0.79f, rho) * (1 - Smooth(0.86f, 0.93f, rho));
                        else if (d1 < -0.93f) h = Smooth(0.93f, 0.995f, -d1) * Smooth(0.72f, 0.79f, rho) * (1 - Smooth(0.83f, 0.89f, rho)) * 0.75f;
                    }
                    float white = w > h ? w : h;
                    cr += (1 - cr) * white; cg += (1 - cg) * white; cb += (1 - cb) * white;
                    if (h * 0.9f > al) al = h * 0.9f;
                    if (w > al) al = w;

                    if (f.Alert > 0)
                    {
                        float q2 = f.Alert * (0.35f + 0.4f * edge);
                        cr += (1f - cr) * q2; cg += (0.12f - cg) * q2; cb += (0.12f - cb) * q2;
                        al += (0.8f - al) * q2;
                    }
                    if (f.Burst > 0)
                    {
                        float swirl = gridSwirl[n0];
                        float keep = Smooth(eat - 0.12f, eat, swirl * 0.6f + 0.4f * (v * 0.5f + 0.5f));
                        al *= keep;
                    }

                    al *= cov * f.Opacity;
                    float o = al * 255f;
                    int ia = (int)(o + 0.5f);
                    buf[row + x] = (ia << 24) | ((int)(cr * o) << 16) | ((int)(cg * o) << 8) | (int)(cb * o);
                }
            }
        }

        // Same film on a flat pane, over a dark tint so white words stay readable. w*h premultiplied pixels.
        public static void Panel(int[] buf, int w, int h, double t, double unit)
        {
            float ax = Wrap(0.31 + t * 0.016), ay = Wrap(0.77 - t * 0.021), bx = Wrap(0.12 - t * 0.018), by = Wrap(0.55 + t * 0.013);
            float inv = (float)(1 / unit);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float u = x * inv, v = y * inv;
                    float a = Samp(u * 0.10f + ax, v * 0.10f + ay), b = Samp(u * 0.10f + bx, v * 0.10f + by);
                    float swirl = Samp(u * 0.07f + a * 0.26f + by, v * 0.13f + b * 0.26f + ax);
                    float patch = Samp(u * 0.11f + b * 0.24f + bx, v * 0.11f + a * 0.24f + ay);
                    int i = (int)((640f + 300f * v / (h * inv) - 110f + 620f * (swirl - 0.5f)) / OpdStep);
                    i = Math.Max(30, Math.Min(L - 1, i)) * 3;
                    float e = Math.Min(Math.Min(x, w - 1 - x), Math.Min(y, h - 1 - y)) * inv;   // distance to the border
                    float edge = 1 - Smooth(0, 0.28f, e);
                    float m = 0.06f + 0.13f * Smooth(0.42f, 0.62f, patch) + 0.34f * edge * edge;
                    float al = 0.80f + 0.08f * edge, o = al * 255;
                    float r = 0.07f + (lut[i] - 0.07f) * m, g = 0.09f + (lut[i + 1] - 0.09f) * m, c = 0.20f + (lut[i + 2] - 0.20f) * m;
                    buf[y * w + x] = ((int)o << 24) | ((int)(r * o) << 16) | ((int)(g * o) << 8) | (int)(c * o);
                }
        }

        // Puts premultiplied src over buf, centred on (cx, cy).
        public static void Over(int[] buf, int box, int[] src, int w, int h, int cx, int cy, float alpha)
        {
            int k = (int)(alpha * 256);
            if (k <= 0) return;
            int ox = cx - w / 2, oy = cy - h / 2;
            for (int y = Math.Max(0, -oy); y < h && y + oy < box; y++)
                for (int x = Math.Max(0, -ox); x < w && x + ox < box; x++)
                {
                    uint p = (uint)src[y * w + x];
                    if (p < 0x01000000) continue;
                    int d = (y + oy) * box + x + ox;
                    uint q = (uint)buf[d];
                    int sa = (int)(p >> 24) * k >> 8, ia = 255 - sa;
                    int r = ((int)((p >> 16) & 255) * k >> 8) + (int)((q >> 16) & 255) * ia / 255;
                    int g = ((int)((p >> 8) & 255) * k >> 8) + (int)((q >> 8) & 255) * ia / 255;
                    int b = ((int)(p & 255) * k >> 8) + (int)(q & 255) * ia / 255;
                    buf[d] = ((sa + (int)(q >> 24) * ia / 255) << 24) | (r << 16) | (g << 8) | b;
                }
        }
    }

    // Words inside a bubble: white with a dark halo, so they read on any background.
    public class Label
    {
        public string Key;
        public double D;            // bubble diameter this was laid out for, px
        public int W;
        public bool HasIcons;
        public int[] Px;

        static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Typeface Icons = new Typeface(new FontFamily("Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        // 0 folder (right), 1 notes, 2 what changed (left)
        public static Point IconAt(double d, int i) { return new Point((1 - i) * d * 0.21, d * (i == 1 ? 0.345 : 0.31)); }

        static FormattedText Text(string s, Typeface f, double size, double width, int lines)
        {
            return new FormattedText(s, CultureInfo.CurrentUICulture, Tr.Flow, f, size, Brushes.White)
            { MaxTextWidth = width, MaxLineCount = lines, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
        }

        static void Draw(DrawingContext dc, Geometry g, Brush fill, double halo)
        {
            double[] w = { 9, 6, 3.2 };
            byte[] a = { 38, 70, 190 };
            for (int i = 0; i < 3; i++)
            {
                var p = new Pen(new SolidColorBrush(Color.FromArgb(a[i], 8, 12, 30)), w[i] * halo) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, p, g);
            }
            dc.DrawGeometry(fill, null, g);
        }

        static Geometry Placed(FormattedText t, double cx, double top)
        {
            var g = t.BuildGeometry(new Point(0, 0));
            var b = g.Bounds;
            if (b.IsEmpty) return g;
            var o = new GeometryGroup();
            o.Children.Add(g);
            o.Transform = new TranslateTransform(cx - (b.Left + b.Width / 2), top);
            return o;
        }

        // d in 96-dpi units, scale = screen scale
        public static Label Make(string key, double d, double scale, string title, string sub, bool alert, bool icons, bool hasFolder, bool hasNotes, bool hasLog, bool isFile = false)
        {
            int n = title.Length;
            bool big = d > 120, mid = !big && d > 96;
            double size = title == "+" ? 21 : big ? (n <= 14 ? 17 : n <= 28 ? 14.5 : 12.5) : mid ? (n <= 12 ? 15.5 : n <= 26 ? 13 : 11.5) : (n <= 10 ? 13 : n <= 22 ? 11.5 : 10.5);
            bool has = !string.IsNullOrEmpty(sub);
            var tt = Text(title, Bold, size, d * 0.76, icons && has ? 2 : 3);
            var st = has ? Text(sub, Semi, big ? 11.5 : 10.5, d * 0.78, big || mid ? 2 : 1) : null;
            double hTitle = tt.Height, hSub = has ? st.Height + 1 : 0;
            double top = (d - hTitle - hSub) / 2 - (icons ? d * 0.095 : 0);

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                Draw(dc, Placed(tt, d / 2, top), Brushes.White, d < 50 ? 0.8 : 1);
                if (has) Draw(dc, Placed(st, d / 2, top + hTitle + 1), alert ? new SolidColorBrush(Color.FromRgb(255, 214, 120)) : new SolidColorBrush(Color.FromRgb(240, 246, 255)), 0.95);
                if (icons)
                    for (int i = 0; i < 3; i++)
                    {
                        var it = new FormattedText(i == 0 ? isFile ? "\uE8A5" : "\uF12B" : i == 1 ? "\uE70B" : "\uE81C", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Icons, 16.5, Brushes.White);
                        var g = it.BuildGeometry(new Point(0, 0));
                        Point at = IconAt(d, i);
                        var b = g.Bounds;
                        var o = new GeometryGroup();
                        o.Children.Add(g);
                        o.Transform = new TranslateTransform(d / 2 + at.X - b.Left - b.Width / 2, d / 2 + at.Y - b.Top - b.Height / 2);
                        bool on = i == 0 ? hasFolder : i == 1 ? hasNotes : hasLog;
                        dc.PushOpacity(on ? 1 : 0.55);
                        Draw(dc, o, on ? new SolidColorBrush(Color.FromRgb(255, 224, 130)) : Brushes.White, 0.9);
                        dc.Pop();
                    }
            }
            int w = (int)Math.Ceiling(d * scale);
            var bmp = new RenderTargetBitmap(w, w, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var px = new int[w * w];
            bmp.CopyPixels(px, w * 4, 0);
            return new Label { Key = key, D = d * scale, W = w, Px = px, HasIcons = icons };
        }
    }

    // Keeps our windows out of screen sharing, recordings and screenshots; the user still sees them.
    public static class Veil
    {
        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint mode);
        public static bool On;
        public static void Apply(IntPtr h) { SetWindowDisplayAffinity(h, On ? 0x11u : 0u); }
        public static void Set(bool on)
        {
            On = on;
            foreach (WF.Form f in WF.Application.OpenForms) if (f is GlassForm && f.IsHandleCreated) Apply(f.Handle);
        }
    }

    // A see-through always-on-top window whose picture and position change in one step.
    public class GlassForm : WF.Form
    {
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)]
        struct BMI { public int Size, W, H; public short Planes, Bits; public int Compression, SizeImage, Xp, Yp, Used, Important, Colors; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref PT pos, ref PT size, IntPtr src, ref PT from, int key, ref BLEND b, int flags);
        [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow")] static extern bool MoveLayeredWindow(IntPtr h, IntPtr dst, ref PT pos, IntPtr size, IntPtr src, IntPtr from, int key, IntPtr b, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr h);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr h, ref BMI b, int usage, out IntPtr bits, IntPtr sec, int off);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr o);

        readonly int max;
        readonly bool ghost;       // lets clicks through
        IntPtr dc, bmp, old, bits;

        public GlassForm(int maxBox) : this(maxBox, false) { }

        public GlassForm(int maxBox, bool clickThrough)
        {
            ghost = clickThrough;
            max = maxBox;
            FormBorderStyle = WF.FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = WF.FormStartPosition.Manual;
            Text = "TaskBubble";
            Cursor = WF.Cursors.Hand;
            AllowDrop = !ghost;
            var b = new BMI { Size = 40, W = max, H = -max, Planes = 1, Bits = 32 };
            dc = CreateCompatibleDC(IntPtr.Zero);
            bmp = CreateDIBSection(dc, ref b, 0, out bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero) throw new InvalidOperationException("no memory for bubble picture");
            old = SelectObject(dc, bmp);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override WF.CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x80 | 0x8 | (ghost ? 0x20 : 0); return p; }  // layered, tool window, topmost
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (Veil.On) Veil.Apply(Handle); }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        public void Below(IntPtr other) { SetWindowPos(Handle, other, 0, 0, 0, 0, 0x1 | 0x2 | 0x10); }

        protected override void WndProc(ref WF.Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }  // clicking a bubble keeps the keyboard in Word/Excel
            // "you were moved", dozens of times a second: nothing here uses the form's own idea of its place, and that bookkeeping was half the cost
            if (m.Msg == 0x46 || m.Msg == 0x47 || m.Msg == 0x3) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        public void Present(int[] px, int box, int left, int top) { Present(px, box, box, left, top); }

        public void Present(int[] px, int w, int h, int left, int top)
        {
            for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, IntPtr.Add(bits, y * max * 4), w);
            var pos = new PT { X = left, Y = top };
            var size = new PT { X = w, Y = h };
            var zero = new PT();
            var b = new BLEND { Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref size, dc, ref zero, 0, ref b, 2);
        }

        // same picture, new place
        public void MoveTo(int left, int top)
        {
            var pos = new PT { X = left, Y = top };
            MoveLayeredWindow(Handle, IntPtr.Zero, ref pos, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero, 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (dc != IntPtr.Zero) { SelectObject(dc, old); DeleteObject(bmp); DeleteDC(dc); dc = IntPtr.Zero; }
            base.Dispose(disposing);
        }
    }

    // One bubble: springs, wobble, picture.
    public class Bubble : IDisposable
    {
        const double BoxPerD = 1.42;
        static readonly Random rnd = new Random();
        public readonly GlassForm Form;
        public readonly string TaskId;
        public double X, Y, VX, VY, D, DV, TX, TY, TD;   // pixels
        public double Squash;                            // >0 flat against floor or ceiling, <0 against a side
        public double Energy;                            // 0 calm .. 1 just disturbed
        public Label Label;
        public bool Bursting;
        public double Pop;                               // 1 when just added: swells for a moment, then falls to 0
        public readonly double Mood = rnd.NextDouble(), Roam = rnd.NextDouble();   // its own way of drifting, and how far it strays
        public double HomeX, HomeY, Bored;         // where it has been lately, and for how long it hardly moved
        public readonly FilmState Film = new FilmState();
        public int[] Px;
        public int Box, Left, Top;
        readonly int maxBox;
        double p2, p3, p4, burst;
        public const double FilmEvery = 0.028;           // about 30 pictures a second; in between only the window moves
        double drawnAt = -1, drawnX, drawnY, drawnSquash;
        Label drawnLabel;
        int drawnX0, drawnY0;
        public int Pictures;

        public Bubble(string id, double maxD, double x, double y)
        {
            TaskId = id;
            maxBox = (int)Math.Ceiling(maxD * BoxPerD) + 6;
            Px = new int[maxBox * maxBox];
            Form = new GlassForm(maxBox);
            X = TX = x; Y = TY = y;
            Film.Seed = (float)rnd.NextDouble();
            p2 = rnd.NextDouble() * 6; p3 = rnd.NextDouble() * 6; p4 = rnd.NextDouble() * 6;
        }

        public bool Gone { get { return burst >= 1; } }
        public bool Hit(double x, double y, double slack) { double r = D / 2 + slack; return D > 8 && (x - X) * (x - X) + (y - Y) * (y - Y) < r * r; }

        public void Step(double dt, double stiff, double damp)
        {
            double c = 2 * damp * Math.Sqrt(stiff);
            VX += ((TX - X) * stiff - VX * c) * dt; VY += ((TY - Y) * stiff - VY * c) * dt;
            X += VX * dt; Y += VY * dt;
            DV += ((TD - D) * 130 - DV * 2 * 0.62 * Math.Sqrt(130)) * dt;
            D = Math.Max(0, Math.Min(maxBox / BoxPerD, D + DV * dt));
            Energy *= Math.Exp(-dt * 1.7);
            Pop = Math.Max(0, Pop - dt / 1.8);
            double rate = 1 + 2.2 * Energy;
            p2 += dt * 1.25 * rate; p3 += dt * 1.0 * rate; p4 += dt * 1.9 * rate;
            if (Bursting) burst = Math.Min(1, burst + dt / 0.30);
        }

        public void Draw(double time)
        {
            if (D < 5) { if (Form.Visible) Form.Hide(); return; }
            // squeezing against an edge is quick, so it is always drawn in time
            if (Form.Visible && time - drawnAt < FilmEvery && Label == drawnLabel && Math.Abs(Squash - drawnSquash) < 0.04)
            {
                int l = drawnX0 + (int)Math.Round(X - drawnX), tp = drawnY0 + (int)Math.Round(Y - drawnY);
                if (l != Left || tp != Top) { Left = l; Top = tp; Form.MoveTo(l, tp); }
                return;
            }
            Box = Math.Min(maxBox, (int)Math.Ceiling(D * BoxPerD) + 4);
            Left = (int)Math.Floor(X - Box / 2.0); Top = (int)Math.Floor(Y - Box / 2.0);
            drawnAt = time; drawnX = X; drawnY = Y; drawnX0 = Left; drawnY0 = Top; drawnSquash = Squash; drawnLabel = Label; Pictures++;
            var f = Film;
            f.Cx = (float)(X - Left); f.Cy = (float)(Y - Top);
            f.R = (float)(D / 2 * (1 + 0.14 * burst));
            double g = 1 + 1.3 * Energy, sp = Math.Sqrt(VX * VX + VY * VY), st = Math.Min(0.08, sp / 9000);
            double ux = sp > 1 ? VX / sp : 0, uy = sp > 1 ? VY / sp : 0;
            f.Flat = (float)Squash;
            f.C2 = (float)(0.030 * g * Math.Sin(p2) + st * (ux * ux - uy * uy));
            f.S2 = (float)(0.024 * g * Math.Sin(p2 * 0.77 + 1) + st * 2 * ux * uy);
            f.C3 = (float)(0.017 * g * Math.Sin(p3 + 2));
            f.S3 = (float)(0.019 * g * Math.Sin(p3 * 0.81) - 0.012);   // slightly heavier bottom, like a real one
            f.C4 = (float)(0.008 * g * Math.Sin(p4)); f.S4 = (float)(0.008 * g * Math.Sin(p4 * 0.9 + 3));
            f.Time = time; f.Burst = (float)burst;
            TaskBubble.Film.Render(Px, Box, f);
            if (Label != null && !Bursting)
            {
                double a = 1.3 - Math.Abs(D / Label.D - 1) * 6;
                TaskBubble.Film.Over(Px, Box, Label.Px, Label.W, Label.W, (int)Math.Floor(X) - Left, (int)Math.Floor(Y) - Top, (float)Math.Max(0, Math.Min(1, a)));
            }
            Form.Present(Px, Box, Left, Top);
            if (!Form.Visible) { Form.Show(); Form.Present(Px, Box, Left, Top); }
        }

        public void Dispose() { Form.Close(); Form.Dispose(); }
    }
}
