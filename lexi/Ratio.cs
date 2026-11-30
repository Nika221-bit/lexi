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

    // Fill mode: the video element is made as big as it needs to cover the frame, so it can be moved to show other parts
    // the size the preview frame has just been given (ActualWidth only catches up after the next layout pass)
    private double FrameW => double.IsNaN(PreviewFrame.Width) ? PreviewFrame.ActualWidth : PreviewFrame.Width;
    private double FrameH => double.IsNaN(PreviewFrame.Height) ? PreviewFrame.ActualHeight : PreviewFrame.Height;

    private void FitPlayer(VlcView m)
    {
        m.HorizontalAlignment = HorizontalAlignment.Center; m.VerticalAlignment = VerticalAlignment.Center;   // an oversized picture must stay centred, not stick to the left/top
        double vw = m.NaturalVideoWidth, vh = m.NaturalVideoHeight;
        double fw = FrameW, fh = FrameH;
        if (ExMode != 1 || vw <= 0 || vh <= 0 || fw <= 0 || fh <= 0)
        {
            m.Stretch = Stretch.Uniform; m.Width = double.NaN; m.Height = double.NaN;
            return;
        }
        double cover = Math.Max(fw / vw, fh / vh);
        m.Stretch = Stretch.Fill; m.Width = vw * cover; m.Height = vh * cover;
    }

    // how far (in preview pixels) the picture can be moved from the centre in Fill mode
    private (double mx, double my) PanLimit(VlcView? v = null)
    {
        v ??= Player;
        double vw = v.NaturalVideoWidth, vh = v.NaturalVideoHeight;
        double fw = FrameW, fh = FrameH;
        if (vw <= 0 || vh <= 0 || fw <= 0 || fh <= 0) return (1e6, 1e6);
        double cover = Math.Max(fw / vw, fh / vh);
        return (Math.Max(0, (vw * cover - fw) / 2), Math.Max(0, (vh * cover - fh) / 2));
    }

    // while dragging, the parts of the picture that are outside the format are shown faintly around the frame
    private void ShowGhost()
    {
        Ghost.Source = Player.Frame;
        Ghost.Width = Player.Width; Ghost.Height = Player.Height;
        Ghost.RenderTransform = Player.RenderTransform;
        Ghost.Visibility = Visibility.Visible;
    }

    private bool _panning; private Point _panP0; private double _panX0, _panY0;

    private void SyncFramingSliders()
    {
        if (_cur == null) return;
        _loading = true;
        PosXSlider.Value = _cur.PosX; PosYSlider.Value = _cur.PosY; ScaleSlider.Value = _cur.Scale * 100;
        _loading = false;
    }

    private void PreviewFrame_Down(object s, MouseButtonEventArgs e)
    {
        if (ExMode != 1 || _cur == null) return;
        _panning = true; _panP0 = e.GetPosition(PreviewFrame); _panX0 = _cur.PosX; _panY0 = _cur.PosY;
        PreviewFrame.CaptureMouse(); PreviewFrame.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void PreviewFrame_Move(object s, MouseEventArgs e)
    {
        if (!_panning || _cur == null) { if (ExMode == 1 && !_panning) PreviewFrame.Cursor = Cursors.Hand; else if (!_panning) PreviewFrame.Cursor = Cursors.Arrow; return; }
        var p = e.GetPosition(PreviewFrame);
        double fw = Math.Max(1, FrameW), fh = Math.Max(1, FrameH);
        var (mx, my) = PanLimit();
        double maxX = mx * 1280.0 / fw, maxY = my * 720.0 / fh;
        _cur.PosX = Math.Clamp(_panX0 + (p.X - _panP0.X) * 1280.0 / fw, -maxX, maxX);
        _cur.PosY = Math.Clamp(_panY0 + (p.Y - _panP0.Y) * 720.0 / fh, -maxY, maxY);
        SyncFramingSliders();
        ApplyPreview(_cur);
    }

    private void PreviewFrame_Up(object s, MouseButtonEventArgs e)
    {
        if (!_panning) return;
        _panning = false; PreviewFrame.ReleaseMouseCapture(); PreviewFrame.Cursor = Cursors.Hand;
        Ghost.Visibility = Visibility.Collapsed;
    }

    private void PreviewFrame_Wheel(object s, MouseWheelEventArgs e)
    {
        if (ExMode != 1 || _cur == null) return;
        _cur.Scale = Math.Clamp(_cur.Scale * (e.Delta > 0 ? 1.06 : 1 / 1.06), 1, 4);
        SyncFramingSliders();
        ApplyPreview(_cur);
        e.Handled = true;
    }

    private void FramingAll_Click(object s, RoutedEventArgs e)
    {
        if (_cur == null) { Status.Text = "Select a clip first."; return; }
        foreach (var c in Timeline) { c.PosX = _cur.PosX; c.PosY = _cur.PosY; c.Scale = _cur.Scale; }
        CommitUndo();
        Status.Text = "Same framing for all clips.";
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
            PreviewFrame.UpdateLayout();
        }
        FitPlayer(Player);
        if (_p2 != null) FitPlayer(_p2);
        if (_cur != null) ApplyPreview(_cur);
        _capShown = null;
        UpdateCaption(CurrentSeqTime());
    }
}
