using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskBubble
{
    // A small orange cat that lives behind the taskbar and bats the bubble back into the air.
    public class Cat : IDisposable
    {
        public enum Mood { Hidden, Peek, Climb, Walk, Crouch, Swat, Watch, Leave, Nap, Stretch, Purr, Run, Wait, Leap, Butt, Wash, Follow }
        public enum Trick { Paw, Leap, Header, Pounce }      // wait until it lies still / jump and hit it / off the head / run in between two bounces

        public const int W = 200, H = 112;           // picture size in 96-dpi units; the ground is its bottom edge
        const double Speed = 105, Reach = 40;        // walking speed, and how far from the bubble's skin it stands

        public Mood State = Mood.Hidden;
        public double X;                             // px, middle of the cat
        public int Dir = 1;                          // 1 looks right
        public double Rise;                          // 0 behind the taskbar .. 1 standing on it
        public int[] Px;
        public int PxW, PxH, Left, Top;
        readonly double S;
        readonly Random rnd = new Random();
        double t, wait = 1.5, stride, time, blink = 2, lookX, lookY;
        bool hit;
        GlassForm form;
        RenderTargetBitmap bmp;

        // body, smoothed toward the pose of the current mood
        struct Pose { public double RumpX, RumpY, ChestX, ChestY, HeadX, HeadY, HindX, FrontX, Tail; }
        static readonly Pose Stand = new Pose { RumpX = -22, RumpY = -29, ChestX = 14, ChestY = -31, HeadX = 31, HeadY = -50, HindX = -23, FrontX = 17, Tail = 1 };
        static readonly Pose Sit = new Pose { RumpX = -13, RumpY = -17, ChestX = 5, ChestY = -34, HeadX = 13, HeadY = -61, HindX = -3, FrontX = 13, Tail = 0.25 };
        static readonly Pose Low = new Pose { RumpX = -22, RumpY = -27, ChestX = 14, ChestY = -17, HeadX = 32, HeadY = -27, HindX = -25, FrontX = 22, Tail = 0.7 };
        static readonly Pose Hit = new Pose { RumpX = -18, RumpY = -26, ChestX = 14, ChestY = -40, HeadX = 26, HeadY = -62, HindX = -19, FrontX = 13, Tail = 1.2 };
        static readonly Pose Lie = new Pose { RumpX = -16, RumpY = -16, ChestX = 7, ChestY = -15, HeadX = 23, HeadY = -18, HindX = -6, FrontX = 17, Tail = 0.05 };
        static readonly Pose Long = new Pose { RumpX = -20, RumpY = -34, ChestX = 14, ChestY = -14, HeadX = 31, HeadY = -24, HindX = -21, FrontX = 38, Tail = 1.3 };
        Pose p = Stand;
        public readonly double[] FootX = new double[4], FootUp = new double[4];     // where its paws are, for the self-test
        public bool Sleepy;                          // on battery or nobody there: it naps instead of playing
        double heat, napFor = 12, hop;
        static readonly Pose Gallop = new Pose { RumpX = -24, RumpY = -28, ChestX = 15, ChestY = -27, HeadX = 36, HeadY = -41, HindX = -26, FrontX = 21, Tail = 0.6 };
        static readonly Pose Tall = new Pose { RumpX = -13, RumpY = -20, ChestX = 6, ChestY = -40, HeadX = 13, HeadY = -68, HindX = -5, FrontX = 13, Tail = 0.6 };

        public bool Falling, Bounced;                // the bubble is coming down by itself / has touched the taskbar
        public Trick Plan, Kind;                     // what it is up to this time / how it hit last
        public bool Again;                           // one more header right after this one
        public readonly int[] Hits = new int[4];
        bool wasFalling, stepping, chasing;
        double gait;                                 // 0 standing .. 1 full steps, so legs ease in and out
        int side = 1;                                // 1: it plays from the left of the bubble

        void Choose()
        {
            Trick last = Plan;
            if (Again) { Again = false; Plan = Trick.Header; return; }
            for (int i = 0; i < 2; i++)
            {
                double r = rnd.NextDouble();
                Plan = r < 0.32 ? Trick.Leap : r < 0.58 ? Trick.Header : r < 0.78 ? Trick.Pounce : Trick.Paw;
                if (Plan != last) break;
            }
        }

        // where to stand for the present plan
        double Spot(double bx, double br, Rect area)
        {
            double off = Plan == Trick.Header ? 13 * S : br + Reach * S, x = bx - side * off, m = 45 * S;
            if (x < area.Left + m || x > area.Right - m) { side = -side; x = bx - side * off; }
            return Math.Max(area.Left + m, Math.Min(area.Right - m, x));
        }

        double Move(double to, double speed, double dt, double legs)
        {
            double d = to - X, go = Math.Sign(d) * Math.Min(Math.Abs(d), speed * S * dt);
            X += go; stride += go * Dir / S * legs;           // stepping back, the legs go back too
            return Math.Abs(to - X);
        }

        int Strike(Trick how, int dir) { Kind = how; Hits[(int)how]++; hit = true; return dir; }

        // the mouse strokes it (the window itself lets every click through)
        public void Stroke(bool on, double dt) { heat = Math.Max(0, Math.Min(1, heat + dt * (on ? 2.5 : -0.7))); }
        public bool Under(double x, double y, double floor) { return Visible && Rise > 0.95 && Math.Abs(x - X) < 42 * S && y < floor && y > floor - 78 * S; }

        public Cat(double scale) { S = scale; }

        public bool Visible { get { return State != Mood.Hidden; } }

        void Go(Mood m) { State = m; t = 0; }

        // bubble: centre and radius in px; resting = lying still on the taskbar and nobody is using it.
        // Returns 0, or the direction of the blow at the moment the paw lands.
        public int Step(double dt, double bx, double by, double br, bool resting, Rect area)
        {
            t += dt; time += dt;
            blink -= dt; if (blink < -0.12) blink = 1.5 + rnd.NextDouble() * 3.5;
            int blow = 0; double high = area.Bottom - by; bool near;
            hop = 0; stepping = false;
            double gap = br + Reach * S;
            if (heat > 0.6 && (State == Mood.Walk || State == Mood.Crouch || State == Mood.Watch || State == Mood.Nap || State == Mood.Stretch || State == Mood.Wash || State == Mood.Follow)) Go(Mood.Purr);
            if (Falling && !wasFalling) Choose();
            wasFalling = Falling;
            // up and running while the bubble is still on its way down
            bool off2 = Falling && (Plan == Trick.Pounce ? Bounced : Plan != Trick.Paw && !Bounced);
            if (off2 && (State == Mood.Watch && t > 0.3 || State == Mood.Nap || State == Mood.Wash || State == Mood.Follow || State == Mood.Stretch)) Go(Mood.Run);
            switch (State)
            {
                case Mood.Hidden:
                    if (off2 && t > 0.4)
                    {
                        side = rnd.Next(2) * 2 - 1;
                        double away = gap + (110 + 230 * rnd.NextDouble()) * S, from = bx - side * away;
                        if (from < area.Left + 50 * S || from > area.Right - 50 * S) { side = -side; from = bx - side * away; }
                        X = Math.Max(area.Left + 50 * S, Math.Min(area.Right - 50 * S, from));
                        Dir = side; Rise = 0; p = Stand; Go(Mood.Climb);
                        break;
                    }
                    if (Falling) break;
                    if (!resting) { t = 0; break; }
                    if (t < wait) break;
                    wait = 1.0 + rnd.NextDouble() * 2.5;
                    // come from the side with less room, so the bubble has somewhere to fly
                    double need = gap + 60 * S;
                    bool roomL = bx - area.Left > need, roomR = area.Right - bx > need;
                    Dir = bx - area.Left < area.Width / 2 ? (roomL ? 1 : -1) : (roomR ? -1 : 1);
                    double off = gap + (50 + 90 * rnd.NextDouble()) * S;
                    X = Math.Max(area.Left + 50 * S, Math.Min(area.Right - 50 * S, bx - Dir * off));
                    Rise = 0; p = Stand; Go(Mood.Peek);
                    break;
                case Mood.Peek:
                    Rise += ((t < 0.9 ? 0.52 : 0.46) - Rise) * Math.Min(1, dt * 7);
                    if (t > 1.3) Go(resting ? Mood.Climb : Mood.Leave);
                    break;
                case Mood.Climb:
                    Rise = Math.Min(1, Rise + dt * 2.6);
                    if (Rise >= 1) Go(off2 ? Mood.Run : Mood.Walk);
                    break;
                case Mood.Walk:
                    if (!resting) { Go(Mood.Watch); break; }
                    Dir = bx > X ? 1 : -1;
                    double goal = bx - Dir * gap, d = goal - X;
                    if (goal < area.Left + 38 * S || goal > area.Right - 38 * S) { wait = 0.5; Go(Mood.Leave); break; }      // no room on this side: it comes up again on the other
                    if (Math.Abs(d) < 3 * S) { Go(Sleepy ? Mood.Nap : Mood.Crouch); break; }
                    double go = Math.Sign(d) * Math.Min(Math.Abs(d), Speed * S * dt);
                    X += go; stride += Math.Abs(go) / S * 0.17;
                    break;
                case Mood.Crouch:
                    if (!resting) { Go(Mood.Watch); break; }
                    if (Math.Abs(bx - Dir * gap - X) > 12 * S) { Go(Mood.Walk); break; }
                    if (Sleepy) { Go(Mood.Nap); break; }
                    if (t > 1.0) { hit = false; Plan = Trick.Paw; Go(Mood.Swat); }
                    break;
                case Mood.Swat:
                    near = Math.Abs(Math.Abs(bx - X) - gap) < 36 * S && high - br < 75 * S;
                    if (!hit && t > 0.10) { hit = true; if (resting || Falling && near) blow = Strike(Plan == Trick.Pounce ? Trick.Pounce : Trick.Paw, Dir); }
                    if (t > 0.42) Go(Mood.Watch);
                    break;
                case Mood.Watch:
                    if (t > 0.5 && Math.Abs(bx - X) > 30 * S) Dir = bx > X ? 1 : -1;
                    if (resting && t > 1.2) { Go(Mood.Walk); break; }
                    if (Falling) break;
                    if (t > 5.0 && !Sleepy)
                    {
                        double r = rnd.NextDouble();
                        if (r < 0.25) { Go(Mood.Wash); break; }
                        if (r < 0.50) { side = X <= bx ? 1 : -1; Go(Mood.Follow); break; }
                    }
                    if (t > 5.0 && (Sleepy || rnd.NextDouble() < 0.45)) { napFor = 9 + 14 * rnd.NextDouble(); Go(Mood.Nap); break; }
                    if (t > 5.0) { wait = 1.0 + rnd.NextDouble() * 2.5; Go(Mood.Leave); }
                    break;
                case Mood.Run:
                    if (!Falling && !resting) { Go(Mood.Watch); break; }
                    if (Bounced && Plan != Trick.Paw) Plan = Trick.Pounce;        // too late for the air, still in time for the bounce
                    if (Plan == Trick.Paw) { Go(Mood.Walk); break; }
                    side = X <= bx ? 1 : -1;
                    double spot = Spot(bx, br, area);
                    Dir = spot >= X ? 1 : -1;
                    if (Move(spot, 310, dt, 0.083) > 5 * S) break;
                    Dir = side;
                    if (Plan != Trick.Pounce) Go(Mood.Wait);
                    else if (resting || high - br < 55 * S) { hit = false; Go(Mood.Swat); }
                    break;
                case Mood.Wait:
                    if (!Falling) { Go(resting ? Mood.Walk : Mood.Watch); break; }
                    if (Bounced) { Go(Mood.Run); break; }
                    double here = X, spot2 = Spot(bx, br, area), left = Math.Abs(spot2 - X);
                    if (left > 70 * S) { Go(Mood.Run); break; }
                    Dir = side;
                    Move(spot2, 150, dt, 0.17); stepping = Math.Abs(X - here) > 0.25 * S;
                    if (Plan == Trick.Leap && high < 188 * S) { hit = false; Go(Mood.Leap); }
                    else if (Plan == Trick.Header && high - br < 97 * S) { hit = false; Go(Mood.Butt); }
                    break;
                case Mood.Leap:
                    hop = 52 * Math.Sin(Math.PI * Math.Min(1, t / 0.42));
                    near = Math.Abs(Math.Abs(bx - X) - gap) < 32 * S && high > 105 * S && high < 210 * S;
                    if (!hit && t > 0.16) { hit = true; if (Falling && near) blow = Strike(Trick.Leap, Dir); }
                    if (t > 0.55) Go(Mood.Watch);
                    break;
                case Mood.Butt:
                    hop = 17 * Math.Sin(Math.PI * Math.Min(1, t / 0.28));
                    near = Math.Abs(bx - X) < 42 * S && high - br < 100 * S;
                    if (!hit && t > 0.09) { hit = true; if (Falling && near) { blow = Strike(Trick.Header, rnd.Next(2) * 2 - 1); Again = rnd.NextDouble() < 0.4; } }
                    if (t > 0.42) Go(Mood.Watch);
                    break;
                case Mood.Wash:
                    if (resting && t > 1) { Go(Mood.Walk); break; }
                    if (t > 3.8) Go(rnd.NextDouble() < 0.5 ? Mood.Watch : Mood.Leave);
                    break;
                case Mood.Follow:
                    if (resting) { Go(Mood.Walk); break; }
                    double under = Math.Max(area.Left + 45 * S, Math.Min(area.Right - 45 * S, bx - side * 60 * S)), was = X;
                    chasing = t < 0.2 || Math.Abs(under - X) > (chasing ? 4 : 45) * S;          // a real walk now and then, not a twitch every moment
                    if (chasing) { Dir = under >= X ? 1 : -1; Move(under, Speed, dt, 0.17); }
                    stepping = Math.Abs(X - was) > 0.1 * S;
                    if (!stepping) Dir = bx >= X ? 1 : -1;
                    if (t > 8) Go(Mood.Watch);
                    break;
                case Mood.Nap:
                    if (Sleepy || t < 3) break;
                    if (resting && Math.Abs(bx - X) < 520 * S) Go(Mood.Stretch);
                    else if (resting || t > napFor) { wait = 0.6 + rnd.NextDouble(); Go(Mood.Leave); }      // too far to walk: it comes up again next to the bubble
                    break;
                case Mood.Stretch:
                    if (t > 1.4) Go(resting ? Mood.Walk : Mood.Watch);
                    break;
                case Mood.Purr:
                    if (heat <= 0) Go(Mood.Watch);
                    break;
                case Mood.Leave:
                    Rise -= dt * 2.0;
                    if (Rise <= 0) { Rise = 0; Go(Mood.Hidden); }
                    break;
            }

            gait += ((State == Mood.Walk || State == Mood.Run || stepping ? 1 : 0) - gait) * Math.Min(1, dt * 16);
            Pose to = State == Mood.Run ? Gallop : State == Mood.Leap ? Hit : State == Mood.Butt ? Tall : State == Mood.Wash || State == Mood.Wait && Plan == Trick.Header && !stepping ? Sit : State == Mood.Wait && !stepping ? Low : State == Mood.Watch || State == Mood.Purr ? Sit : State == Mood.Nap ? Lie : State == Mood.Stretch ? Long : State == Mood.Crouch ? Low : State == Mood.Swat ? Hit : Stand;
            double k = Math.Min(1, dt * (State == Mood.Swat || State == Mood.Leap || State == Mood.Butt ? 26 : State == Mood.Run ? 14 : 9));
            p.RumpX += (to.RumpX - p.RumpX) * k; p.RumpY += (to.RumpY - p.RumpY) * k;
            p.ChestX += (to.ChestX - p.ChestX) * k; p.ChestY += (to.ChestY - p.ChestY) * k;
            p.HeadX += (to.HeadX - p.HeadX) * k; p.HeadY += (to.HeadY - p.HeadY) * k;
            p.HindX += (to.HindX - p.HindX) * k; p.FrontX += (to.FrontX - p.FrontX) * k; p.Tail += (to.Tail - p.Tail) * k;

            double lx = (bx - X) * Dir, ly = by - (area.Bottom - 50 * S), ll = Math.Sqrt(lx * lx + ly * ly) + 1;
            lookX += (lx / ll - lookX) * Math.Min(1, dt * 8); lookY += (ly / ll - lookY) * Math.Min(1, dt * 8);
            return blow;
        }

        // straight home, e.g. when the cat is switched off
        public void Dismiss() { if (Visible && State != Mood.Leave) Go(Mood.Leave); }

        // ---- picture
        static SolidColorBrush B(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        // one light from above over the whole cat, so parts painted one by one match where they meet
        static Brush Lit(Color top, Color mid, Color low)
        {
            var g = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, -84), EndPoint = new Point(0, 0) };
            g.GradientStops.Add(new GradientStop(top, 0)); g.GradientStops.Add(new GradientStop(mid, 0.55)); g.GradientStops.Add(new GradientStop(low, 1)); g.Freeze(); return g;
        }
        static SolidColorBrush A(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static readonly Brush Fur = Lit(Color.FromRgb(255, 196, 122), Color.FromRgb(250, 174, 94), Color.FromRgb(240, 154, 74)), Far = Lit(Color.FromRgb(222, 146, 74), Color.FromRgb(216, 134, 62), Color.FromRgb(204, 120, 52)),
            Dark = B(219, 126, 50), Cream = B(255, 243, 224), Line = B(104, 58, 30), Soft = A(120, 150, 82, 36), Pink = B(247, 158, 158), Blush = A(70, 244, 110, 100), Eye = Lit2(), Ink = B(38, 26, 22);
        static Brush Lit2() { var g = new LinearGradientBrush(Color.FromRgb(122, 190, 84), Color.FromRgb(206, 230, 120), 90); g.Freeze(); return g; }

        class Part { public Geometry G; public double Width; public Brush Color; }

        static Part Limb(double x1, double y1, double x2, double y2, double w, Brush c)
        {
            return new Part { G = new LineGeometry(new Point(x1, y1), new Point(x2, y2)), Width = w, Color = c };
        }

        static Part Bend(Brush c, double w, params double[] q)      // cubic curve
        {
            var f = new PathFigure { StartPoint = new Point(q[0], q[1]) };
            f.Segments.Add(new BezierSegment(new Point(q[2], q[3]), new Point(q[4], q[5]), new Point(q[6], q[7]), true));
            return new Part { G = new PathGeometry(new[] { f }), Width = w, Color = c };
        }

        static Part Shape(Geometry g, Brush c) { return new Part { G = g, Width = 0, Color = c }; }

        static Geometry Poly(params double[] q)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(q[0], q[1]), true, true);
                for (int i = 2; i < q.Length; i += 2) c.LineTo(new Point(q[i], q[i + 1]), true, true);
            }
            return g;
        }

        // two circles of different size and everything between them
        static Geometry Taper(double x1, double y1, double w1, double x2, double y2, double w2)
        {
            double a = w1 / 2, b = w2 / 2, dx = x2 - x1, dy = y2 - y1, d = Math.Sqrt(dx * dx + dy * dy);
            if (d <= Math.Abs(a - b) + 0.01) return a > b ? new EllipseGeometry(new Point(x1, y1), a, a) : new EllipseGeometry(new Point(x2, y2), b, b);
            double th = Math.Atan2(dy, dx), al = Math.Acos((a - b) / d), u = th + al, v = th - al;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x1 + a * Math.Cos(u), y1 + a * Math.Sin(u)), true, true);
                c.ArcTo(new Point(x1 + a * Math.Cos(v), y1 + a * Math.Sin(v)), new Size(a, a), 0, a >= b, SweepDirection.Clockwise, true, true);
                c.LineTo(new Point(x2 + b * Math.Cos(v), y2 + b * Math.Sin(v)), true, true);
                c.ArcTo(new Point(x2 + b * Math.Cos(u), y2 + b * Math.Sin(u)), new Size(b, b), 0, b > a, SweepDirection.Clockwise, true, true);
            }
            return g;
        }

        // part of a curved tube that gets thinner; round: with a round end
        static Geometry Tube(Point a, Point b, Point c, Point d, double from, double to, double w1, double w2, bool round = true)
        {
            const int n = 14; var l = new Point[n + 1]; var r = new Point[n + 1]; Point end = d;
            for (int i = 0; i <= n; i++)
            {
                double q = from + (to - from) * i / n, k = 1 - q, w = (w1 + (w2 - w1) * i / n) / 2;
                double x = k * k * k * a.X + 3 * k * k * q * b.X + 3 * k * q * q * c.X + q * q * q * d.X, y = k * k * k * a.Y + 3 * k * k * q * b.Y + 3 * k * q * q * c.Y + q * q * q * d.Y;
                double vx = k * k * (b.X - a.X) + 2 * k * q * (c.X - b.X) + q * q * (d.X - c.X), vy = k * k * (b.Y - a.Y) + 2 * k * q * (c.Y - b.Y) + q * q * (d.Y - c.Y), v = Math.Sqrt(vx * vx + vy * vy) + 0.001;
                l[i] = new Point(x - vy / v * w, y + vx / v * w); r[i] = new Point(x + vy / v * w, y - vx / v * w);
            }
            var g = new StreamGeometry();
            using (var o = g.Open())
            {
                o.BeginFigure(l[0], true, true);
                for (int i = 1; i <= n; i++) o.LineTo(l[i], true, true);
                if (round) o.ArcTo(r[n], new Size(w2 / 2, w2 / 2), 0, false, SweepDirection.Counterclockwise, true, true);
                for (int i = round ? n - 1 : n; i >= 0; i--) o.LineTo(r[i], true, true);
            }
            return g;
        }

        static Geometry Paw(double x, double y) { return new EllipseGeometry(new Point(x, y + 0.4), 6.2, 4.4); }
        static void Toes(DrawingContext dc, double x, double y) { for (int i = 0; i < 2; i++) dc.DrawLine(P(Soft, 0.9), new Point(x + 1.2 + i * 2.4, y + 0.6), new Point(x + 1.4 + i * 2.4, y + 3)); }

        static Geometry Ear(double x1, double y1, double x2, double y2, double x3, double y3)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x1, y1), true, true);
                c.QuadraticBezierTo(new Point(x1 + (x2 - x1) * 0.4 - (x2 < x3 && x1 < x2 + 3 ? 1.6 : 0), (y1 + y2) / 2), new Point(x2 - 0.6, y2 + 1.2), true, true);
                c.QuadraticBezierTo(new Point(x2 + 0.3, y2 - 0.6), new Point(x2 + 1.2, y2 + 1), true, true);
                c.QuadraticBezierTo(new Point(x2 + (x3 - x2) * 0.6 + 1, (y2 + y3) / 2 - 1), new Point(x3, y3), true, true);
            }
            return g;
        }

        static Pen P(Brush b, double w) { return new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; }

        // one shared outline around a group of parts, then their colours
        static void Group(DrawingContext dc, params Part[] parts)
        {
            foreach (var x in parts) dc.DrawGeometry(x.Width > 0 ? null : Line, P(Line, x.Width + 2.6), x.G);
            foreach (var x in parts) dc.DrawGeometry(x.Width > 0 ? null : x.Color, x.Width > 0 ? P(x.Color, x.Width) : null, x.G);
        }

        static double Paces(double phase, double leg, out double up)
        {
            double q = phase / Math.PI % 2; if (q < 0) q += 2;
            if (q < 1) { up = 0; return leg * (1 - 2 * q); }
            up = 5.5 * Math.Sin(Math.PI * (q - 1)); return -leg * Math.Cos(Math.PI * (q - 1));
        }

        void Draw(DrawingContext dc)
        {
            bool walking = gait > 0.03;
            // a paw on the ground stays where it is while the body passes over it; in the air it swings forward.
            // a: near hind and far front, b: the other two, half a step later
            double leg = (State == Mood.Run ? 19 : 9.2) * gait, stepA = 0, stepB = 0, up0 = 0, up1 = 0;
            if (walking) { stepA = Paces(stride, leg, out up0); stepB = Paces(stride + Math.PI, leg, out up1); up0 *= gait; up1 *= gait; }
            double c1 = walking ? Math.Sin(stride) * gait : 0;
            double wiggle = State == Mood.Crouch && t > 0.35 ? Math.Sin(t * 26) * 1.8 : 0, bounce = State == Mood.Run ? Math.Abs(c1) * 4 : walking ? Math.Abs(c1) * 1.4 : State == Mood.Nap ? Math.Sin(time * 1.7) * 0.9 : State == Mood.Purr ? Math.Sin(time * 40) * 0.35 : Math.Sin(time * 2.2) * 0.4;
            double rx = p.RumpX + wiggle, ry = p.RumpY - bounce, cx = p.ChestX, cy = p.ChestY - bounce, hx = p.HeadX, hy = p.HeadY - bounce * 1.2;
            if (State == Mood.Wash) { hy += 3 + Math.Sin(t * 9) * 1.5; hx += 2; }
            if (State == Mood.Watch || State == Mood.Peek || State == Mood.Wait || State == Mood.Follow) { hx += lookX * 2; hy += lookY * 3; }

            // tail: thick at the root, ringed, dark at the end
            double sway = Math.Sin(time * (State == Mood.Crouch ? 9 : 2.6)) * (State == Mood.Watch ? 9 : 6), up = p.Tail;
            Point t0 = new Point(rx - 9, ry - 1), t1 = new Point(rx - 30, ry + 7 - 8 * up), t2 = new Point(rx - 25 - sway * 0.4, ry - 30 * up), t3 = new Point(rx - 37 + sway, ry - 9 - 38 * up);
            Group(dc, Shape(Tube(t0, t1, t2, t3, 0, 1, 10, 6.8), Fur));
            dc.DrawGeometry(Dark, null, Tube(t0, t1, t2, t3, 0.86, 1, 7.3, 6.8));
            for (int i = 0; i < 3; i++) dc.DrawGeometry(Dark, null, Tube(t0, t1, t2, t3, 0.42 + i * 0.14, 0.47 + i * 0.14, 8.6 - i * 0.4, 8.5 - i * 0.4, false));

            // far legs
            double foot = -4.2, lift1 = up1, lift2 = up0;
            double fh = p.HindX + 9 + stepB, ff = p.FrontX + 6 + stepA;
            Group(dc, Shape(Taper(rx + 5, ry + 5, 13, fh, foot - lift1, 7.5), Far), Shape(Paw(fh + 2, foot - lift1), Far),
                      Shape(Taper(cx + 3, cy + 6, 11, ff, foot - lift2, 7), Far), Shape(Paw(ff + 2, foot - lift2), Far));

            // body: round behind, a little slimmer at the chest, and the neck into the head
            double nhx = p.HindX + stepA, nhy = foot - lift2;
            for (int i = 0; i < 4; i++) { FootX[i] = X + Dir * S * (i == 0 ? nhx : i == 1 ? p.FrontX + stepB : i == 2 ? fh : ff); FootUp[i] = i == 0 ? up0 : i == 1 ? up1 : i == 2 ? up1 : up0; }
            double kx = rx + (nhx - rx) * 0.30 + 1.5, ky = ry + (nhy - ry) * 0.22 + 1;            // thigh
            Group(dc, Shape(Taper(rx, ry, 31, cx, cy, 28), Fur), Shape(Taper(cx + 1, cy - 2, 25, hx - 2, hy + 5, 22), Fur), Shape(new EllipseGeometry(new Point(kx, ky), 12.5, 12.5), Fur),
                      Shape(Taper(kx - 1, ky + 4, 15, nhx, nhy, 7.5), Fur), Shape(Paw(nhx + 3, nhy), Cream));
            Toes(dc, nhx + 3, nhy);
            // the edge of the thigh, only hinted
            var thigh = new StreamGeometry();
            using (var c = thigh.Open()) { c.BeginFigure(new Point(kx + 3, ky - 11.5), false, false); c.BezierTo(new Point(kx + 12, ky - 8), new Point(kx + 14, ky + 3), new Point(kx + 7, ky + 10), true, true); }
            dc.DrawGeometry(null, P(Soft, 1.4), thigh);

            // pale chest under the chin
            double tx = hx - cx, ty = hy - cy, tl = Math.Sqrt(tx * tx + ty * ty) + 0.01; tx /= tl; ty /= tl;
            dc.PushClip(Taper(cx + 1, cy - 2, 25, hx - 2, hy + 5, 22).GetFlattenedPathGeometry()); dc.PushTransform(new RotateTransform(Math.Atan2(ty, tx) * 180 / Math.PI, cx + 9, cy - 3));
            dc.DrawEllipse(Cream, null, new Point(cx + 9, cy - 1), 13, 8.5);
            dc.Pop(); dc.Pop();

            // stripes across the back, pointed at the lower end
            double bx = cx - rx, by = cy - ry, bl = Math.Sqrt(bx * bx + by * by) + 0.01, ax = bx / bl, ay = by / bl, nx = ay, ny = -ax;
            for (int i = 0; i < 4; i++)
            {
                double q = -0.12 + i * 0.27, half = 15.2 - 1.3 * Math.Max(0, q), sx = rx + bx * q, sy = ry + by * q, len = i % 2 == 0 ? 11 : 8.5;
                var a0 = new Point(sx + nx * half - ax * 2.6, sy + ny * half - ay * 2.6); var a1 = new Point(sx + nx * half + ax * 2.6, sy + ny * half + ay * 2.6); var a2 = new Point(sx + nx * (half - len) - ax * 2.5, sy + ny * (half - len) - ay * 2.5);
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(a0, true, true); c.LineTo(a1, true, true); c.QuadraticBezierTo(new Point(a2.X + ax * 4.2 + nx * 3, a2.Y + ay * 4.2 + ny * 3), a2, true, true); c.QuadraticBezierTo(new Point(a2.X - ax * 0.5 + nx * 4, a2.Y - ay * 0.5 + ny * 4), a0, true, true); }
                dc.PushClip(Taper(rx, ry, 30, cx, cy, 27)); dc.DrawGeometry(Dark, null, g); dc.Pop();
            }

            // near front leg, or the paw in mid-blow
            double fx = p.FrontX + stepB, fy = foot - lift1;
            if (State == Mood.Wash) { fx = hx + 6; fy = hy + 12 + Math.Sin(t * 9) * 3.5; }
            bool raised = State == Mood.Swat || State == Mood.Leap || State == Mood.Wash;
            if (State == Mood.Swat || State == Mood.Leap)
            {
                double q = State == Mood.Leap ? t * 0.62 : t, a = Math.Min(1, q / 0.10), b = Math.Max(0, Math.Min(1, (q - 0.14) / 0.24));
                fx = 20 + 36 * a - 26 * b; fy = -12 - 32 * a - 22 * Math.Min(1, Math.Max(0, (q - 0.08) / 0.1)) + 46 * b;
            }
            Group(dc, Shape(Taper(cx + 1, cy + 4, 13, fx, fy, 7.5), Fur), Shape(raised ? (Geometry)new EllipseGeometry(new Point(fx + 1, fy), 5.6, 5.2) : Paw(fx + 3, fy), Cream));
            if (!raised) Toes(dc, fx + 3, fy);
            dc.DrawGeometry(Fur, null, new EllipseGeometry(new Point(cx, cy + 1), 7.6, 8));                                   // shoulder melts into the body

            // head: ears, then a face wide at the cheeks
            double ear = State == Mood.Crouch ? 4 : 0;
            var face = new StreamGeometry();
            using (var c = face.Open())
            {
                c.BeginFigure(new Point(hx + 0.5, hy - 16), true, true);
                c.BezierTo(new Point(hx + 11, hy - 16), new Point(hx + 18.5, hy - 9.5), new Point(hx + 20.5, hy + 1.5), true, true);
                c.BezierTo(new Point(hx + 21.5, hy + 9.5), new Point(hx + 12, hy + 15.5), new Point(hx + 1.5, hy + 15.5), true, true);
                c.BezierTo(new Point(hx - 10, hy + 15.5), new Point(hx - 20.5, hy + 9.5), new Point(hx - 19.5, hy + 1.5), true, true);
                c.BezierTo(new Point(hx - 17.5, hy - 9.5), new Point(hx - 10, hy - 16), new Point(hx + 0.5, hy - 16), true, true);
            }
            Group(dc, Shape(Ear(hx - 17.5, hy - 3, hx - 15.5 - ear, hy - 26 + ear * 1.6, hx - 2, hy - 13), Fur), Shape(Ear(hx + 3, hy - 13, hx + 16.5 + ear * 0.4, hy - 26 + ear * 1.6, hx + 18.5, hy - 3), Fur), Shape(face, Fur));
            dc.DrawGeometry(Pink, null, Ear(hx - 14.3, hy - 9, hx - 13.8 - ear, hy - 21 + ear * 1.5, hx - 6, hy - 13.6));
            dc.DrawGeometry(Pink, null, Ear(hx + 7.2, hy - 13.6, hx + 14.8 + ear * 0.4, hy - 21 + ear * 1.5, hx + 15.4, hy - 9));
            for (int i = -1; i <= 1; i++) dc.DrawGeometry(Dark, null, Taper(hx + 1.5 + i * 5.2, hy - 13.8 + Math.Abs(i) * 0.9, 3.2, hx + 1.5 + i * 3.9, hy - 8.2 - Math.Abs(i) * 0.8, 1.2));
            dc.DrawGeometry(Dark, null, Taper(hx - 18.4, hy + 3, 2.6, hx - 13, hy + 3.6, 1)); dc.DrawGeometry(Dark, null, Taper(hx + 19.4, hy + 3, 2.6, hx + 15.8, hy + 3.6, 1));
            // muzzle, cheeks
            dc.DrawEllipse(Cream, null, new Point(hx + 0.2, hy + 8.4), 6.2, 4.9); dc.DrawEllipse(Cream, null, new Point(hx + 7.8, hy + 8.4), 6.2, 4.9); dc.DrawEllipse(Cream, null, new Point(hx + 4, hy + 5.4), 4, 4.6);
            dc.DrawEllipse(Blush, null, new Point(hx - 11, hy + 7), 3.8, 2.4); dc.DrawEllipse(Blush, null, new Point(hx + 16.4, hy + 7), 2.8, 2.4);
            // eyes follow the bubble
            bool shut = blink < 0;
            foreach (double ex in new[] { hx - 6, hx + 11.5 })
            {
                if (State == Mood.Nap || State == Mood.Purr || State == Mood.Stretch || State == Mood.Wash)
                {
                    double curve = State == Mood.Nap || State == Mood.Wash ? 3.4 : -5;       // asleep, or smiling
                    dc.DrawGeometry(null, P(Line, 1.9), Bend(Line, 2, ex - 4.8, hy - 0.5, ex - 2.6, hy - 0.5 + curve, ex + 2.6, hy - 0.5 + curve, ex + 4.8, hy - 0.5).G);
                    continue;
                }
                if (shut) { dc.DrawLine(P(Line, 1.8), new Point(ex - 4, hy - 0.5), new Point(ex + 4, hy - 0.5)); continue; }
                var ball = new EllipseGeometry(new Point(ex, hy - 1.2), 5.3, 5.9);
                dc.DrawGeometry(Eye, P(Line, 1.3), ball);
                double wide = State == Mood.Crouch || State == Mood.Peek || State == Mood.Wait || State == Mood.Leap ? 4.3 : 3.2;
                var pu = new Point(ex + lookX * 1.4, hy - 1.2 + lookY * 1.3);
                dc.PushClip(ball);
                dc.DrawEllipse(Ink, null, pu, wide, 4.7);
                dc.DrawEllipse(Brushes.White, null, new Point(pu.X + 1.4, pu.Y - 2), 1.5, 1.6);
                dc.DrawEllipse(Brushes.White, null, new Point(pu.X - 1.4, pu.Y + 2.1), 0.75, 0.75);
                dc.Pop();
            }
            // nose and a small smile
            var nose = new StreamGeometry();
            using (var c = nose.Open()) { c.BeginFigure(new Point(hx + 1.7, hy + 4), true, true); c.QuadraticBezierTo(new Point(hx + 4, hy + 2.9), new Point(hx + 6.3, hy + 4), true, true); c.QuadraticBezierTo(new Point(hx + 5.8, hy + 6), new Point(hx + 4, hy + 6.8), true, true); c.QuadraticBezierTo(new Point(hx + 2.2, hy + 6), new Point(hx + 1.7, hy + 4), true, true); }
            dc.DrawGeometry(B(232, 112, 112), P(Line, 0.7), nose);
            dc.DrawGeometry(null, P(Line, 1.1), Bend(Line, 1, hx + 4, hy + 7, hx + 3.8, hy + 10, hx + 0.4, hy + 10.4, hx - 0.6, hy + 8.6).G);
            dc.DrawGeometry(null, P(Line, 1.1), Bend(Line, 1, hx + 4, hy + 7, hx + 4.2, hy + 10, hx + 7.6, hy + 10.4, hx + 8.6, hy + 8.6).G);
            // whiskers: pale with a dark edge, to show on any background
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < 2; i++)
                {
                    var wh = pass == 0 ? P(A(90, 104, 58, 30), 1.7) : P(B(255, 250, 240), 0.85);
                    dc.DrawGeometry(null, wh, Bend(Line, 1, hx + 13, hy + 7.6 + i * 2.4, hx + 18, hy + 6 + i * 3, hx + 23, hy + 5.6 + i * 3.6, hx + 27, hy + 6.4 + i * 4.6).G);
                    dc.DrawGeometry(null, wh, Bend(Line, 1, hx - 5, hy + 7.6 + i * 2.4, hx - 11, hy + 6 + i * 3, hx - 17, hy + 5.6 + i * 3.6, hx - 22, hy + 6.8 + i * 4.6).G);
                }
            if (State == Mood.Nap && t > 0.8 || State == Mood.Purr)
                for (int i = 0; i < 2; i++)
                {
                    double q = (time * 0.42 + i * 0.5) % 1, z = 3 + 3.2 * q, zx = hx + 15 + 11 * q + 2 * Math.Sin(q * 7), zy = hy - 19 - q * (State == Mood.Nap ? 34 : 20);
                    dc.PushOpacity(Math.Sin(Math.PI * q));
                    if (State == Mood.Nap)
                    {
                        double zw = z * Dir;      // the picture is mirrored when it looks left; a Z should not be
                        var g = new PathGeometry(new[] { new PathFigure(new Point(zx - zw, zy - z), new PathSegment[] { new PolyLineSegment(new[] { new Point(zx + zw, zy - z), new Point(zx - zw, zy + z), new Point(zx + zw, zy + z) }, true) }, false) });
                        dc.DrawGeometry(null, P(Line, 4.2), g); dc.DrawGeometry(null, P(Brushes.White, 1.9), g);
                    }
                    else
                    {
                        var f = new PathFigure { StartPoint = new Point(zx, zy + z), IsClosed = true };
                        f.Segments.Add(new BezierSegment(new Point(zx - 2.4 * z, zy - 0.4 * z), new Point(zx - 0.9 * z, zy - 1.8 * z), new Point(zx, zy - 0.5 * z), true));
                        f.Segments.Add(new BezierSegment(new Point(zx + 0.9 * z, zy - 1.8 * z), new Point(zx + 2.4 * z, zy - 0.4 * z), new Point(zx, zy + z), true));
                        dc.DrawGeometry(Pink, P(Line, 1.2), new PathGeometry(new[] { f }));
                    }
                    dc.Pop();
                }
        }

        // Fills Px; floor = px of the taskbar's top edge
        public void Picture(double floor)
        {
            PxW = (int)Math.Ceiling(W * S); PxH = (int)Math.Ceiling(H * S);
            if (bmp == null) { bmp = new RenderTargetBitmap(PxW, PxH, 96, 96, PixelFormats.Pbgra32); Px = new int[PxW * PxH]; }
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                // the window ends at the taskbar, so whatever is still "behind" it is cut off
                dc.PushTransform(new MatrixTransform(S * Dir, 0, 0, S, PxW / 2.0, PxH + (1 - Rise) * 88 * S));
                Draw(dc);
            }
            bmp.Clear();
            bmp.Render(dv);
            bmp.CopyPixels(Px, PxW * 4, 0);
            Left = (int)Math.Round(X - PxW / 2.0); Top = (int)Math.Round(floor - PxH - hop * S);
        }

        double shownAt = -1;

        public void Show(double floor)
        {
            if (Visible && form != null && form.Visible && time - shownAt < (State == Mood.Nap ? 0.09 : Bubble.FilmEvery)) return;      // asleep it hardly moves
            shownAt = time;
            if (!Visible) { if (form != null && form.Visible) form.Hide(); return; }
            if (form == null) form = new GlassForm((int)Math.Ceiling(W * S), true);
            Picture(floor);
            form.Present(Px, PxW, PxH, Left, Top);
            if (!form.Visible) { form.Show(); form.Present(Px, PxW, PxH, Left, Top); }
        }

        public void Hide() { if (form != null && form.Visible) form.Hide(); }
        public void Dispose() { if (form != null) { form.Close(); form.Dispose(); form = null; } }
    }
}
