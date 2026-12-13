using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Infrastructure;

public sealed record DocumentSnapshot(
    byte[] PdfBytes,
    List<PageAnnotation> Annotations,
    List<WatermarkConfig> Watermarks,
    int CurrentPageIndex);

public sealed class UndoRedoManager
{
    // Keep history useful without allowing large PDFs to multiply RAM usage.
    private const int MaxDepth = 25;
    private const long MaxBytesPerStack = 64L * 1024 * 1024;
    private readonly List<DocumentSnapshot> _undoStack = [];
    private readonly List<DocumentSnapshot> _redoStack = [];

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public long RetainedBytes => GetBytes(_undoStack) + GetBytes(_redoStack);

    public void PushUndo(DocumentSnapshot snapshot)
    {
        _undoStack.Add(snapshot);
        _redoStack.Clear();
        Trim(_undoStack);
    }

    public DocumentSnapshot? Undo(DocumentSnapshot current)
    {
        if (_undoStack.Count == 0) return null;
        var previous = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(current);
        Trim(_redoStack);
        return previous;
    }

    public DocumentSnapshot? Redo(DocumentSnapshot current)
    {
        if (_redoStack.Count == 0) return null;
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(current);
        Trim(_undoStack);
        return next;
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }

    private static long GetBytes(List<DocumentSnapshot> stack) =>
        stack.Sum(snapshot => (long)snapshot.PdfBytes.Length);

    private static void Trim(List<DocumentSnapshot> stack)
    {
        while (stack.Count > 1 &&
               (stack.Count > MaxDepth || GetBytes(stack) > MaxBytesPerStack))
        {
            // Oldest snapshots are the least useful; retain at least the newest
            // snapshot even when one individual PDF exceeds the history budget.
            stack.RemoveAt(0);
        }
    }
}
