using System.Windows.Controls;

namespace eWeb.UI.Controls;

/// <summary>The fields of a bookmark. Its data context is a <see cref="Shell.BookmarkEditor"/>.</summary>
public sealed partial class BookmarkForm : UserControl
{
    public BookmarkForm() => InitializeComponent();

    public void FocusFirst()
    {
        First.Focus();
        First.SelectAll();
    }
}