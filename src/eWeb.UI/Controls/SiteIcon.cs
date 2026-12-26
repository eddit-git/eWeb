using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using eWeb.UI.Shell;

namespace eWeb.UI.Controls;

/// <summary>Turns stored pictures into something that can be shown.</summary>
internal static class Pictures
{
    private static readonly ConditionalWeakTable<byte[], BitmapImage> Decoded = [];

    /// <summary>The picture of a site, or null.</summary>
    public static ImageSource? OfSite(ProfileContext context, string host) => Decode(context.Icons.Find(host));

    /// <returns>Null if this is not a picture. Pictures from sites are untrusted and may be malformed.</returns>
    public static ImageSource? Decode(byte[]? bytes, int width = 32)
    {
        if (bytes is null) return null;
        if (Decoded.TryGetValue(bytes, out var known)) return known;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            Decoded.AddOrUpdate(bytes, image);
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or OverflowException) { return null; }
    }

    /// <summary>Makes a small PNG of any picture Windows can read.</summary>
    public static byte[]? ToIcon(byte[] bytes)
    {
        if (Decode(bytes) is not BitmapSource image) return null;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }
}

/// <summary>A small picture, or a sign while there is none.</summary>
public sealed class SiteIcon : Grid
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(SiteIcon), new PropertyMetadata(null, (d, _) => ((SiteIcon)d).Update()));
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(SiteIcon), new PropertyMetadata("\uE774", (d, _) => ((SiteIcon)d).Update()));

    private readonly TextBlock _sign = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Image _picture = new() { Stretch = Stretch.Uniform };

    public SiteIcon()
    {
        Width = Height = 16;
        VerticalAlignment = VerticalAlignment.Center;
        _sign.SetResourceReference(StyleProperty, "Icon");
        _sign.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.HighQuality);
        Children.Add(_sign);
        Children.Add(_picture);
        SizeChanged += (_, _) => Update();
        Update();
    }

    public ImageSource? Source { get => (ImageSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    private void Update()
    {
        _picture.Source = Source;
        _sign.Text = Glyph;
        _sign.FontSize = Math.Max(8, (double.IsNaN(Width) ? 16 : Width) * 0.9);
        _sign.Visibility = Source is null ? Visibility.Visible : Visibility.Collapsed;
    }
}
