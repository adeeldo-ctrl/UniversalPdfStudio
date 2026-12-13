using System.Collections.ObjectModel;
using System.IO;
using UniversalPdfStudio.Infrastructure;

namespace UniversalPdfStudio.Models;

public sealed class PdfDocumentTab : ObservableObject
{
    private string? _filePath;
    private string _displayName = "Untitled.pdf";
    private bool _isDirty;
    private int _currentPageIndex;
    private double _zoom = 1.0;
    private bool _continuousView = true;
    private string _searchQuery = string.Empty;
    private PageAnnotation? _selectedAnnotation;
    private PdfPageViewModel? _selectedPage;

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public byte[] WorkingPdfBytes { get; set; } = [];
    public UndoRedoManager History { get; } = new();
    public DocumentSnapshot? DiscardBaseline { get; private set; }
    public bool DiscardBaselineIsDirty { get; private set; }

    public void CaptureDiscardBaseline(bool isDirty)
    {
        // WorkingPdfBytes is treated as immutable and replaced by edit operations,
        // so the discard baseline can safely retain the original array reference
        // instead of allocating another full-PDF copy for every open tab.
        var annotations = Pages.SelectMany(page => page.Annotations.Select(annotation => annotation.Clone())).ToList();
        var watermarks = Watermarks.Select(watermark => watermark.Clone()).ToList();
        DiscardBaseline = new DocumentSnapshot(WorkingPdfBytes, annotations, watermarks, CurrentPageIndex);
        DiscardBaselineIsDirty = isDirty;
    }

    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (SetProperty(ref _filePath, value))
                DisplayName = string.IsNullOrWhiteSpace(value) ? "Untitled.pdf" : Path.GetFileName(value);
        }
    }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (SetProperty(ref _displayName, value))
                OnPropertyChanged(nameof(TabTitle));
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (SetProperty(ref _isDirty, value))
                OnPropertyChanged(nameof(TabTitle));
        }
    }

    public string TabTitle => IsDirty ? $"{DisplayName} *" : DisplayName;

    public int CurrentPageIndex
    {
        get => _currentPageIndex;
        set
        {
            var clamped = Pages.Count == 0 ? 0 : Math.Clamp(value, 0, Pages.Count - 1);
            if (SetProperty(ref _currentPageIndex, clamped))
            {
                OnPropertyChanged(nameof(CurrentPageNumber));
                if (Pages.Count > 0)
                    SelectedPage = Pages[clamped];
            }
        }
    }

    public int CurrentPageNumber => Pages.Count == 0 ? 0 : CurrentPageIndex + 1;
    public int PageCount => Pages.Count;

    public double Zoom
    {
        get => _zoom;
        set
        {
            if (SetProperty(ref _zoom, Math.Clamp(value, 0.05, 4.0)))
                OnPropertyChanged(nameof(ZoomPercentText));
        }
    }

    public string ZoomPercentText => $"{Math.Round(Zoom * 100)}%";

    public bool ContinuousView
    {
        get => _continuousView;
        set => SetProperty(ref _continuousView, value);
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set => SetProperty(ref _searchQuery, value);
    }

    public PageAnnotation? SelectedAnnotation
    {
        get => _selectedAnnotation;
        set
        {
            if (_selectedAnnotation != null) _selectedAnnotation.IsSelected = false;
            if (SetProperty(ref _selectedAnnotation, value))
            {
                if (_selectedAnnotation != null) _selectedAnnotation.IsSelected = true;
            }
        }
    }

    public PdfPageViewModel? SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (_selectedPage != null) _selectedPage.IsSelectedThumbnail = false;
            if (SetProperty(ref _selectedPage, value))
            {
                if (_selectedPage != null) _selectedPage.IsSelectedThumbnail = true;
            }
        }
    }

    public ObservableCollection<PdfPageViewModel> Pages { get; } = [];
    public ObservableCollection<WatermarkConfig> Watermarks { get; } = [];
    public ObservableCollection<SearchResultItem> SearchResults { get; } = [];

    public void NotifyPageCountChanged()
    {
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(CurrentPageNumber));
    }

    public DocumentSnapshot CaptureSnapshot()
    {
        var anns = Pages.SelectMany(p => p.Annotations.Select(a => a.Clone())).ToList();
        var wms = Watermarks.Select(w => w.Clone()).ToList();
        return new DocumentSnapshot(WorkingPdfBytes.ToArray(), anns, wms, CurrentPageIndex);
    }
}
