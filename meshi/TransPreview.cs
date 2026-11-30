using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace lexi;

// Shows the transition in the preview: the next clip is played on top of the current one during the last
// TransDur seconds, revealed the way the chosen transition does it (fade, wipe, slide, circle...).
public partial class MainWindow
{
    private MediaElement? _p2;
    private Uri? _p2Src;
    private TimeSpan? _p2Seek;

    private void InitTransPreview()
    {
        Player.ScrubbingEnabled = true;   // paused seeks now draw the new frame
        if (Player.Parent is not Grid g) return;
        _p2 = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual,
            IsMuted = true, ScrubbingEnabled = true, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        _p2.MediaOpened += Player_MediaOpened;
        _p2.MediaEnded += Player_MediaEnded;
        _p2.MediaFailed += Player_MediaFailed;
        g.Children.Insert(g.Children.IndexOf(Player) + 1, _p2);
    }

    // Seconds at the start of a clip that were already shown during the transition from the previous clip.
    private double Skip(Clip c)
    {
        int i = Timeline.IndexOf(c);
        if (i <= 0 || c.TransIn == "" || !Trans.ContainsKey(c.TransIn)) return 0;
        return Math.Max(0.04, Math.Min(c.TransDur, Math.Min(Timeline[i - 1].Length, c.Length) / 2));
    }

    private bool _p2Run;
    private DateTime _p2Hold = DateTime.MinValue;
    private TimeSpan _p2HoldTarget;

    // When playback crosses the cut, keep the incoming clip fully shown for a moment so the main player
    // (which still has to seek) can't flash one frame of the outgoing clip.
    private void HoldP2(Clip next)
    {
        if (_p2 == null || _p2.Visibility != Visibility.Visible || next.TransIn == "" || !_playing) return;
        _p2.Clip = null; _p2.RenderTransform = null; _p2.Opacity = 1; Player.Opacity = 1;
        _p2.Play();
        _p2Hold = DateTime.UtcNow.AddSeconds(2);   // safety limit
        _p2HoldTarget = next.In + TimeSpan.FromSeconds(Skip(next) * next.Speed);
    }

    // Seamless cut: the second player already has the next clip loaded (and, during a transition, playing),
    // so it simply becomes the main player. No seek, so no stall.
    private bool TrySwap(Clip next)
    {
        if (_p2 == null || !_playing || _p2Src == null || _p2Src != SourceUri(next) || _p2.Visibility != Visibility.Visible) return false;
        if (Player.Parent is not Grid g) return false;
        var old = Player; var neu = _p2;
        Player = neu; _p2 = old;
        Player.IsMuted = false; Player.Opacity = 1; Player.Clip = null; Player.RenderTransform = null;
        _p2.IsMuted = true; _p2.Pause(); _p2.Opacity = 0; _p2.Clip = null; _p2.RenderTransform = null;
        _p2.Visibility = Visibility.Collapsed; _p2.Source = null;
        _p2Src = null; _p2Run = false; _p2Hold = DateTime.MinValue; _p2Seek = null;
        g.Children.Remove(Player); g.Children.Remove(_p2);
        g.Children.Insert(0, Player); g.Children.Insert(1, _p2);
        Player.Play();
        return true;
    }

    // True when the next clip simply continues the same video at the same speed: no seek or swap is needed.
    private bool Contiguous(Clip a, Clip b) =>
        b.TransIn == "" && SourceUri(a) == SourceUri(b) && Math.Abs(a.Speed - b.Speed) < 0.001 &&
        Math.Abs((b.In - a.Out).TotalSeconds) < 0.1;

    private void HideP2()
    {
        _p2Run = false;
        Player.Opacity = 1;
        if (_p2 == null) return;
        _p2.Pause();
        _p2.Clip = null; _p2.RenderTransform = null;
        if (_p2.Visibility == Visibility.Visible) _p2.Opacity = 0;   // stays loaded (preloaded) but invisible
    }

    private void TransitionTick()
    {
        if (DateTime.UtcNow < _p2Hold)
        {
            // keep the incoming clip on top until the main player has really started playing from the new spot
            if (Player.Position < _p2HoldTarget + TimeSpan.FromSeconds(0.35 * Math.Max(0.5, Player.SpeedRatio))) return;
            _p2Hold = DateTime.MinValue;
        }
        if (_p2 == null || _cur == null) { HideP2(); return; }
        int i = Timeline.IndexOf(_cur);
        if (i < 0 || i + 1 >= Timeline.Count) { HideP2(); return; }
        var next = Timeline[i + 1];
        if (next.TransIn == "" || !Trans.TryGetValue(next.TransIn, out var tr))
        {
            Player.Opacity = 1; _p2.Opacity = 0; _p2.Clip = null; _p2.RenderTransform = null;
            double left = Starts()[i] + _cur.Length - CurrentSeqTime();
            if (Contiguous(_cur, next))
            {   // same video, next frame follows: the player just keeps going, nothing to prepare
                if (_p2Src != null) { _p2.Pause(); _p2.Source = null; _p2.Visibility = Visibility.Collapsed; _p2Src = null; _p2Run = false; }
                return;
            }
            var u = SourceUri(next);
            const double lead = 0.3;   // start the next clip a moment early (muted, hidden) so it is already running at the cut
            double inSec = next.In.TotalSeconds;
            if (left < 1.5 && _playing && _p2Src != u)
            {
                _p2Src = u; _p2Run = false; _p2Seek = TimeSpan.FromSeconds(Math.Max(0, inSec - (inSec >= lead ? lead : 0)));
                _p2.SpeedRatio = next.Speed; _p2.Source = u; _p2.Visibility = Visibility.Visible; _p2.Opacity = 0;
                _p2.Play(); _p2.Pause();
            }
            else if (left > 3 && _p2Src != null) { _p2.Pause(); _p2.Source = null; _p2.Visibility = Visibility.Collapsed; _p2Src = null; _p2Run = false; }
            if (_playing && _p2Src == u && !_p2Run && inSec >= lead && left <= lead && left > 0)
            {
                _p2.Position = next.In - TimeSpan.FromSeconds(left * next.Speed);
                _p2.Play(); _p2Run = true;
            }
            return;
        }

        double d = Skip(next);
        double end = Starts()[i] + _cur.Length;
        double seq = CurrentSeqTime();
        double t = (seq - (end - d)) / d;

        // preload the next clip a little before the blend so it is ready (no stutter at the start)
        var uri = SourceUri(next);
        double pre = seq - (end - d);
        if (pre > -1.5 && _p2Src != uri)
        {
            _p2Src = uri; _p2Seek = next.In; _p2.SpeedRatio = next.Speed; _p2.Source = uri; _p2.Visibility = Visibility.Visible; _p2.Opacity = 0;
            _p2.Play(); _p2.Pause(); _p2Run = false;
        }
        if (pre <= 0 || t > 1) { HideP2(); return; }

        _p2.Visibility = Visibility.Visible;
        var target = next.In + TimeSpan.FromSeconds(t * d * next.Speed);
        double drift = Math.Abs((_p2.Position - target).TotalSeconds);
        if (_playing)
        {
            if (!_p2Run) { _p2.Position = target; _p2Run = true; }
            else if (drift > 0.5) _p2.Position = target;
            _p2.Play();
        }
        else
        {
            _p2Run = false;
            if (drift > 0.04) _p2.Position = target;
            _p2.Pause();
        }

        double W = Math.Max(1, _p2.ActualWidth), H = Math.Max(1, _p2.ActualHeight);
        _p2.Clip = null; _p2.RenderTransform = null; _p2.Opacity = 1; Player.Opacity = 1;
        switch (tr.xfade)
        {
            case "fadeblack": case "fadewhite":
                if (t < .5) { Player.Opacity = 1 - 2 * t; _p2.Opacity = 0; } else { Player.Opacity = 0; _p2.Opacity = 2 * t - 1; }
                break;
            case "slideleft": case "smoothleft": _p2.RenderTransform = new TranslateTransform(W * (1 - t), 0); break;
            case "slideright": case "smoothright": _p2.RenderTransform = new TranslateTransform(-W * (1 - t), 0); break;
            case "slideup": _p2.RenderTransform = new TranslateTransform(0, H * (1 - t)); break;
            case "slidedown": _p2.RenderTransform = new TranslateTransform(0, -H * (1 - t)); break;
            case "wipeleft": _p2.Clip = new RectangleGeometry(new Rect(W * (1 - t), 0, W * t, H)); break;
            case "wiperight": _p2.Clip = new RectangleGeometry(new Rect(0, 0, W * t, H)); break;
            case "wipeup": _p2.Clip = new RectangleGeometry(new Rect(0, H * (1 - t), W, H * t)); break;
            case "wipedown": _p2.Clip = new RectangleGeometry(new Rect(0, 0, W, H * t)); break;
            case "wipetl": _p2.Clip = new RectangleGeometry(new Rect(0, 0, W * t, H * t)); break;
            case "circleopen": case "circleclose": case "radial":
                _p2.Clip = new EllipseGeometry(new Point(W / 2, H / 2), t * Math.Sqrt(W * W + H * H) / 2, t * Math.Sqrt(W * W + H * H) / 2); break;
            case "vertopen": _p2.Clip = new RectangleGeometry(new Rect(W * (1 - t) / 2, 0, W * t, H)); break;
            case "horzopen": _p2.Clip = new RectangleGeometry(new Rect(0, H * (1 - t) / 2, W, H * t)); break;
            case "rectcrop": _p2.Clip = new RectangleGeometry(new Rect(W * (1 - t) / 2, H * (1 - t) / 2, W * t, H * t)); break;
            case "hlslice": case "vuslice": case "squeezeh": case "squeezev":
                _p2.Clip = new RectangleGeometry(new Rect(0, 0, W * t, H)); break;
            case "zoomin": _p2.RenderTransform = new ScaleTransform(Math.Max(.01, t), Math.Max(.01, t)); _p2.Opacity = t; break;
            default: _p2.Opacity = t; break;   // fade, dissolve, pixelize, distance...
        }
    }
}
