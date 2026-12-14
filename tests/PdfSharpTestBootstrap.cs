using System.Runtime.CompilerServices;
using UniversalPdfStudio.Services;
using Xunit;

// PdfSharp font settings are process-wide and must be initialized before any test
// creates a PdfDocument or XFont. Serial execution also avoids races in that global state.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace UniversalPdfStudio.Tests;

internal static class PdfSharpTestBootstrap
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        PdfFontHelper.EnsureInitialized();
    }
}
