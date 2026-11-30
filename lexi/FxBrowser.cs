using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace lexi;

// Effects / Transitions / Filters / Audio browser (category list + search + card grid)
public partial class MainWindow
{
    // ---------- transitions (ffmpeg xfade) ----------
    private static readonly Dictionary<string, (string name, string xfade)> Trans = new()
    {
        ["x_fade"] = ("Fade", "fade"), ["x_dissolve"] = ("Dissolve", "dissolve"),
        ["x_fadeblack"] = ("Dip to Black", "fadeblack"), ["x_fadewhite"] = ("Dip to White", "fadewhite"),
        ["x_fadegrays"] = ("Fade Grays", "fadegrays"),
        ["x_slideleft"] = ("Slide Left", "slideleft"), ["x_slideright"] = ("Slide Right", "slideright"),
        ["x_slideup"] = ("Slide Up", "slideup"), ["x_slidedown"] = ("Slide Down", "slidedown"),
        ["x_smoothleft"] = ("Smooth Left", "smoothleft"), ["x_smoothright"] = ("Smooth Right", "smoothright"),
        ["x_wipeleft"] = ("Wipe Left", "wipeleft"), ["x_wiperight"] = ("Wipe Right", "wiperight"),
        ["x_wipeup"] = ("Wipe Up", "wipeup"), ["x_wipedown"] = ("Wipe Down", "wipedown"),
        ["x_wipetl"] = ("Wipe Corner", "wipetl"),
        ["x_circleopen"] = ("Circle Open", "circleopen"), ["x_circleclose"] = ("Circle Close", "circleclose"),
        ["x_radial"] = ("Radial", "radial"), ["x_rectcrop"] = ("Rect Crop", "rectcrop"),
        ["x_vertopen"] = ("Vertical Open", "vertopen"), ["x_horzopen"] = ("Horizontal Open", "horzopen"),
        ["x_pixelize"] = ("Pixelize", "pixelize"), ["x_hlslice"] = ("Slice Across", "hlslice"),
        ["x_vuslice"] = ("Slice Up", "vuslice"), ["x_squeezeh"] = ("Squeeze H", "squeezeh"),
        ["x_squeezev"] = ("Squeeze V", "squeezev"), ["x_zoomin"] = ("Zoom In", "zoomin"),
        ["x_distance"] = ("Distance", "distance"),
    };

    private static readonly Dictionary<string, string> Misc = new()
    {
        ["t_in"] = "Fade In", ["t_out"] = "Fade Out", ["t_dip"] = "Fade In & Out",
        ["t_inw"] = "Fade In (white)", ["t_outw"] = "Fade Out (white)", ["t_dipw"] = "Fade In & Out (white)",
        ["a_mute"] = "Mute", ["a_loud"] = "Loud",
    };

    private static readonly Dictionary<string, string> ThumbKind = new()
    {
        ["v_bw"] = "bw", ["v_sepia"] = "sepia", ["v_invert"] = "invert", ["v_blur"] = "blur", ["v_boxblur"] = "blur",
        ["v_blurmax"] = "blurmax", ["v_sharp"] = "none", ["v_vig"] = "vig", ["v_flipv"] = "flipv", ["v_flip"] = "flip",
        ["v_noise"] = "noise", ["v_pix"] = "pix", ["v_rgb"] = "rgb", ["v_trail"] = "trail", ["v_sketch"] = "sketch",
        ["v_vintage"] = "vintage", ["v_cross"] = "cross", ["v_bulge"] = "bulge", ["v_pinch"] = "bulge",
        ["f_warm"] = "warm", ["f_cool"] = "cool", ["f_vivid"] = "vivid", ["f_muted"] = "muted", ["f_moody"] = "dark",
        ["f_bright"] = "bright", ["f_contrast"] = "contrast", ["f_faded"] = "faded", ["f_noir"] = "noir",
    };

    private static readonly Dictionary<string, List<(string cat, string[] ids)>> FxLib = new()
    {
        ["Effects"] = new()
        {
            ("Trending", new[] { "v_rgb", "v_blur", "v_noise", "v_pix", "v_vig", "v_trail" }),
            ("Basic", new[] { "v_bw", "v_sepia", "v_invert", "v_flip", "v_flipv", "v_sharp" }),
            ("Blur", new[] { "v_blur", "v_boxblur", "v_blurmax" }),
            ("Glitch", new[] { "v_rgb", "v_noise", "v_pix", "v_trail", "v_sketch" }),
            ("Retro", new[] { "v_sepia", "v_vintage", "v_vig", "v_noise", "v_cross" }),
            ("Distortion", new[] { "v_bulge", "v_pinch", "v_flip", "v_flipv" }),
        },
        ["Transitions"] = new()
        {
            ("Trending", new[] { "x_dissolve", "x_zoomin", "x_pixelize", "x_circleopen", "x_slideleft", "x_fadeblack" }),
            ("Basic", new[] { "x_fade", "x_dissolve", "x_fadeblack", "x_fadewhite", "x_fadegrays", "x_distance" }),
            ("Slide", new[] { "x_slideleft", "x_slideright", "x_slideup", "x_slidedown", "x_smoothleft", "x_smoothright" }),
            ("Wipe", new[] { "x_wipeleft", "x_wiperight", "x_wipeup", "x_wipedown", "x_wipetl" }),
            ("Shape", new[] { "x_circleopen", "x_circleclose", "x_radial", "x_rectcrop", "x_vertopen", "x_horzopen" }),
            ("Glitch", new[] { "x_pixelize", "x_hlslice", "x_vuslice", "x_squeezeh", "x_squeezev", "x_zoomin" }),
            ("Clip fades", new[] { "t_in", "t_out", "t_dip", "t_inw", "t_outw", "t_dipw" }),
        },
        ["Filters"] = new()
        {
            ("Trending", new[] { "f_vivid", "f_warm", "f_cool", "f_moody" }),
            ("Warm & Cool", new[] { "f_warm", "f_cool", "f_bright" }),
            ("Film", new[] { "v_vintage", "v_cross", "f_faded", "f_contrast" }),
            ("Mono", new[] { "f_noir", "v_bw", "f_muted" }),
        },
        ["Audio"] = new()
        {
            ("Basic", new[] { "a_mute", "a_loud" }),
            ("Voice", new[] { "a_tel", "a_chip" }),
            ("Space", new[] { "a_echo", "a_bass" }),
        },
    };

    private string _fxTab = "Effects", _fxCat = "Trending";

    private static string NameOf(string id) =>
        Trans.TryGetValue(id, out var t) ? t.name :
        Fx.TryGetValue(id, out var f) ? f.name :
        Misc.TryGetValue(id, out var m) ? m : id;

    // ---------- browser UI ----------
    private void BuildFxBrowser() { RefreshFxTabs(); RefreshFxCats(); RefreshFxGrid(); }

    private void RefreshFxTabs()
    {
        FxTabs.Children.Clear();
        foreach (var tab in FxLib.Keys)
        {
            var tb = new TextBlock { Text = tab, FontSize = 13 };
            tb.SetResourceReference(TextBlock.ForegroundProperty, tab == _fxTab ? "TextBrush" : "DimBrush");
            var b = new Border
            {
                Padding = new Thickness(10, 6, 10, 6), Cursor = Cursors.Hand, Background = Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, 2), Child = tb
            };
            if (tab == _fxTab) b.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else b.BorderBrush = Brushes.Transparent;
            var t = tab;
            b.MouseLeftButtonDown += (_, _) =>
            {
                _fxTab = t; _fxCat = FxLib[t][0].cat; FxSearch.Text = "";
                BuildFxBrowser();
                Status.Text = t == "Transitions"
                    ? "Drag a transition onto the cut between two clips on the timeline (a diamond marks each cut)."
                    : "Click an item to apply it to the selected clip, or drag it onto a clip.";
            };
            FxTabs.Children.Add(b);
        }
    }

    private void RefreshFxCats()
    {
        FxCats.Children.Clear();
        foreach (var (cat, _) in FxLib[_fxTab])
        {
            bool on = cat == _fxCat;
            var tb = new TextBlock { Text = cat, FontSize = 13 };
            tb.SetResourceReference(TextBlock.ForegroundProperty, on ? "AccentSoftBrush" : "TextSoftBrush");
            var row = new Border
            {
                Padding = new Thickness(10, 8, 6, 8), Cursor = Cursors.Hand, CornerRadius = new CornerRadius(7),
                Margin = new Thickness(0, 1, 0, 1), Child = tb, Background = Brushes.Transparent
            };
            if (on) row.SetResourceReference(Border.BackgroundProperty, "ControlBrush");
            var c = cat;
            row.MouseLeftButtonDown += (_, _) => { _fxCat = c; FxSearch.Text = ""; RefreshFxCats(); RefreshFxGrid(); };
            FxCats.Children.Add(row);
        }
    }

    private void FxSearch_Changed(object s, TextChangedEventArgs e)
    {
        FxSearchHint.Visibility = string.IsNullOrEmpty(FxSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (FxGrid != null) RefreshFxGrid();
    }

    private void RefreshFxGrid()
    {
        FxGrid.Children.Clear();
        var q = FxSearch.Text.Trim();
        IEnumerable<string> ids;
        if (q.Length == 0)
        {
            FxHeading.Text = _fxCat;
            ids = FxLib[_fxTab].First(x => x.cat == _fxCat).ids;
        }
        else
        {
            FxHeading.Text = "Results";
            ids = FxLib[_fxTab].SelectMany(x => x.ids).Distinct()
                    .Where(id => NameOf(id).Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        foreach (var id in ids) FxGrid.Children.Add(MakeCard(id));
    }

    private UIElement MakeCard(string id)
    {
        FrameworkElement thumb =
            Trans.TryGetValue(id, out var tr) ? TransThumb(tr.xfade) :
            id.StartsWith("t_") ? ClipFadeThumb(id) :
            id.StartsWith("a_") ? AudioThumb(id) :
            Scene(ThumbKind.TryGetValue(id, out var k) ? k : "none");

        var box = new Border
        {
            Width = 100, Height = 76, Child = thumb, Clip = new RectangleGeometry(new Rect(0, 0, 100, 76), 9, 9)
        };
        if (id.StartsWith("a_")) box.SetResourceReference(Border.BackgroundProperty, "ControlBrush");

        var name = new TextBlock
        {
            Text = NameOf(id), FontSize = 11, Width = 100, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 5, 0, 0)
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextSoftBrush");

        var card = new StackPanel { Margin = new Thickness(4, 4, 4, 8), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = NameOf(id) };
        card.Children.Add(box); card.Children.Add(name);
        card.MouseLeftButtonDown += (_, e) => { _fxDragStart = e.GetPosition(null); _fxDragId = id; };
        card.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _fxDragId == null) return;
            var d = e.GetPosition(null) - _fxDragStart;
            if (Math.Abs(d.X) < 8 && Math.Abs(d.Y) < 8) return;
            var drag = _fxDragId; _fxDragId = null;
            DragDrop.DoDragDrop(card, new DataObject("lexi.fx", drag), DragDropEffects.Copy);
        };
        card.MouseLeftButtonUp += (_, _) =>
        {
            if (_fxDragId == null) return;
            var i = _fxDragId; _fxDragId = null; ApplyEffect(i);
        };
        return card;
    }

    // ---------- thumbnails ----------
    private static Color Tint(Color c, string kind)
    {
        double r = c.R, g = c.G, b = c.B, l = 0.3 * r + 0.59 * g + 0.11 * b;
        double sr = 0.393 * r + 0.769 * g + 0.189 * b, sg = 0.349 * r + 0.686 * g + 0.168 * b, sb = 0.272 * r + 0.534 * g + 0.131 * b;
        switch (kind)
        {
            case "bw": r = g = b = l; break;
            case "noir": r = g = b = (l - 128) * 1.4 + 128; break;
            case "sepia": r = sr; g = sg; b = sb; break;
            case "vintage": r = (r + sr) / 2 + 8; g = (g + sg) / 2; b = (b + sb) / 2 - 8; break;
            case "faded": r = (r + sr) / 2 + 25; g = (g + sg) / 2 + 25; b = (b + sb) / 2 + 25; break;
            case "invert": r = 255 - r; g = 255 - g; b = 255 - b; break;
            case "warm": r += 28; b -= 28; break;
            case "cool": r -= 25; b += 30; break;
            case "vivid": r = l + (r - l) * 1.6; g = l + (g - l) * 1.6; b = l + (b - l) * 1.6; break;
            case "muted": r = l + (r - l) * 0.45; g = l + (g - l) * 0.45; b = l + (b - l) * 0.45; break;
            case "dark": r *= 0.7; g *= 0.7; b *= 0.7; break;
            case "bright": r += 32; g += 32; b += 32; break;
            case "contrast": r = (r - 128) * 1.35 + 128; g = (g - 128) * 1.35 + 128; b = (b - 128) * 1.35 + 128; break;
            case "cross": r -= 10; g += 12; b += 25; break;
        }
        byte K(double v) => (byte)Math.Max(0, Math.Min(255, v));
        return Color.FromRgb(K(r), K(g), K(b));
    }

    private static FrameworkElement Scene(string kind, double w = 100, double h = 76)
    {
        string tk = kind is "blur" or "blurmax" or "flip" or "flipv" or "vig" or "noise" or "pix" or "rgb" or "trail"
            or "sketch" or "bulge" or "none" ? "none" : kind;
        bool sketch = kind == "sketch";
        Brush Fill(string hex) => sketch ? Brushes.White
            : new SolidColorBrush(Tint((Color)ColorConverter.ConvertFromString(hex), tk));
        Brush Ink() => sketch ? new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)) : Brushes.Transparent;

        var cv = new Canvas { Width = w, Height = h, ClipToBounds = true };
        cv.Children.Add(new Rectangle { Width = w, Height = h, Fill = Fill("#86A9C8") });
        var sun = new Ellipse { Width = 18, Height = 18, Fill = Fill("#EBC96E"), Stroke = Ink(), StrokeThickness = 1 };
        Canvas.SetLeft(sun, w * 0.66); Canvas.SetTop(sun, h * 0.1); cv.Children.Add(sun);

        Polygon Poly(string hex, params double[] p)
        {
            var pg = new Polygon { Fill = Fill(hex), Stroke = Ink(), StrokeThickness = 1 };
            for (int i = 0; i < p.Length; i += 2) pg.Points.Add(new Point(p[i] * w, p[i + 1] * h));
            return pg;
        }
        cv.Children.Add(Poly("#8D97A6", 0, .75, .35, .3, .62, .7, .8, .45, 1, .78, 1, 1, 0, 1));
        cv.Children.Add(Poly("#F2F2F2", .35, .3, .29, .43, .41, .43));
        cv.Children.Add(Poly("#5F8250", 0, .86, .4, .66, 1, .9, 1, 1, 0, 1));

        FrameworkElement result = cv;
        switch (kind)
        {
            case "blur": cv.Effect = new BlurEffect { Radius = 3 }; break;
            case "blurmax": cv.Effect = new BlurEffect { Radius = 7 }; break;
            case "flip": cv.RenderTransformOrigin = new Point(.5, .5); cv.RenderTransform = new ScaleTransform(-1, 1); break;
            case "flipv": cv.RenderTransformOrigin = new Point(.5, .5); cv.RenderTransform = new ScaleTransform(1, -1); break;
            case "vig":
                foreach (var (x, y, rw, rh) in new[] { (0.0, 0.0, 14.0, h), (w - 14, 0.0, 14.0, h), (0.0, 0.0, w, 12.0), (0.0, h - 12, w, 12.0) })
                {
                    var r = new Rectangle { Width = rw, Height = rh, Fill = Brushes.Black, Opacity = 0.5 };
                    Canvas.SetLeft(r, x); Canvas.SetTop(r, y); cv.Children.Add(r);
                }
                break;
            case "noise":
                var rnd = new Random(7);
                for (int i = 0; i < 38; i++)
                {
                    var r = new Rectangle { Width = 2, Height = 2, Fill = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)) };
                    Canvas.SetLeft(r, rnd.Next((int)w)); Canvas.SetTop(r, rnd.Next((int)h)); cv.Children.Add(r);
                }
                break;
            case "rgb":
                foreach (var (col, dx) in new[] { (Colors.Red, -3.0), (Colors.DeepSkyBlue, 3.0) })
                {
                    var o = Poly("#000000", 0, .75, .35, .3, .62, .7, .8, .45, 1, .78);
                    o.Fill = null; o.Stroke = new SolidColorBrush(col); o.StrokeThickness = 2; o.Opacity = 0.85;
                    o.RenderTransform = new TranslateTransform(dx, 0); cv.Children.Add(o);
                }
                break;
            case "trail":
                for (int i = 1; i <= 3; i++)
                {
                    var g = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(Color.FromRgb(0xEB, 0xC9, 0x6E)), Opacity = 0.6 - i * 0.14 };
                    Canvas.SetLeft(g, w * 0.66 - i * 15); Canvas.SetTop(g, h * 0.1); cv.Children.Add(g);
                }
                break;
            case "bulge":
                var lens = new Ellipse { Width = 54, Height = 54, Stroke = Brushes.White, StrokeThickness = 2, Opacity = 0.6 };
                Canvas.SetLeft(lens, w / 2 - 27); Canvas.SetTop(lens, h / 2 - 27); cv.Children.Add(lens);
                break;
            case "pix":
                cv.Measure(new Size(w, h)); cv.Arrange(new Rect(0, 0, w, h));
                var rtb = new RenderTargetBitmap(14, 11, 96, 96, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.PushTransform(new ScaleTransform(14 / w, 11 / h));
                    dc.DrawRectangle(new VisualBrush(cv), null, new Rect(0, 0, w, h));
                }
                rtb.Render(dv);
                var img = new Image { Source = rtb, Width = w, Height = h, Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                result = img;
                break;
        }
        return result;
    }

    private static FrameworkElement ClipFadeThumb(string id)
    {
        bool white = id.EndsWith("w");
        bool fin = id.StartsWith("t_in") || id.StartsWith("t_dip");
        bool fout = id.StartsWith("t_out") || id.StartsWith("t_dip");
        var g = new Grid { Width = 100, Height = 76 };
        g.Children.Add(Scene("none"));
        var strips = new Canvas { Width = 100, Height = 76 };
        double[] a = { 0.85, 0.55, 0.28, 0.0 };
        for (int i = 0; i < 4; i++)
        {
            double o = 0;
            if (fin) o = Math.Max(o, a[i]);
            if (fout) o = Math.Max(o, a[3 - i]);
            var r = new Rectangle { Width = 25, Height = 76, Opacity = o, Fill = white ? Brushes.White : Brushes.Black };
            Canvas.SetLeft(r, i * 25); strips.Children.Add(r);
        }
        g.Children.Add(strips);
        return g;
    }

    private static FrameworkElement AudioThumb(string id)
    {
        double[] hs = id switch
        {
            "a_mute" => new[] { 2.0, 2, 2, 2, 2, 2, 2, 2, 2, 2 },
            "a_loud" => new[] { 30.0, 46, 56, 40, 60, 48, 34, 52, 44, 30 },
            "a_bass" => new[] { 56.0, 60, 50, 38, 24, 16, 12, 10, 8, 6 },
            "a_echo" => new[] { 50.0, 36, 28, 22, 40, 28, 20, 14, 28, 18 },
            "a_tel" => new[] { 6.0, 10, 28, 40, 44, 40, 28, 12, 8, 6 },
            _ => new[] { 14.0, 34, 18, 44, 22, 52, 26, 46, 20, 34 },
        };
        var cv = new Canvas { Width = 100, Height = 76 };
        for (int i = 0; i < hs.Length; i++)
        {
            var r = new Rectangle { Width = 5, Height = hs[i], RadiusX = 2, RadiusY = 2 };
            r.SetResourceReference(Shape.FillProperty, "AccentBrush");
            if (id == "a_echo") r.Opacity = 1.0 - i * 0.07;
            Canvas.SetLeft(r, 11 + i * 8.6); Canvas.SetTop(r, 38 - hs[i] / 2); cv.Children.Add(r);
        }
        return cv;
    }

    private static FrameworkElement TransThumb(string x)
    {
        var A = new SolidColorBrush(Color.FromRgb(0xA8, 0x68, 0x42));
        var B = new SolidColorBrush(Color.FromRgb(0x6B, 0x82, 0x5E));
        const double W = 100, H = 76;
        var cv = new Canvas { Width = W, Height = H, ClipToBounds = true };
        Rectangle R(double l, double t, double w, double h, Brush f, double op = 1)
        {
            var r = new Rectangle { Width = w, Height = h, Fill = f, Opacity = op };
            Canvas.SetLeft(r, l); Canvas.SetTop(r, t); cv.Children.Add(r); return r;
        }
        Ellipse E(double w, double h, Brush f)
        {
            var e = new Ellipse { Width = w, Height = h, Fill = f };
            Canvas.SetLeft(e, (W - w) / 2); Canvas.SetTop(e, (H - h) / 2); cv.Children.Add(e); return e;
        }

        if (x == "fadeblack") { R(0, 0, W, H, A); R(W / 2, 0, W / 2, H, Brushes.Black); }
        else if (x == "fadewhite") { R(0, 0, W, H, A); R(W / 2, 0, W / 2, H, Brushes.White); }
        else if (x == "fadegrays") { R(0, 0, W, H, A); R(W / 2, 0, W / 2, H, Brushes.Gray); }
        else if (x == "circleopen") { R(0, 0, W, H, A); E(58, 58, B); }
        else if (x == "circleclose") { R(0, 0, W, H, B); E(58, 58, A); }
        else if (x == "radial")
        {
            R(0, 0, W, H, A);
            cv.Children.Add(new Polygon { Fill = B, Points = new PointCollection { new Point(50, 38), new Point(50, 0), new Point(100, 0), new Point(100, 76), new Point(50, 76) } });
        }
        else if (x == "vertopen" || x == "squeezeh") { R(0, 0, W, H, A); R(30, 0, 40, H, B); }
        else if (x == "horzopen" || x == "squeezev") { R(0, 0, W, H, A); R(0, 22, W, 32, B); }
        else if (x == "rectcrop") { R(0, 0, W, H, A); R(18, 14, 64, 48, B); }
        else if (x == "zoomin") { R(0, 0, W, H, A); R(34, 26, 32, 24, B); }
        else if (x == "pixelize")
        {
            for (int i = 0; i < 4; i++) for (int j = 0; j < 3; j++) R(i * 25, j * 25.34, 25, 25.34, (i + j) % 2 == 0 ? A : B);
        }
        else if (x == "hlslice") { for (int i = 0; i < 4; i++) R(0, i * 19, W, 19, i % 2 == 0 ? A : B); }
        else if (x == "vuslice") { for (int i = 0; i < 5; i++) R(i * 20, 0, 20, H, i % 2 == 0 ? A : B); }
        else if (x == "wipetl") { R(0, 0, W, H, A); R(0, 0, 52, 40, B); }
        else if (x.EndsWith("left")) { R(0, 0, W, H, A); R(W / 2, 0, W / 2, H, B); }
        else if (x.EndsWith("right")) { R(0, 0, W, H, A); R(0, 0, W / 2, H, B); }
        else if (x.EndsWith("up")) { R(0, 0, W, H, A); R(0, H / 2, W, H / 2, B); }
        else if (x.EndsWith("down")) { R(0, 0, W, H, A); R(0, 0, W, H / 2, B); }
        else { R(0, 0, W, H, A); R(0, 0, W, H, B, 0.5); }
        return cv;
    }

    // ---------- applying a transition ----------
    private void ApplyTransition(Clip c, string id)
    {
        int idx = Timeline.IndexOf(c);
        if (idx <= 0)
        {
            Status.Text = "A transition blends a clip with the one before it. Select a clip that comes after another one.";
            return;
        }
        c.TransIn = id;
        if (ReferenceEquals(c, _cur)) LoadControls(c);
        BuildTimeline();
        Status.Text = Trans[id].name + " added between " + Timeline[idx - 1].Name + " and " + c.Name + ". Press play to see it.";
    }

    // ---------- export with transitions ----------
    // A transition never touches the sound or the length: the sound is simply the clips one after another, and the
    // picture blends the end of the outgoing clip (which carries on a little past its cut point) into the start of the next one.

    // Length of the transition at the start of clips[i] (0 = a plain cut).
    private static double TransLen(List<Clip> clips, int i)
    {
        if (i <= 0 || i >= clips.Count) return 0;
        var c = clips[i];
        if (c.TransIn == "" || !Trans.ContainsKey(c.TransIn)) return 0;
        return Math.Max(0.04, Math.Min(c.TransDur, Math.Min(clips[i - 1].Length, c.Length) / 2.0));
    }

    private static string BuildXfadeArgs(List<Clip> clips, string tmp, string outPath)
    {
        string F(double d) => d.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        int n = clips.Count;
        var sb = new StringBuilder("-y ");
        for (int i = 0; i < n; i++) sb.Append($"-i \"{System.IO.Path.Combine(tmp, $"p{i}.mp4")}\" ");

        var fc = new StringBuilder();
        // picture: every clip file is as long as the clip plus the transition into the next one
        string v = "[0:v]";
        double acc = clips[0].Length + TransLen(clips, 1);
        for (int i = 1; i < n; i++)
        {
            double d = TransLen(clips, i);
            double len = clips[i].Length + TransLen(clips, i + 1);
            if (d > 0)
            {
                fc.Append($"{v}[{i}:v]xfade=transition={Trans[clips[i].TransIn].xfade}:duration={F(d)}:offset={F(acc - d)}[v{i}];");
                acc = acc - d + len;
            }
            else
            {
                fc.Append($"{v}[{i}:v]concat=n=2:v=1:a=0[v{i}];");
                acc += len;
            }
            v = $"[v{i}]";
        }
        // sound: each clip's own sound, cut to the clip's length, one after another
        for (int i = 0; i < n; i++) fc.Append($"[{i}:a]atrim=duration={F(clips[i].Length)},asetpts=PTS-STARTPTS[a{i}];");
        for (int i = 0; i < n; i++) fc.Append($"[a{i}]");
        fc.Append($"concat=n={n}:v=0:a=1[aout]");
        sb.Append($"-filter_complex \"{fc}\" -map \"{v}\" -map \"[aout]\" -c:v libx264 -preset veryfast -c:a aac -ar 44100 -ac 2 \"{outPath}\"");
        return sb.ToString();
    }
}
