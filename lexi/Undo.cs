using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace lexi;

// Undo / redo and the effect preview (ffmpeg renders a small proxy so effects show in the player).
public partial class MainWindow
{
    private record Snap(List<Clip> Clips, int Cur, List<Caption>? Caps = null);

    private readonly List<Snap> _undo = new(), _redo = new();
    private Snap _base = new(new List<Clip>(), -1);
    private string _baseSig = "";
    private DispatcherTimer? _proxyTimer;
    private readonly HashSet<string> _rendering = new();

    private void InitUndo()
    {
        _baseSig = Sig();
        // keep temp usage small: drop preview copies older than a day
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "lexi_proxy");
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir))
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f);
        }
        catch { }
        void Later() => Dispatcher.BeginInvoke(new Action(CommitUndo), DispatcherPriority.Background);
        PreviewMouseUp += (_, _) => Later();
        PreviewKeyUp += (_, _) => Later();
        AddHandler(DragDrop.DropEvent, new DragEventHandler((_, _) => Later()), true);
        _proxyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _proxyTimer.Tick += (_, _) => { _proxyTimer!.Stop(); UpdateProxy(); };
    }

    private string Sig() => string.Join("|", Timeline.Select(c => string.Join(",",
        c.FilePath, c.In.Ticks, c.Out.Ticks, c.Speed, c.Volume, c.Brightness, c.Contrast, c.Saturation,
        c.Scale, c.Rotation, c.PosX, c.PosY, c.FlipH, c.FadeIn, c.FadeOut, c.Mute, c.FadeColor,
        c.TransIn, c.TransDur, string.Join(";", c.Effects)))) + "#" + string.Join("|", Captions.Select(c => string.Join(",", c.Text, c.Start, c.Dur, c.Size, c.Color, c.Pos, c.Font, c.Bold, c.Anim)));

    private Snap Snapshot() => new(Timeline.Select(c => c.Copy()).ToList(), _cur == null ? -1 : Timeline.IndexOf(_cur), Captions.Select(c => c.Copy()).ToList());

    private void CommitUndo()
    {
        var sig = Sig();
        if (sig == _baseSig) return;
        _undo.Add(_base);
        if (_undo.Count > 100) _undo.RemoveAt(0);
        _redo.Clear();
        _base = Snapshot(); _baseSig = sig;
    }

    private void Restore(Snap s)
    {
        SetPlaying(false);
        Timeline.Clear();
        Timeline.AddRange(s.Clips.Select(c => c.Copy()));
        if (s.Caps != null) { Captions = s.Caps.Select(c => c.Copy()).ToList(); _capSel = null; RefreshCapPanel(); }
        _base = Snapshot(); _baseSig = Sig();
        if (Timeline.Count == 0)
        {
            _cur = null; Player.Source = null; Hint.Visibility = Visibility.Visible;
            EffClipName.Text = "Select a clip on the timeline"; ProgramTab.Text = "Preview";
        }
        else SelectClip(Timeline[Math.Clamp(s.Cur, 0, Timeline.Count - 1)]);
        BuildTimeline();
        QueueProxy();
    }

    private void Undo()
    {
        CommitUndo();
        if (_undo.Count == 0) { Status.Text = "Nothing to undo."; return; }
        _redo.Add(_base);
        Restore(_undo[^1]); _undo.RemoveAt(_undo.Count - 1);
        Status.Text = "Undo";
    }

    private void Redo()
    {
        CommitUndo();
        if (_redo.Count == 0) { Status.Text = "Nothing to redo."; return; }
        _undo.Add(_base);
        var s = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        Restore(s);
        Status.Text = "Redo";
    }

    // ---------- effect preview proxy ----------
    private static string F3(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);

    private (string vf, string af)? ProxyFilters(Clip c)
    {
        var vf = new List<string>(); var af = new List<string>();
        if (c.Brightness != 0 || c.Contrast != 1 || c.Saturation != 1)
            vf.Add($"eq=brightness={F3(c.Brightness)}:contrast={F3(c.Contrast)}:saturation={F3(c.Saturation)}");
        bool compat = _compatFiles.Contains(c.FilePath);
        string pw = (PrevH[PrevQ] * 16 / 9 / 2 * 2).ToString();     // preview width from the chosen preview quality
        vf.Add($"scale='min({pw},iw)':-2,setsar=1,fps=24");   // never enlarge: a 480p video stays 480p, which is much faster
        bool any = vf.Count > 1 || compat;
        foreach (var id in c.Effects)
            if (Fx.TryGetValue(id, out var fx))
            {
                if (fx.vf != "") { vf.Add(fx.vf.Replace("%W%", pw).Replace("%H%", "-2")); any = true; }
                if (fx.af != "") { af.Add(fx.af); any = true; }
            }
        return any ? (string.Join(",", vf), string.Join(",", af)) : null;
    }

    private string? ProxyFile(Clip c)
    {
        var f = ProxyFilters(c);
        if (f == null) return null;
        var key = c.FilePath + "|" + f.Value.vf + "|" + f.Value.af;
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..12];
        var dir = Path.Combine(Path.GetTempPath(), "lexi_proxy");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, hash + ".mp4");
    }

    private Uri SourceUri(Clip c)
    {
        var p = ProxyFile(c);
        return p != null && File.Exists(p) ? new Uri(p) : new Uri(c.FilePath);
    }

    private void QueueProxy() { _proxyTimer?.Stop(); _proxyTimer?.Start(); }

    private void UpdateProxy()
    {
        if (_cur is not Clip c) return;
        EnsureProxy(c);
        SwapSource(c);
    }

    private void SwapSource(Clip c)
    {
        if (_cur != c) return;
        var uri = SourceUri(c);
        if (Player.Source == uri) return;
        var pos = Player.Position;
        _pendingSeek = pos;
        Player.Source = uri;
        Player.Play();
        if (!_playing) Player.Pause();
    }

    // videos Windows cannot play directly (AV1, VP9 ...): lexi makes one small H.264 preview copy with ffmpeg
    private readonly HashSet<string> _compatFiles = new();

    private void Player_MediaFailed(VlcView s, string message)
    {
        if (!ReferenceEquals(s, Player) || _cur is not Clip c) return;
        if (_compatFiles.Add(c.FilePath))
        {
            Status.Text = "Windows can't play this video's format directly, so lexi is making a preview copy (one time, can take a few minutes)…";
            EnsureProxy(c);
        }
        else Status.Text = "Can't play this video: " + message;
    }

    // preview quality: 0 fast (360p), 1 balanced (540p), 2 sharp (720p)
    private static int PrevQ = 1;
    private static readonly int[] PrevH = { 360, 540, 720 };
    private static readonly int[] PrevCrf = { 32, 28, 25 };

    private System.Diagnostics.Process? _proxyProc;
    private string? _proxyBusyFile;
    private readonly HashSet<string> _proxyCancelled = new();
    private bool _longNoted;

    private void EnsureProxy(Clip c)
    {
        var file = ProxyFile(c);
        var f = ProxyFilters(c);
        if (file == null || f == null || File.Exists(file)) return;
        if (c.Duration.TotalMinutes > 20 && !_compatFiles.Contains(c.FilePath))
        {
            // a preview copy of a very long video would take ages and fill the disk; the export still has every effect
            if (!_longNoted) { Status.Text = "This video is long, so effects are not previewed. They are still applied when you export."; _longNoted = true; }
            return;
        }
        if (_rendering.Contains(file)) return;
        // only one preview render at a time: stop the one for older settings
        var old = _proxyProc;
        if (old != null)
        {
            try { if (!old.HasExited) { if (_proxyBusyFile != null) _proxyCancelled.Add(_proxyBusyFile); old.Kill(true); } } catch { }
        }
        _rendering.Add(file); _proxyBusyFile = file;
        Status.Text = _compatFiles.Contains(c.FilePath) ? "Preparing a preview copy of this video…" : "Rendering effect preview…";
        var tmp = file + ".part.mp4";
        var args = $"-y -loglevel error -progress pipe:1 -nostats -threads 0 -i \"{c.FilePath}\" -sws_flags fast_bilinear -vf \"{f.Value.vf}\" " +
                   (f.Value.af != "" ? $"-af \"{f.Value.af}\" " : "") +
                   $"-c:v libx264 -preset ultrafast -crf {PrevCrf[PrevQ]} -threads 0 -c:a aac -b:a 64k -ar 44100 -ac 2 \"{tmp}\"";
        double totalSec = Math.Max(1, c.Duration.TotalSeconds);
        bool isCompat = _compatFiles.Contains(c.FilePath);
        Task.Run(() =>
        {
            try
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FfPath(), args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true })!;
                _proxyProc = p;
                try { p.PriorityClass = isCompat ? System.Diagnostics.ProcessPriorityClass.Normal : System.Diagnostics.ProcessPriorityClass.BelowNormal; } catch { }   // keep the editor responsive
                p.ErrorDataReceived += (_, _) => { };
                p.BeginErrorReadLine();
                var lastUi = DateTime.MinValue; string? line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    if (!(line.StartsWith("out_time_us=") || line.StartsWith("out_time_ms="))) continue;
                    if (!long.TryParse(line[(line.IndexOf('=') + 1)..], out long us) || us < 0) continue;
                    if (DateTime.UtcNow - lastUi < TimeSpan.FromSeconds(1)) continue;
                    lastUi = DateTime.UtcNow;
                    int pct = (int)Math.Min(99, us / 1e6 / totalSec * 100);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_proxyBusyFile != file) return;
                        PrepBar.Visibility = Visibility.Visible; PrepBar.Value = pct;
                        Status.Text = (isCompat ? "Preparing a preview copy of this video… " : "Rendering effect preview… ") + pct + "%  (you can keep editing the timeline meanwhile)";
                    }));
                }
                p.WaitForExit();
                if (p.ExitCode != 0) { try { File.Delete(tmp); } catch { } return _proxyCancelled.Contains(file) ? "" : "ffmpeg failed"; }
                try { File.Move(tmp, file, true); } catch { return "move failed"; }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            _rendering.Remove(file);
            if (_proxyBusyFile == file) { _proxyBusyFile = null; PrepBar.Value = 0; PrepBar.Visibility = Visibility.Collapsed; }
            _proxyCancelled.Remove(file);
            if (t.Result == "") return;                       // replaced by a newer render
            if (t.Result != null) { Status.Text = "Effect preview failed: " + t.Result; return; }
            Status.Text = "Effect preview ready.";
            if (_cur is Clip cur) SwapSource(cur);
        }));
    }

    private static string? _ffPath;
    private static string FfPath()
    {
        if (_ffPath != null && File.Exists(_ffPath)) return _ffPath;
        var cands = new List<string> { Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"), Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe") };
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            try { cands.Add(Path.Combine(d.Trim('"'), "ffmpeg.exe")); } catch { }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        cands.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"));
        cands.Add(@"C:\ffmpeg\bin\ffmpeg.exe");
        cands.Add(@"C:\Program Files\ffmpeg\bin\ffmpeg.exe");
        try
        {
            var pk = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(pk))
                cands.AddRange(Directory.GetFiles(pk, "ffmpeg.exe", SearchOption.AllDirectories));
        }
        catch { }
        _ffPath = cands.FirstOrDefault(File.Exists) ?? "ffmpeg";
        return _ffPath;
    }
}
