using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using eWeb.Core;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Dedicated toolbar shield and enhancer popup for YouTube.</summary>
public sealed partial class YouTubeShieldButton : UserControl, IToolbarPart
{
    private bool _loading;

    public YouTubeShieldButton()
    {
        InitializeComponent();
        BarColorBox.ItemsSource = BrowserSettings.YouTubeBarColor.Choices;
        DataContextChanged += (_, _) => SyncFromSettings();
    }

    private ISettingsService? Settings => (DataContext as BrowserWindowViewModel)?.Context.Settings;

    public void OpenTo(PlacementMode side) => Menu.Placement = side;

    public void ClosePopup() => Menu.IsOpen = false;

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (Menu.IsOpen) { Menu.IsOpen = false; return; }
        SyncFromSettings();
        Menu.IsOpen = true;
    }

    private void SyncFromSettings()
    {
        if (Settings is not { } s) return;
        _loading = true;
        try
        {
            var adBlock = s.Get(BrowserSettings.YouTubeAdBlock);
            AdBlockBox.IsChecked = adBlock;
            SponsorBlockBox.IsChecked = s.Get(BrowserSettings.YouTubeSponsorBlock);
            ShortsBox.IsChecked = s.Get(BrowserSettings.YouTubeHideShorts);
            BloatBox.IsChecked = s.Get(BrowserSettings.YouTubeHideBloat);
            EndCardsBox.IsChecked = s.Get(BrowserSettings.YouTubeHideEndCards);
            CommentsBox.IsChecked = s.Get(BrowserSettings.YouTubeHideComments);
            AudioOnlyBox.IsChecked = s.Get(BrowserSettings.YouTubeAudioOnly);
            BarColorBox.SelectedValue = s.Get(BrowserSettings.YouTubeBarColor);
            var gain = s.Get(BrowserSettings.AudioGain);
            var bass = s.Get(BrowserSettings.AudioBass);
            var treble = s.Get(BrowserSettings.AudioTreble);
            GainSlider.Value = gain;
            BassSlider.Value = bass;
            TrebleSlider.Value = treble;
            GainLabel.Text = $"{gain}%";
            BassLabel.Text = $"{(bass > 0 ? "+" : "")}{bass} dB";
            TrebleLabel.Text = $"{(treble > 0 ? "+" : "")}{treble} dB";
            CompressorBox.IsChecked = s.Get(BrowserSettings.AudioCompressor);
            MonoBox.IsChecked = s.Get(BrowserSettings.AudioMono);
            var active = adBlock || s.Get(BrowserSettings.YouTubeHideShorts) || s.Get(BrowserSettings.YouTubeHideBloat) || s.Get(BrowserSettings.YouTubeAudioOnly);
            ShieldIcon.Opacity = active ? 1.0 : 0.45;
            Badge.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _loading = false; }
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (_loading || Settings is not { } s) return;
        s.Set(BrowserSettings.YouTubeAdBlock, AdBlockBox.IsChecked == true);
        s.Set(BrowserSettings.YouTubeSponsorBlock, SponsorBlockBox.IsChecked == true);
        s.Set(BrowserSettings.YouTubeHideShorts, ShortsBox.IsChecked == true);
        s.Set(BrowserSettings.YouTubeHideBloat, BloatBox.IsChecked == true);
        s.Set(BrowserSettings.YouTubeHideEndCards, EndCardsBox.IsChecked == true);
        s.Set(BrowserSettings.YouTubeHideComments, CommentsBox.IsChecked == true);
        s.Set(BrowserSettings.YouTubeAudioOnly, AudioOnlyBox.IsChecked == true);
        s.Set(BrowserSettings.AudioCompressor, CompressorBox.IsChecked == true);
        s.Set(BrowserSettings.AudioMono, MonoBox.IsChecked == true);
        SyncFromSettings();
    }

    private void OnAudioChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || Settings is not { } s) return;
        var gain = (int)Math.Round(GainSlider.Value);
        var bass = (int)Math.Round(BassSlider.Value);
        var treble = (int)Math.Round(TrebleSlider.Value);
        GainLabel.Text = $"{gain}%";
        BassLabel.Text = $"{(bass > 0 ? "+" : "")}{bass} dB";
        TrebleLabel.Text = $"{(treble > 0 ? "+" : "")}{treble} dB";
        s.Set(BrowserSettings.AudioGain, gain);
        s.Set(BrowserSettings.AudioBass, bass);
        s.Set(BrowserSettings.AudioTreble, treble);
    }

    private void OnResetAudio(object sender, RoutedEventArgs e)
    {
        if (Settings is not { } s) return;
        s.Reset(BrowserSettings.AudioGain);
        s.Reset(BrowserSettings.AudioBass);
        s.Reset(BrowserSettings.AudioTreble);
        s.Reset(BrowserSettings.AudioCompressor);
        s.Reset(BrowserSettings.AudioMono);
        SyncFromSettings();
    }

    private void OnColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || Settings is not { } s) return;
        if (BarColorBox.SelectedValue is string color) s.Set(BrowserSettings.YouTubeBarColor, color);
    }

    private void OnPanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Menu.IsOpen = false; e.Handled = true; }
    }
}
