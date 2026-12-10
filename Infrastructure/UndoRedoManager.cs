using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Infrastructure;

public sealed record DocumentSnapshot(
    byte[] PdfBytes,
    List<PageAnnotation> Annotations,
    List<WatermarkConfig> Watermarks,
    int CurrentPageIndex);

public sealed class UndoRedoManager
{
    private const int MaxDepth = 25;
    private readonly List<DocumentSnapshot> _undoStack = [];
    private readonly List<DocumentSnapshot> _redoStack = [];

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public void PushUndo(DocumentSnapshot snapshot)
    {
        _undoStack.Add(snapshot);
        if (_undoStack.Count > MaxDepth)
            _undoStack.RemoveAt(0);
        _redoStack.Clear();
    }

    public DocumentSnapshot? Undo(DocumentSnapshot current)
    {
        if (_undoStack.Count == 0) return null;
        var prev = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(current);
        return prev;
    }

    public DocumentSnapshot? Redo(DocumentSnapshot current)
    {
        if (_redoStack.Count == 0) return null;
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(current);
        return next;
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }
}
