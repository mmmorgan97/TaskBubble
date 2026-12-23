using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TaskBubble
{
    // Soap-film background and matching buttons for the menu and the cards.
    public static class Glass
    {
        public static Effect Shadow() { return new DropShadowEffect { Color = Color.FromRgb(6, 8, 28), BlurRadius = 5, ShadowDepth = 0, Opacity = 0.95 }; }

        static LinearGradientBrush Rim()
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            uint[] c = { 0xF0FFFFFF, 0xE07FD8FF, 0xE0B48CFF, 0xE0FF9AD2, 0xE0FFE08A, 0xF08CF5E0 };
            for (int i = 0; i < c.Length; i++)
                b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(c[i] >> 24), (byte)(c[i] >> 16), (byte)(c[i] >> 8), (byte)c[i]), i / 5.0));
            return b;
        }

        public static UIElement Wrap(Window w, UIElement body)
        {
            var brush = new ImageBrush { Stretch = Stretch.Fill };
            var film = new Border { CornerRadius = new CornerRadius(24), Background = brush, BorderBrush = Rim(), BorderThickness = new Thickness(1.8) };
            var shine = new Border
            {
                Height = 9, Width = 74, CornerRadius = new CornerRadius(5), Margin = new Thickness(20, 6, 0, 0), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Background = new LinearGradientBrush(Color.FromArgb(170, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0)
            };
            var back = new Grid { FlowDirection = FlowDirection.LeftToRight };
            back.Children.Add(film); back.Children.Add(shine);
            var g = new Grid();
            g.Children.Add(back); g.Children.Add(body);

            WriteableBitmap bmp = null; int[] px = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Action draw = delegate
            {
                int pw = (int)(g.ActualWidth / 2), ph = (int)(g.ActualHeight / 2);     // half size: the film is soft anyway
                if (pw < 4 || ph < 4) return;
                if (bmp == null || bmp.PixelWidth != pw || bmp.PixelHeight != ph)
                {
                    bmp = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32, null);
                    px = new int[pw * ph];
                    brush.ImageSource = bmp;
                }
                Film.Panel(px, pw, ph, clock.Elapsed.TotalSeconds, 45);
                bmp.WritePixels(new Int32Rect(0, 0, pw, ph), px, pw * 4, 0);
            };
            g.SizeChanged += delegate { draw(); };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
            timer.Tick += delegate { draw(); };
            timer.Start();
            w.Closed += delegate { timer.Stop(); };
            return g;
        }

        static Button Make(object content, Color rest, Color hot, CornerRadius r, Action act)
        {
            var f = new FrameworkElementFactory(typeof(Border));
            f.SetValue(Border.CornerRadiusProperty, r);
            f.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            f.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            f.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            f.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            f.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            var b = new Button
            {
                Content = content, Cursor = Cursors.Hand, Background = new SolidColorBrush(rest), BorderThickness = new Thickness(0),
                FocusVisualStyle = null, Template = new ControlTemplate(typeof(Button)) { VisualTree = f }
            };
            Action look = delegate { b.Background = new SolidColorBrush(b.IsMouseOver || b.IsKeyboardFocused ? hot : rest); };
            b.MouseEnter += delegate { look(); };
            b.MouseLeave += delegate { look(); };
            b.GotKeyboardFocus += delegate { look(); };
            b.LostKeyboardFocus += delegate { look(); };
            b.Click += delegate { act(); };
            return b;
        }

        public static Button Row(UIElement content, Action act)
        {
            var b = Make(content, Color.FromArgb(1, 255, 255, 255), Color.FromArgb(64, 255, 255, 255), new CornerRadius(12), act);
            b.Padding = new Thickness(12, 6, 12, 7);
            return b;
        }

        public static Button Pill(string text, bool main, Action act)
        {
            var t = new TextBlock { Text = text, FontWeight = main ? FontWeights.Bold : FontWeights.Normal, Foreground = main ? new SolidColorBrush(Color.FromRgb(24, 28, 70)) : Brushes.White };
            var b = main ? Make(t, Color.FromArgb(225, 255, 255, 255), Color.FromArgb(255, 255, 255, 255), new CornerRadius(17), act)
                         : Make(t, Color.FromArgb(30, 255, 255, 255), Color.FromArgb(80, 255, 255, 255), new CornerRadius(17), act);
            b.Padding = new Thickness(main ? 24 : 16, 6, main ? 24 : 16, 7);
            b.BorderThickness = new Thickness(1);
            b.BorderBrush = new SolidColorBrush(Color.FromArgb(130, 255, 255, 255));
            return b;
        }
    }
}
