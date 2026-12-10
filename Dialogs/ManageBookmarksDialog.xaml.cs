using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio.Dialogs;

public sealed record BookmarkListItem(int Index, string Title, int PageNumber)
{
    public string Display => PageNumber > 0 ? $"{Title}  —  Page {PageNumber}" : $"{Title}  —  Destination unavailable";
}

public partial class ManageBookmarksDialog : Window
{
    private byte[] _workingBytes;
    private readonly int _currentPageNumber;
    public byte[] UpdatedPdfBytes { get; private set; }

    public ManageBookmarksDialog(byte[] sourcePdfBytes, int currentPageNumber)
    {
        InitializeComponent();
        _workingBytes = sourcePdfBytes.ToArray();
        UpdatedPdfBytes = _workingBytes;
        _currentPageNumber = Math.Max(1, currentPageNumber);
        PageNumberTextBox.Text = _currentPageNumber.ToString(CultureInfo.InvariantCulture);
        RefreshList();
    }

    private void RefreshList(int? selectIndex = null)
    {
        var all = PdfBookmarkService.List(_workingBytes);
        BookmarkList.ItemsSource = all.Select((item, index) => (item, index))
            .Where(pair => pair.item.Depth == 0)
            .Select(pair => new BookmarkListItem(pair.index, pair.item.Title, pair.item.PageNumber))
            .ToList();
        if (selectIndex.HasValue)
            BookmarkList.SelectedItem = ((IEnumerable<BookmarkListItem>)BookmarkList.ItemsSource)
                .FirstOrDefault(item => item.Index == selectIndex.Value);
    }

    private void BookmarkList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BookmarkList.SelectedItem is BookmarkListItem selected)
        {
            TitleTextBox.Text = selected.Title;
            if (selected.PageNumber > 0)
                PageNumberTextBox.Text = selected.PageNumber.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetPageNumber(out int page)) return;
        try
        {
            _workingBytes = PdfBookmarkService.Add(_workingBytes, TitleTextBox.Text, page);
            RefreshList(PdfBookmarkService.List(_workingBytes).Count(item => item.Depth == 0) - 1);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkListItem selected)
        {
            MessageBox.Show(this, "Select a top-level bookmark first.", "Bookmarks", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            _workingBytes = PdfBookmarkService.Rename(_workingBytes, new[] { selected.Index }, TitleTextBox.Text);
            RefreshList(selected.Index);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (BookmarkList.SelectedItem is not BookmarkListItem selected)
        {
            MessageBox.Show(this, "Select a top-level bookmark first.", "Bookmarks", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(this, $"Remove bookmark “{selected.Title}”? Its child bookmarks will also be removed.",
                "Remove Bookmark", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        try
        {
            _workingBytes = PdfBookmarkService.Remove(_workingBytes, new[] { selected.Index });
            RefreshList();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private bool TryGetPageNumber(out int page)
    {
        if (!int.TryParse(PageNumberTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page < 1)
        {
            MessageBox.Show(this, "Enter a valid positive page number.", "Invalid page", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        UpdatedPdfBytes = _workingBytes;
        DialogResult = true;
    }

    private void ShowError(Exception ex) =>
        MessageBox.Show(this, ex.Message, "Bookmark operation failed", MessageBoxButton.OK, MessageBoxImage.Warning);
}
