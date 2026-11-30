using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace lexi;

// Saving and opening projects: one small .lexi file (text) with the clips, captions and format.
// The videos themselves stay where they are; the project only remembers where they are.
public class ProjectFile
{
    public int Version { get; set; } = 1;
    public List<Clip> Library { get; set; } = new();
    public List<Clip> Clips { get; set; } = new();
    public List<Caption> Captions { get; set; } = new();
    public string Ratio { get; set; } = "16:9";
    public int Quality { get; set; } = 720;
    public int Mode { get; set; }
    public int Current { get; set; }
}

public partial class MainWindow
{
    private string? _projPath;
    private static readonly JsonSerializerOptions ProjJson = new() { IncludeFields = true, WriteIndented = true };

    private void SetProjectTitle() => Title = "Lexi – " + (_projPath == null ? "Video Editor" : Path.GetFileNameWithoutExtension(_projPath));

    private void SaveProject_Click(object s, RoutedEventArgs e) => SaveProject(false);

    private void SaveProject(bool askPath)
    {
        try
        {
            if (askPath || _projPath == null)
            {
                var dlg = new SaveFileDialog { Filter = "lexi project (*.lexi)|*.lexi", DefaultExt = ".lexi", FileName = _projPath == null ? "my project" : Path.GetFileName(_projPath) };
                if (dlg.ShowDialog(this) != true) return;
                _projPath = dlg.FileName;
            }
            var p = new ProjectFile
            {
                Library = Bin.Select(c => c.Copy()).ToList(),
                Clips = Timeline.Select(c => c.Copy()).ToList(),
                Captions = Captions.Select(c => c.Copy()).ToList(),
                Ratio = ExRatio, Quality = ExQ, Mode = ExMode,
                Current = _cur == null ? 0 : Math.Max(0, Timeline.IndexOf(_cur))
            };
            var tmp = _projPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(p, ProjJson));
            File.Move(tmp, _projPath, true);
            SetProjectTitle();
            Status.Text = "Project saved: " + _projPath;
        }
        catch (Exception ex) { MessageBox.Show(this, "The project could not be saved:\n" + ex.Message, "Save project"); }
    }

    private void OpenProject_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "lexi project (*.lexi)|*.lexi" };
        if (dlg.ShowDialog(this) != true) return;
        OpenProject(dlg.FileName);
    }

    private void OpenProject(string path)
    {
        ProjectFile? p;
        try { p = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), ProjJson); }
        catch (Exception ex) { MessageBox.Show(this, "This project file could not be read:\n" + ex.Message, "Open project"); return; }
        if (p == null) { MessageBox.Show(this, "This project file is empty.", "Open project"); return; }

        var missing = new List<string>();
        bool Ok(Clip c) { if (File.Exists(c.FilePath)) return true; if (!missing.Contains(c.FilePath)) missing.Add(c.FilePath); return false; }
        var clips = p.Clips.Where(Ok).ToList();
        var lib = p.Library.Where(c => File.Exists(c.FilePath)).ToList();

        SetPlaying(false);
        SetExport(p.Quality, p.Ratio);
        ExMode = p.Mode is >= 0 and <= 2 ? p.Mode : 0;
        UpdateSizeButtons(); SaveSettings(); ApplyPreviewFrame();

        Bin.Clear();
        foreach (var c in lib) Bin.Add(c);
        Restore(new Snap(clips, Math.Clamp(p.Current, 0, Math.Max(0, clips.Count - 1)), p.Captions));
        _undo.Clear(); _redo.Clear(); _base = Snapshot(); _baseSig = Sig();
        _projPath = path;
        SetProjectTitle();
        Status.Text = missing.Count == 0 ? "Project opened." : "Project opened, but " + missing.Count + " video file(s) were not found and were left out.";
        if (missing.Count > 0)
            MessageBox.Show(this, "These videos were moved or deleted, so they were left out:\n\n" + string.Join("\n", missing.Take(8)), "Open project");
    }
}
