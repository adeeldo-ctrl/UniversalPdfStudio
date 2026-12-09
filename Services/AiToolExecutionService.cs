using System.Text.Json;
using UniversalPdfStudio.Models;
using UniversalPdfStudio.ViewModels;

namespace UniversalPdfStudio.Services;

/// <summary>
/// Executes only pre-validated AI tool calls through the application's existing ViewModel
/// services. UI-only workflows are injected as narrow callbacks; model output never invokes
/// arbitrary UI event handlers or generated code.
/// </summary>
public sealed class AiToolExecutionService
{
    private readonly MainViewModel _viewModel;
    private readonly Func<AiToolCall, int> _resolvePageIndex;
    private readonly Func<string, Task> _navigateWorkspace;
    private readonly Func<Task> _openFiles;
    private readonly Func<Task> _protectPdf;
    private readonly Action _comparePdfs;
    private readonly Func<Task> _savePdf;
    private readonly Func<Task> _saveAsPdf;
    private readonly Func<Dictionary<string, JsonElement>, bool> _formatSelectedText;
    private readonly Action _showDocumentWorkspace;

    public AiToolExecutionService(
        MainViewModel viewModel,
        Func<AiToolCall, int> resolvePageIndex,
        Func<string, Task> navigateWorkspace,
        Func<Task> openFiles,
        Func<Task> protectPdf,
        Action comparePdfs,
        Func<Task> savePdf,
        Func<Task> saveAsPdf,
        Func<Dictionary<string, JsonElement>, bool> formatSelectedText,
        Action showDocumentWorkspace)
    {
        _viewModel = viewModel;
        _resolvePageIndex = resolvePageIndex;
        _navigateWorkspace = navigateWorkspace;
        _openFiles = openFiles;
        _protectPdf = protectPdf;
        _comparePdfs = comparePdfs;
        _savePdf = savePdf;
        _saveAsPdf = saveAsPdf;
        _formatSelectedText = formatSelectedText;
        _showDocumentWorkspace = showDocumentWorkspace;
    }

    public async Task<bool> ExecuteAsync(AiToolCall action)
    {
        switch (action.Tool)
        {
            case "open_watermark": await _viewModel.OpenWatermarkManagerAsync(); break;
            case "run_ocr": await _viewModel.RunOcrAsync(); break;
            case "compress_pdf": await _viewModel.CompressPdfAsync(); break;
            case "export_word": await _viewModel.ConvertPdfToWordAsync(); break;
            case "export_powerpoint": await _viewModel.ConvertPdfToPowerPointAsync(); break;
            case "export_excel": await _viewModel.ConvertPdfToExcelAsync(); break;
            case "rotate_left": await _viewModel.RotatePagesAsync(new[] { _resolvePageIndex(action) }, -90); break;
            case "rotate_right": await _viewModel.RotatePagesAsync(new[] { _resolvePageIndex(action) }, 90); break;
            case "navigate_to_page": _viewModel.ActiveTab!.CurrentPageIndex = _resolvePageIndex(action); break;
            case "insert_blank_page": await _viewModel.InsertBlankPageAfterCurrentAsync(); break;
            case "delete_current_page": await _viewModel.DeletePagesAsync(new[] { _resolvePageIndex(action) }); break;
            case "move_page_up": await _viewModel.MoveCurrentPageAsync(-1); break;
            case "move_page_down": await _viewModel.MoveCurrentPageAsync(1); break;
            case "select_highlight_tool": _viewModel.ActiveTool = ToolMode.Highlight; _showDocumentWorkspace(); break;
            case "select_edit_text_tool": _viewModel.ActiveTool = ToolMode.EditContent; _showDocumentWorkspace(); break;
            case "select_add_text_tool": _viewModel.ActiveTool = ToolMode.AddText; _showDocumentWorkspace(); break;
            case "select_selection_tool": _viewModel.ActiveTool = ToolMode.Select; _showDocumentWorkspace(); break;
            case "select_move_object_tool": _viewModel.ActiveTool = ToolMode.MoveContent; _showDocumentWorkspace(); break;
            case "select_add_image_tool": _viewModel.ActiveTool = ToolMode.AddImage; _showDocumentWorkspace(); break;
            case "select_rectangle_tool": _viewModel.ActiveTool = ToolMode.ShapeRect; _showDocumentWorkspace(); break;
            case "select_circle_tool": _viewModel.ActiveTool = ToolMode.ShapeEllipse; _showDocumentWorkspace(); break;
            case "select_line_tool": _viewModel.ActiveTool = ToolMode.ShapeLine; _showDocumentWorkspace(); break;
            case "select_arrow_tool": _viewModel.ActiveTool = ToolMode.ShapeArrow; _showDocumentWorkspace(); break;
            case "save_pdf": await _savePdf(); break;
            case "duplicate_current_page": await _viewModel.DuplicateCurrentPageAsync(); break;
            case "insert_pdf_pages": await _viewModel.InsertPdfAtIndexAsync(_viewModel.ActiveTab!.CurrentPageIndex + 1); break;
            case "insert_pdf_pages_before":
            {
                int beforeIndex = action.Arguments.ContainsKey("pageNumber") ? _resolvePageIndex(action) : _viewModel.ActiveTab!.CurrentPageIndex;
                await _viewModel.InsertPdfAtIndexAsync(beforeIndex);
                break;
            }
            case "replace_current_page": await _viewModel.ReplaceCurrentPageFromPdfAsync(); break;
            case "extract_pages": await _viewModel.ExtractPagesAsync(); break;
            case "merge_pdfs": await _viewModel.MergePdfsAsync(); break;
            case "split_pdf": await _viewModel.SplitPdfAsync(); break;
            case "add_page_numbers": await _viewModel.AddPageNumbersAsync(); break;
            case "print_pdf": _viewModel.OpenPrintDialog(); break;
            case "create_signature": _viewModel.OpenNewSignatureCreator(); break;
            case "compare_pdfs": _comparePdfs(); break;
            case "open_forms_workspace": await _navigateWorkspace("Forms"); break;
            case "open_organize_workspace": await _navigateWorkspace("Organize Pages"); break;
            case "open_export_workspace": await _navigateWorkspace("Export PDF"); break;
            case "open_view_workspace": await _navigateWorkspace("View PDF"); break;
            case "open_edit_workspace": await _navigateWorkspace("Edit PDF"); break;
            case "open_scan_ocr_workspace": await _navigateWorkspace("Scan & OCR"); break;
            case "open_combine_workspace": await _navigateWorkspace("Combine Files"); break;
            case "open_sign_workspace": await _navigateWorkspace("Sign PDF"); break;
            case "open_protect_workspace": await _navigateWorkspace("Protect PDF"); break;
            case "save_as_pdf": await _saveAsPdf(); break;
            case "undo": _viewModel.Undo(); break;
            case "redo": _viewModel.Redo(); break;
            case "create_blank_pdf": _viewModel.CreateNewBlankTab(); break;
            case "open_files": await _openFiles(); break;
            case "close_active_pdf": _viewModel.CloseTab(_viewModel.ActiveTab!); break;
            case "insert_first_page_from_pdf": await _viewModel.InsertFirstPageFromPdfAsync(); break;
            case "convert_word_to_pdf": await _viewModel.ConvertWordToPdfAsync(); break;
            case "convert_excel_to_pdf": await _viewModel.ConvertExcelToPdfAsync(); break;
            case "convert_powerpoint_to_pdf": await _viewModel.ConvertPowerPointToPdfAsync(); break;
            case "convert_images_to_pdf": await _viewModel.ConvertImagesToPdfAsync(); break;
            case "export_jpeg": await _viewModel.ConvertPdfToImagesAsync(ExportImageFormat.Jpg); break;
            case "export_png": await _viewModel.ConvertPdfToImagesAsync(ExportImageFormat.Png); break;
            case "protect_pdf": await _protectPdf(); break;
            case "replace_selected_image": _viewModel.ReplaceSelectedAnnotationImage(); break;
            case "reload_form_fields": await _navigateWorkspace("Forms"); break;
            case "apply_form_changes": await _viewModel.ApplyFormFieldsAsync(); break;
            case "search_pdf":
                if (action.Arguments.TryGetValue("query", out var searchValue) && searchValue.ValueKind == JsonValueKind.String)
                {
                    _viewModel.ActiveTab!.SearchQuery = searchValue.GetString() ?? string.Empty;
                    await _viewModel.ExecuteSearchAsync();
                }
                break;
            case "clear_search": _viewModel.ClearSearch(); break;
            case "format_selected_text": return _formatSelectedText(action.Arguments);
            default: throw new InvalidOperationException("AI tool is not implemented by the execution service: " + action.Tool);
        }
        return true;
    }
}
