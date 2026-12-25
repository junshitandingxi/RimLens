using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RimLens.Core.Models;

namespace RimLens.App.Views;

public partial class AlienPresetDialog : Window
{
    private readonly ObservableCollection<AlienBackdropPreset> _presets;

    public AlienPresetDialog(List<AlienBackdropPreset> presets)
    {
        InitializeComponent();
        _presets = new ObservableCollection<AlienBackdropPreset>(presets);
        PresetListBox.ItemsSource = _presets;
        if (_presets.Count > 0)
            PresetListBox.SelectedIndex = 0;
    }

    public List<AlienBackdropPreset> ResultPresets => _presets.ToList();

    private void OnPresetSelected(object sender, SelectionChangedEventArgs e)
    {
        if (PresetListBox.SelectedItem is not AlienBackdropPreset p)
            return;

        NameBox.Text = p.Name;
        BodyPathBox.Text = p.BodyTexturePrefixOrFile ?? string.Empty;
        HeadPathBox.Text = p.HeadTexturePrefixOrFile ?? string.Empty;
        BodySizeBox.Text = p.BodyDrawSizeX.ToString("0.##", CultureInfo.InvariantCulture);
        HeadSizeBox.Text = p.HeadDrawSizeX.ToString("0.##", CultureInfo.InvariantCulture);
        HeadOffsetXBox.Text = p.HeadOffsetX.ToString("0.##", CultureInfo.InvariantCulture);
        HeadOffsetYBox.Text = p.HeadOffsetY.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private void OnAddPreset(object sender, RoutedEventArgs e)
    {
        var p = new AlienBackdropPreset { Name = $"外星人预设 {_presets.Count + 1}" };
        _presets.Add(p);
        PresetListBox.SelectedItem = p;
    }

    private void OnDeletePreset(object sender, RoutedEventArgs e)
    {
        if (PresetListBox.SelectedItem is AlienBackdropPreset p)
        {
            _presets.Remove(p);
        }
    }

    private void OnBrowseBody(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "PNG 贴图 (*.png)|*.png" };
        if (dlg.ShowDialog() == true)
            BodyPathBox.Text = dlg.FileName;
    }

    private void OnBrowseHead(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "PNG 贴图 (*.png)|*.png" };
        if (dlg.ShowDialog() == true)
            HeadPathBox.Text = dlg.FileName;
    }

    private void OnSaveCurrent(object sender, RoutedEventArgs e)
    {
        if (PresetListBox.SelectedItem is not AlienBackdropPreset p)
        {
            p = new AlienBackdropPreset();
            _presets.Add(p);
            PresetListBox.SelectedItem = p;
        }

        p.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "未命名种族" : NameBox.Text.Trim();
        p.BodyTexturePrefixOrFile = string.IsNullOrWhiteSpace(BodyPathBox.Text) ? null : BodyPathBox.Text.Trim();
        p.HeadTexturePrefixOrFile = string.IsNullOrWhiteSpace(HeadPathBox.Text) ? null : HeadPathBox.Text.Trim();

        if (double.TryParse(BodySizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var bs) && bs > 0.1)
        {
            p.BodyDrawSizeX = bs;
            p.BodyDrawSizeY = bs;
        }
        if (double.TryParse(HeadSizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var hs) && hs > 0.1)
        {
            p.HeadDrawSizeX = hs;
            p.HeadDrawSizeY = hs;
        }
        if (double.TryParse(HeadOffsetXBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var hx))
            p.HeadOffsetX = hx;
        if (double.TryParse(HeadOffsetYBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var hy))
            p.HeadOffsetY = hy;

        PresetListBox.Items.Refresh();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
