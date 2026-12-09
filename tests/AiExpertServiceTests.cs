using UniversalPdfStudio.Services;
using Xunit;

namespace UniversalPdfStudio.Ai.Tests;

public sealed class AiExpertServiceTests
{
    private static readonly AiDocumentContext EmptyContext =
        new(null, 0, 0, null, "View PDF", "Select", false, false);

    [Fact]
    public async Task RejectsEmptyPromptWithoutStartingInference()
    {
        var service = new AiExpertService();
        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CreatePlanAsync(" ", EmptyContext));
    }

    [Fact]
    public void OfflineModelPathIsInsideApplicationFolder()
    {
        Assert.EndsWith(
            Path.Combine("Models", LocalAiModelService.ModelFileName),
            LocalAiModelService.ModelPath,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MissingBundledModelFailsClearlyInsteadOfCallingAService()
    {
        if (LocalAiModelService.IsModelAvailable)
            return;

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => LocalAiModelService.GenerateAsync("system", "hello"));
    }

    [Fact]
    public void ToolRegistryContainsWatermarkWorkflow()
    {
        Assert.True(AiToolRegistry.Contains("open_watermark"));
    }
}
