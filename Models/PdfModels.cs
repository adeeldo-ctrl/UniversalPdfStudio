using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using UniversalPdfStudio.Infrastructure;

namespace UniversalPdfStudio.Models;

public enum ToolMode
{
    Select,
    EditContent,
    SelectImage,
    MoveContent,
    AddText,
    AddImage,
    Highlight,
    Underline,
    Strikeout,
    Ink,
    StickyNote,
    Stamp,
    ShapeRect,
    ShapeEllipse,
    ShapeLine,
    ShapeArrow,
    Signature
}

public enum AnnotationType
{
    AddedText,
    EditedText,
    AddedImage,
    EditedImage,
    Highlight,
    Underline,
    Strikeout,
    Ink,
    ShapeRect,
    ShapeEllipse,
    ShapeLine,
    ShapeArrow,
    Signature,
    StickyNote,
    Stamp
}

public enum WatermarkLayoutMode
{
    Diagonal,
    Centered,
    Tiled,
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
    Custom
}

public enum WatermarkPageScope
{
    AllPages,
    CurrentPage,
    SelectedPages,
    PageRange
}

public enum CompressionLevel
{
    Low,
    Medium,
    High
}

public enum TextAlignMode
{
    Left,
    Center,
    Right
}

public enum ExportImageFormat
{
    Png,
    Jpg,
    Bmp,
    Webp
}

public sealed record RectPt(double X, double Y, double Width, double Height);

public sealed record InkPoint(double X, double Y);

public sealed class DetectedTextBlock
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public int PdfiumObjectIndex { get; init; } = -1;
    public int PageIndex { get; init; }
    public string Text { get; init; } = string.Empty;
    // Leading whitespace advances the original PDF text matrix but has no visible glyph.
    // Keep it separate so the inline editor starts exactly at the first visible character.
    public string NativeTextPrefix { get; init; } = string.Empty;
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public double FontSize { get; init; } = 12;
    public string FontName { get; init; } = "Segoe UI";
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public string ColorHex { get; init; } = "#111827";
    public bool IsEdited { get; set; }
}

public sealed class DetectedPdfImage
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public int PageIndex { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public byte[]? PngBytes { get; init; }
    public bool IsEdited { get; set; }
}

public sealed class SearchMatchBox
{
    public int PageIndex { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
}

public sealed class SearchResultItem
{
    public int PageIndex { get; init; }
    public int PageNumber => PageIndex + 1;
    public string MatchText { get; init; } = string.Empty;
    public string Snippet { get; init; } = string.Empty;
    public List<SearchMatchBox> Boxes { get; init; } = [];
}

public sealed class PageAnnotation : ObservableObject
{
    private double _x;
    private double _y;
    private double _width;
    private double _height;
    private string _text = string.Empty;
    private string _fontFamily = "Segoe UI";
    private double _fontSize = 14;
    private bool _isBold;
    private bool _isItalic;
    private string _colorHex = "#111827";
    private string _fillColorHex = "#00000000";
    private double _strokeThickness = 2;
    private double _opacity = 1.0;
    private double _rotationDegrees;
    private byte[]? _imageBytes;
    private string _backgroundColorHex = "#FFFFFFFF";
    private bool _isDeletedReplacement;
    private bool _isSelected;
    private TextAlignMode _textAlign = TextAlignMode.Left;
    private double _originalNativeFontSize;
    private string _originalNativeColorHex = string.Empty;
    private List<InkPoint> _inkPoints = [];

    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public int PageIndex { get; set; }
    public AnnotationType Type { get; set; }
    public RectPt? OriginalBounds { get; set; }
    public string? SourceDetectedId { get; set; }
    public int PdfiumObjectIndex { get; set; } = -1;
    public bool IsNativePdfTextEdit { get; set; }
    // Preserve invisible leading advances when replacing the visible text of a native PDF object.
    public string NativeTextPrefix { get; set; } = string.Empty;
    public double OriginalNativeFontSize { get => _originalNativeFontSize; set => SetProperty(ref _originalNativeFontSize, value); }
    public string OriginalNativeColorHex { get => _originalNativeColorHex; set => SetProperty(ref _originalNativeColorHex, value); }
    public List<InkPoint> InkPoints { get => _inkPoints; set => SetProperty(ref _inkPoints, value ?? []); }

    public double X { get => _x; set => SetProperty(ref _x, value); }
    public double Y { get => _y; set => SetProperty(ref _y, value); }
    public double Width { get => _width; set => SetProperty(ref _width, Math.Max(4, value)); }
    public double Height { get => _height; set => SetProperty(ref _height, Math.Max(4, value)); }
    public string Text { get => _text; set => SetProperty(ref _text, value); }
    public string FontFamily { get => _fontFamily; set => SetProperty(ref _fontFamily, value); }
    public double FontSize { get => _fontSize; set => SetProperty(ref _fontSize, Math.Clamp(value, 6, 144)); }
    public bool IsBold { get => _isBold; set => SetProperty(ref _isBold, value); }
    public bool IsItalic { get => _isItalic; set => SetProperty(ref _isItalic, value); }
    public string ColorHex { get => _colorHex; set => SetProperty(ref _colorHex, value); }
    public string FillColorHex { get => _fillColorHex; set => SetProperty(ref _fillColorHex, value); }
    public double StrokeThickness { get => _strokeThickness; set => SetProperty(ref _strokeThickness, Math.Clamp(value, 0.5, 24)); }
    public double Opacity { get => _opacity; set => SetProperty(ref _opacity, Math.Clamp(value, 0.05, 1.0)); }
    public double RotationDegrees { get => _rotationDegrees; set => SetProperty(ref _rotationDegrees, Math.Clamp(value, -180, 180)); }
    public byte[]? ImageBytes { get => _imageBytes; set => SetProperty(ref _imageBytes, value); }
    public string BackgroundColorHex { get => _backgroundColorHex; set => SetProperty(ref _backgroundColorHex, value); }
    public bool IsDeletedReplacement { get => _isDeletedReplacement; set => SetProperty(ref _isDeletedReplacement, value); }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public TextAlignMode TextAlign { get => _textAlign; set => SetProperty(ref _textAlign, value); }

    public bool IsTextType => Type is AnnotationType.AddedText or AnnotationType.EditedText or AnnotationType.StickyNote;
    public bool IsImageType => Type is AnnotationType.AddedImage or AnnotationType.EditedImage or AnnotationType.Signature;
    public bool IsShapeType => Type is AnnotationType.Highlight or AnnotationType.Underline or AnnotationType.Strikeout or AnnotationType.ShapeRect or AnnotationType.ShapeEllipse or AnnotationType.ShapeLine or AnnotationType.ShapeArrow or AnnotationType.Ink;

    public PageAnnotation Clone() => new()
    {
        Id = Id,
        PageIndex = PageIndex,
        Type = Type,
        OriginalBounds = OriginalBounds,
        SourceDetectedId = SourceDetectedId,
        PdfiumObjectIndex = PdfiumObjectIndex,
        IsNativePdfTextEdit = IsNativePdfTextEdit,
        NativeTextPrefix = NativeTextPrefix,
        OriginalNativeFontSize = OriginalNativeFontSize,
        OriginalNativeColorHex = OriginalNativeColorHex,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        Text = Text,
        FontFamily = FontFamily,
        FontSize = FontSize,
        IsBold = IsBold,
        IsItalic = IsItalic,
        ColorHex = ColorHex,
        FillColorHex = FillColorHex,
        StrokeThickness = StrokeThickness,
        Opacity = Opacity,
        RotationDegrees = RotationDegrees,
        ImageBytes = ImageBytes?.ToArray(),
        InkPoints = [.. InkPoints],
        BackgroundColorHex = BackgroundColorHex,
        IsDeletedReplacement = IsDeletedReplacement,
        TextAlign = TextAlign,
        IsSelected = false
    };
}

public sealed class WatermarkConfig : ObservableObject
{
    private string _name = "Watermark";
    private bool _isImage;
    private string _text = "CONFIDENTIAL";
    private string _fontFamily = "Segoe UI";
    private double _fontSize = 48;
    private bool _isBold = true;
    private bool _isItalic;
    private string _colorHex = "#DC2626";
    private double _opacity = 0.28;
    private double _rotationDegrees = -45;
    private WatermarkLayoutMode _layoutMode = WatermarkLayoutMode.Diagonal;
    private double _offsetX;
    private double _offsetY;
    private double _tileSpacingX = 180;
    private double _tileSpacingY = 140;
    private double _imageScalePercent = 40;
    private string? _imageBase64;
    private WatermarkPageScope _pageScope = WatermarkPageScope.AllPages;
    private string _pageRangeText = "1";
    private List<int> _targetPages = [];
    private bool _isEnabled = true;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public bool IsImage { get => _isImage; set => SetProperty(ref _isImage, value); }
    public string Text { get => _text; set => SetProperty(ref _text, value); }
    public string FontFamily { get => _fontFamily; set => SetProperty(ref _fontFamily, value); }
    public double FontSize { get => _fontSize; set => SetProperty(ref _fontSize, Math.Clamp(value, 8, 220)); }
    public bool IsBold { get => _isBold; set => SetProperty(ref _isBold, value); }
    public bool IsItalic { get => _isItalic; set => SetProperty(ref _isItalic, value); }
    public string ColorHex { get => _colorHex; set => SetProperty(ref _colorHex, value); }
    public double Opacity { get => _opacity; set => SetProperty(ref _opacity, Math.Clamp(value, 0.03, 1.0)); }
    public double RotationDegrees { get => _rotationDegrees; set => SetProperty(ref _rotationDegrees, Math.Clamp(value, -180, 180)); }
    public WatermarkLayoutMode LayoutMode { get => _layoutMode; set => SetProperty(ref _layoutMode, value); }
    public double OffsetX { get => _offsetX; set => SetProperty(ref _offsetX, value); }
    public double OffsetY { get => _offsetY; set => SetProperty(ref _offsetY, value); }
    public double TileSpacingX { get => _tileSpacingX; set => SetProperty(ref _tileSpacingX, Math.Clamp(value, 40, 600)); }
    public double TileSpacingY { get => _tileSpacingY; set => SetProperty(ref _tileSpacingY, Math.Clamp(value, 40, 600)); }
    public double ImageScalePercent { get => _imageScalePercent; set => SetProperty(ref _imageScalePercent, Math.Clamp(value, 5, 200)); }
    public string? ImageBase64 { get => _imageBase64; set => SetProperty(ref _imageBase64, value); }
    public WatermarkPageScope PageScope { get => _pageScope; set => SetProperty(ref _pageScope, value); }
    public string PageRangeText { get => _pageRangeText; set => SetProperty(ref _pageRangeText, value); }
    public List<int> TargetPages { get => _targetPages; set => SetProperty(ref _targetPages, value); }
    public bool IsEnabled { get => _isEnabled; set => SetProperty(ref _isEnabled, value); }

    public byte[]? GetImageBytes() =>
        string.IsNullOrEmpty(ImageBase64) ? null : Convert.FromBase64String(ImageBase64);

    public void SetImageBytes(byte[]? bytes) =>
        ImageBase64 = bytes is null ? null : Convert.ToBase64String(bytes);

    public string SummaryLabel =>
        $"{(IsImage ? "[Image]" : $"\"{Text}\"")} • {LayoutMode} • {(int)(Opacity * 100)}%";

    public WatermarkConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        IsImage = IsImage,
        Text = Text,
        FontFamily = FontFamily,
        FontSize = FontSize,
        IsBold = IsBold,
        IsItalic = IsItalic,
        ColorHex = ColorHex,
        Opacity = Opacity,
        RotationDegrees = RotationDegrees,
        LayoutMode = LayoutMode,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
        TileSpacingX = TileSpacingX,
        TileSpacingY = TileSpacingY,
        ImageScalePercent = ImageScalePercent,
        ImageBase64 = ImageBase64,
        PageScope = PageScope,
        PageRangeText = PageRangeText,
        TargetPages = [.. TargetPages],
        IsEnabled = IsEnabled
    };
}

public sealed class PdfPageViewModel : ObservableObject
{
    private BitmapSource? _pageImage;
    private BitmapSource? _thumbnailImage;
    private double _widthPt = 612;
    private double _heightPt = 792;
    private bool _isSelectedThumbnail;
    private bool _isInspected;

    public int PageIndex { get; set; }
    public int PageNumber => PageIndex + 1;
    public double WidthPt { get => _widthPt; set => SetProperty(ref _widthPt, value); }
    public double HeightPt { get => _heightPt; set => SetProperty(ref _heightPt, value); }
    public BitmapSource? PageImage { get => _pageImage; set => SetProperty(ref _pageImage, value); }
    public BitmapSource? ThumbnailImage { get => _thumbnailImage; set => SetProperty(ref _thumbnailImage, value); }
    public bool IsSelectedThumbnail { get => _isSelectedThumbnail; set => SetProperty(ref _isSelectedThumbnail, value); }
    public bool IsInspected { get => _isInspected; set => SetProperty(ref _isInspected, value); }

    public ObservableCollection<PageAnnotation> Annotations { get; } = [];
    public ObservableCollection<DetectedTextBlock> DetectedTextBlocks { get; } = [];
    public ObservableCollection<DetectedPdfImage> DetectedImages { get; } = [];
    public ObservableCollection<SearchMatchBox> SearchHighlights { get; } = [];
}
