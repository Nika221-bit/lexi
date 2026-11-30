using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace lexi;

// Video formats (shape of the picture): decides the export size and the shape of the preview frame.
public partial class MainWindow
{
    private static int ExQ = 720;                 // length of the short side: 720 or 1080
    private static string ExRatio = "16:9";
    private static int ExMode;                    // 0 fit (black bars), 1 fill (crop), 2 blurred background
    private static bool ExFill => ExMode == 1;
    private static readonly string[] Ratios = { "16:9", "9:16", "1:1", "4:5", "4:3", "21:9" };
    private static readonly (string ratio, string name)[] FormatNames =
    {
        ("16:9", "Wide"), ("9:16", "Tall"), ("1:1", "Square"), ("4:5", "Portrait"), ("4:3", "Classic"), ("21:9", "Cinema")
    };

    private static (int w, int h) DimsFor(int q, string ratio)
    {
        var p = ratio.Split(':');
        int rw = int.Parse(p[0]), rh = int.Parse(p[1]);
        return rw >= rh ? ((int)Math.Round(q * (double)rw / rh / 2) * 2, q) : (q, (int)Math.Round(q * (double)rh / rw / 2) * 2);
    }

    private static void SetExport(int q, string ratio)
    {
        if (q != 720 && q != 1080) q = 720;
        if (Array.IndexOf(Ratios, ratio) < 0) ratio = "16:9";
        ExQ = q; ExRatio = ratio;
        (ExW, ExH) = DimsFor(q, ratio);
    }

    private void Mode_Click(object s, RoutedEventArgs e)
    {
        if (s is not Button b || !int.TryParse(b.Tag as string, out int m)) return;
        ExMode = m;
        UpdateSizeButtons(); SaveSettings(); ApplyPreviewFrame();
        Status.Text = m == 1 ? "Fill: the picture is cropped to the format. Use Position X in the Inspector to move the crop."
                    : m == 2 ? "Blur: the whole picture stays visible over a blurred copy. It shows in the exported video, not in the preview."
                    : "Fit: the whole picture, with black bars where the shape differs.";
    }

    // clicking a format card
    private void Format_Click(object s, MouseButtonEventArgs e)
    {
        if (s is not FrameworkElement el || el.Tag is not string r) return;
        SetExport(ExQ, r);
        if (r == "16:9") ExMode = 0; else if (ExMode == 0) ExMode = 1;   // other shapes: fill by default
        UpdateSizeButtons(); SaveSettings(); ApplyPreviewFrame();
        var name = Array.Find(FormatNames, f => f.ratio == r).name;
        Status.Text = $"{name} format {r} ({ExW}×{ExH}).";
    }

    private void TabCaptions_Click(object s, MouseButtonEventArgs e)
    {
        CapView.Visibility = Visibility.Visible; FmtView.Visibility = Visibility.Collapsed;
        TabCap.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        TabFmt.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
    }

    private void TabFormats_Click(object s, MouseButtonEventArgs e)
    {
        CapView.Visibility = Visibility.Collapsed; FmtView.Visibility = Visibility.Visible;
        TabFmt.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        TabCap.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        BuildFormatCards();
    }

    private void BuildFormatCards()
    {
        if (FmtCards == null) return;
        FmtCards.Children.Clear();
        foreach (var (r, name) in FormatNames)
        {
            var p = r.Split(':');
            double rw = int.Parse(p[0]), rh = int.Parse(p[1]);
            double bw = rw >= rh ? 54 : 54 * rw / rh, bh = rw >= rh ? 54 * rh / rw : 54;
            bool on = r == ExRatio;
            var (w, h) = DimsFor(ExQ, r);

            var shape = new Border { Width = bw, Height = bh, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            shape.SetResourceReference(Border.BackgroundProperty, on ? "OnAccentBrush" : "DimBrush");
            var holder = new Grid { Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Center };
            holder.Children.Add(shape);

            var title = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            var info = new TextBlock { Text = $"{r}  ·  {w}×{h}", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.8 };
            var fg = on ? "OnAccentBrush" : "TextBrush";
            title.SetResourceReference(TextBlock.ForegroundProperty, fg);
            info.SetResourceReference(TextBlock.ForegroundProperty, fg);

            var sp = new StackPanel(); sp.Children.Add(holder); sp.Children.Add(title); sp.Children.Add(info);
            var card = new Border { Width = 142, Padding = new Thickness(6, 10, 6, 10), Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand, Tag = r, Child = sp, ToolTip = $"{name} · {r}" };
            card.SetResourceReference(Border.BackgroundProperty, on ? "AccentBrush" : "ControlBrush");
            card.MouseLeftButtonDown += Format_Click;
            FmtCards.Children.Add(card);
        }
    }

    // shapes the preview like the chosen format
    private void ApplyPreviewFrame()
    {
        if (PreviewHost == null || PreviewFrame == null) return;
        double aw = PreviewHost.ActualWidth, ah = PreviewHost.ActualHeight;
        if (aw > 0 && ah > 0)
        {
            double r = (double)ExW / ExH, w = aw, h = w / r;
            if (h > ah) { h = ah; w = h * r; }
            PreviewFrame.Width = Math.Max(1, w); PreviewFrame.Height = Math.Max(1, h);
        }
        var st = ExFill ? Stretch.UniformToFill : Stretch.Uniform;
        Player.Stretch = st;
        if (_p2 != null) _p2.Stretch = st;
        _capShown = null;
        UpdateCaption(CurrentSeqTime());
    }
}
