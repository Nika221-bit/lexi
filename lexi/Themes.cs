using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace lexi;

// Themes + settings popup (theme list, export size)
public partial class MainWindow
{
    private static readonly string[] ThemeKeys =
    {
        "Bg","Panel","Inset","Card","Control","Control2","Text","TextSoft","Dim","Accent","AccentSoft","OnAccent",
        "Danger","ThumbHover","Scroll","TrackA","TrackB","ClipVideo","ClipAudio","Playhead"
    };

    private static readonly Dictionary<string, string[]> Themes = new()
    {
        ["Clay"]     = "1C1A17,262320,1F1D1A,2E2A26,3A3530,443E37,E8E2D6,CFC8BA,8C8478,D08A4E,E0A670,1C1A17,7A3B30,F3E3CF,5C554C,25221F,2B2824,A86842,6B825E,E2674A".Split(','),
        ["Graphite"] = "17181A,222427,1B1C1F,2A2D31,363A3F,41464C,E6E8EB,C3C7CD,868C94,7FA6C9,A3C0DA,15181B,8A4040,EEF3F8,565B62,1F2124,25282B,5C7F9F,6F8E7F,E8B64C".Split(','),
        ["Forest"]   = "141A16,1C241F,171D19,232D27,2E3A33,3A483F,E2E8DC,BCC7B5,7E8C78,9DB86A,B8CD87,141A16,8A4538,EEF5DD,4B5A50,181F1B,1E2621,5E7F4F,587A82,E0B25A".Split(','),
        ["Paper"]    = "E9E4DA,F6F2EA,FBF9F4,EDE7DB,DDD5C6,CFC6B4,2B2722,4A443B,8A8274,B5562B,C9703F,FFFFFF,C95F4F,FFFFFF,B8AE9C,E4DED2,ECE6DA,C07A50,8FA882,B3342A".Split(','),
    };

    private static string SettingsFile => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lexi", "settings.txt");

    private static string LoadSettings()
    {
        string theme = "Clay";
        try
        {
            var lines = File.ReadAllLines(SettingsFile);
            if (lines.Length > 0 && Themes.ContainsKey(lines[0].Trim())) theme = lines[0].Trim();
            int q = 720; string ratio = "16:9";
            if (lines.Length > 1 && int.TryParse(lines[1], out int h) && (h == 720 || h == 1080)) q = h;
            if (lines.Length > 3 && Array.IndexOf(Ratios, lines[3].Trim()) >= 0) ratio = lines[3].Trim();
            ExMode = lines.Length > 4 ? (lines[4].Trim() == "fill" ? 1 : lines[4].Trim() == "blur" ? 2 : 0) : 0;
            SetExport(q, ratio);
            if (lines.Length > 5 && int.TryParse(lines[5], out int pq) && pq >= 0 && pq <= 2) PrevQ = pq;
        }
        catch { }
        return theme;
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllLines(SettingsFile, new[] { _themeName, ExQ.ToString(), string.Join(",", _panels.Count == 5 ? CurrentOrder() : DefaultLayout), ExRatio, ExMode == 1 ? "fill" : ExMode == 2 ? "blur" : "fit", PrevQ.ToString() });
        }
        catch { }
    }

    private void Settings_Click(object s, RoutedEventArgs e) => SettingsPopup.IsOpen = true;

    private void Size_Click(object s, RoutedEventArgs e)
    {
        if (s is Button b && int.TryParse(b.Tag as string, out int h)) SetExport(h, ExRatio);
        UpdateSizeButtons(); SaveSettings();
        Status.Text = $"Export size: {ExW}×{ExH}.";
    }

    private void UpdateSizeButtons()
    {
        foreach (var b in new[] { Size720, Size1080 })
        {
            bool on = (b.Tag as string) == ExQ.ToString();
            b.SetResourceReference(Control.BackgroundProperty, on ? "AccentBrush" : "ControlBrush");
            b.SetResourceReference(Control.ForegroundProperty, on ? "OnAccentBrush" : "TextBrush");
        }
        if (ModeList.Children.Count == 0)
            foreach (var (name, tag) in new[] { ("Fit", "0"), ("Fill", "1"), ("Blur", "2") })
            {
                var mb = new Button { Content = name, Tag = tag, Margin = new Thickness(0, 0, 6, 6) };
                mb.Click += Mode_Click;
                ModeList.Children.Add(mb);
            }
        foreach (Button mb in ModeList.Children)
        {
            bool on = (mb.Tag as string) == ExMode.ToString();
            mb.SetResourceReference(Control.BackgroundProperty, on ? "AccentBrush" : "ControlBrush");
            mb.SetResourceReference(Control.ForegroundProperty, on ? "OnAccentBrush" : "TextBrush");
        }
        if (PrevQList.Children.Count == 0)
            foreach (var (name, tag) in new[] { ("Fast", "0"), ("Balanced", "1"), ("Sharp", "2") })
            {
                var pb = new Button { Content = name, Tag = tag, Margin = new Thickness(0, 0, 6, 6) };
                pb.Click += PrevQ_Click;
                PrevQList.Children.Add(pb);
            }
        foreach (Button pb in PrevQList.Children)
        {
            bool on = (pb.Tag as string) == PrevQ.ToString();
            pb.SetResourceReference(Control.BackgroundProperty, on ? "AccentBrush" : "ControlBrush");
            pb.SetResourceReference(Control.ForegroundProperty, on ? "OnAccentBrush" : "TextBrush");
        }
        BuildFormatCards();
    }

    private void PrevQ_Click(object s, RoutedEventArgs e)
    {
        if (s is not Button b || !int.TryParse(b.Tag as string, out int q)) return;
        PrevQ = q;
        UpdateSizeButtons(); SaveSettings();
        Status.Text = $"Preview quality: {PrevH[q]}p. Copies of videos Windows can't play are prepared again at this quality.";
        QueueProxy();
    }

    private void BuildThemeList()
    {
        ThemeList.Children.Clear();
        foreach (var name in Themes.Keys)
        {
            var p = Themes[name];
            bool on = name == _themeName;
            var dot = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + p[1])),
                BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + p[9])),
                BorderThickness = new Thickness(4)
            };
            var label = new TextBlock { Text = name, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var row = new Border
            {
                CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, label } }
            };
            if (on) row.SetResourceReference(Border.BackgroundProperty, "ControlBrush");
            else row.Background = Brushes.Transparent;
            row.MouseLeftButtonDown += (_, _) => ApplyTheme(name);
            ThemeList.Children.Add(row);
        }
    }

    private void ApplyTheme(string name)
    {
        if (!Themes.TryGetValue(name, out var p)) return;
        for (int i = 0; i < ThemeKeys.Length; i++)
            Application.Current.Resources[ThemeKeys[i] + "Brush"] =
                new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + p[i]));
        _themeName = name;
        SaveSettings();
        BuildThemeList();
        if (_ready) { DrawLabels(); BuildTimeline(); }
        Status.Text = name + " theme.";
    }
}
