using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace lexi;

public partial class MainWindow : Window
{
    // timeline geometry (matches Premiere-style tracks)
    private const double RulerH = 24, V3H = 34, V2H = 34, V1H = 44, A1H = 60, A2H = 34;
    private const double FPS = 30;
    private static int ExW = 1280, ExH = 720;
    private string _themeName = "Clay";

    private readonly ObservableCollection<Clip> Bin = new();
    private readonly List<Clip> Timeline = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(20) };
    private readonly Line _playLine = new() { Stroke = new SolidColorBrush(Color.FromRgb(0xE2, 0x67, 0x4A)), StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Polygon _playHead = new() { Fill = new SolidColorBrush(Color.FromRgb(0xE2, 0x67, 0x4A)), IsHitTestVisible = false,
        Points = new PointCollection { new Point(0, 0), new Point(12, 0), new Point(6, 12) } };

    private Clip? _cur;
    private bool _playing, _dragging, _loading, _ready, _scrubbing;
    private TimeSpan? _pendingSeek;
    private double _zoom = 30; // pixels per second

    public MainWindow()
    {
        InitializeComponent();
        InitPanels();
        _junctionHi.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        var savedLayout = LoadLayout();
        BinList.ItemsSource = Bin;
        _playLine.SetResourceReference(Shape.StrokeProperty, "PlayheadBrush");
        _playHead.SetResourceReference(Shape.FillProperty, "PlayheadBrush");
        BuildFxBrowser();
        ApplyTheme(LoadSettings());
        UpdateSizeButtons();
        ApplyLayout(savedLayout);
        InitUndo();
        InitTransPreview();
        PreviewHost.SizeChanged += (_, _) => ApplyPreviewFrame();
        ApplyPreviewFrame();
        _ready = true;
        _timer.Tick += Tick;
        _timer.Start();
        Loaded += (_, _) => { DrawLabels(); BuildTimeline(); };
        TimelineScroll.ScrollChanged += (_, e) => { if (_ready && (e.HorizontalChange != 0 || e.ViewportWidthChange != 0)) DrawRuler(TimelineCanvas); };
    }

    private static string TC(double sec)
    {
        if (sec < 0) sec = 0;
        var t = TimeSpan.FromSeconds(sec);
        int f = (int)((sec - Math.Floor(sec)) * FPS);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}:{f:00}";
    }

    private double[] Starts()
    {
        var s = new double[Timeline.Count];
        double acc = 0;
        for (int i = 0; i < Timeline.Count; i++) { s[i] = acc; acc += Timeline[i].Length; }
        return s;
    }

    private double Total => Timeline.Sum(c => c.Length);

    // ---------- media / project ----------
    private void AddMedia_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "Video|*.mp4;*.mov;*.avi;*.mkv;*.wmv;*.webm|All files|*.*" };
        if (dlg.ShowDialog() == true) foreach (var f in dlg.FileNames) AddToBin(f);
    }

    private void Window_Drop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) foreach (var f in files) AddToBin(f);
    }

    private void AddToBin(string path)
    {
        var c = new Clip { FilePath = path };
        Bin.Add(c);
        var mp = new MediaPlayer();
        mp.MediaOpened += (_, _) => Dispatcher.Invoke(() =>
        {
            c.Duration = mp.NaturalDuration.HasTimeSpan ? mp.NaturalDuration.TimeSpan : TimeSpan.FromSeconds(10);
            c.Out = c.Duration;
            mp.Close();
            Status.Text = $"Imported {c.Name} ({TC(c.Duration.TotalSeconds)}). Double-click it to add it to the timeline.";
        });
        mp.MediaFailed += (_, _) => Dispatcher.Invoke(() => { Status.Text = "Can't open " + c.Name; Bin.Remove(c); });
        mp.Open(new Uri(path));
    }

    private void BinList_DoubleClick(object s, MouseButtonEventArgs e) => AddToTimeline_Click(s, e);

    private void AddToTimeline_Click(object s, RoutedEventArgs e)
    {
        if (BinList.SelectedItem is not Clip b) { Status.Text = "Select a clip in Project first."; return; }
        if (b.Duration == TimeSpan.Zero) { Status.Text = "Still reading that file, try again."; return; }
        var c = b.Copy();
        Timeline.Add(c);
        SelectClip(c);
        BuildTimeline();
    }

    private void RemoveBin_Click(object s, RoutedEventArgs e)
    {
        if (BinList.SelectedItem is Clip b) Bin.Remove(b);
    }

    // ---------- timeline drawing ----------
    private void DrawLabels()
    {
        LabelCanvas.Children.Clear();
        double y = RulerH;
        foreach (var (name, h) in new[] { ("V3", V3H), ("V2", V2H), ("V1", V1H), ("A1", A1H), ("A2", A2H) })
        {
            var tb = new TextBlock { Text = name, FontSize = 11 };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            Canvas.SetLeft(tb, 10); Canvas.SetTop(tb, y + h / 2 - 8);
            LabelCanvas.Children.Add(tb);
            y += h;
        }
    }

    private void BuildTimeline()
    {
        if (!_ready) return;
        var cv = TimelineCanvas;
        cv.Children.Clear();
        double total = Total;
        double w = Math.Max(total * _zoom + 300, Math.Max(TimelineScroll.ViewportWidth, 600));
        double totalH = RulerH + V3H + V2H + V1H + A1H + A2H;
        cv.Width = w; cv.Height = totalH;
        Seek.Maximum = Math.Max(total, 0.01);
        TotalText.Text = TC(total);

        // track backgrounds
        double y = RulerH; bool alt = false;
        foreach (var h in new[] { V3H, V2H, V1H, A1H, A2H })
        {
            var r = new Rectangle { Width = w, Height = h, Fill = (Brush)FindResource(alt ? "TrackABrush" : "TrackBBrush"), IsHitTestVisible = false };
            Canvas.SetTop(r, y); cv.Children.Add(r);
            y += h; alt = !alt;
        }

        // ruler (only the visible part is drawn, so hour-long timelines stay fast)
        _ruler.Clear();
        DrawRuler(cv);

        // clips on V1 + their audio on A1
        var st = Starts();
        double v1Top = RulerH + V3H + V2H, a1Top = v1Top + V1H;
        for (int i = 0; i < Timeline.Count; i++)
        {
            var c = Timeline[i];
            double x = st[i] * _zoom, cw = Math.Max(4, c.Length * _zoom - 2);
            bool sel = ReferenceEquals(c, _cur);
            AddClipRect(cv, x, v1Top + 2, cw, V1H - 4, (Brush)FindResource("ClipVideoBrush"), $"{c.Name}  [V]{(c.Effects.Count > 0 ? "  fx" : "")}", sel);
            if (i > 0)
            {
                // transition slot: sits on the cut, on top of the end of the previous clip and the start of this one
                bool has = c.TransIn != "" && Trans.ContainsKey(c.TransIn);
                double tw = SlotWidth(c);
                var slot = new Border { Width = tw, Height = V1H - 8, CornerRadius = new CornerRadius(7), IsHitTestVisible = false };
                var lbl = new TextBlock
                {
                    Text = has ? Trans[c.TransIn].name : "+", FontSize = 11, Margin = new Thickness(3, 0, 3, 0),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (has)
                {
                    slot.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
                }
                else
                {
                    slot.Background = Brushes.Transparent; slot.BorderThickness = new Thickness(2);
                    slot.SetResourceReference(Border.BorderBrushProperty, "DimBrush");
                    lbl.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
                }
                slot.Child = lbl;
                Canvas.SetLeft(slot, x - tw / 2); Canvas.SetTop(slot, v1Top + 4);
                cv.Children.Add(slot);
            }
            AddClipRect(cv, x, a1Top + 2, cw, A1H - 4, (Brush)FindResource("ClipAudioBrush"), c.Mute ? "muted" : "audio", sel);
        }

        DrawCaptions(cv);
        cv.Children.Add(_junctionHi);
        cv.Children.Add(_playLine);
        cv.Children.Add(_playHead);
        _playLine.Y1 = 0; _playLine.Y2 = totalH;
        UpdatePlayhead(CurrentSeqTime());
    }

    private readonly List<UIElement> _ruler = new();

    private void DrawRuler(Canvas cv)
    {
        if (cv.Children.Count < 5) return;                  // timeline not built yet
        foreach (var el in _ruler) cv.Children.Remove(el);
        _ruler.Clear();
        double[] steps = { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800 };
        double step = steps.FirstOrDefault(x => x * _zoom >= 64);
        if (step == 0) step = steps[^1];
        double vx = TimelineScroll.HorizontalOffset, vw = Math.Max(TimelineScroll.ViewportWidth, 900);
        double t0 = Math.Max(0, Math.Floor((vx - 150) / _zoom / step) * step), t1 = (vx + vw + 150) / _zoom;
        void Add(UIElement el) { cv.Children.Insert(Math.Min(5 + _ruler.Count, cv.Children.Count), el); _ruler.Add(el); }
        for (double t = t0; t <= t1; t += step)
        {
            Add(new Line { X1 = t * _zoom, X2 = t * _zoom, Y1 = RulerH - 8, Y2 = RulerH, Stroke = (Brush)FindResource("DimBrush"), IsHitTestVisible = false });
            var tb = new TextBlock { Text = TC(t), FontSize = 10, Foreground = (Brush)FindResource("DimBrush"), IsHitTestVisible = false };
            Canvas.SetLeft(tb, t * _zoom + 3); Canvas.SetTop(tb, 2);
            Add(tb);
        }
    }

    private void AddClipRect(Canvas cv, double x, double y, double w, double h, Brush fill, string label, bool selected)
    {
        var r = new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(5), IsHitTestVisible = false,
            Background = fill,
            BorderBrush = selected ? (Brush)FindResource("TextBrush") : (Brush)FindResource("BgBrush"),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Child = new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 11, Margin = new Thickness(5, 2, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis }
        };
        Canvas.SetLeft(r, x); Canvas.SetTop(r, y);
        cv.Children.Add(r);
    }

    private void UpdatePlayhead(double seq)
    {
        double x = seq * _zoom;
        _playLine.X1 = _playLine.X2 = x;
        Canvas.SetLeft(_playHead, x - 6);
        Canvas.SetTop(_playHead, RulerH - 14);
    }

    private void Zoom_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _zoom = ZoomSlider.Value;
        BuildTimeline();
    }

    // timeline mouse: click or drag anywhere to move the playhead / pick a clip;
    // drag the side of a clip to trim it, drag the side of a transition to make it shorter / longer
    private int _edgeKind, _edgeIdx;            // 1 = clip start, 2 = clip end, 3 = transition
    private double _edgeX0; private TimeSpan _edgeT0;

    private (int kind, int idx) HitEdge(Point p)
    {
        double v1Top = RulerH + V3H + V2H, a1Bottom = v1Top + V1H + A1H;
        if (p.Y < v1Top || p.Y > a1Bottom || Timeline.Count == 0) return (0, -1);
        var st = Starts();
        const double tol = 6;
        // transitions first: their sides sit on the cut
        if (p.Y <= v1Top + V1H)
            for (int i = 1; i < Timeline.Count; i++)
            {
                var c = Timeline[i];
                if (c.TransIn == "" || !Trans.ContainsKey(c.TransIn)) continue;
                double cx = st[i] * _zoom, hw = SlotWidth(c) / 2;
                if (Math.Abs(p.X - (cx - hw)) <= tol || Math.Abs(p.X - (cx + hw)) <= tol) return (3, i);
            }
        int best = -1, bk = 0; double bd = tol + 1;
        for (int i = 0; i < Timeline.Count; i++)
        {
            double l = st[i] * _zoom, r = (st[i] + Timeline[i].Length) * _zoom;
            double dl = Math.Abs(p.X - l), dr = Math.Abs(p.X - r);
            if (dl < bd) { bd = dl; best = i; bk = 1; }
            if (dr < bd) { bd = dr; best = i; bk = 2; }
        }
        return best >= 0 ? (bk, best) : (0, -1);
    }

    private void Canvas_Down(object s, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(TimelineCanvas);
        if (CapDown(p, e.ClickCount)) { _capDelArmed = true; return; }
        _capDelArmed = false;
        var (kind, idx) = HitEdge(p);
        if (kind != 0)
        {
            _edgeKind = kind; _edgeIdx = idx; _edgeX0 = p.X;
            var c = Timeline[idx];
            _edgeT0 = kind == 1 ? c.In : c.Out;
            TimelineCanvas.CaptureMouse();
            return;
        }
        _scrubbing = true; TimelineCanvas.CaptureMouse();
        SeekSeq(p.X / _zoom);
    }
    private void Canvas_Move(object s, MouseEventArgs e)
    {
        var p = e.GetPosition(TimelineCanvas);
        if (CapMove(p)) return;
        if (_edgeKind != 0) { DragEdge(p); return; }
        if (_scrubbing) { SeekSeq(p.X / _zoom); return; }
        TimelineCanvas.Cursor = HitEdge(p).kind != 0 ? Cursors.SizeWE : Cursors.Arrow;
    }
    private void Canvas_Up(object s, MouseButtonEventArgs e)
    {
        if (CapUp()) return;
        _scrubbing = false; _edgeKind = 0; TimelineCanvas.ReleaseMouseCapture();
    }

    private void DragEdge(Point p)
    {
        var c = Timeline[_edgeIdx];
        if (_edgeKind == 3)
        {
            double cut = Starts()[_edgeIdx] * _zoom;
            double max = Math.Min(Timeline[_edgeIdx - 1].Length, c.Length);
            max = Math.Min(max, TransSlider.Maximum);
            c.TransDur = Math.Max(Math.Min(TransSlider.Minimum, max), Math.Min(max, 2 * Math.Abs(p.X - cut) / _zoom));
        }
        else
        {
            double d = (p.X - _edgeX0) / _zoom * c.Speed;                 // seconds of source
            double min = 0.2 * c.Speed;
            if (_edgeKind == 1)
            {
                double v = Math.Max(0, Math.Min(_edgeT0.TotalSeconds + d, c.Out.TotalSeconds - min));
                c.In = TimeSpan.FromSeconds(v);
            }
            else
            {
                double v = Math.Min(c.Duration.TotalSeconds, Math.Max(_edgeT0.TotalSeconds + d, c.In.TotalSeconds + min));
                c.Out = TimeSpan.FromSeconds(v);
            }
        }
        if (ReferenceEquals(c, _cur))
        {
            var pos = Player.Position;
            if (pos < c.In || pos > c.Out) Player.Position = c.In;
            LoadControls(c);
        }
        BuildTimeline();
    }

    private void SeekSeq(double t)
    {
        if (Timeline.Count == 0) return;
        double total = Total;
        t = Math.Max(0, Math.Min(t, total - 0.001));
        var st = Starts();
        int idx = 0;
        for (int i = 0; i < Timeline.Count; i++) if (t >= st[i]) idx = i;
        var c = Timeline[idx];
        var at = c.In + TimeSpan.FromSeconds((t - st[idx] + Skip(c)) * c.Speed);
        if (at > c.Out) at = c.Out;
        if (!ReferenceEquals(c, _cur)) { SelectClip(c, at); BuildTimeline(); }
        else Player.Position = at;
        UpdatePlayhead(t);
    }

    private double CurrentSeqTime()
    {
        if (_cur == null) return 0;
        int idx = Timeline.IndexOf(_cur);
        if (idx < 0) return 0;
        var st = Starts();
        double seq = st[idx] + (Player.Position - _cur.In).TotalSeconds / _cur.Speed - Skip(_cur);
        return Math.Max(st[idx], seq);
    }

    // ---------- selecting / loading ----------
    private void SelectClip(Clip c, TimeSpan? at = null)
    {
        _cur = c;
        LoadControls(c);
        Hint.Visibility = Visibility.Collapsed;
        EffClipName.Text = c.Name;
        ProgramTab.Text = "Preview – " + c.Name;
        TitleText.Text = c.Name;
        ApplyPreview(c);

        var uri = SourceUri(c);
        EnsureProxy(c);
        var target = at ?? c.In + TimeSpan.FromSeconds(Skip(c) * c.Speed);
        if (Player.Source != null && Player.Source == uri)
        {
            if (Math.Abs((Player.Position - target).TotalSeconds) > 0.3) Player.Position = target;   // already there after a swap
        }
        else
        {
            _pendingSeek = target;
            Player.Source = uri;
            Player.Play();
            if (!_playing) Player.Pause();
        }
        if (_playing) Player.Play();
    }

    private void LoadControls(Clip c)
    {
        _loading = true;
        PosXSlider.Value = c.PosX; PosYSlider.Value = c.PosY;
        ScaleSlider.Value = c.Scale * 100; RotSlider.Value = c.Rotation;
        SpeedSlider.Value = c.Speed; VolSlider.Value = c.Volume;
        BrightSlider.Value = c.Brightness; ContrastSlider.Value = c.Contrast; SatSlider.Value = c.Saturation;
        FlipCheck.IsChecked = c.FlipH; MuteCheck.IsChecked = c.Mute;
        FadeInCheck.IsChecked = c.FadeIn; FadeOutCheck.IsChecked = c.FadeOut;
        TransSlider.Value = c.TransDur;
        _loading = false;
        RefreshApplied(c);
    }

    private void ApplyPreview(Clip c)
    {
        if (Math.Abs(Player.SpeedRatio - c.Speed) > 1e-6) Player.SpeedRatio = c.Speed;   // re-setting it causes a hitch
        double vol = c.Mute ? 0 : Math.Min(1, c.Volume);
        if (Math.Abs(Player.Volume - vol) > 1e-6) Player.Volume = vol;
        Player.RenderTransform = FramingFor(c, Player);
        if (Ghost.Visibility == Visibility.Visible) Ghost.RenderTransform = Player.RenderTransform;
    }

    // Position / scale / rotation / flip of a clip as a transform for the given player (the main one or the transition one)
    private TransformGroup FramingFor(Clip c, VlcView v)
    {
        if (ExMode == 1)
        {
            // Fill: the picture is bigger than the frame; Position X / Y and Scale decide which part of it you see
            double fw = Math.Max(1, FrameW), fh = Math.Max(1, FrameH);
            var (mx, my) = PanLimit(v);
            double sx = Math.Clamp(c.PosX * fw / 1280.0, -mx, mx), sy = Math.Clamp(c.PosY * fh / 720.0, -my, my);
            return new TransformGroup
            {
                Children =
                {
                    new ScaleTransform(c.FlipH ? -1 : 1, 1),
                    new RotateTransform(c.Rotation),
                    new TranslateTransform(sx, sy),
                    new ScaleTransform(c.Scale, c.Scale)
                }
            };
        }
        double k = FrameW > 0 ? FrameW / 1280.0 : 0.5;
        return new TransformGroup
        {
            Children =
            {
                new ScaleTransform((c.FlipH ? -1 : 1) * c.Scale, c.Scale),
                new RotateTransform(c.Rotation),
                new TranslateTransform(c.PosX * k, c.PosY * k)
            }
        };
    }

    private void Select_Click(object s, RoutedEventArgs e) => Status.Text = "Click the timeline to move the playhead or pick a clip.";

    // ---------- editing ----------
    private void Split_Click(object s, RoutedEventArgs e)
    {
        if (_cur == null) { Status.Text = "Put the playhead on a clip first."; return; }
        var pos = Player.Position;
        if (pos <= _cur.In + TimeSpan.FromSeconds(0.2) || pos >= _cur.Out - TimeSpan.FromSeconds(0.2))
        { Status.Text = "Move the playhead inside the clip to split."; return; }
        var b = _cur.Copy();
        b.In = pos; _cur.Out = pos;
        Timeline.Insert(Timeline.IndexOf(_cur) + 1, b);
        BuildTimeline();
        Status.Text = "Clip split at playhead.";
    }

    private void Delete_Click(object s, RoutedEventArgs e)
    {
        if (_cur == null) return;
        SetPlaying(false);
        int i = Timeline.IndexOf(_cur);
        Timeline.Remove(_cur);
        if (Timeline.Count == 0)
        {
            _cur = null; Player.Source = null; Hint.Visibility = Visibility.Visible;
            EffClipName.Text = "Select a clip on the timeline"; ProgramTab.Text = "Preview";
        }
        else SelectClip(Timeline[Math.Min(i, Timeline.Count - 1)]);
        BuildTimeline();
        Status.Text = "Clip deleted.";
    }

    private void MoveLeft_Click(object s, RoutedEventArgs e) => Move(-1);
    private void MoveRight_Click(object s, RoutedEventArgs e) => Move(1);

    private void Move(int d)
    {
        if (_cur == null) return;
        int i = Timeline.IndexOf(_cur), j = i + d;
        if (j < 0 || j >= Timeline.Count) return;
        (Timeline[i], Timeline[j]) = (Timeline[j], Timeline[i]);
        BuildTimeline();
    }

    // ---------- playback ----------
    private void Player_MediaOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(s, Player))
        {
            if (s is VlcView other) FitPlayer(other);
            if (ReferenceEquals(s, _p2) && _p2Seek is TimeSpan q) { _p2.Position = q; _p2Seek = null; }
            if (ReferenceEquals(s, _ov) && _ovSeek is TimeSpan q2) { _ov.Position = q2; _ovSeek = null; }
            return;
        }
        if (_pendingSeek is TimeSpan t) { Player.Position = t; _pendingSeek = null; }
        FitPlayer(Player);
        if (_cur != null) ApplyPreview(_cur);
    }

    private void Player_MediaEnded(object s, RoutedEventArgs e) { if (ReferenceEquals(s, Player)) Advance(); }

    private void SetPlaying(bool p)
    {
        _playing = p;
        if (p) Player.Play(); else Player.Pause();
        PlayBtn.Content = p ? "Pause" : "Play";
    }

    private void Play_Click(object s, RoutedEventArgs e)
    {
        if (_cur == null && Timeline.Count > 0) SelectClip(Timeline[0]);
        if (_cur == null) { Status.Text = "Add a clip to the timeline first."; return; }
        SetPlaying(!_playing);
    }

    private void Advance()
    {
        if (_cur == null) return;
        int i = Timeline.IndexOf(_cur);
        if (i + 1 < Timeline.Count)
        {
            var nx = Timeline[i + 1];
            if (Contiguous(_cur, nx))
            {
                // same video continues: touch nothing that could interrupt playback, refresh the UI a moment later
                _cur = nx;
                ApplyPreview(nx);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_cur != nx) return;
                    LoadControls(nx);
                    EffClipName.Text = nx.Name; ProgramTab.Text = "Preview – " + nx.Name; TitleText.Text = nx.Name;
                    BuildTimeline();
                }), DispatcherPriority.Background);
                return;
            }
            TrySwap(nx);
            SelectClip(nx); BuildTimeline();
        }
        else { SetPlaying(false); Player.Position = _cur.Out; }
    }

    private void Tick(object? s, EventArgs e)
    {
        if (_cur == null || !Player.NaturalDuration.HasTimeSpan) return;
        double seq = CurrentSeqTime();
        if (!_dragging && !_scrubbing) Seek.Value = Math.Min(seq, Seek.Maximum);
        TimeText.Text = TC(seq);
        SeqTime.Text = TC(seq);
        UpdatePlayhead(seq);
        UpdateCaption(seq);
        TransitionTick();
        AudioGuard();
        if (_playing && Player.Position >= _cur.Out) Advance();
    }

    private void StepBack_Click(object s, RoutedEventArgs e) => SeekSeq(CurrentSeqTime() - 1 / FPS);
    private void StepFwd_Click(object s, RoutedEventArgs e) => SeekSeq(CurrentSeqTime() + 1 / FPS);
    private void ToStart_Click(object s, RoutedEventArgs e) => SeekSeq(0);
    private void ToEnd_Click(object s, RoutedEventArgs e) => SeekSeq(Total);

    private void Seek_Down(object s, MouseButtonEventArgs e) => _dragging = true;
    private void Seek_Up(object s, MouseButtonEventArgs e) { _dragging = false; SeekSeq(Seek.Value); }
    private void Seek_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (_dragging) SeekSeq(Seek.Value); }

    private void Window_KeyDown(object s, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
        if (e.Key == Key.Delete && _capDelArmed && _capSel != null) { DeleteCaption(_capSel); e.Handled = true; return; }
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (ctrl && e.Key == Key.Z) { if (shift) Redo(); else Undo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Y) { Redo(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.S) { SaveProject(shift); e.Handled = true; return; }
        if (ctrl && e.Key == Key.O) { OpenProject_Click(s, e); e.Handled = true; return; }
        if (ctrl) return;
        switch (e.Key)
        {
            case Key.Space: Play_Click(s, e); e.Handled = true; break;
            case Key.Left: StepBack_Click(s, e); e.Handled = true; break;
            case Key.Right: StepFwd_Click(s, e); e.Handled = true; break;
            case Key.C: Split_Click(s, e); e.Handled = true; break;
            case Key.V: Select_Click(s, e); e.Handled = true; break;
            case Key.Delete: Delete_Click(s, e); e.Handled = true; break;
        }
    }

    private void Shortcuts_Click(object s, RoutedEventArgs e) =>
        MessageBox.Show("Space – play / pause\nLeft / Right – step 1 frame\nC – razor (split at playhead)\nV – selection tool\nDelete – delete the selected clip or caption\nCtrl+Z – undo, Ctrl+Y – redo\nClick / drag on the timeline – move playhead\nDouble-click in Project – add to timeline\nDrag files into the window – import", "Shortcuts");

    // ---------- effect controls ----------
    private void ReadProps()
    {
        if (!_ready || _loading || _cur is not Clip c) return;
        c.PosX = PosXSlider.Value; c.PosY = PosYSlider.Value;
        c.Scale = ScaleSlider.Value / 100.0; c.Rotation = RotSlider.Value;
        c.Speed = SpeedSlider.Value; c.Volume = VolSlider.Value;
        c.Brightness = BrightSlider.Value; c.Contrast = ContrastSlider.Value; c.Saturation = SatSlider.Value;
        c.FlipH = FlipCheck.IsChecked == true; c.Mute = MuteCheck.IsChecked == true;
        c.FadeIn = FadeInCheck.IsChecked == true; c.FadeOut = FadeOutCheck.IsChecked == true;
        c.TransDur = TransSlider.Value;
        ApplyPreview(c);
        BuildTimeline();
        QueueProxy();
    }

    private void Prop_Changed(object s, RoutedPropertyChangedEventArgs<double> e) => ReadProps();

    // Scale is shown and typed as a percentage: 100 = original size, 124 = 1.24 times bigger
    private void Scale_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ScaleBox != null && !ScaleBox.IsKeyboardFocused)
            ScaleBox.Text = Math.Round(ScaleSlider.Value, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        ReadProps();
    }

    private void ScaleBox_Key(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ScaleBox_Commit(s, e); Keyboard.ClearFocus(); e.Handled = true; }
    }

    private void ScaleBox_Commit(object s, RoutedEventArgs e)
    {
        var t = ScaleBox.Text.Replace("%", "").Replace(',', '.').Trim();
        bool factor = t.EndsWith("x", StringComparison.OrdinalIgnoreCase);
        if (factor) t = t[..^1];
        if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
        {
            if (factor || v <= 5) v *= 100;   // 1.24 or 1.24x means 124 %
            ScaleSlider.Value = Math.Clamp(v, ScaleSlider.Minimum, ScaleSlider.Maximum);
        }
        ScaleBox.Text = Math.Round(ScaleSlider.Value, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }
    private void Check_Changed(object s, RoutedEventArgs e) => ReadProps();

    private void ResetMotion_Click(object s, RoutedEventArgs e)
    {
        if (_cur is not Clip c) return;
        c.PosX = c.PosY = 0; c.Scale = 1; c.Rotation = 0; c.FlipH = false;
        LoadControls(c); ApplyPreview(c);
    }

    private void Preset_Click(object s, RoutedEventArgs e)
    {
        if (_cur is not Clip c) { Status.Text = "Select a timeline clip first."; return; }
        switch ((s as Button)?.Tag as string)
        {
            case "bw": c.Saturation = 0; c.Contrast = 1.1; c.Brightness = 0; break;
            case "vivid": c.Saturation = 1.5; c.Contrast = 1.2; c.Brightness = 0.02; break;
            case "dark": c.Saturation = 0.9; c.Contrast = 1.1; c.Brightness = -0.15; break;
            default: c.Saturation = 1; c.Contrast = 1; c.Brightness = 0; break;
        }
        LoadControls(c);
    }

    private void SetIn_Click(object s, RoutedEventArgs e)
    {
        if (_cur is not Clip c) return;
        if (Player.Position >= c.Out) { Status.Text = "Start must be before the end."; return; }
        c.In = Player.Position; BuildTimeline();
    }

    private void SetOut_Click(object s, RoutedEventArgs e)
    {
        if (_cur is not Clip c) return;
        if (Player.Position <= c.In) { Status.Text = "End must be after the start."; return; }
        c.Out = Player.Position; BuildTimeline();
    }

    private void ResetTrim_Click(object s, RoutedEventArgs e)
    {
        if (_cur is not Clip c) return;
        c.In = TimeSpan.Zero; c.Out = c.Duration; BuildTimeline();
    }

    // ---------- effects & transitions library ----------
    private static readonly Dictionary<string, (string name, string vf, string af)> Fx = new()
    {
        ["v_bw"]    = ("Black & White", "hue=s=0", ""),
        ["v_sepia"] = ("Sepia", "colorchannelmixer=.393:.769:.189:0:.349:.686:.168:0:.272:.534:.131", ""),
        ["v_invert"]= ("Invert", "negate", ""),
        ["v_blur"]  = ("Gaussian Blur", "gblur=sigma=4", ""),
        ["v_sharp"] = ("Sharpen", "unsharp=5:5:1.0:5:5:0.0", ""),
        ["v_vig"]   = ("Vignette", "vignette=PI/4", ""),
        ["v_flipv"] = ("Vertical Flip", "vflip", ""),
        ["v_noise"] = ("Film Noise", "noise=alls=20:allf=t", ""),
        ["v_pix"]   = ("Pixelate", "scale=trunc(iw/32)*2:trunc(ih/32)*2,scale=%W%:%H%:flags=neighbor", ""),
        ["a_bass"]  = ("Bass Boost", "", "bass=g=8"),
        ["a_echo"]  = ("Echo", "", "aecho=0.8:0.9:500:0.4"),
        ["a_tel"]   = ("Telephone", "", "highpass=f=300,lowpass=f=3400"),
        ["a_chip"]  = ("Chipmunk", "", "asetrate=44100*1.25,aresample=44100,atempo=0.8"),
        ["v_flip"]    = ("Mirror", "hflip", ""),
        ["v_boxblur"] = ("Box Blur", "boxblur=6:2", ""),
        ["v_blurmax"] = ("Heavy Blur", "gblur=sigma=12", ""),
        ["v_rgb"]     = ("RGB Split", "rgbashift=rh=-8:bh=8", ""),
        ["v_trail"]   = ("Echo Trail", "tmix=frames=4", ""),
        ["v_sketch"]  = ("Sketch", "edgedetect=low=0.1:high=0.4", ""),
        ["v_vintage"] = ("Vintage", "curves=preset=vintage", ""),
        ["v_cross"]   = ("Cross Process", "curves=preset=cross_process", ""),
        ["v_bulge"]   = ("Bulge", "lenscorrection=k1=-0.35:k2=-0.35", ""),
        ["v_pinch"]   = ("Pinch", "lenscorrection=k1=0.35:k2=0.35", ""),
        ["f_warm"]    = ("Warm", "colorbalance=rs=.25:gs=.05:bs=-.25", ""),
        ["f_cool"]    = ("Cool", "colorbalance=rs=-.2:bs=.25", ""),
        ["f_vivid"]   = ("Vivid", "eq=saturation=1.5:contrast=1.15", ""),
        ["f_muted"]   = ("Muted", "eq=saturation=.6", ""),
        ["f_moody"]   = ("Moody", "eq=brightness=-.1:contrast=1.15:saturation=.85", ""),
        ["f_bright"]  = ("Bright", "eq=brightness=.1:contrast=1.05", ""),
        ["f_contrast"]= ("Strong Contrast", "curves=preset=strong_contrast", ""),
        ["f_faded"]   = ("Faded", "curves=preset=lighter,eq=saturation=.8", ""),
        ["f_noir"]    = ("Noir", "hue=s=0,curves=preset=strong_contrast", ""),
    };

    private Point _fxDragStart;
    private string? _fxDragId;

    private void TabProject_Click(object s, MouseButtonEventArgs e)
    {
        ProjectView.Visibility = Visibility.Visible; EffectsView.Visibility = Visibility.Collapsed;
        TabProject.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        TabEffects.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
    }

    private void TabEffects_Click(object s, MouseButtonEventArgs e)
    {
        ProjectView.Visibility = Visibility.Collapsed; EffectsView.Visibility = Visibility.Visible;
        TabEffects.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        TabProject.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
    }

    // ----- dropping on the timeline -----
    private readonly Border _junctionHi = new()
    {
        Width = 36, Height = V1H, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2),
        Background = Brushes.Transparent, IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };

    // Which junction (index of the clip that starts after it) should a transition dropped at time t go to?
    private int JunctionTarget(double t)
    {
        if (Timeline.Count < 2) return -1;
        var st = Starts();
        int best = -1; double bestD = double.MaxValue;
        for (int j = 1; j < Timeline.Count; j++)
        {
            double d = Math.Abs(t - st[j]);
            if (d < bestD) { bestD = d; best = j; }
        }
        if (best >= 0 && bestD * _zoom <= Math.Max(30, SlotWidth(Timeline[best]) / 2 + 8)) return best;     // close to a cut: use that cut

        int idx = -1;                                          // otherwise: nearer edge of the clip under the pointer
        for (int i = 0; i < Timeline.Count; i++) if (t >= st[i] && t < st[i] + Timeline[i].Length) idx = i;
        if (idx < 0) return -1;
        double left = idx > 0 ? t - st[idx] : double.MaxValue;
        double right = idx + 1 < Timeline.Count ? st[idx + 1] - t : double.MaxValue;
        if (left == double.MaxValue && right == double.MaxValue) return -1;
        return left <= right ? idx : idx + 1;
    }

    private double SlotWidth(Clip c) =>
        c.TransIn != "" && Trans.ContainsKey(c.TransIn) ? Math.Max(48, c.TransDur * _zoom) : 28;

    private void ShowJunctionHighlight(int j)
    {
        if (j < 0) { _junctionHi.Visibility = Visibility.Collapsed; return; }
        _junctionHi.Width = Math.Max(SlotWidth(Timeline[j]), 44) + 12;
        double x = Starts()[j] * _zoom;
        Canvas.SetLeft(_junctionHi, x - _junctionHi.Width / 2);
        Canvas.SetTop(_junctionHi, RulerH + V3H + V2H);
        _junctionHi.Visibility = Visibility.Visible;
    }

    private static bool IsTransitionDrag(DragEventArgs e) =>
        e.Data.GetDataPresent("lexi.fx") && ((string)e.Data.GetData("lexi.fx")!).StartsWith("x_");

    private void Canvas_DragOver(object s, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("lexi.fx")) return;          // panel drags are handled by the panel
        try
        {
            var id = (string)e.Data.GetData("lexi.fx")!;
            if (id.StartsWith("x_"))
            {
                int j = JunctionTarget(e.GetPosition(TimelineCanvas).X / _zoom);
                ShowJunctionHighlight(j);
                e.Effects = j >= 0 ? DragDropEffects.Copy : DragDropEffects.None;
            }
            else { ShowJunctionHighlight(-1); e.Effects = DragDropEffects.Copy; }
        }
        catch { e.Effects = DragDropEffects.Copy; }
        e.Handled = true;
    }

    private void Canvas_DragLeave(object s, DragEventArgs e) => ShowJunctionHighlight(-1);

    private void Canvas_Drop(object s, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("lexi.fx")) return;
        e.Handled = true;
        ShowJunctionHighlight(-1);
        var id = (string)e.Data.GetData("lexi.fx")!;
        double t = e.GetPosition(TimelineCanvas).X / _zoom;

        if (id.StartsWith("x_"))
        {
            int j = JunctionTarget(t);
            if (j < 0) { Status.Text = "Drop a transition between two clips on the timeline."; return; }
            SelectClip(Timeline[j]);
            ApplyTransition(Timeline[j], id);
            return;
        }

        var st = Starts();
        int idx = -1;
        for (int i = 0; i < Timeline.Count; i++) if (t >= st[i] && t < st[i] + Timeline[i].Length) idx = i;
        if (idx < 0) { Status.Text = "Drop the effect onto a clip."; return; }
        if (!ReferenceEquals(Timeline[idx], _cur)) SelectClip(Timeline[idx]);
        ApplyEffect(id);
    }

    private void ApplyEffect(string id)
    {
        if (_cur is not Clip c) { Status.Text = "Select a clip on the timeline first."; return; }
        if (id.StartsWith("x_")) { ApplyTransition(c, id); return; }
        string msg;
        switch (id)
        {
            case "t_in":   c.FadeIn = true; c.FadeColor = "black"; msg = "Fade In added"; break;
            case "t_out":  c.FadeOut = true; c.FadeColor = "black"; msg = "Fade Out added"; break;
            case "t_dip":  c.FadeIn = c.FadeOut = true; c.FadeColor = "black"; msg = "Dip to Black added"; break;
            case "t_inw":  c.FadeIn = true; c.FadeColor = "white"; msg = "Fade In (white) added"; break;
            case "t_outw": c.FadeOut = true; c.FadeColor = "white"; msg = "Fade Out (white) added"; break;
            case "t_dipw": c.FadeIn = c.FadeOut = true; c.FadeColor = "white"; msg = "Dip to White added"; break;
            case "a_mute": c.Mute = true; msg = "Clip muted"; break;
            case "a_loud": c.Volume = 1.5; msg = "Volume set to 150%"; break;
            default:
                if (!Fx.TryGetValue(id, out var fx)) return;
                if (c.Effects.Contains(id)) { Status.Text = fx.name + " is already on this clip."; return; }
                c.Effects.Add(id); msg = fx.name + " added"; break;
        }
        LoadControls(c);
        ApplyPreview(c);
        BuildTimeline();
        QueueProxy();
        Status.Text = msg + " to " + c.Name + ". Rendering preview…";
    }

    private void RefreshApplied(Clip c)
    {
        var items = new List<string>();
        if (c.TransIn != "" && Trans.TryGetValue(c.TransIn, out var t)) items.Add("Transition: " + t.name);
        items.AddRange(c.Effects.Select(NameOf));
        AppliedList.ItemsSource = items;
    }

    private void RemoveFx_Click(object s, RoutedEventArgs e)
    {
        if (_cur is not Clip c) return;
        int i = AppliedList.SelectedIndex;
        int off = c.TransIn != "" ? 1 : 0;
        if (i < 0) { Status.Text = "Select an effect in Applied effects first."; return; }
        if (off == 1 && i == 0) c.TransIn = "";
        else if (i - off < c.Effects.Count) c.Effects.RemoveAt(i - off);
        RefreshApplied(c); BuildTimeline(); QueueProxy();
    }

    // ---------- export ----------
    private async void Export_Click(object s, RoutedEventArgs e)
    {
        if (Timeline.Count == 0) { Status.Text = "The timeline is empty."; return; }
        var dlg = new SaveFileDialog { Filter = "MP4|*.mp4", FileName = "lexi_export.mp4" };
        if (dlg.ShowDialog() != true) return;

        SetPlaying(false);
        var clips = Timeline.Select(c => c.Copy()).ToList();
        var caps = Captions.Select(c => c.Copy()).ToList();
        var outPath = dlg.FileName;
        var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lexi_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        ExportBar.Visibility = Visibility.Visible;
        Status.Text = "Exporting…";

        string? error = await Task.Run(() => RunExport(clips, caps, tmp, outPath));

        ExportBar.Visibility = Visibility.Collapsed;
        try { Directory.Delete(tmp, true); } catch { }
        Status.Text = error ?? "Saved: " + outPath;
        if (error != null) MessageBox.Show(error, "Export problem");
    }

    private static string? RunExport(List<Clip> clips, List<Caption> caps, string tmp, string finalPath)
    {
        string outPath = caps.Count > 0 ? System.IO.Path.Combine(tmp, "merged.mp4") : finalPath;
        var list = new List<string>();
        for (int i = 0; i < clips.Count; i++)
        {
            var part = System.IO.Path.Combine(tmp, $"p{i}.mp4");
            var err = Ffmpeg(BuildArgs(clips[i], part, TransLen(clips, i + 1)));   // + the stretch that the next transition blends over
            if (err != null) return err;
            list.Add("file '" + part.Replace('\\', '/').Replace("'", "'\\''") + "'");
        }
        string? res;
        if (clips.Skip(1).Any(cl => cl.TransIn != "" && Trans.ContainsKey(cl.TransIn)))
            res = Ffmpeg(BuildXfadeArgs(clips, tmp, outPath));
        else
        {
            var listFile = System.IO.Path.Combine(tmp, "list.txt");
            File.WriteAllLines(listFile, list);
            res = Ffmpeg($"-y -f concat -safe 0 -i \"{listFile}\" -c copy \"{outPath}\"");
        }
        if (res != null || caps.Count == 0) return res;
        return BurnCaptions(clips, caps, outPath, tmp, finalPath);
    }

    private static string BuildArgs(Clip c, string outFile, double ext = 0)
    {
        var inv = CultureInfo.InvariantCulture;
        string F(double d) => d.ToString("0.###", inv);

        var vf = new List<string>();
        if (c.Brightness != 0 || c.Contrast != 1 || c.Saturation != 1)
            vf.Add($"eq=brightness={F(c.Brightness)}:contrast={F(c.Contrast)}:saturation={F(c.Saturation)}");
        if (c.FlipH) vf.Add("hflip");
        if (c.Rotation != 0) vf.Add($"rotate={F(c.Rotation)}*PI/180:c=black");
        int fitIdx = vf.Count;
        if (ExMode == 1)    // fill: crop to the frame, Position X / Y pan the crop
            vf.Add($"scale={ExW}:{ExH}:force_original_aspect_ratio=increase,crop={ExW}:{ExH}:" +
                   $"x=clip((iw-{ExW})/2-({F(c.PosX * ExW / 1280.0)})\\,0\\,iw-{ExW}):y=clip((ih-{ExH})/2-({F(c.PosY * ExH / 720.0)})\\,0\\,ih-{ExH}),setsar=1,fps=30");
        else if (ExMode == 2) vf.Add("@@BLUR@@");   // blurred copy behind the picture, built below
        else vf.Add($"scale={ExW}:{ExH}:force_original_aspect_ratio=decrease,pad={ExW}:{ExH}:(ow-iw)/2:(oh-ih)/2:black,setsar=1,fps=30");
        double panX = ExMode == 1 ? 0 : c.PosX, panY = ExMode == 1 ? 0 : c.PosY;
        foreach (var id in c.Effects)
            if (Fx.TryGetValue(id, out var fx) && fx.vf != "") vf.Add(fx.vf.Replace("%W%", ExW.ToString()).Replace("%H%", ExH.ToString()));
        if (c.Scale != 1 || panX != 0 || panY != 0)
        {
            vf.Add($"scale=trunc(iw*{F(c.Scale)}/2)*2:trunc(ih*{F(c.Scale)}/2)*2");
            vf.Add($"pad=max(iw\\,{ExW}):max(ih\\,{ExH}):(ow-iw)/2:(oh-ih)/2:black");
            vf.Add($"crop={ExW}:{ExH}:(iw-{ExW})/2-({F(panX * ExW / 1280.0)}):(ih-{ExH})/2-({F(panY * ExH / 720.0)})");
        }
        if (c.Speed != 1) vf.Add($"setpts=PTS/{F(c.Speed)}");

        double len = c.Length;
        var af = new List<string>();
        if (c.Speed != 1) af.Add($"atempo={F(c.Speed)}");
        foreach (var id in c.Effects)
            if (Fx.TryGetValue(id, out var fx) && fx.af != "") af.Add(fx.af);
        af.Add($"volume={F(c.Mute ? 0 : c.Volume)}");
        if (c.FadeIn) { vf.Add($"fade=t=in:st=0:d=1:color={c.FadeColor}"); af.Add("afade=t=in:st=0:d=1"); }
        if (c.FadeOut && len > 2) { vf.Add($"fade=t=out:st={F(len - 1)}:d=1:color={c.FadeColor}"); af.Add($"afade=t=out:st={F(len - 1)}:d=1"); }
        if (ext > 0) vf.Add($"tpad=stop_mode=clone:stop_duration={F(ext)}");   // if the video ends, its last picture stays for the transition

        string tlim = ext > 0 ? "-t " + F(len + ext) + " " : "";
        if (ExMode == 2)
        {
            // blurred, enlarged copy as the background with the whole picture on top (typical for YouTube -> TikTok)
            string pre = string.Join(",", vf.Take(fitIdx)), post = string.Join(",", vf.Skip(fitIdx + 1));
            int bw = Math.Max(2, ExW / 8 / 2 * 2), bh = Math.Max(2, ExH / 8 / 2 * 2);
            string fc = $"[0:v]{(pre != "" ? pre + "," : "")}split=2[a][b];" +
                        $"[a]scale={bw}:{bh}:force_original_aspect_ratio=increase,crop={bw}:{bh},boxblur=4:2,scale={ExW}:{ExH},setsar=1[bg];" +
                        $"[b]scale={ExW}:{ExH}:force_original_aspect_ratio=decrease,setsar=1[fg];" +
                        $"[bg][fg]overlay=(W-w)/2:(H-h)/2,fps=30{(post != "" ? "," + post : "")}[v]";
            return $"-y -ss {F(c.In.TotalSeconds)} -to {F(c.Out.TotalSeconds + ext * c.Speed)} -i \"{c.FilePath}\" " +
                   $"-filter_complex \"{fc}\" -map \"[v]\" -map 0:a? -af \"{string.Join(",", af)}\" " +
                   $"-c:v libx264 -preset veryfast -c:a aac -ar 44100 -ac 2 {tlim}\"{outFile}\"";
        }
        return $"-y -ss {F(c.In.TotalSeconds)} -to {F(c.Out.TotalSeconds + ext * c.Speed)} -i \"{c.FilePath}\" " +
               $"-vf \"{string.Join(",", vf)}\" -af \"{string.Join(",", af)}\" " +
               $"-c:v libx264 -preset veryfast -c:a aac -ar 44100 -ac 2 {tlim}\"{outFile}\"";
    }

    private static string? Ffmpeg(string args)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(FfPath(), args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode == 0) return null;
            var lines = err.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return "ffmpeg failed:\n" + string.Join("\n", lines.TakeLast(4));
        }
        catch (Win32Exception)
        {
            return "ffmpeg was not found. Install it (winget install Gyan.FFmpeg) and restart lexi, or put ffmpeg.exe next to lexi.exe.";
        }
    }
}
