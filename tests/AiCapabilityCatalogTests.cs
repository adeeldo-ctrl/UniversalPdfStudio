using UniversalPdfStudio.Services;
using Xunit;

namespace UniversalPdfStudio.Ai.Tests;

public sealed class AiCapabilityCatalogTests
{
    [Fact]
    public void DocumentsOptInTextOnlyPdfContextAndItsBounds()
    {
        Assert.Contains("Include PDF text context option is off by default", AiCapabilityCatalog.Knowledge, StringComparison.Ordinal);
        Assert.Contains("24,000 characters", AiCapabilityCatalog.Knowledge, StringComparison.Ordinal);
        Assert.Contains("page images and original PDF bytes are never sent", AiCapabilityCatalog.Knowledge, StringComparison.Ordinal);
        Assert.Contains("up to 300 pages", AiCapabilityCatalog.Knowledge, StringComparison.Ordinal);
    }

    [Fact]
    public void ClearlyStatesVisualInspectionLimit()
    {
        Assert.Contains("does not visually inspect the rendered PDF page", AiCapabilityCatalog.Knowledge, StringComparison.Ordinal);
        Assert.Contains("font appearance or image context", AiCapabilityCatalog.Knowledge, StringComparison.Ordinal);
    }

    [Fact]
    public void CapabilityVersionIsExplicit()
    {
        Assert.False(string.IsNullOrWhiteSpace(AiCapabilityCatalog.Version));
        Assert.Matches(@"^\d+\.\d+\.\d+$", AiCapabilityCatalog.Version);
    }
}
