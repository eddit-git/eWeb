using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using eWeb.Core;

namespace eWeb.UI.Pages;

/// <summary>Lays out an article as a document, so that its text can be selected and copied.</summary>
public sealed partial class ReaderPage : UserControl
{
    private const double TextWidth = 740;
    private ReaderViewModel? _model;

    public ReaderPage()
    {
        InitializeComponent();
        // The menu that belongs to the control is in the language of Windows.
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Copy", Command = ApplicationCommands.Copy, InputGestureText = "Ctrl+C" });
        menu.Items.Add(new MenuItem { Header = "Select all", Command = ApplicationCommands.SelectAll, InputGestureText = "Ctrl+A" });
        Viewer.ContextMenu = menu;
        DataContextChanged += (_, _) => Attach(DataContext as ReaderViewModel);
        Loaded += (_, _) => Attach(DataContext as ReaderViewModel);
        Unloaded += (_, _) => Attach(null);
        Viewer.SizeChanged += (_, _) => Center();
    }

    private void Attach(ReaderViewModel? model)
    {
        if (model == _model) return;
        if (_model is not null) _model.PropertyChanged -= OnChanged;
        _model = model;
        if (model is null) return;
        model.PropertyChanged += OnChanged;
        Show();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReaderViewModel.Article) or nameof(ReaderViewModel.TextSize)) Show();
    }

    private void Show()
    {
        if (_model?.Article is not { } article) { Viewer.Document = null; return; }
        var document = new FlowDocument { FontSize = _model.TextSize, TextAlignment = TextAlignment.Left };
        document.SetResourceReference(FlowDocument.FontFamilyProperty, "UiFont");
        document.SetResourceReference(FlowDocument.ForegroundProperty, "TextBrush");
        document.Blocks.Add(Create(article.Title, 1.7, isBold: true, new Thickness(0, 0, 0, 18)));
        List? list = null;
        foreach (var block in article.Blocks)
        {
            if (block.Kind != ArticleBlockKind.ListItem) list = null;
            switch (block.Kind)
            {
                case ArticleBlockKind.Heading:
                    document.Blocks.Add(Create(block.Text, 1.25, isBold: true, new Thickness(0, 22, 0, 8)));
                    break;
                case ArticleBlockKind.Quote:
                    var quote = Create(block.Text, 1, isBold: false, new Thickness(0, 10, 0, 14));
                    (quote.BorderThickness, quote.Padding) = (new Thickness(3, 0, 0, 0), new Thickness(16, 2, 0, 2));
                    quote.SetResourceReference(Block.BorderBrushProperty, "AccentBrush");
                    quote.SetResourceReference(TextElement.ForegroundProperty, "SecondaryTextBrush");
                    document.Blocks.Add(quote);
                    break;
                case ArticleBlockKind.Code:
                    var code = Create(block.Text, 0.85, isBold: false, new Thickness(0, 8, 0, 14));
                    (code.FontFamily, code.Padding) = (new FontFamily("Cascadia Mono, Consolas"), new Thickness(14, 10, 14, 10));
                    code.SetResourceReference(TextElement.BackgroundProperty, "SurfaceBrush");
                    document.Blocks.Add(code);
                    break;
                case ArticleBlockKind.ListItem:
                    if (list is null) document.Blocks.Add(list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(24, 0, 0, 0) });
                    list.ListItems.Add(new ListItem(Create(block.Text, 1, isBold: false, new Thickness(0, 3, 0, 3))));
                    break;
                default:
                    document.Blocks.Add(Create(block.Text, 1, isBold: false, new Thickness(0, 0, 0, 14)));
                    break;
            }
        }
        Viewer.Document = document;
        Center();
    }

    // Long lines are hard to follow.
    private void Center()
    {
        var side = Math.Max(36, (Viewer.ActualWidth - TextWidth) / 2);
        if (Viewer.Document is { } document) document.PagePadding = new Thickness(side, 32, side, 60);
    }

    private Paragraph Create(string text, double scale, bool isBold, Thickness margin)
    {
        var paragraph = new Paragraph(new Run(text)) { Margin = margin };
        if (isBold) paragraph.FontWeight = FontWeights.SemiBold;
        if (scale != 1) paragraph.FontSize = _model!.TextSize * scale;
        return paragraph;
    }
}
