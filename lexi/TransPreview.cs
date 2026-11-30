using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace lexi;

// Transitions in the preview. The sound is never touched: it plays exactly as if the clips were simply cut together.
// Only the picture changes: during the first moments of a clip the outgoing clip (which simply keeps playing past its
// cut point, silent) is shown on top and removed the way the chosen transition does it (fade, wipe, slide, circle...).
//
// Three pictures are used and they rotate: Player (the one you hear), _p2 (the next clip, loaded and started silently
// just before the cut so the cut does not stall) and _ov (the outgoing clip during a transition).
public partial class MainWindow
{
    private VlcView? _p2;
    private Uri? _p2Src;
    private TimeSpan? _p2Seek;
    private bool _p2Run;

    private VlcView? _ov;
    private Uri? _ovSrc;
    private TimeSpan? _ovSeek;
    private bool _ovRun;
    private DateTime _ovSeekAt = DateTime.MinValue;

    private void InitTransPreview()
    {
        Player.ScrubbingEnabled = true;
        // whenever the frame changes size the picture is re-fitted, so the editor always shows exactly what the export will contain
        PreviewFrame.SizeChanged += (_, _) =>
        {
            FitPlayer(Player);
            if (_p2 != null) FitPlayer(_p2);
            if (_ov != null) FitPlayer(_ov);
            if (_cur != null) ApplyPreview(_cur);
        };
        Player.MediaOpened += Player_MediaOpened;
        Player.MediaEnded += Player_MediaEnded;
        Player.MediaFailed += Player_MediaFailed;
        if (Player.Parent is not Grid g) return;
        VlcView Make()
        {
            var v = new VlcView
            {
                IsMuted = true, ScrubbingEnabled = true, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5)
            };
            v.MediaOpened += Player_MediaOpened;
            v.MediaEnded += Player_MediaEnded;
            v.MediaFailed += Player_MediaFailed;
            g.Children.Add(v);
            return v;
        }
        _p2 = Make();
        _ov = Make();
        ZOrder();
    }

    // the pictures swap roles by z-order; they are never moved in the tree
    private void ZOrder()
    {
        Panel.SetZIndex(Player, -3);
        if (_p2 != null) Panel.SetZIndex(_p2, -2);
        if (_ov != null) Panel.SetZIndex(_ov, -1);
    }

    private static void SetVol(VlcView v, double x) { if (Math.Abs(v.Volume - x) > 0.004) v.Volume = x; }
    private static double ClipVol(Clip c) => c.Mute ? 0 : Math.Min(1, c.Volume);

    // Transitions don't shorten or shift anything: the timeline and the sound stay as they are.
    private double Skip(Clip c) => 0;

    // Length of the transition at the start of clip c (0 = none).
    private double TDur(Clip c)
    {
        int i = Timeline.IndexOf(c);
        if (i <= 0 || c.TransIn == "" || !Trans.ContainsKey(c.TransIn)) return 0;
        return Math.Max(0.04, Math.Min(c.TransDur, Math.Min(Timeline[i - 1].Length, c.Length) / 2));
    }

    // The sound is simple: the main picture plays at its clip's volume, the others are silent. Always.
    private DateTime _audioChk = DateTime.MinValue;
    private void AudioGuard()
    {
        if (_p2 == null || _ov == null || _cur == null) return;
        Player.IsMuted = false;
        SetVol(Player, ClipVol(_cur));
        _p2.IsMuted = true; SetVol(_p2, 0);
        _ov.IsMuted = true; SetVol(_ov, 0);
        if ((DateTime.UtcNow - _audioChk).TotalSeconds > 0.3)
        {
            _audioChk = DateTime.UtcNow;
            Player.SyncAudio(); _p2.SyncAudio(); _ov.SyncAudio();
        }
    }

    // The playing time, smoothed: the player reports its time in small jumps, which made fades and slides stutter.
    private DateTime _clkAt; private double _clkSeq; private bool _clkOn;
    private double Smooth(double measured)
    {
        if (!_playing) { _clkOn = false; return measured; }
        var now = DateTime.UtcNow;
        if (!_clkOn) { _clkSeq = measured; _clkAt = now; _clkOn = true; return measured; }
        double est = _clkSeq + (now - _clkAt).TotalSeconds;
        if (Math.Abs(est - measured) > 0.25) { _clkSeq = measured; _clkAt = now; return measured; }
        est += (measured - est) * 0.08;   // follow the real time gently
        _clkSeq = est; _clkAt = now;
        return est;
    }

    private static void Idle(VlcView v)
    {
        v.IsMuted = true; SetVol(v, 0);
        v.Pause(); v.Opacity = 0; v.Clip = null; v.RenderTransform = null;
        v.Visibility = Visibility.Collapsed; v.Source = null;
    }

    // Seamless cut: the second picture already has the next clip loaded (and running, silent), so it simply becomes
    // the main picture. No seek, so no stall. The old main picture keeps playing, silent, as the outgoing clip of a transition.
    private bool TrySwap(Clip next)
    {
        if (_p2 == null || _ov == null || !_playing || _p2Src == null || _p2Src != SourceUri(next) || _p2.Visibility != Visibility.Visible) return false;
        var prev = _cur;
        bool tr = prev != null && TDur(next) > 0;
        var oldMain = Player; var neu = _p2; var idle = _ov;

        Player = neu;
        Player.IsMuted = false; SetVol(Player, ClipVol(next)); Player.Opacity = 1; Player.Clip = null; Player.RenderTransform = FramingFor(next, Player);

        if (tr && prev != null)
        {
            Idle(idle);
            _ov = oldMain; _p2 = idle;
            _ov.IsMuted = true; SetVol(_ov, 0);          // the sound ends exactly at the cut
            _ov.Visibility = Visibility.Visible; _ov.Clip = null; _ov.Opacity = 1;
            _ov.RenderTransform = FramingFor(prev, _ov);   // looks exactly like the frame before, so nothing flashes
            _ovSrc = SourceUri(prev); _ovRun = true; _ovSeek = null; _ovSeekAt = DateTime.UtcNow;
        }
        else
        {
            Idle(oldMain);
            _p2 = oldMain;
        }
        _p2Src = null; _p2Run = false; _p2Seek = null;
        ZOrder();
        Player.Play();
        return true;
    }

    // True when the next clip simply continues the same video at the same speed: no seek or swap is needed.
    private bool Contiguous(Clip a, Clip b) =>
        b.TransIn == "" && SourceUri(a) == SourceUri(b) && Math.Abs(a.Speed - b.Speed) < 0.001 &&
        Math.Abs((b.In - a.Out).TotalSeconds) < 0.1;

    private void HideOverlay()
    {
        if (_ov == null) return;
        if (_ovSrc == null && _ov.Visibility != Visibility.Visible) return;
        Idle(_ov);
        _ovSrc = null; _ovRun = false; _ovSeek = null;
        Player.Opacity = 1;
        if (_cur != null) Player.RenderTransform = FramingFor(_cur, Player);
    }

    private void TransitionTick()
    {
        if (_p2 == null || _ov == null || _cur == null) { HideOverlay(); return; }
        int i = Timeline.IndexOf(_cur);
        if (i < 0) { HideOverlay(); return; }
        var st = Starts();
        double seq = Smooth(CurrentSeqTime());

        // 1. the outgoing clip is removed over the first moments of this clip
        double d = TDur(_cur);
        double tau = seq - st[i];
        if (d > 0 && tau >= 0 && tau < d && i > 0 && Trans.TryGetValue(_cur.TransIn, out var tr)) OverlayStep(Timeline[i - 1], _cur, tau / d, tau, tr.xfade);
        else HideOverlay();

        // 2. get the next clip ready a little before the cut
        PreloadNext(i, st[i] + _cur.Length - CurrentSeqTime());
    }

    private void UnloadP2()
    {
        if (_p2 == null || _p2Src == null) return;
        _p2.Pause(); _p2.Source = null; _p2.Visibility = Visibility.Collapsed; _p2Src = null; _p2Run = false;
    }

    private void PreloadNext(int i, double left)
    {
        if (_p2 == null) return;
        if (i + 1 >= Timeline.Count) { UnloadP2(); return; }
        var next = Timeline[i + 1];
        if (Contiguous(_cur!, next)) { UnloadP2(); return; }   // same video, next frame follows: the player just keeps going
        var u = SourceUri(next);
        const double lead = 0.3;   // start the next clip a moment early (silent, hidden) so it is already running at the cut
        double inSec = next.In.TotalSeconds;
        if (left < 1.5 && _playing && _p2Src != u)
        {
            _p2Src = u; _p2Run = false; _p2Seek = TimeSpan.FromSeconds(Math.Max(0, inSec - (inSec >= lead ? lead : 0)));
            _p2.IsMuted = true; SetVol(_p2, 0); _p2.ClearFrame();
            _p2.SpeedRatio = next.Speed; _p2.Source = u; _p2.Visibility = Visibility.Visible; _p2.Opacity = 0;
            _p2.Play(); _p2.Pause();
        }
        else if (left > 3 && _p2Src != null) UnloadP2();
        if (_playing && _p2Src == u && !_p2Run && inSec >= lead && left <= lead && left > 0)
        {
            _p2Seek = null;
            _p2.Position = next.In - TimeSpan.FromSeconds(left * next.Speed);
            _p2.Play(); _p2Run = true;
        }
    }

    // One step of the transition: t = 0 (only the outgoing clip) ... 1 (only this clip).
    private void OverlayStep(Clip prev, Clip cur, double t, double tau, string kind)
    {
        var ov = _ov!;
        var u = SourceUri(prev);
        var target = prev.Out + TimeSpan.FromSeconds(tau * prev.Speed);
        if (_ovSrc != u)
        {
            // not handed over by a cut (the playhead was moved, or playback started inside the transition): load it
            _ovSrc = u; _ovRun = false; _ovSeek = target;
            ov.IsMuted = true; SetVol(ov, 0); ov.ClearFrame();
            ov.SpeedRatio = prev.Speed; ov.Source = u; ov.Visibility = Visibility.Visible; ov.Opacity = 0;
            ov.Play(); ov.Pause();
        }
        ov.Visibility = Visibility.Visible;
        if (ov.NaturalDuration.HasTimeSpan)
        {
            var last = ov.NaturalDuration.TimeSpan - TimeSpan.FromSeconds(0.15);
            if (target > last && last > TimeSpan.Zero) target = last;   // the video ends: its last picture stays
        }
        double drift = Math.Abs((ov.Position - target).TotalSeconds);
        if (_playing)
        {
            if (!ov.IsEnded)
            {
                if (!_ovRun) { _ovSeek = null; ov.Position = target; _ovRun = true; _ovSeekAt = DateTime.UtcNow; }
                else if (drift > 0.5 && (DateTime.UtcNow - _ovSeekAt).TotalSeconds > 0.8) { _ovSeek = null; ov.Position = target; _ovSeekAt = DateTime.UtcNow; }
                ov.Play();
            }
        }
        else
        {
            _ovRun = false;
            if (drift > 0.04) { _ovSeek = null; ov.Position = target; }
            ov.Pause();
        }

        // everything below is in frame coordinates, so slides and wipes look right in every format (Fit, Fill, Tall...)
        double W = Math.Max(1, FrameW), H = Math.Max(1, FrameH);
        Transform? outExtra = null, inExtra = null; Geometry? reveal = null;   // reveal = the part of the new clip that is already visible
        double outOp = 1 - t, inOp = 1;
        switch (kind)
        {
            case "fadeblack": case "fadewhite":
                if (t < .5) { inOp = 0; outOp = 1 - 2 * t; } else { outOp = 0; inOp = 2 * t - 1; }
                break;
            case "slideleft": case "smoothleft": outExtra = new TranslateTransform(-W * t, 0); inExtra = new TranslateTransform(W * (1 - t), 0); outOp = 1; break;
            case "slideright": case "smoothright": outExtra = new TranslateTransform(W * t, 0); inExtra = new TranslateTransform(-W * (1 - t), 0); outOp = 1; break;
            case "slideup": outExtra = new TranslateTransform(0, -H * t); inExtra = new TranslateTransform(0, H * (1 - t)); outOp = 1; break;
            case "slidedown": outExtra = new TranslateTransform(0, H * t); inExtra = new TranslateTransform(0, -H * (1 - t)); outOp = 1; break;
            case "wipeleft": reveal = new RectangleGeometry(new Rect(W * (1 - t), 0, W * t, H)); outOp = 1; break;
            case "wiperight": reveal = new RectangleGeometry(new Rect(0, 0, W * t, H)); outOp = 1; break;
            case "wipeup": reveal = new RectangleGeometry(new Rect(0, H * (1 - t), W, H * t)); outOp = 1; break;
            case "wipedown": reveal = new RectangleGeometry(new Rect(0, 0, W, H * t)); outOp = 1; break;
            case "wipetl": reveal = new RectangleGeometry(new Rect(0, 0, W * t, H * t)); outOp = 1; break;
            case "circleopen": case "circleclose": case "radial":
                { double r = t * Math.Sqrt(W * W + H * H) / 2; reveal = new EllipseGeometry(new Point(W / 2, H / 2), r, r); outOp = 1; break; }
            case "vertopen": reveal = new RectangleGeometry(new Rect(W * (1 - t) / 2, 0, W * t, H)); outOp = 1; break;
            case "horzopen": reveal = new RectangleGeometry(new Rect(0, H * (1 - t) / 2, W, H * t)); outOp = 1; break;
            case "rectcrop": reveal = new RectangleGeometry(new Rect(W * (1 - t) / 2, H * (1 - t) / 2, W * t, H * t)); outOp = 1; break;
            case "hlslice": case "vuslice": case "squeezeh": case "squeezev":
                reveal = new RectangleGeometry(new Rect(0, 0, W * t, H)); outOp = 1; break;
            default: break;   // fade, dissolve, zoomin, pixelize, distance...: the outgoing clip fades away
        }

        var inG = FramingFor(cur, Player);
        if (inExtra != null) inG.Children.Add(inExtra);
        Player.RenderTransform = inG; Player.Opacity = inOp;

        var outG = FramingFor(prev, ov);
        if (outExtra != null) outG.Children.Add(outExtra);
        ov.RenderTransform = outG;
        ov.Opacity = ov.HasFrame ? outOp : 0;   // never show a leftover picture of some other clip
        ov.Clip = null;
        if (reveal != null)
        {
            // the outgoing clip keeps everything that is not yet revealed. An element's Clip lives in the element's own
            // (unmoved, unzoomed) space: bring the frame-space shape back into it.
            var gm = outG.Value;
            if (gm.HasInverse)
            {
                gm.Invert();
                var m = Matrix.Identity;
                m.Translate(-W / 2, -H / 2);
                m.Append(gm);
                m.Translate(ov.ActualWidth / 2, ov.ActualHeight / 2);
                var keep = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, W, H)), reveal);
                keep.Transform = new MatrixTransform(m);
                ov.Clip = keep;
            }
        }
    }
}
