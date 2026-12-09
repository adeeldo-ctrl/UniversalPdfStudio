using System.Text.Json;
using UniversalPdfStudio.Services;
using Xunit;

namespace UniversalPdfStudio.Ai.Tests;

public sealed class AiToolRegistryTests
{
    private static JsonElement Json(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private static AiToolCall Call(string tool, string arguments = "{}") =>
        new(tool, Json(arguments).EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.Clone(),
            StringComparer.OrdinalIgnoreCase), false);

    private static AiExpertPlan Plan(params AiToolCall[] actions)
    {
        var first = actions.FirstOrDefault();
        return new AiExpertPlan(
            "test",
            first?.Tool,
            first?.Arguments ?? new Dictionary<string, JsonElement>(),
            false,
            actions);
    }

    [Fact]
    public void RegistryContainsNamedAndImplementedTools()
    {
        Assert.Equal(64, AiToolRegistry.All.Count);
        Assert.All(AiToolRegistry.All, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Name)));
        Assert.All(AiToolRegistry.All, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Description)));
        Assert.All(AiToolRegistry.All, tool => Assert.NotEmpty(tool.Aliases!));
        Assert.All(AiToolRegistry.All, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Prerequisites)));
        Assert.All(AiToolRegistry.All, tool => Assert.False(string.IsNullOrWhiteSpace(tool.ExpectedResult)));
        Assert.All(AiToolRegistry.All, tool => Assert.False(string.IsNullOrWhiteSpace(tool.RecoveryGuidance)));
    }

    [Fact]
    public void RegistryIncludesAllPdfSelectionAndDrawingModes()
    {
        string[] toolNames =
        [
            "select_selection_tool",
            "select_edit_text_tool",
            "select_move_object_tool",
            "select_add_text_tool",
            "select_add_image_tool",
            "select_highlight_tool",
            "select_rectangle_tool",
            "select_circle_tool",
            "select_line_tool",
            "select_arrow_tool"
        ];

        foreach (string toolName in toolNames)
            Assert.NotNull(AiToolRegistry.Find(toolName));
    }

    [Fact]
    public void ToolMetadataIncludesAliasesPrerequisitesAndRecoveryGuidance()
    {
        var wordExport = AiToolRegistry.Find("export_word");
        Assert.NotNull(wordExport);
        Assert.Contains("PDF to Word", wordExport!.Aliases!);
        Assert.True(wordExport.RequiresDocument);
        Assert.Contains("valid page range", wordExport.Prerequisites!, StringComparison.OrdinalIgnoreCase);
        Assert.False(AiToolRegistry.Find("create_blank_pdf")!.RequiresDocument);

        var ocr = AiToolRegistry.Find("run_ocr");
        Assert.Contains("Windows OCR language pack", ocr!.Prerequisites!, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(ocr.ExpectedResult));
        Assert.False(string.IsNullOrWhiteSpace(ocr.RecoveryGuidance));
    }

    [Fact]
    public void ValidMultiStepPlanPassesValidation()
    {
        var plan = Plan(
            Call("navigate_to_page", """{"pageNumber":2}"""),
            Call("rotate_right", """{"pageNumber":2}"""),
            Call("save_pdf"));

        Assert.True(AiToolRegistry.Validate(plan, out var error), error);
    }

    [Fact]
    public void UnknownToolIsRejected()
    {
        var plan = Plan(Call("run_powershell", "{}"));
        Assert.False(AiToolRegistry.Validate(plan, out _));
    }

    [Fact]
    public void UnexpectedArgumentIsRejected()
    {
        var plan = Plan(Call("rotate_right", """{"pageNumber":2,"script":"bad"}"""));
        Assert.False(AiToolRegistry.Validate(plan, out _));
    }

    [Fact]
    public void WrongArgumentTypeIsRejected()
    {
        var plan = Plan(Call("rotate_right", """{"pageNumber":"two"}"""));
        Assert.False(AiToolRegistry.Validate(plan, out _));
    }

    [Fact]
    public void OutOfRangeFontSizeIsRejected()
    {
        var plan = Plan(Call("format_selected_text", """{"size":200}"""));
        Assert.False(AiToolRegistry.Validate(plan, out _));
    }

    [Fact]
    public void RequiredSearchQueryCannotBeOmitted()
    {
        var plan = Plan(Call("search_pdf"));
        Assert.False(AiToolRegistry.Validate(plan, out _));
    }

    [Fact]
    public void EmptyRequiredSearchQueryIsRejected()
    {
        var plan = Plan(Call("search_pdf", """{"query":"   "}"""));
        Assert.False(AiToolRegistry.Validate(plan, out _));
    }

    [Fact]
    public void PageNumberMustBeAnInteger()
    {
        var action = new AiToolCall("navigate_to_page", new Dictionary<string, JsonElement>
        {
            ["pageNumber"] = JsonDocument.Parse("2.5").RootElement
        }, false);

        var plan = Plan(action);
        Assert.False(AiToolRegistry.Validate(plan, out var error));
        Assert.Contains("integer", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PageNumberMustBePositive()
    {
        var plan = Plan(Call("navigate_to_page", """{"pageNumber":0}"""));
        Assert.False(AiToolRegistry.Validate(plan, out _));
    }

    [Fact]
    public void DestructiveActionsAreMarkedForConfirmation()
    {
        Assert.True(AiToolRegistry.Find("delete_current_page")?.Destructive == true);
        Assert.True(AiToolRegistry.Find("replace_current_page")?.Destructive == true);
        Assert.True(AiToolRegistry.Find("close_active_pdf")?.Destructive == true);
    }
}
