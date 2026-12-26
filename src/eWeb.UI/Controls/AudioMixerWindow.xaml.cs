using System.Windows;
using eWeb.Core;

namespace eWeb.UI.Controls;

/// <summary>Dedicated Audio Mixer &amp; Enhancer window for all tabs.</summary>
public sealed partial class AudioMixerWindow : Window
{
    private readonly ISettingsService _settings;
    private bool _loading;

    public AudioMixerWindow(ISettingsService settings)
    {
        InitializeComponent();
        _settings = settings;
        Sync();
    }

    private void Sync()
    {
        _loading = true;
        try
        {
            var gain = _settings.Get(BrowserSettings.AudioGain);
            var bass = _settings.Get(BrowserSettings.AudioBass);
            var treble = _settings.Get(BrowserSettings.AudioTreble);
            GainSlider.Value = gain;
            BassSlider.Value = bass;
            TrebleSlider.Value = treble;
            GainLabel.Text = $"{gain}%";
            BassLabel.Text = $"{(bass > 0 ? "+" : "")}{bass} dB";
            TrebleLabel.Text = $"{(treble > 0 ? "+" : "")}{treble} dB";
            CompressorBox.IsChecked = _settings.Get(BrowserSettings.AudioCompressor);
            MonoBox.IsChecked = _settings.Get(BrowserSettings.AudioMono);
        }
        finally { _loading = false; }
    }

    private void OnChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        var gain = (int)Math.Round(GainSlider.Value);
        var bass = (int)Math.Round(BassSlider.Value);
        var treble = (int)Math.Round(TrebleSlider.Value);
        GainLabel.Text = $"{gain}%";
        BassLabel.Text = $"{(bass > 0 ? "+" : "")}{bass} dB";
        TrebleLabel.Text = $"{(treble > 0 ? "+" : "")}{treble} dB";
        _settings.Set(BrowserSettings.AudioGain, gain);
        _settings.Set(BrowserSettings.AudioBass, bass);
        _settings.Set(BrowserSettings.AudioTreble, treble);
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Set(BrowserSettings.AudioCompressor, CompressorBox.IsChecked == true);
        _settings.Set(BrowserSettings.AudioMono, MonoBox.IsChecked == true);
    }

    private void ApplyPreset(int gain, int bass, int treble, bool compressor, bool mono)
    {
        _settings.Set(BrowserSettings.AudioGain, gain);
        _settings.Set(BrowserSettings.AudioBass, bass);
        _settings.Set(BrowserSettings.AudioTreble, treble);
        _settings.Set(BrowserSettings.AudioCompressor, compressor);
        _settings.Set(BrowserSettings.AudioMono, mono);
        Sync();
    }

    private void OnReset(object sender, RoutedEventArgs e) => ApplyPreset(100, 0, 0, false, false);
    private void OnPresetDefault(object sender, RoutedEventArgs e) => ApplyPreset(100, 0, 0, false, false);
    private void OnPresetBass(object sender, RoutedEventArgs e) => ApplyPreset(140, 12, 2, false, false);
    private void OnPresetVoice(object sender, RoutedEventArgs e) => ApplyPreset(160, -2, 6, true, false);
    private void OnPresetLoud(object sender, RoutedEventArgs e) => ApplyPreset(280, 6, 4, true, false);
}
