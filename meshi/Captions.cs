using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace lexi;

public class Caption
{
    public string Text = "Your caption";
    public double Start, Dur = 2;
    public int Size = 36;            // pixels at 720p, scaled for other sizes
    public string Color = "White";
    public int Pos = 2;              // 0 top, 1 middle, 2 bottom
    public string Font = "Arial";
    public bool Bold = true;
    public bool Auto;                // made by Automatic captions
    public Caption Copy() => (Caption)MemberwiseClone();
}

// Text captions: a row on the timeline (V2), shown in the preview and burned in on export.
public partial class MainWindow
{
    private List<Caption> Captions = new();
    private int _capIdx = -1, _capMode;                // 1 = start edge, 2 = end edge, 3 = move
    private double _capX0, _capS0, _capD0;
    private Caption? _capShown; private double _capShownH;

    private static readonly (string name, string reg, string bold)[] CapFontTable =
    {
        ("Arial", "arial.ttf", "arialbd.ttf"), ("Arial Black", "ariblk.ttf", "ariblk.ttf"), ("Impact", "impact.ttf", "impact.ttf"),
        ("Segoe UI", "segoeui.ttf", "segoeuib.ttf"), ("Sylfaen", "sylfaen.ttf", "sylfaen.ttf"), ("Georgia", "georgia.ttf", "georgiab.ttf"),
        ("Times New Roman", "times.ttf", "timesbd.ttf"), ("Verdana", "verdana.ttf", "verdanab.ttf"), ("Tahoma", "tahoma.ttf", "tahomabd.ttf"),
        ("Trebuchet MS", "trebuc.ttf", "trebucbd.ttf"), ("Comic Sans MS", "comic.ttf", "comicbd.ttf"), ("Courier New", "cour.ttf", "courbd.ttf"),
        ("Calibri", "calibri.ttf", "calibrib.ttf"), ("Consolas", "consola.ttf", "consolab.ttf")
    };
    private static string FontsDir => Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
    private static readonly string[] AvailFonts = CapFontTable.Where(f => File.Exists(Path.Combine(FontsDir, f.reg))).Select(f => f.name).ToArray();
    private bool _capDelArmed;

    private static string FontFile(string name, bool bold)
    {
        var f = CapFontTable.FirstOrDefault(x => x.name == name);
        foreach (var file in new[] { bold ? f.bold : f.reg, f.reg, "arial.ttf", "segoeui.ttf", "tahoma.ttf" })
            if (file != null && File.Exists(Path.Combine(FontsDir, file))) return Path.Combine(FontsDir, file);
        return Path.Combine(FontsDir, "arial.ttf");
    }

    private static readonly string[] CapColors_ = { "White", "Yellow", "Cyan", "Lime", "Orange", "Red" };

    // ----- timeline row -----
    private void DrawCaptions(Canvas cv)
    {
        double top = RulerH + V3H + 3;
        foreach (var c in Captions)
        {
            var b = new Border
            {
                Width = Math.Max(8, c.Dur * _zoom - 2), Height = V2H - 6, CornerRadius = new CornerRadius(5), IsHitTestVisible = false,
                BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = c.Text.Replace('\n', ' '), FontSize = 11, Margin = new Thickness(5, 3, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis }
            };
            b.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            b.SetResourceReference(Border.BorderBrushProperty, ReferenceEquals(c, _capSel) ? "TextBrush" : "BgBrush");
            if (ReferenceEquals(c, _capSel)) b.BorderThickness = new Thickness(2);
            ((TextBlock)b.Child).SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            if (ReferenceEquals(c, _capSel) && c.Dur * _zoom > 60)
            {
                var g = new Grid();
                g.Children.Add(b.Child);
                var x = new TextBlock { Text = "✕", FontSize = 11, Margin = new Thickness(0, 3, 6, 0), HorizontalAlignment = HorizontalAlignment.Right };
                x.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
                g.Children.Add(x);
                b.Child = g;
            }
            Canvas.SetLeft(b, c.Start * _zoom); Canvas.SetTop(b, top);
            cv.Children.Add(b);
        }
    }

    // returns the caption under the pointer and which part of it (1 start edge, 2 end edge, 3 body)
    private (int idx, int mode) CapHit(Point p)
    {
        double top = RulerH + V3H;
        if (p.Y < top || p.Y > top + V2H) return (-1, 0);
        for (int i = Captions.Count - 1; i >= 0; i--)
        {
            double l = Captions[i].Start * _zoom, r = (Captions[i].Start + Captions[i].Dur) * _zoom;
            if (p.X < l - 4 || p.X > r + 4) continue;
            if (Math.Abs(p.X - l) <= 6) return (i, 1);
            if (Math.Abs(p.X - r) <= 6) return (i, 2);
            return (i, 3);
        }
        return (-1, 0);
    }

    private bool CapDown(Point p, int clicks)
    {
        var (i, m) = CapHit(p);
        if (i < 0) return false;
        double right = (Captions[i].Start + Captions[i].Dur) * _zoom;
        if (ReferenceEquals(_capSel, Captions[i]) && Captions[i].Dur * _zoom > 60 && p.X >= right - 22 && p.X <= right - 8) { DeleteCaption(Captions[i]); return true; }
        if (!ReferenceEquals(_capSel, Captions[i])) { _capSel = Captions[i]; RefreshCapPanel(); BuildTimeline(); }
        if (clicks >= 2) { _capMode = 0; TimelineCanvas.ReleaseMouseCapture(); CapTextBox.Focus(); CapTextBox.SelectAll(); return true; }
        _capIdx = i; _capMode = m; _capX0 = p.X; _capS0 = Captions[i].Start; _capD0 = Captions[i].Dur;
        TimelineCanvas.CaptureMouse();
        return true;
    }

    private bool CapMove(Point p)
    {
        if (_scrubbing || _edgeKind != 0) return false;
        if (_capMode != 0)
        {
            var c = Captions[_capIdx];
            double dx = (p.X - _capX0) / _zoom;
            if (_capMode == 3) c.Start = Math.Max(0, _capS0 + dx);
            else if (_capMode == 1)
            {
                double s = Math.Max(0, Math.Min(_capS0 + dx, _capS0 + _capD0 - 0.3));
                c.Start = s; c.Dur = _capS0 + _capD0 - s;
            }
            else c.Dur = Math.Max(0.3, _capD0 + dx);
            _capLoading = true; CapStartBox.Text = c.Start.ToString("0.0", CultureInfo.InvariantCulture); CapDurBox.Text = c.Dur.ToString("0.0", CultureInfo.InvariantCulture); _capLoading = false;
            BuildTimeline(); UpdateCaption(CurrentSeqTime());
            return true;
        }
        var (i, m) = CapHit(p);
        if (i < 0) return false;
        TimelineCanvas.Cursor = m == 3 ? Cursors.SizeAll : Cursors.SizeWE;
        return true;
    }

    private bool CapUp()
    {
        if (_capMode == 0) return false;
        _capMode = 0; _capIdx = -1; TimelineCanvas.ReleaseMouseCapture();
        RefreshCapPanel();
        return true;
    }

    // ----- preview -----
    private void UpdateCaption(double seq)
    {
        Caption? hit = null;
        foreach (var c in Captions) if (seq >= c.Start && seq < c.Start + c.Dur) { hit = c; break; }
        if (hit == null) { if (_capShown != null || CapBox.Visibility != Visibility.Collapsed) { CapBox.Visibility = Visibility.Collapsed; _capShown = null; } return; }
        var par = CapBox.Parent as FrameworkElement;
        double h = par?.ActualHeight ?? 360, pw = par?.ActualWidth ?? 640;
        if (h < 1) h = 360; if (pw < 1) pw = 640;
        CapText.Text = hit.Text;
        CapText.FontSize = Math.Max(8, hit.Size * Math.Min(pw, h) / 720.0);
        try { CapText.FontFamily = new FontFamily(hit.Font); } catch { CapText.FontFamily = new FontFamily("Arial"); }
        CapText.FontWeight = hit.Bold ? FontWeights.Bold : FontWeights.Normal;
        try { CapText.Foreground = (Brush)new BrushConverter().ConvertFromString(hit.Color)!; } catch { CapText.Foreground = Brushes.White; }
        CapBox.VerticalAlignment = hit.Pos == 0 ? VerticalAlignment.Top : hit.Pos == 1 ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        CapBox.Margin = new Thickness(20, hit.Pos == 0 ? h * 0.06 : 0, 20, hit.Pos == 2 ? h * 0.06 : 0);
        CapBox.Visibility = Visibility.Visible;
        _capShown = hit; _capShownH = h;
    }

    // ----- the Captions panel -----
    private Caption? _capSel;
    private bool _capLoading;

    private static string CapTime(double s) => $"{(int)(s / 60)}:{(int)(s % 60):00}";
    private static string CapLabel(Caption c) => CapTime(c.Start) + "   " + c.Text.Replace('\n', ' ');

    private void AddCaption_Click(object s, RoutedEventArgs e)
    {
        var c = new Caption { Start = Math.Max(0, CurrentSeqTime()) };
        var like = _capSel ?? Captions.LastOrDefault();
        if (like != null) { c.Font = like.Font; c.Bold = like.Bold; c.Color = like.Color; c.Size = like.Size; c.Pos = like.Pos; }
        Captions.Add(c);
        _capDelArmed = true;
        SelectCaption(c, true);
        CommitUndo();
    }

    private void SelectCaption(Caption? c, bool focusText = false)
    {
        _capSel = c;
        RefreshCapPanel();
        BuildTimeline();
        UpdateCaption(CurrentSeqTime());
        if (focusText && c != null) { CapTextBox.Focus(); CapTextBox.SelectAll(); }
    }

    // rebuilds the list and fills the editor from the selected caption
    private void RefreshCapPanel()
    {
        if (CapList == null) return;
        _capLoading = true;
        if (_capSel != null && !Captions.Contains(_capSel)) _capSel = null;
        CapList.Items.Clear();
        foreach (var c in Captions.OrderBy(x => x.Start))
        {
            var it = new ListBoxItem { Tag = c, Content = new TextBlock { Text = CapLabel(c), TextTrimming = TextTrimming.CharacterEllipsis }, Padding = new Thickness(8, 5, 8, 5) };
            CapList.Items.Add(it);
            if (ReferenceEquals(c, _capSel)) it.IsSelected = true;
        }
        CapEmpty.Visibility = Captions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CapListBox.Visibility = Captions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        LoadCapFields();
        _capLoading = false;
    }

    private void LoadCapFields()
    {
        var c = _capSel;
        CapEditor.IsEnabled = c != null; CapEditor.Opacity = c != null ? 1 : 0.45;
        CapTextBox.Text = c?.Text ?? "";
        CapStartBox.Text = c == null ? "" : c.Start.ToString("0.0", CultureInfo.InvariantCulture);
        CapDurBox.Text = c == null ? "" : c.Dur.ToString("0.0", CultureInfo.InvariantCulture);
        CapSizeSlider.Value = c?.Size ?? 36; CapSizeLbl.Text = ((int)CapSizeSlider.Value).ToString();
        if (CapFontBox.ItemsSource == null) CapFontBox.ItemsSource = AvailFonts;
        CapFontBox.SelectedItem = c != null && AvailFonts.Contains(c.Font) ? c.Font : null;
        CapBoldCheck.IsChecked = c?.Bold ?? true;
        MarkCapButtons();
    }

    private void MarkCapButtons()
    {
        var c = _capSel;
        foreach (Button b in new[] { CapPos0, CapPos1, CapPos2 })
        {
            bool on = c != null && (string)b.Tag == c.Pos.ToString();
            if (on) { b.SetResourceReference(Button.BackgroundProperty, "AccentBrush"); b.SetResourceReference(Button.ForegroundProperty, "OnAccentBrush"); }
            else { b.ClearValue(Button.BackgroundProperty); b.ClearValue(Button.ForegroundProperty); }
        }
        if (CapColors.Children.Count == 0)
            foreach (var name in CapColors_)
            {
                var sw = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 9, 0), Cursor = Cursors.Hand,
                    Tag = name, BorderThickness = new Thickness(2), ToolTip = name
                };
                try { sw.Background = (Brush)new BrushConverter().ConvertFromString(name)!; } catch { sw.Background = Brushes.White; }
                sw.MouseLeftButtonDown += CapColor_Click;
                CapColors.Children.Add(sw);
            }
        foreach (Border sw in CapColors.Children)
        {
            bool on = c != null && string.Equals((string)sw.Tag, c.Color, StringComparison.OrdinalIgnoreCase);
            if (on) sw.SetResourceReference(Border.BorderBrushProperty, "TextBrush"); else sw.BorderBrush = Brushes.Transparent;
        }
    }

    private void CapAfterEdit(bool relist = false)
    {
        if (relist) RefreshCapPanel();
        _capShown = null;
        BuildTimeline(); UpdateCaption(CurrentSeqTime());
    }

    private void CapText_Changed(object s, TextChangedEventArgs e)
    {
        if (_capLoading || _capSel == null) return;
        _capSel.Text = CapTextBox.Text;
        foreach (ListBoxItem it in CapList.Items)
            if (ReferenceEquals(it.Tag, _capSel)) ((TextBlock)it.Content).Text = CapLabel(_capSel);
        CapAfterEdit();
    }

    private void CapTimes_Commit(object s, RoutedEventArgs e)
    {
        if (_capLoading || _capSel == null) return;
        if (double.TryParse(CapStartBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var st) && st >= 0) _capSel.Start = Math.Min(st, 36000);
        if (double.TryParse(CapDurBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0.3) _capSel.Dur = Math.Min(d, 600);
        _capLoading = true; CapStartBox.Text = _capSel.Start.ToString("0.0", CultureInfo.InvariantCulture); CapDurBox.Text = _capSel.Dur.ToString("0.0", CultureInfo.InvariantCulture); _capLoading = false;
        CapAfterEdit(true);
    }

    private void CapTimes_Key(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CapTimes_Commit(s, e); e.Handled = true; }
    }

    private void CapSize_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CapSizeLbl == null) return;
        CapSizeLbl.Text = ((int)CapSizeSlider.Value).ToString();
        if (_capLoading || _capSel == null) return;
        _capSel.Size = (int)CapSizeSlider.Value;
        CapAfterEdit();
    }

    private void CapFont_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_capLoading || _capSel == null || CapFontBox.SelectedItem is not string f) return;
        _capSel.Font = f; CapAfterEdit(); CommitUndo();
    }

    private void CapBold_Click(object s, RoutedEventArgs e)
    {
        if (_capSel == null) return;
        _capSel.Bold = CapBoldCheck.IsChecked == true; CapAfterEdit(); CommitUndo();
    }

    private void CapApplyAll_Click(object s, RoutedEventArgs e)
    {
        if (_capSel == null) return;
        foreach (var c in Captions) { c.Font = _capSel.Font; c.Bold = _capSel.Bold; c.Color = _capSel.Color; c.Size = _capSel.Size; c.Pos = _capSel.Pos; }
        CapAfterEdit(); CommitUndo();
        Status.Text = "Style applied to all captions.";
    }

    private void CapPos_Click(object s, RoutedEventArgs e)
    {
        if (_capSel == null) return;
        _capSel.Pos = int.Parse((string)((Button)s).Tag);
        MarkCapButtons(); CapAfterEdit();
    }

    private void CapColor_Click(object s, MouseButtonEventArgs e)
    {
        if (_capSel == null) return;
        _capSel.Color = (string)((Border)s).Tag;
        MarkCapButtons(); CapAfterEdit();
        CommitUndo();
    }

    private void CapDelete_Click(object s, RoutedEventArgs e) { if (_capSel != null) DeleteCaption(_capSel); }

    private void DeleteCaption(Caption c)
    {
        Captions.Remove(c); if (ReferenceEquals(_capSel, c)) _capSel = null;
        _capDelArmed = false;
        RefreshCapPanel(); CapAfterEdit();
        CommitUndo();
    }

    private void CapList_Selected(object s, SelectionChangedEventArgs e)
    {
        if (_capLoading) return;
        var c = (CapList.SelectedItem as ListBoxItem)?.Tag as Caption;
        if (c == null) return;
        _capSel = c; _capDelArmed = true;
        _capLoading = true; LoadCapFields(); _capLoading = false;
        BuildTimeline();
        SeekSeq(c.Start + 0.02);
    }

    // ----- export (burn in) -----
    private static string? BurnCaptions(List<Clip> clips, List<Caption> caps, string input, string tmp, string outPath)
    {
        bool hasTr = clips.Skip(1).Any(cl => cl.TransIn != "" && Trans.ContainsKey(cl.TransIn));
        int n = clips.Count;
        var st = new double[n]; var shift = new double[n];
        double acc = 0, sh = 0;
        for (int i = 0; i < n; i++)
        {
            st[i] = acc; acc += clips[i].Length;
            if (i > 0 && hasTr)
            {
                var c = clips[i];
                bool tr = c.TransIn != "" && Trans.ContainsKey(c.TransIn);
                double d = tr ? c.TransDur : 0.04;
                d = Math.Max(0.04, Math.Min(d, Math.Min(clips[i - 1].Length, c.Length) / 2.0));
                sh += d;
            }
            shift[i] = sh;
        }
        double Map(double t)
        {
            int k = 0;
            for (int i = 0; i < n; i++) if (t >= st[i]) k = i;
            return Math.Max(0, t - shift[k]);
        }
        string Esc(string p) => p.Replace('\\', '/').Replace(":", "\\:");
        var inv = CultureInfo.InvariantCulture;
        var chain = new List<string>();
        for (int k = 0; k < caps.Count; k++)
        {
            var c = caps[k];
            string font = FontFile(c.Font, c.Bold);
            var tf = Path.Combine(tmp, $"cap{k}.txt");
            File.WriteAllText(tf, c.Text.Replace("\r", ""), new UTF8Encoding(false));
            double s = Map(c.Start), e = Map(c.Start + c.Dur);
            string y = c.Pos == 0 ? "h*0.06" : c.Pos == 1 ? "(h-text_h)/2" : "h-text_h-h*0.06";
            double fs = Math.Max(8, c.Size * Math.Min(ExW, ExH) / 720.0);
            chain.Add($"drawtext=fontfile='{Esc(font)}':textfile='{Esc(tf)}':fontsize={fs.ToString("0.#", inv)}:fontcolor={c.Color}" +
                      $":box=1:boxcolor=black@0.55:boxborderw={(fs * 0.3).ToString("0", inv)}:x=(w-text_w)/2:y={y}" +
                      $":enable='between(t,{s.ToString("0.###", inv)},{e.ToString("0.###", inv)})'");
        }
        return Ffmpeg($"-y -i \"{input}\" -vf \"{string.Join(",", chain)}\" -c:v libx264 -preset veryfast -c:a copy \"{outPath}\"");
    }
}
