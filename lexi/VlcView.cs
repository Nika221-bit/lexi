using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace lexi;

// A video picture that plays almost any format (AV1, VP9, HEVC...) without converting it first.
// It looks like MediaElement from the outside (Source, Position, Play, Pause...), so the editor code barely changes.
// Frames are copied into a bitmap, so the picture can be moved, zoomed, clipped and faded like any WPF element.
public class VlcView : Image
{
    private static LibVLC? _lib;
    private static LibVLC Lib
    {
        get
        {
            if (_lib == null)
            {
                Core.Initialize();
                _lib = new LibVLC("--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--quiet", "--file-caching=300");
            }
            return _lib;
        }
    }

    private VlcPlayer? _mp;
    private Media? _media;
    private bool _wantPlay;
    private bool _opened;
    private TimeSpan? _pendingPos;
    private Uri? _source;
    private TimeSpan _setPos; private DateTime? _setAt;   // the last jump: the player needs a moment to report the new time

    // frame buffer shared with the decoder thread
    private IntPtr _buf = IntPtr.Zero;
    private int _bw, _bh, _bytes;
    private readonly object _bufLock = new();
    private int _renderQueued;
    private WriteableBitmap? _bmp;

    public event RoutedEventHandler? MediaOpened;
    public event RoutedEventHandler? MediaEnded;
    public event Action<VlcView, string>? MediaFailed;

    public ImageSource? Frame => base.Source;

    public bool ScrubbingEnabled { get; set; }
    public int NaturalVideoWidth { get; private set; }
    public int NaturalVideoHeight { get; private set; }
    private double _speed = 1, _volume = 1;
    private bool _muted;

    // WPF normally cuts a picture that is bigger than its slot to the slot's size *before* it is moved or zoomed,
    // which chopped the edges off. The preview frame does the cropping instead, so no cut here.
    protected override Geometry? GetLayoutClip(Size layoutSlotSize) => null;

    public VlcView()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);
        Dispatcher.ShutdownStarted += (_, _) => Release();
    }

    private VlcPlayer Mp
    {
        get
        {
            if (_mp != null) return _mp;
            _mp = new VlcPlayer(Lib);
            _mp.SetVideoFormatCallbacks(OnFormat, OnCleanup);
            _mp.SetVideoCallbacks(OnLock, OnUnlock, OnDisplay);
            _mp.Playing += (_, _) => Dispatcher.BeginInvoke(new Action(Opened));
            _mp.EndReached += (_, _) => Dispatcher.BeginInvoke(new Action(() => MediaEnded?.Invoke(this, new RoutedEventArgs())));
            _mp.EncounteredError += (_, _) => Dispatcher.BeginInvoke(new Action(() => MediaFailed?.Invoke(this, "This video could not be opened.")));
            ApplyAudio();
            return _mp;
        }
    }

    // ----- MediaElement-like API -----
    public new Uri? Source
    {
        get => _source;
        set
        {
            _source = value;
            _opened = false; _pendingPos = null; _setAt = null; NaturalVideoWidth = NaturalVideoHeight = 0;
            var old = _media;
            try { _mp?.Stop(); } catch { }          // the old picture must really stop before a new one starts
            if (value == null)
            {
                try { if (_mp != null) _mp.Media = null; } catch { }
                old?.Dispose(); _media = null;
                return;
            }
            _media = value.IsFile ? new Media(Lib, value.LocalPath, FromType.FromPath) : new Media(Lib, value);
            Mp.Media = _media;
            ApplyAudio();
            _framed = false;
            _wantPlay = false;
            old?.Dispose();
        }
    }

    public void Play()
    {
        _wantPlay = true;
        if (_mp == null || _media == null) return;
        var st = _mp.State;
        if (st == VLCState.Paused) _mp.SetPause(false);
        else if (st == VLCState.Ended || st == VLCState.Stopped || st == VLCState.NothingSpecial || st == VLCState.Error)
        {
            _opened = false;
            ApplyAudio();
            _mp.Play();
        }
    }

    public void Pause()
    {
        _wantPlay = false;
        if (_mp == null) return;
        var st = _mp.State;
        if (st == VLCState.Playing) _mp.SetPause(true);
    }

    public TimeSpan Position
    {
        get
        {
            if (_pendingPos is TimeSpan p) return p;
            if (_mp == null) return TimeSpan.Zero;
            if (_setAt is DateTime t0)
            {
                double el = (DateTime.UtcNow - t0).TotalSeconds;
                if (el < 0.5) return _setPos + TimeSpan.FromSeconds(_mp.State == VLCState.Playing ? el * _speed : 0);
                _setAt = null;
            }
            return TimeSpan.FromMilliseconds(Math.Max(0, _mp.Time));
        }
        set
        {
            if (_mp == null) { _pendingPos = value; return; }
            var st = _mp.State;
            if (!_opened || st == VLCState.Opening || st == VLCState.Buffering) { _pendingPos = value; return; }
            _pendingPos = null;
            if (st == VLCState.Ended || st == VLCState.Stopped)
            {
                _pendingPos = value;   // restart, then jump when it plays
                _opened = false;
                ApplyAudio();
                _mp.Play();
                return;
            }
            _mp.Time = (long)value.TotalMilliseconds;
            _setPos = value; _setAt = DateTime.UtcNow;
        }
    }

    public Duration NaturalDuration
    {
        get
        {
            long len = _mp?.Length ?? -1;
            return len > 0 ? new Duration(TimeSpan.FromMilliseconds(len)) : Duration.Automatic;
        }
    }

    public double SpeedRatio
    {
        get => _speed;
        set { _speed = Math.Clamp(value, 0.1, 8); try { _mp?.SetRate((float)_speed); } catch { } }
    }

    public double Volume
    {
        get => _volume;
        set { value = Math.Clamp(value, 0, 1); if (Math.Abs(value - _volume) < 1e-4) return; _volume = value; ApplyAudio(); }
    }

    public bool IsMuted
    {
        get => _muted;
        set { if (value == _muted) return; _muted = value; ApplyAudio(); }
    }

    private void ApplyAudio()
    {
        if (_mp == null) return;
        // a muted picture is also set to volume 0, so not even a short burst of sound can leak while it starts up
        try { _mp.Mute = _muted; _mp.Volume = _muted ? 0 : (int)Math.Round(_volume * 100); } catch { }
    }

    // Makes sure the sound really is what it should be (the player can lose its mute / volume when it switches video).
    public void SyncAudio()
    {
        if (_mp == null) return;
        try
        {
            int want = _muted ? 0 : (int)Math.Round(_volume * 100);
            if (_mp.Mute != _muted || _mp.Volume != want) { _mp.Mute = _muted; _mp.Volume = want; }
        }
        catch { }
    }

    public bool IsEnded => _mp != null && _mp.State == VLCState.Ended;

    private bool _framed;
    public bool HasFrame => _framed;

    // Forget the last picture (a reused player would otherwise show the previous clip for a moment).
    public void ClearFrame()
    {
        lock (_bufLock) { _bmp = null; }
        _framed = false;
        base.Source = null;
    }

    private void Opened()
    {
        if (_opened) return;
        _opened = true;
        try { if (Math.Abs(_speed - 1) > 1e-6) _mp?.SetRate((float)_speed); } catch { }
        ApplyAudio();
        MediaOpened?.Invoke(this, new RoutedEventArgs());
        if (_pendingPos is TimeSpan p) { _pendingPos = null; try { if (_mp != null) { _mp.Time = (long)p.TotalMilliseconds; _setPos = p; _setAt = DateTime.UtcNow; } } catch { } }
        if (!_wantPlay) { try { _mp?.SetPause(true); } catch { } }
    }

    // ----- video frames -----
    private uint OnFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        int ow = (int)width, oh = (int)height;
        NaturalVideoWidth = ow; NaturalVideoHeight = oh;
        // never decode into a picture bigger than the preview needs (keeps memory and processor use low)
        double k = Math.Min(1.0, 960.0 / Math.Max(ow, oh));
        int w = Math.Max(16, (int)(ow * k) / 2 * 2), h = Math.Max(16, (int)(oh * k) / 2 * 2);
        Marshal.Copy(new byte[] { (byte)'B', (byte)'G', (byte)'R', (byte)'A' }, 0, chroma, 4);
        width = (uint)w; height = (uint)h; pitches = (uint)(w * 4); lines = (uint)h;
        lock (_bufLock)
        {
            if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf);
            _bw = w; _bh = h; _bytes = w * h * 4;
            _buf = Marshal.AllocHGlobal(_bytes);
        }
        return 1;
    }

    private void OnCleanup(ref IntPtr opaque) { }

    private IntPtr OnLock(IntPtr opaque, IntPtr planes)
    {
        Monitor.Enter(_bufLock);
        Marshal.WriteIntPtr(planes, _buf);
        return IntPtr.Zero;
    }

    private void OnUnlock(IntPtr opaque, IntPtr picture, IntPtr planes) => Monitor.Exit(_bufLock);

    private void OnDisplay(IntPtr opaque, IntPtr picture)
    {
        if (Interlocked.Exchange(ref _renderQueued, 1) == 0)
            Dispatcher.BeginInvoke(new Action(Render), System.Windows.Threading.DispatcherPriority.Render);
    }

    private void Render()
    {
        Interlocked.Exchange(ref _renderQueued, 0);
        lock (_bufLock)
        {
            if (_buf == IntPtr.Zero || _bw <= 0 || _bh <= 0) return;
            if (_bmp == null || _bmp.PixelWidth != _bw || _bmp.PixelHeight != _bh)
            {
                _bmp = new WriteableBitmap(_bw, _bh, 96, 96, PixelFormats.Bgra32, null);
                base.Source = _bmp;
            }
            _bmp.WritePixels(new Int32Rect(0, 0, _bw, _bh), _buf, _bytes, _bw * 4);
            _framed = true;
        }
    }

    public void Release()
    {
        try { _mp?.Stop(); } catch { }
        try { _media?.Dispose(); } catch { }
        _media = null;
        var mp = _mp; _mp = null;
        if (mp != null) System.Threading.Tasks.Task.Run(() => { try { mp.Dispose(); } catch { } });
    }
}
