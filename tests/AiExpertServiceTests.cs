using System.IO;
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
    public async Task BundledOfflineModelRunsInProcessWhenIncludedInReleasePackage()
    {
        if (!LocalAiModelService.IsModelAvailable)
            return; // Standard compile/test workflow intentionally omits the 1.1 GB model.

        string response = await LocalAiModelService.GenerateAsync(
            "You are a local runtime smoke test. Reply briefly and do not call tools.",
            "Reply with the single word READY.");
        Assert.False(string.IsNullOrWhiteSpace(response));
    }

    [Fact]
    public void ToolRegistryContainsWatermarkWorkflow()
    {
        Assert.True(AiToolRegistry.Contains("open_watermark"));
    }
}
