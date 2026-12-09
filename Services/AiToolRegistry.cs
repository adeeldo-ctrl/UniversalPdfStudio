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
            ["duplicate_current_page"] = Tool("Duplicate the current page."),
            ["insert_pdf_pages"] = Tool("Open a PDF picker and insert all pages after the current page."),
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
        error = string.Empty;
        if (plan.Tool is null) return true;
        if (!Definitions.TryGetValue(plan.Tool, out var definition))
        {
            error = "Requested tool is not registered.";
            return false;
        }

        foreach (var pair in plan.Arguments)
        {
            if (!definition.Parameters.TryGetValue(pair.Key, out var parameter))
            {
                error = $"Argument '{pair.Key}' is not allowed for {plan.Tool}.";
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
                error = $"Argument '{pair.Key}' has the wrong data type.";
                return false;
            }

            if (parameter.Type == AiArgumentType.Number && value.TryGetDouble(out double number) &&
                ((parameter.Minimum.HasValue && number < parameter.Minimum.Value) ||
                 (parameter.Maximum.HasValue && number > parameter.Maximum.Value)))
            {
                error = $"Argument '{pair.Key}' is outside its permitted range.";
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
