using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

namespace lexi;

// Automatic captions: listens to the audio of every clip with whisper.cpp (small offline speech engine,
// downloaded once into %LOCALAPPDATA%\lexi\whisper) and turns the speech into caption blocks.
public partial class MainWindow
{
    private const string WhisperZipUrl = "https://github.com/ggml-org/whisper.cpp/releases/download/v1.8.2/whisper-bin-x64.zip";
    private static readonly (string file, int mb)[] AsrModels =
    {
        ("ggml-base-q5_1.bin", 60), ("ggml-small-q5_1.bin", 190), ("ggml-medium-q5_0.bin", 540)
    };
    private static string ModelUrl(string file) => "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + file;
    private (string file, int mb) CurModel => AsrModels[Math.Clamp(AccBox.SelectedIndex, 0, AsrModels.Length - 1)];
    private string CurLang => (LangBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "auto";

    // languages the small "fast" model hardly understands: suggest a better one
    private void LangBox_Changed(object s, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (AccBox == null) return;
        if (CurLang is "ka" or "hy" or "az" && AccBox.SelectedIndex == 0)
        {
            AccBox.SelectedIndex = 1;
            Status.Text = "Accuracy set to Better: this language is not recognised well by the Fast one.";
        }
    }
    private bool _autoBusy;

    private static string WhisperDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "lexi", "whisper");

    private static string? FindWhisperExe()
    {
        try
        {
            if (!Directory.Exists(WhisperDir)) return null;
            return Directory.GetFiles(WhisperDir, "whisper-cli.exe", SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { return null; }
    }

    private async Task Download(string url, string dest, string label)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        var part = dest + ".part";
        await using (var src = await resp.Content.ReadAsStreamAsync())
        await using (var dst = File.Create(part))
        {
            var buf = new byte[81920]; long done = 0; int n; var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(300))
                {
                    last = DateTime.UtcNow;
                    Status.Text = total > 0 ? $"Downloading {label}… {done * 100 / total}%" : $"Downloading {label}… {done / 1048576} MB";
                }
            }
        }
        File.Move(part, dest, true);
    }

    private async void AutoCaptions_Click(object s, RoutedEventArgs e)
    {
        if (_autoBusy) return;
        if (Timeline.Count == 0) { Status.Text = "Add a clip to the timeline first."; return; }
        _autoBusy = true;
        SetPlaying(false);
        try
        {
            // 1. speech engine + model (first use only)
            var exe = FindWhisperExe();
            var (modelFile, modelMb) = CurModel;
            var lang = CurLang;
            var model = Path.Combine(WhisperDir, modelFile);
            if (exe == null || !File.Exists(model))
            {
                var ask = MessageBox.Show(this,
                    "Automatic captions need an offline speech engine" + (exe == null ? " (about 65 MB)" : "") + " and a language model (about " + modelMb + " MB). Both are downloaded once.\n\nAfter that everything runs on your computer, nothing is uploaded.\n\nDownload now?",
                    "Automatic captions", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ask != MessageBoxResult.Yes) { Status.Text = "Automatic captions cancelled."; return; }
                Directory.CreateDirectory(WhisperDir);
                if (exe == null)
                {
                    var zip = Path.Combine(WhisperDir, "engine.zip");
                    await Download(WhisperZipUrl, zip, "speech engine");
                    await Task.Run(() => ZipFile.ExtractToDirectory(zip, WhisperDir, true));
                    try { File.Delete(zip); } catch { }
                    exe = FindWhisperExe();
                    if (exe == null) { MessageBox.Show(this, "The speech engine download did not contain whisper-cli.exe.", "Automatic captions"); return; }
                }
                if (!File.Exists(model)) await Download(ModelUrl(modelFile), model, "speech model");
            }

            // 2. listen to every clip
            var clips = Timeline.Select(c => c.Copy()).ToList();
            var starts = new double[clips.Count]; double acc = 0;
            for (int i = 0; i < clips.Count; i++) { starts[i] = acc; acc += clips[i].Length; }
            var tmp = Path.Combine(Path.GetTempPath(), "lexi_asr_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            var words = new List<(double t0, double t1, string text, int clip)>();
            string? problem = null;
            await Task.Run(() =>
            {
                for (int i = 0; i < clips.Count; i++)
                {
                    var c = clips[i];
                    if (c.Mute) continue;
                    Dispatcher.Invoke(() => Status.Text = $"Listening… clip {i + 1} of {clips.Count}");
                    var wav = Path.Combine(tmp, $"c{i}.wav");
                    var inv = CultureInfo.InvariantCulture;
                    string af = c.Speed != 1 ? $"-af atempo={c.Speed.ToString("0.###", inv)} " : "";
                    var err = Ffmpeg($"-y -ss {c.In.TotalSeconds.ToString("0.###", inv)} -to {c.Out.TotalSeconds.ToString("0.###", inv)} -i \"{c.FilePath}\" -vn -ac 1 -ar 16000 {af}-c:a pcm_s16le \"{wav}\"");
                    if (err != null || !File.Exists(wav)) continue;          // clip without sound
                    var outBase = Path.Combine(tmp, $"c{i}");
                    int threads = Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
                    try
                    {
                        var psi = new ProcessStartInfo(exe!, $"-m \"{model}\" -f \"{wav}\" -l {lang} -osrt -of \"{outBase}\" -ml 1 -sow -t {threads}")
                        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                        using var p = Process.Start(psi)!;
                        p.OutputDataReceived += (_, _) => { }; p.ErrorDataReceived += (_, _) => { };
                        p.BeginOutputReadLine(); p.BeginErrorReadLine();
                        p.WaitForExit();
                    }
                    catch (Exception ex) { problem = ex.Message; break; }
                    var srt = outBase + ".srt";
                    if (!File.Exists(srt)) continue;
                    foreach (var (t0, t1, text) in ParseSrt(File.ReadAllText(srt, Encoding.UTF8)))
                    {
                        if (t0 >= c.Length) continue;
                        words.Add((starts[i] + t0, starts[i] + Math.Min(t1, c.Length), text, i));
                    }
                }
            });
            try { Directory.Delete(tmp, true); } catch { }

            if (problem != null) { MessageBox.Show(this, "The speech engine could not start:\n" + problem, "Automatic captions"); Status.Text = "Automatic captions failed."; return; }
            _asrWords = words;
            int made = RegroupAuto();
            CommitUndo();
            Status.Text = made == 0 ? "No speech found in the clips." : $"Added {made} captions. Change \"Words per caption\" to re-split them, or click one to fix a word.";
        }
        catch (Exception ex)
        {
            Status.Text = "Automatic captions failed.";
            MessageBox.Show(this, ex.Message, "Automatic captions");
        }
        finally { _autoBusy = false; }
    }

    private List<(double t0, double t1, string text, int clip)> _asrWords = new();

    // groups the recognised words into captions of N words (breaks at clip cuts and at pauses)
    private int RegroupAuto()
    {
        int n = Math.Max(1, (int)AutoWordsSlider.Value);
        var style = Captions.FirstOrDefault(c => c.Auto) ?? Captions.LastOrDefault() ?? new Caption();
        Captions.RemoveAll(c => c.Auto);
        var cur = new List<(double t0, double t1, string text, int clip)>();
        int made = 0;
        void Flush()
        {
            if (cur.Count == 0) return;
            double s = cur[0].t0, e = cur[^1].t1;
            Captions.Add(new Caption
            {
                Text = string.Join(" ", cur.Select(w => w.text)), Start = s, Dur = Math.Max(0.4, e - s), Auto = true,
                Font = style.Font, Bold = style.Bold, Color = style.Color, Size = style.Size, Pos = style.Pos
            });
            made++; cur.Clear();
        }
        foreach (var w in _asrWords)
        {
            if (cur.Count > 0 && (cur.Count >= n || w.clip != cur[^1].clip || w.t0 - cur[^1].t1 > 1.2)) Flush();
            cur.Add(w);
        }
        Flush();
        _capShown = null; _capSel = null; RefreshCapPanel();
        BuildTimeline(); UpdateCaption(CurrentSeqTime());
        return made;
    }

    private void AutoWords_Changed(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AutoWordsLbl == null) return;
        AutoWordsLbl.Text = ((int)AutoWordsSlider.Value).ToString();
        if (_ready && !_autoBusy && _asrWords.Count > 0) RegroupAuto();
    }

    private static IEnumerable<(double t0, double t1, string text)> ParseSrt(string srt)
    {
        var rx = new Regex(@"(\d+):(\d+):(\d+)[,.](\d+)\s*-->\s*(\d+):(\d+):(\d+)[,.](\d+)\s*\r?\n(.*?)(?=\r?\n\r?\n|\z)", RegexOptions.Singleline);
        double T(Match m, int g) => int.Parse(m.Groups[g].Value) * 3600 + int.Parse(m.Groups[g + 1].Value) * 60 + int.Parse(m.Groups[g + 2].Value)
                                    + int.Parse(m.Groups[g + 3].Value.PadRight(3, '0')[..3]) / 1000.0;
        foreach (Match m in rx.Matches(srt))
        {
            var text = Regex.Replace(m.Groups[9].Value, @"\s*\r?\n\s*", " ").Trim();
            if (text.Length == 0) continue;
            if ((text.StartsWith('[') && text.EndsWith(']')) || (text.StartsWith('(') && text.EndsWith(')')) || (text.StartsWith('*') && text.EndsWith('*'))) continue;   // [MUSIC], (silence)
            yield return (T(m, 1), T(m, 5), text);
        }
    }
}
