using System.Text.Json;

namespace UniversalPdfStudio.Services;

public enum AiArgumentType { String, Number, Integer, Boolean }

public sealed record AiToolParameter(AiArgumentType Type, bool Required = false, double? Minimum = null, double? Maximum = null);
public sealed record AiToolDefinition(
    string Name,
    string Description,
    IReadOnlyDictionary<string, AiToolParameter> Parameters,
    bool Destructive = false,
    IReadOnlyList<string>? Aliases = null,
    bool RequiresDocument = true,
    string? Prerequisites = null,
    string? ExpectedResult = null,
    string? RecoveryGuidance = null);

/// <summary>
/// Central allow-list and argument contract for every action the Virtual AI can invoke.
/// Tool names and argument types are validated again after model output is parsed.
/// </summary>
public static class AiToolRegistry
{
    private static readonly IReadOnlyDictionary<string, AiToolDefinition> Definitions =
        new Dictionary<string, AiToolDefinition>(StringComparer.Ordinal)
        {
            ["open_watermark"] = Tool("Open watermark settings; user chooses text, style and pages."),
            ["run_ocr"] = Tool("Start OCR; app asks permission before processing scanned pages."),
            ["compress_pdf"] = Tool("Open PDF compression options."),
            ["export_word"] = Tool("Export current PDF to editable Word."),
            ["export_powerpoint"] = Tool("Export current PDF to editable PowerPoint."),
            ["export_excel"] = Tool("Export current PDF to Excel."),
            ["rotate_left"] = new AiToolDefinition("rotate_left", "Rotate current page or requested page left by 90 degrees.",
                new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Integer, Minimum: 1, Maximum: 99999) }),
            ["rotate_right"] = new AiToolDefinition("rotate_right", "Rotate current page or requested page right by 90 degrees.",
                new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Integer, Minimum: 1, Maximum: 99999) }),
            ["insert_blank_page"] = Tool("Insert a blank page after the current page."),
            ["delete_current_page"] = new AiToolDefinition("delete_current_page", "Delete current or requested page.",
                new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Integer, Minimum: 1, Maximum: 99999) }, Destructive: true),
            ["move_page_up"] = Tool("Move current page one position earlier."),
            ["move_page_down"] = Tool("Move current page one position later."),
            ["select_highlight_tool"] = Tool("Select highlight tool for user to mark an area."),
            ["select_edit_text_tool"] = Tool("Select Edit Content tool."),
            ["select_add_text_tool"] = Tool("Select Add Text tool."),
            ["select_selection_tool"] = Tool("Select the normal object-selection tool."),
            ["select_move_object_tool"] = Tool("Select the tool for moving existing PDF objects."),
            ["select_add_image_tool"] = Tool("Select the tool for placing a new image on the PDF."),
            ["select_rectangle_tool"] = Tool("Select the rectangle drawing tool."),
            ["select_circle_tool"] = Tool("Select the ellipse/circle drawing tool."),
            ["select_line_tool"] = Tool("Select the line drawing tool."),
            ["select_arrow_tool"] = Tool("Select the arrow drawing tool."),
            ["save_pdf"] = Tool("Save current PDF."),
            ["navigate_to_page"] = new AiToolDefinition("navigate_to_page", "Navigate to the specified page number.", new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Integer, Required: true, Minimum: 1, Maximum: 99999) }),
            ["duplicate_current_page"] = Tool("Duplicate the current page."),
            ["insert_pdf_pages"] = Tool("Open a PDF picker and insert all pages after the current page."),
            ["insert_pdf_pages_before"] = new AiToolDefinition("insert_pdf_pages_before", "Open a PDF picker and insert all pages before the requested/current page.", new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Integer, Minimum: 1, Maximum: 99999) }),
            ["replace_current_page"] = Tool("Open a PDF picker and replace the current page with its first page.", destructive: true),
            ["extract_pages"] = Tool("Open page extraction options and save selected pages as a new PDF."),
            ["merge_pdfs"] = Tool("Open the PDF merge workflow."),
            ["split_pdf"] = Tool("Open split options and choose an output folder."),
            ["add_page_numbers"] = Tool("Open page numbering options and save a numbered PDF as a new file."),
            ["print_pdf"] = Tool("Open print preview for the active PDF."),
            ["create_signature"] = Tool("Open signature creator; user places the signature on the page."),
            ["compare_pdfs"] = Tool("Open the PDF comparison workflow."),
            ["open_forms_workspace"] = Tool("Open the interactive PDF forms workspace."),
            ["open_organize_workspace"] = Tool("Open Organize Pages workspace."),
            ["open_export_workspace"] = Tool("Open Export PDF workspace."),
            ["open_view_workspace"] = Tool("Return to normal PDF viewing workspace."),
            ["open_edit_workspace"] = Tool("Enter Edit PDF mode; app will ask before OCR if pages appear scanned."),
            ["open_scan_ocr_workspace"] = Tool("Open Scan and OCR workspace."),
            ["open_combine_workspace"] = Tool("Open Combine Files workspace."),
            ["open_sign_workspace"] = Tool("Open signature workspace."),
            ["open_protect_workspace"] = Tool("Open PDF protection workspace."),
            ["save_as_pdf"] = Tool("Open Save As for the active PDF."),
            ["undo"] = Tool("Undo the most recent PDF edit."),
            ["redo"] = Tool("Redo the most recently undone PDF edit."),
            ["create_blank_pdf"] = Tool("Create a new blank PDF tab."),
            ["open_files"] = Tool("Open the file picker for PDF, Office or supported image files."),
            ["close_active_pdf"] = Tool("Close the active PDF tab; app handles unsaved-change confirmation.", destructive: true),
            ["insert_first_page_from_pdf"] = Tool("Open a PDF picker and insert its first page after the current page."),
            ["convert_word_to_pdf"] = Tool("Open Word-to-PDF conversion workflow."),
            ["convert_excel_to_pdf"] = Tool("Open Excel-to-PDF conversion workflow."),
            ["convert_powerpoint_to_pdf"] = Tool("Open PowerPoint-to-PDF conversion workflow."),
            ["convert_images_to_pdf"] = Tool("Open image-to-PDF workflow and select images."),
            ["export_jpeg"] = Tool("Export PDF pages as JPEG images."),
            ["export_png"] = Tool("Export PDF pages as PNG images."),
            ["protect_pdf"] = Tool("Open PDF password and permissions protection workflow.", destructive: true),
            ["replace_selected_image"] = Tool("Replace the currently selected image object.", destructive: true),
            ["reload_form_fields"] = Tool("Detect or reload interactive form fields."),
            ["apply_form_changes"] = Tool("Apply edited interactive form field values."),
            ["search_pdf"] = new AiToolDefinition("search_pdf", "Search the active PDF for the supplied text.",
                new Dictionary<string, AiToolParameter> { ["query"] = new(AiArgumentType.String, Required: true) }),
            ["clear_search"] = Tool("Clear current PDF search highlights and query."),
            ["format_selected_text"] = new AiToolDefinition(
                "format_selected_text",
                "Format currently selected text.",
                new Dictionary<string, AiToolParameter>(StringComparer.OrdinalIgnoreCase)
                {
                    ["size"] = new(AiArgumentType.Number, Minimum: 6, Maximum: 144),
                    ["fontFamily"] = new(AiArgumentType.String),
                    ["bold"] = new(AiArgumentType.Boolean),
                    ["italic"] = new(AiArgumentType.Boolean),
                    ["color"] = new(AiArgumentType.String)
                })
        };

    private static readonly HashSet<string> DocumentIndependentTools = new(StringComparer.Ordinal)
    {
        "create_blank_pdf", "open_files", "open_view_workspace", "open_edit_workspace",
        "open_scan_ocr_workspace", "open_combine_workspace", "open_sign_workspace",
        "open_protect_workspace", "open_forms_workspace", "open_organize_workspace",
        "open_export_workspace"
    };

    private static readonly IReadOnlyDictionary<string, string[]> NaturalLanguageAliases =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["open_watermark"] = ["watermark", "water mark", "duplicate watermark", "duplicate ka watermark", "watermark lagana", "watermark add karo", "watermark laga do", "واٹرمارک", "واٹر مارک لگاؤ"],
            ["save_pdf"] = ["save PDF", "save document", "PDF save kar do", "file save karo", "فائل محفوظ کرو"],
            ["save_as_pdf"] = ["save as", "new filename", "naye naam se save", "نئے نام سے محفوظ کرو"],
            ["open_files"] = ["open PDF", "open document", "PDF kholo", "file open karo", "فائل کھولو"],
            ["run_ocr"] = ["OCR", "scan text recognize", "scanned PDF editable", "scan se text nikalo", "اسکین کا متن پہچانو"],
            ["rotate_left"] = ["rotate left", "left rotate", "baen taraf ghumao", "بائیں گھماؤ"],
            ["rotate_right"] = ["rotate right", "right rotate", "daen taraf ghumao", "دائیں گھماؤ"],
            ["export_word"] = ["PDF to Word", "Word export", "Word mein convert karo", "ورڈ میں تبدیل کرو"],
            ["export_excel"] = ["PDF to Excel", "Excel export", "Excel mein convert karo", "ایکسل میں تبدیل کرو"],
            ["export_powerpoint"] = ["PDF to PowerPoint", "PowerPoint export", "slides banao", "پاورپوائنٹ میں تبدیل کرو"],
            ["compare_pdfs"] = ["compare two PDFs", "PDF comparison", "do PDF compare karo", "دو پی ڈی ایف کا موازنہ"],
            ["compress_pdf"] = ["compress PDF", "reduce PDF size", "PDF ka size kam karo", "پی ڈی ایف کا سائز کم کرو"],
            ["delete_current_page"] = ["delete page", "remove page", "page hatao", "صفحہ حذف کرو"],
            ["insert_pdf_pages"] = ["insert PDF pages", "add pages from PDF", "PDF ke pages shamil karo", "صفحات شامل کرو"],
            ["search_pdf"] = ["find text", "search in PDF", "PDF mein dhoondo", "متن تلاش کرو"],
            ["format_selected_text"] = ["format selected text", "bold selected text", "font size change", "selected text format karo", "منتخب متن کی فارمیٹنگ"],
            ["select_selection_tool"] = ["select tool", "normal select", "selection mode", "select mode lagao"],
            ["select_move_object_tool"] = ["move object", "move tool", "object move karo"],
            ["select_add_image_tool"] = ["add image", "insert image", "tasveer lagao", "تصویر شامل کرو"],
            ["select_rectangle_tool"] = ["rectangle tool", "draw rectangle", "rectangle banao"],
            ["select_circle_tool"] = ["circle tool", "draw circle", "circle banao"],
            ["select_line_tool"] = ["line tool", "draw line", "line banao"],
            ["select_arrow_tool"] = ["arrow tool", "draw arrow", "arrow banao"]
        };

    public static IReadOnlyCollection<AiToolDefinition> All =>
        Definitions.Select(pair => Enrich(pair.Key, pair.Value)).ToArray();

    public static bool Contains(string name) => Definitions.ContainsKey(name);

    public static AiToolDefinition? Find(string name) =>
        Definitions.TryGetValue(name, out var item) ? Enrich(name, item) : null;

    /// <summary>
    /// Narrow offline fallback for clear, allow-listed commands when a configured local
    /// model is not running. This is intentionally not a general-purpose language model.
    /// </summary>
    public static AiExpertPlan? TryCreateOfflinePlan(string userMessage)
    {
        if (string.IsNullOrWhiteSpace(userMessage)) return null;
        string normalized = string.Join(' ', userMessage.Trim().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        foreach (var entry in NaturalLanguageAliases)
        {
            if (!entry.Value.Any(alias => normalized.Contains(alias.ToLowerInvariant(), StringComparison.Ordinal)))
                continue;
            if (!Definitions.TryGetValue(entry.Key, out var definition)) return null;
            var action = new AiToolCall(entry.Key,
                new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase),
                definition.Destructive);
            var plan = new AiExpertPlan(
                "AI local service se connect nahi hua. Is clear command ko offline mode mein pehchan kar related tool khol raha hoon; final settings aap confirm karein.",
                entry.Key, action.Arguments, action.RequiresConfirmation, [action]);
            return Validate(plan, out _) ? plan : null;
        }
        return null;
    }

    private static AiToolDefinition Enrich(string name, AiToolDefinition definition)
    {
        string prerequisite = name switch
        {
            "run_ocr" => "An active PDF and at least one installed Windows OCR language pack; the application asks permission before automatic OCR.",
            "format_selected_text" => "An active PDF in Edit PDF mode with a text object selected; the user confirms the formatting change.",
            "search_pdf" => "An active PDF and a non-empty query string.",
            "export_word" or "export_excel" or "export_powerpoint" or "export_jpeg" or "export_png" =>
                "An active PDF, a valid page range, and a user-selected output path.",
            "navigate_to_page" or "rotate_left" or "rotate_right" or "delete_current_page" =>
                "An active PDF; an optional page number must be within the document's page count.",
            "insert_pdf_pages" or "insert_pdf_pages_before" or "replace_current_page" =>
                "An active PDF and a source PDF selected in the file picker.",
            "replace_selected_image" => "An active PDF in which an image object is selected.",
            "apply_form_changes" => "An active PDF in the Forms workspace with modified supported fields.",
            "reload_form_fields" => "An active PDF; the Forms workspace is opened before detection.",
            "undo" => "An active PDF with an available undo snapshot.",
            "redo" => "An active PDF with an available redo state.",
            "close_active_pdf" => "An active PDF tab; the application handles unsaved-change confirmation.",
            _ when DocumentIndependentTools.Contains(name) => "No active PDF is required to open this workspace or create/open a document.",
            _ => "An active PDF is required."
        };

        string expected = name switch
        {
            "format_selected_text" => "The selected text object is updated and an Undo snapshot is created.",
            "run_ocr" => "The approved scanned pages receive recognized text; the source scan remains recoverable.",
            "export_word" => "A DOCX containing editable text, inferred headings/tables, and separate extracted images is created.",
            "export_excel" => "An XLSX workbook is created in editable-cell or visual-page mode.",
            "export_powerpoint" => "A PPTX is created with editable text boxes and separate extracted image objects.",
            _ when definition.Destructive => "The requested destructive workflow opens only after explicit user confirmation.",
            _ => "The registered application workflow runs or opens; the application reports its own result."
        };

        string recovery = name switch
        {
            "format_selected_text" => "If the text is not selected or a font is unavailable, select a supported text object or choose an installed font and retry; use Undo to revert an applied change.",
            "run_ocr" => "If OCR fails, retain the original scan and retry from Scan & OCR after checking installed Windows language packs.",
            _ when definition.Destructive => "Decline the confirmation to leave the document unchanged; use Undo where the underlying operation supports it.",
            _ => "Check the application's status/error message, confirm prerequisites, and retry. Do not claim success until the application reports it."
        };

        return definition with
        {
            Name = name,
            Aliases = NaturalLanguageAliases.TryGetValue(name, out var aliases)
                ? aliases
                : new[] { name.Replace('_', ' ') },
            RequiresDocument = !DocumentIndependentTools.Contains(name),
            Prerequisites = prerequisite,
            ExpectedResult = expected,
            RecoveryGuidance = recovery
        };
    }

    public static bool Validate(AiExpertPlan plan, out string error)
    {
        if (plan.Actions.Count > 0)
        {
            foreach (var action in plan.Actions)
                if (!ValidateAction(action, out error)) return false;
            error = string.Empty;
            return true;
        }
        if (plan.Tool is null) { error = string.Empty; return true; }
        return ValidateAction(new AiToolCall(plan.Tool, plan.Arguments, plan.RequiresConfirmation), out error);
    }

    private static bool ValidateAction(AiToolCall action, out string error)
    {
        error = string.Empty;
        if (!Definitions.TryGetValue(action.Tool, out var definition))
        {
            error = "Requested tool is not registered: " + action.Tool;
            return false;
        }
        foreach (var required in definition.Parameters.Where(pair => pair.Value.Required))
        {
            if (!action.Arguments.ContainsKey(required.Key))
            {
                error = "Required argument '" + required.Key + "' is missing.";
                return false;
            }
        }
        foreach (var pair in action.Arguments)
        {
            if (!definition.Parameters.TryGetValue(pair.Key, out var parameter))
            {
                error = "Argument '" + pair.Key + "' is not allowed for " + action.Tool + ".";
                return false;
            }
            var value = pair.Value;
            bool typeMatches = parameter.Type switch
            {
                AiArgumentType.String => value.ValueKind == JsonValueKind.String,
                AiArgumentType.Number => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out _),
                AiArgumentType.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
                AiArgumentType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                _ => false
            };
            if (!typeMatches)
            {
                error = $"Argument '{pair.Key}' must be {parameter.Type.ToString().ToLowerInvariant()}.";                return false;
            }
            if (parameter.Required && value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()))
            {
                error = "Required argument '" + pair.Key + "' cannot be empty.";
                return false;
            }
            if (parameter.Type is AiArgumentType.Number or AiArgumentType.Integer &&
                value.TryGetDouble(out double number) &&
                ((parameter.Minimum.HasValue && number < parameter.Minimum.Value) ||
                 (parameter.Maximum.HasValue && number > parameter.Maximum.Value)))
            {
                error = "Argument '" + pair.Key + "' is outside its permitted range.";
                return false;
            }
        }
        return true;
    }
    public static string DescribeForPrompt() => JsonSerializer.Serialize(
        All.Select(tool => new
        {
            name = tool.Name,
            description = tool.Description,
            aliases = tool.Aliases,
            requiresDocument = tool.RequiresDocument,
            prerequisites = tool.Prerequisites,
            expectedResult = tool.ExpectedResult,
            recoveryGuidance = tool.RecoveryGuidance,
            destructive = tool.Destructive,
            riskLevel = tool.Destructive ? "confirmation-required" : "standard",
            reversibility = tool.Destructive
                ? "Confirmation is required; undo support depends on the underlying operation."
                : "Operation-specific; verify the application result and use Undo where available.",
            arguments = tool.Parameters.Select(parameter => new
            {
                name = parameter.Key,
                type = parameter.Value.Type.ToString().ToLowerInvariant(),
                required = parameter.Value.Required,
                minimum = parameter.Value.Minimum,
                maximum = parameter.Value.Maximum
            })
        }));

    private static AiToolDefinition Tool(string description, bool destructive = false) =>
        new("", description, new Dictionary<string, AiToolParameter>(), destructive);
}
