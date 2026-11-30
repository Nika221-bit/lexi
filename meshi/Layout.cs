using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace lexi;

// Movable panels: drag a panel's title onto another panel to swap places.
// Drag an effect/transition onto the Inspector or the Preview to apply it to the selected clip.
public partial class MainWindow
{
    private static readonly string[] DefaultLayout = { "Captions", "Preview", "Inspector", "Library", "Timeline" };
    private readonly Dictionary<string, Border> _panels = new();
    private Point _hdrStart;
    private string? _hdrPanel;

    private void InitPanels()
    {
        _panels["Captions"] = PanelCaptions;
        _panels["Inspector"] = PanelInspector;
        _panels["Preview"] = PanelPreview;
        _panels["Library"] = PanelLibrary;
        _panels["Timeline"] = PanelTimeline;
    }

    // slot order: top-left, top-middle, top-right, bottom-left, bottom-right
    private string[] CurrentOrder() => new[]
    {
        PanelAt(TopGrid, 0), PanelAt(TopGrid, 2), PanelAt(TopGrid, 4), PanelAt(BottomGrid, 0), PanelAt(BottomGrid, 3)
    };

    private string PanelAt(Grid g, int col) =>
        _panels.First(kv => ReferenceEquals(kv.Value.Parent, g) && Grid.GetColumn(kv.Value) == col).Key;

    private static string[] LoadLayout()
    {
        try
        {
            var lines = File.ReadAllLines(SettingsFile);
            if (lines.Length > 2)
            {
                var order = lines[2].Split(',').Select(x => x.Trim()).ToArray();
                if (order.Length == 5 && DefaultLayout.All(order.Contains)) return order;
            }
        }
        catch { }
        return DefaultLayout;
    }

    private void ApplyLayout(string[] order)
    {
        for (int i = 0; i < 5; i++)
        {
            var cur = CurrentOrder();
            if (cur[i] != order[i]) SwapPanels(cur[i], order[i], false);
        }
        SaveSettings();
    }

    private void ResetLayout_Click(object s, RoutedEventArgs e)
    {
        ApplyLayout(DefaultLayout);
        Status.Text = "Panel layout reset.";
    }

    private void SwapPanels(string a, string b, bool save = true)
    {
        if (a == b) return;
        var pa = _panels[a]; var pb = _panels[b];
        var ga = (Grid)pa.Parent; var gb = (Grid)pb.Parent;
        int ca = Grid.GetColumn(pa), cb = Grid.GetColumn(pb);
        ga.Children.Remove(pa); gb.Children.Remove(pb);
        Grid.SetColumn(pa, cb); Grid.SetColumn(pb, ca);
        gb.Children.Add(pa); ga.Children.Add(pb);
        if (save) { SaveSettings(); Status.Text = $"Swapped {a} and {b}. Drag any panel title to move it; drag the grey bars to resize."; }
        Dispatcher.BeginInvoke(new Action(() => { BuildTimeline(); }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ----- dragging a panel by its title -----
    private void Header_Down(object s, MouseButtonEventArgs e)
    {
        _hdrStart = e.GetPosition(null);
        _hdrPanel = (s as FrameworkElement)?.Tag as string;
    }

    private void Header_Up(object s, MouseButtonEventArgs e) => _hdrPanel = null;

    private void Header_Move(object s, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _hdrPanel == null) return;
        var d = e.GetPosition(null) - _hdrStart;
        if (Math.Abs(d.X) < 10 && Math.Abs(d.Y) < 10) return;
        var name = _hdrPanel; _hdrPanel = null;
        DragDrop.DoDragDrop((DependencyObject)s, new DataObject("lexi.panel", name), DragDropEffects.Move);
    }

    // ----- panels as drop targets -----
    private static bool AcceptsDrop(Border b, DragEventArgs e)
    {
        var name = b.Tag as string;
        if (e.Data.GetDataPresent("lexi.panel")) return true;
        if (e.Data.GetDataPresent("lexi.fx")) return name == "Inspector" || name == "Preview" || name == "Timeline";
        return false;
    }

    private void Panel_DragOver(object s, DragEventArgs e)
    {
        if (s is Border b && AcceptsDrop(b, e))
            e.Effects = e.Data.GetDataPresent("lexi.panel") ? DragDropEffects.Move : DragDropEffects.Copy;
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Panel_DragEnter(object s, DragEventArgs e)
    {
        if (s is Border b && AcceptsDrop(b, e))
        {
            b.BorderThickness = new Thickness(2);
            b.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        }
    }

    private void Panel_DragLeave(object s, DragEventArgs e)
    {
        if (s is Border b) b.BorderThickness = new Thickness(0);
    }

    private void Panel_Drop(object s, DragEventArgs e)
    {
        if (s is not Border target) return;
        target.BorderThickness = new Thickness(0);
        var name = target.Tag as string ?? "";
        if (e.Data.GetDataPresent("lexi.panel"))
        {
            SwapPanels((string)e.Data.GetData("lexi.panel")!, name);
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent("lexi.fx") && (name == "Inspector" || name == "Preview"))
        {
            ApplyEffect((string)e.Data.GetData("lexi.fx")!);
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent("lexi.fx") && name == "Timeline")
        {
            Status.Text = "Drop it onto a clip, or onto the cut between two clips.";
            e.Handled = true;
        }
    }
}
