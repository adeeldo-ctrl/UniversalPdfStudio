using System.Text.Json;

namespace UniversalPdfStudio.Services;

public enum AiArgumentType { String, Number, Boolean }

public sealed record AiToolParameter(AiArgumentType Type, bool Required = false, double? Minimum = null, double? Maximum = null);
public sealed record AiToolDefinition(string Name, string Description, IReadOnlyDictionary<string, AiToolParameter> Parameters, bool Destructive = false);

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
                new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Number, Minimum: 1, Maximum: 99999) }),
            ["rotate_right"] = new AiToolDefinition("rotate_right", "Rotate current page or requested page right by 90 degrees.",
                new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Number, Minimum: 1, Maximum: 99999) }),
            ["insert_blank_page"] = Tool("Insert a blank page after the current page."),
            ["delete_current_page"] = new AiToolDefinition("delete_current_page", "Delete current or requested page.",
                new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Number, Minimum: 1, Maximum: 99999) }, Destructive: true),
            ["move_page_up"] = Tool("Move current page one position earlier."),
            ["move_page_down"] = Tool("Move current page one position later."),
            ["select_highlight_tool"] = Tool("Select highlight tool for user to mark an area."),
            ["select_edit_text_tool"] = Tool("Select Edit Content tool."),
            ["select_add_text_tool"] = Tool("Select Add Text tool."),
            ["save_pdf"] = Tool("Save current PDF."),
            ["navigate_to_page"] = new AiToolDefinition("navigate_to_page", "Navigate to the specified page number.", new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Number, Required: true, Minimum: 1, Maximum: 99999) }),
            ["duplicate_current_page"] = Tool("Duplicate the current page."),
            ["insert_pdf_pages"] = Tool("Open a PDF picker and insert all pages after the current page."),
            ["insert_pdf_pages_before"] = new AiToolDefinition("insert_pdf_pages_before", "Open a PDF picker and insert all pages before the requested/current page.", new Dictionary<string, AiToolParameter> { ["pageNumber"] = new(AiArgumentType.Number, Minimum: 1, Maximum: 99999) }),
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

    public static IReadOnlyCollection<AiToolDefinition> All => Definitions.Select(pair => pair.Value with { Name = pair.Key }).ToArray();
    public static bool Contains(string name) => Definitions.ContainsKey(name);
    public static AiToolDefinition? Find(string name) => Definitions.TryGetValue(name, out var item) ? item with { Name = name } : null;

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
                AiArgumentType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                _ => false
            };
            if (!typeMatches)
            {
                error = "Argument '" + pair.Key + "' has the wrong data type.";                return false;
            }
            if (parameter.Required && value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()))
            {
                error = "Required argument '" + pair.Key + "' cannot be empty.";
                return false;
            }
            if (parameter.Type == AiArgumentType.Number && value.TryGetDouble(out double number) &&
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
            destructive = tool.Destructive,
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
