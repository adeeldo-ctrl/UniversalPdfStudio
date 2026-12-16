using System.IO;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using UniversalPdfStudio.Services;
using UniversalPdfStudio.Infrastructure;
using UniversalPdfStudio.Models;
using SkiaSharp;
using Xunit;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace UniversalPdfStudio.Tests;

public sealed class PdfWorkspaceRegressionTests
{
    [Fact]
    public async Task Ocr_ScanDetectionFindsImageOnlyPagesButSkipsNativeTextAndBlankPages()
    {
        using var source = new PdfDocument();
        var nativePage = source.AddPage();
        using (var graphics = XGraphics.FromPdfPage(nativePage))
        {
            graphics.DrawString(
                "This page contains enough selectable native text to avoid unnecessary OCR detection.",
                new XFont("Arial", 12), XBrushes.Black, new XPoint(24, 40));
        }

        var scannedPage = source.AddPage();
        using (var bitmap = new SKBitmap(640, 840))
        {
            bitmap.Erase(SKColors.White);
            using (var canvas = new SKCanvas(bitmap))
            using (var paint = new SKPaint { Color = SKColors.Black, TextSize = 34, IsAntialias = true })
            {
                canvas.DrawText("Scanned page sample", 45, 130, paint);
                canvas.DrawText("Recognize this image", 45, 200, paint);
                canvas.Flush();
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            using var imageStream = new MemoryStream(encoded.ToArray());
            using var xImage = XImage.FromStream(imageStream);
            using var graphics = XGraphics.FromPdfPage(scannedPage);
            graphics.DrawImage(xImage, 20, 20, scannedPage.Width - 40, scannedPage.Height - 40);
        }

        source.AddPage(); // genuinely blank page should not trigger OCR
        using var pdfStream = new MemoryStream();
        source.Save(pdfStream, false);

        var detected = await OcrService.DetectScannedPagesAsync(pdfStream.ToArray());

        Assert.Equal(new[] { 1 }, detected);
    }

    [Fact]
    public void PdfiumTextInspection_UsesVisibleGlyphBoundsNotLeadingWhitespace()
    {
        byte[] source = CreateTextPdf("          Visible text");

        var detected = PdfInspectService.InspectPage(source, 0).TextBlocks;
        var block = Assert.Single(detected);

        using var pdf = PdfPigDocument.Open(new MemoryStream(source));
        var visibleWord = Assert.Single(pdf.GetPage(1).GetWords().Where(word => word.Text == "Visible"));

        // The edit target must begin at the first visible glyph, not at the
        // text object's origin, which includes the ten leading spaces.
        Assert.InRange(Math.Abs(block.X - visibleWord.BoundingBox.Left), 0, 2.5);
        Assert.True(block.X > 30, $"Expected visible text to start after leading whitespace, got X={block.X:0.##}.");
        Assert.NotEmpty(block.NativeTextPrefix);
        Assert.All(block.NativeTextPrefix, character => Assert.True(char.IsWhiteSpace(character)));
        Assert.StartsWith(block.NativeTextPrefix, block.Text);
    }

    [Fact]
    public void Ocr_RtlScriptsUseSearchableOnlyReconstructionSafetyPath()
    {
        Assert.True(OcrService.ContainsRightToLeftScript("اردو متن"));
        Assert.True(OcrService.ContainsRightToLeftScript("العربية"));
        Assert.True(OcrService.ContainsRightToLeftScript("עברית"));
        Assert.False(OcrService.ContainsRightToLeftScript("English document 123"));
        Assert.False(OcrService.ContainsRightToLeftScript(string.Empty));
        Assert.False(OcrService.ContainsRightToLeftScript(null));
    }

    [Fact]
    public void BatchRotate_ProcessesFilesWithoutOverwritingSourcesAndReportsProgress()
    {
        string root = Path.Combine(Path.GetTempPath(), "PdfEditorBatchTests", Guid.NewGuid().ToString("N"));
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(root);
        try
        {
            string first = Path.Combine(root, "first.pdf");
            string second = Path.Combine(root, "second.pdf");
            byte[] firstBytes = CreatePdf(100, 110);
            byte[] secondBytes = CreatePdf(120);
            File.WriteAllBytes(first, firstBytes);
            File.WriteAllBytes(second, secondBytes);
            Directory.CreateDirectory(output);
            string existingOutput = Path.Combine(output, "first_rotate.pdf");
            File.WriteAllText(existingOutput, "keep this existing file");
            var progressUpdates = new List<BatchPdfProgress>();
            var progress = new InlineProgress<BatchPdfProgress>(progressUpdates.Add);

            var results = BatchPdfService.ProcessFiles(
                new[] { first, second, first }, output,
                new BatchPdfOptions(BatchPdfOperation.Rotate, RotationDegrees: 90), progress);

            Assert.Equal(2, results.Count);
            Assert.All(results, result => Assert.True(result.Succeeded, result.Error));
            Assert.All(results, result => Assert.True(File.Exists(result.OutputPath)));
            Assert.EndsWith("first_rotate_2.pdf", results[0].OutputPath!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("keep this existing file", File.ReadAllText(existingOutput));
            Assert.Equal(firstBytes, File.ReadAllBytes(first));
            Assert.Equal(secondBytes, File.ReadAllBytes(second));
            Assert.Equal(new[] { 1, 2 }, progressUpdates.Select(item => item.Completed));
            Assert.All(results, result =>
            {
                using var stream = File.OpenRead(result.OutputPath!);
                using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
                for (int pageIndex = 0; pageIndex < pdf.PageCount; pageIndex++)
                    Assert.Equal(90, pdf.Pages[pageIndex].Rotate);
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task BatchRotate_ConcurrentJobsReserveDistinctOutputNames()
    {
        string root = Path.Combine(Path.GetTempPath(), "PdfEditorBatchTests", Guid.NewGuid().ToString("N"));
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(root);
        try
        {
            string sourcePath = Path.Combine(root, "same-name.pdf");
            byte[] source = CreatePdf(140, 160);
            File.WriteAllBytes(sourcePath, source);

            var options = new BatchPdfOptions(BatchPdfOperation.Rotate, RotationDegrees: 90);
            var jobs = await Task.WhenAll(
                Task.Run(() => BatchPdfService.ProcessFiles(new[] { sourcePath }, output, options)),
                Task.Run(() => BatchPdfService.ProcessFiles(new[] { sourcePath }, output, options)));

            var results = jobs.SelectMany(result => result).ToArray();
            Assert.Equal(2, results.Length);
            Assert.All(results, result => Assert.True(result.Succeeded, result.Error));
            Assert.Equal(2, results.Select(result => result.OutputPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(results, result => Assert.True(File.Exists(result.OutputPath)));
            Assert.Equal(source, File.ReadAllBytes(sourcePath));
            Assert.Equal(2, Directory.GetFiles(output, "*.pdf").Length);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BatchWatermark_UsesExistingWatermarkEngineAndPreservesSource()
    {
        string root = Path.Combine(Path.GetTempPath(), "PdfEditorBatchTests", Guid.NewGuid().ToString("N"));
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(root);
        try
        {
            string sourcePath = Path.Combine(root, "source.pdf");
            byte[] source = CreatePdf(200, 220);
            File.WriteAllBytes(sourcePath, source);
            var watermark = new WatermarkConfig
            {
                Name = "Batch test watermark",
                Text = "BATCH COPY",
                IsEnabled = true,
                PageScope = WatermarkPageScope.AllPages
            };

            var result = Assert.Single(BatchPdfService.ProcessFiles(
                new[] { sourcePath }, output,
                new BatchPdfOptions(BatchPdfOperation.Watermark, Watermark: watermark)));

            Assert.True(result.Succeeded, result.Error);
            Assert.True(File.Exists(result.OutputPath));
            Assert.Equal(source, File.ReadAllBytes(sourcePath));
            Assert.Single(WatermarkService.ReadWatermarks(File.ReadAllBytes(result.OutputPath!)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BatchRotate_IsolatesMissingFileAndDoesNotStopFollowingFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "PdfEditorBatchTests", Guid.NewGuid().ToString("N"));
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(root);
        try
        {
            string missing = Path.Combine(root, "missing.pdf");
            string valid = Path.Combine(root, "valid.pdf");
            File.WriteAllBytes(valid, CreatePdf(100));

            var results = BatchPdfService.ProcessFiles(
                new[] { missing, valid }, output,
                new BatchPdfOptions(BatchPdfOperation.Rotate));

            Assert.Equal(2, results.Count);
            Assert.False(results[0].Succeeded);
            Assert.Contains("not found", results[0].Error, StringComparison.OrdinalIgnoreCase);
            Assert.True(results[1].Succeeded, results[1].Error);
            Assert.True(File.Exists(results[1].OutputPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task BatchOcr_ReportsEmptyPdfAsPerFileFailureAndPreservesSource()
    {
        string root = Path.Combine(Path.GetTempPath(), "PdfEditorBatchTests", Guid.NewGuid().ToString("N"));
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(root);
        try
        {
            string sourcePath = Path.Combine(root, "empty-scan.pdf");
            byte[] source = Array.Empty<byte>();
            File.WriteAllBytes(sourcePath, source);

            var result = Assert.Single(await BatchPdfService.ProcessFilesAsync(
                new[] { sourcePath }, output,
                new BatchPdfOptions(BatchPdfOperation.Ocr)));

            Assert.False(result.Succeeded);
            Assert.Contains("empty", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(source, File.ReadAllBytes(sourcePath));
            Assert.False(Directory.Exists(output) && Directory.EnumerateFiles(output).Any());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BatchOcr_OptionsExposeVisibleEditableReconstruction()
    {
        var options = new BatchPdfOptions(
            BatchPdfOperation.Ocr,
            OcrLanguageTag: "en-US",
            OcrVisibleEditableText: true);

        Assert.Equal("en-US", options.OcrLanguageTag);
        Assert.True(options.OcrVisibleEditableText);
    }

    [Fact]
    public void BatchOcr_RequiresAsyncEntryPoint()
    {
        Assert.Throws<InvalidOperationException>(() => BatchPdfService.ProcessFiles(
            new[] { "not-opened.pdf" }, Path.GetTempPath(),
            new BatchPdfOptions(BatchPdfOperation.Ocr)));
    }

    [Fact]
    public void OrganizePages_ReordersSelectedPagesAndPreservesSourceBytes()
    {
        byte[] source = CreatePdf(100, 110, 120, 130);
        byte[] snapshot = source.ToArray();

        byte[] reordered = PdfEditorService.ReorderPages(source, new[] { 2, 0, 3, 1 });

        Assert.Equal(snapshot, source);
        using var stream = new MemoryStream(reordered);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(4, pdf.PageCount);
        Assert.Equal(new[] { 120d, 100d, 130d, 110d },
            Enumerable.Range(0, pdf.PageCount).Select(pageIndex => pdf.Pages[pageIndex].Width.Point).ToArray());
    }

    [Fact]
    public void OrganizePages_InsertsBlankPageAtRequestedPosition()
    {
        byte[] source = CreatePdf(100, 110, 120);
        byte[] snapshot = source.ToArray();

        byte[] inserted = PdfEditorService.InsertBlankPage(source, 1, 300, 400);

        Assert.Equal(snapshot, source);
        using var stream = new MemoryStream(inserted);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(4, pdf.PageCount);
        Assert.Equal(new[] { 100d, 300d, 110d, 120d },
            Enumerable.Range(0, pdf.PageCount).Select(pageIndex => pdf.Pages[pageIndex].Width.Point).ToArray());
        Assert.Equal(400, pdf.Pages[1].Height.Point, 1);
    }

    [Fact]
    public void OrganizePages_RejectsIncompleteOrDuplicateReorderMaps()
    {
        byte[] source = CreatePdf(100, 110, 120);

        Assert.Throws<ArgumentException>(() =>
            PdfEditorService.ReorderPages(source, new[] { 0, 1 }));
        Assert.Throws<ArgumentException>(() =>
            PdfEditorService.ReorderPages(source, new[] { 0, 0, 2 }));
        Assert.Throws<ArgumentException>(() =>
            PdfEditorService.ReorderPages(source, new[] { 0, 1, 3 }));
    }

    [Fact]
    public void RotatePages_RotatesOnlySelectedPagesAndNormalizesAngles()
    {
        byte[] source = CreatePdf(100, 110, 120);
        byte[] once = PdfEditorService.RotatePages(source, new[] { 0, 2, 2 }, 90);
        byte[] twice = PdfEditorService.RotatePages(once, new[] { 0 }, 270);

        using var stream = new MemoryStream(twice);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(3, pdf.PageCount);
        Assert.Equal(0, pdf.Pages[0].Rotate);
        Assert.Equal(0, pdf.Pages[1].Rotate);
        Assert.Equal(90, pdf.Pages[2].Rotate);
    }

    [Fact]
    public void RotatePages_RejectsInvalidSelectionAndNonRightAngleRotation()
    {
        byte[] source = CreatePdf(100, 110);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PdfEditorService.RotatePages(source, Array.Empty<int>(), 90));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PdfEditorService.RotatePages(source, new[] { 0, 4 }, 90));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PdfEditorService.RotatePages(source, new[] { 0 }, 45));
    }

    [Fact]
    public void BakeAnnotations_PreservesRotationAndProducesValidPdf()
    {
        byte[] source = CreatePdf(200);
        var annotation = new PageAnnotation
        {
            PageIndex = 0,
            Type = AnnotationType.ShapeRect,
            X = 30,
            Y = 40,
            Width = 80,
            Height = 50,
            RotationDegrees = 37,
            ColorHex = "#2563EB"
        };

        var clone = annotation.Clone();
        Assert.Equal(37, clone.RotationDegrees);

        byte[] result = PdfEditorService.BakeAnnotations(source, new[] { annotation });
        using var stream = new MemoryStream(result);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Single(pdf.Pages);
    }

    [Fact]
    public void DeletePages_RemovesSelectedPagesAndPreservesRemainingOrder()
    {
        byte[] source = CreatePdf(100, 110, 120, 130);
        byte[] result = PdfEditorService.DeletePages(source, new[] { 1, 3 });

        using var stream = new MemoryStream(result);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(2, pdf.PageCount);
        Assert.Equal(100, pdf.Pages[0].Width.Point, 1);
        Assert.Equal(120, pdf.Pages[1].Width.Point, 1);
    }

    [Fact]
    public void CropPages_SetsVisibleCropBoxAndKeepsPageCount()
    {
        byte[] source = CreatePdf(200, 240);
        byte[] result = PdfEditorService.CropPages(source, new[] { 0 }, 10, 20, 30, 40);

        using var stream = new MemoryStream(result);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(2, pdf.PageCount);
        Assert.Equal(10, pdf.Pages[0].CropBox.X1, 1);
        Assert.Equal(40, pdf.Pages[0].CropBox.Y1, 1);
        Assert.Equal(170, pdf.Pages[0].CropBox.X2, 1);
        Assert.Equal(380, pdf.Pages[0].CropBox.Y2, 1);
        Assert.Equal(200, pdf.Pages[0].Width.Point, 1);
    }

    [Fact]
    public void ResetCropPages_RestoresFullMediaBoxWithoutChangingPageCount()
    {
        byte[] source = CreatePdf(200, 240);
        byte[] cropped = PdfEditorService.CropPages(source, new[] { 0 }, 10, 20, 30, 40);
        byte[] restored = PdfEditorService.ResetCropPages(cropped, new[] { 0 });

        using var stream = new MemoryStream(restored);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(2, pdf.PageCount);
        Assert.Equal(pdf.Pages[0].MediaBox.X1, pdf.Pages[0].CropBox.X1, 1);
        Assert.Equal(pdf.Pages[0].MediaBox.Y1, pdf.Pages[0].CropBox.Y1, 1);
        Assert.Equal(pdf.Pages[0].MediaBox.X2, pdf.Pages[0].CropBox.X2, 1);
        Assert.Equal(pdf.Pages[0].MediaBox.Y2, pdf.Pages[0].CropBox.Y2, 1);
    }

    [Fact]
    public void CropPages_AppliesSameMarginsToMultipleSelectedPages()
    {
        byte[] source = CreatePdf(200, 240, 260);
        byte[] result = PdfEditorService.CropPages(source, new[] { 0, 2, 2 }, 5, 10, 15, 20);

        using var stream = new MemoryStream(result);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(3, pdf.PageCount);
        Assert.Equal(5, pdf.Pages[0].CropBox.X1, 1);
        Assert.Equal(390, pdf.Pages[0].CropBox.Y2, 1);
        Assert.Equal(5, pdf.Pages[2].CropBox.X1, 1);
        // CropBox uses a bottom-left origin: a 10pt top margin leaves Y2 at height - 10.
        Assert.Equal(390, pdf.Pages[2].CropBox.Y2, 1);
        Assert.Equal(pdf.Pages[1].MediaBox.X1, pdf.Pages[1].CropBox.X1, 1);
    }

    [Fact]
    public void ResetCropPages_RestoresOnlyRequestedPages()
    {
        byte[] source = CreatePdf(200, 240, 260);
        byte[] cropped = PdfEditorService.CropPages(source, new[] { 0, 1 }, 5, 10, 15, 20);
        byte[] restored = PdfEditorService.ResetCropPages(cropped, new[] { 1 });

        using var stream = new MemoryStream(restored);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.NotEqual(pdf.Pages[0].MediaBox.X1, pdf.Pages[0].CropBox.X1);
        Assert.Equal(pdf.Pages[1].MediaBox.X1, pdf.Pages[1].CropBox.X1, 1);
        Assert.Equal(pdf.Pages[2].MediaBox.X1, pdf.Pages[2].CropBox.X1, 1);
    }

    [Fact]
    public void CropPages_RejectsMarginsThatRemoveTheWholePage()
    {
        byte[] source = CreatePdf(200);
        Assert.Throws<ArgumentException>(() =>
            PdfEditorService.CropPages(source, new[] { 0 }, 100, 0, 100, 0));
    }

    [Fact]
    public void ReplacePagesFromPdf_ReplacesMatchingTargetRangeInOrder()
    {
        byte[] destination = CreatePdf(100, 110, 120);
        byte[] replacements = CreatePdf(210, 220);

        byte[] result = PdfEditorService.ReplacePagesFromPdf(
            destination, replacements, new[] { 0, 2 }, new[] { 0, 1 });

        using var stream = new MemoryStream(result);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(3, pdf.PageCount);
        Assert.Equal(210, pdf.Pages[0].Width.Point, 1);
        Assert.Equal(110, pdf.Pages[1].Width.Point, 1);
        Assert.Equal(220, pdf.Pages[2].Width.Point, 1);
    }

    [Fact]
    public void ReplacePagesFromPdf_RejectsDifferentRangeLengths()
    {
        byte[] destination = CreatePdf(100, 110);
        byte[] replacements = CreatePdf(210);

        Assert.Throws<ArgumentException>(() =>
            PdfEditorService.ReplacePagesFromPdf(destination, replacements, new[] { 0, 1 }, new[] { 0 }));
    }

    [Fact]
    public void SplitPdfAdvanced_ByPageCountCreatesExpectedParts()
    {
        byte[] source = CreatePdf(100, 110, 120);
        string folder = CreateTempFolder();
        try
        {
            var files = PdfEditorService.SplitPdfAdvanced(source, folder, "pages", 2, 0, false);
            Assert.Equal(2, files.Count);
            using var first = PdfReader.Open(files[0], PdfDocumentOpenMode.Import);
            using var second = PdfReader.Open(files[1], PdfDocumentOpenMode.Import);
            Assert.Equal(2, first.PageCount);
            Assert.Equal(1, second.PageCount);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void BookmarkService_ListsAddsRenamesAndRemovesPageDestinations()
    {
        byte[] source = CreateBookmarkedPdf();
        var listed = PdfBookmarkService.List(source);
        Assert.Equal(2, listed.Count);
        Assert.Equal("Introduction", listed[0].Title);
        Assert.Equal(1, listed[0].PageNumber);
        Assert.Equal("Appendix", listed[1].Title);
        Assert.Equal(3, listed[1].PageNumber);

        byte[] added = PdfBookmarkService.Add(source, "New section", 2);
        Assert.Equal(3, PdfBookmarkService.List(added).Count);

        byte[] renamed = PdfBookmarkService.Rename(added, new[] { 2 }, "Middle section");
        Assert.Equal("Middle section", PdfBookmarkService.List(renamed)[2].Title);

        byte[] removed = PdfBookmarkService.Remove(renamed, new[] { 1 });
        var remaining = PdfBookmarkService.List(removed);
        Assert.Equal(2, remaining.Count);
        Assert.Equal("Introduction", remaining[0].Title);
        Assert.Equal("Middle section", remaining[1].Title);
    }

    [Fact]
    public void BookmarkService_PreservesNestedOutlinesWhenEditingTopLevelEntries()
    {
        using var sourceDocument = new PdfDocument();
        var first = sourceDocument.AddPage();
        var second = sourceDocument.AddPage();
        var third = sourceDocument.AddPage();
        var parent = sourceDocument.Outlines.Add("Chapter", first, true);
        parent.Outlines.Add("Section", second, true);
        sourceDocument.Outlines.Add("Appendix", third, true);
        using var sourceStream = new MemoryStream();
        sourceDocument.Save(sourceStream, false);

        byte[] renamed = PdfBookmarkService.Rename(sourceStream.ToArray(), new[] { 0 }, "Main chapter");
        var listed = PdfBookmarkService.List(renamed);
        Assert.Equal(3, listed.Count);
        Assert.Equal("Main chapter", listed[0].Title);
        Assert.Equal(0, listed[0].Depth);
        Assert.Equal("Section", listed[1].Title);
        Assert.Equal(1, listed[1].Depth);
        Assert.Equal("Appendix", listed[2].Title);
        Assert.Equal(0, listed[2].Depth);
    }

    [Fact]
    public void BookmarkService_RejectsInvalidPageAndBookmarkSelection()
    {
        byte[] source = CreateBookmarkedPdf();
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfBookmarkService.Add(source, "Invalid", 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfBookmarkService.Rename(source, new[] { 8 }, "Invalid"));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfBookmarkService.Remove(source, new[] { 8 }));
    }

    [Fact]
    public void SplitPdfAdvanced_ByTopLevelBookmarksSplitsAtBookmarkPagesAndCopiesBookmarks()
    {
        byte[] source = CreateBookmarkedPdf();
        string folder = CreateTempFolder();
        try
        {
            var files = PdfEditorService.SplitPdfAdvanced(source, folder, "bookmarks", 1, 0, true);
            Assert.Equal(2, files.Count);

            using var first = PdfReader.Open(files[0], PdfDocumentOpenMode.Import);
            using var second = PdfReader.Open(files[1], PdfDocumentOpenMode.Import);
            Assert.Equal(2, first.PageCount);
            Assert.Equal(1, second.PageCount);
            Assert.Equal("Introduction", first.Outlines[0].Title);
            Assert.Equal("Appendix", second.Outlines[0].Title);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SplitPdfAdvanced_ByVerySmallTargetSizeSplitsOnlyAtPageBoundaries()
    {
        byte[] source = CreatePdf(100, 110, 120);
        string folder = CreateTempFolder();
        try
        {
            var files = PdfEditorService.SplitPdfAdvanced(source, folder, "size", 1, 0.0001, false);
            Assert.Equal(3, files.Count);
            foreach (string file in files)
            {
                using var part = PdfReader.Open(file, PdfDocumentOpenMode.Import);
                Assert.Equal(1, part.PageCount);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task CompareWorkspace_ReportsRepeatedWordInsertionInSequence()
    {
        byte[] original = CreateTextPdf("alpha beta");
        byte[] revised = CreateTextPdf("alpha alpha beta");

        var result = await PdfComparisonService.CompareAsync(original, revised, renderDpi: 72);

        var page = Assert.Single(result.Pages);
        Assert.Equal(PdfPageDifferenceKind.Changed, page.Difference);
        Assert.Equal(new[] { "alpha" }, page.AddedText);
        Assert.Empty(page.RemovedText);
    }

    [Fact]
    public async Task CompareWorkspace_ReportsRepeatedWordDeletionInSequence()
    {
        byte[] original = CreateTextPdf("alpha alpha beta");
        byte[] revised = CreateTextPdf("alpha beta");

        var result = await PdfComparisonService.CompareAsync(original, revised, renderDpi: 72);

        var page = Assert.Single(result.Pages);
        Assert.Equal(PdfPageDifferenceKind.Changed, page.Difference);
        Assert.Empty(page.AddedText);
        Assert.Equal(new[] { "alpha" }, page.RemovedText);
    }

    [Fact]
    public async Task CompareWorkspace_ReportsWordReorderingAsOrderedChanges()
    {
        byte[] original = CreateTextPdf("alpha beta");
        byte[] revised = CreateTextPdf("beta alpha");

        var result = await PdfComparisonService.CompareAsync(original, revised, renderDpi: 72);

        var page = Assert.Single(result.Pages);
        Assert.Equal(PdfPageDifferenceKind.Changed, page.Difference);
        Assert.Single(page.AddedText);
        Assert.Single(page.RemovedText);
        Assert.Equal(page.AddedText[0], page.RemovedText[0]);
    }

    [Fact]
    public async Task CompareWorkspace_IdenticalPdfsAreReportedUnchanged()
    {
        byte[] source = CreatePdf(100, 110);

        var result = await PdfComparisonService.CompareAsync(source, source, renderDpi: 72);

        Assert.Equal(2, result.OriginalPageCount);
        Assert.Equal(2, result.RevisedPageCount);
        Assert.Equal(0, result.ChangedPageCount);
        Assert.Equal(0, result.AddedPageCount);
        Assert.Equal(0, result.RemovedPageCount);
        Assert.All(result.Pages, page => Assert.Equal(PdfPageDifferenceKind.Unchanged, page.Difference));
    }

    [Fact]
    public async Task CompareWorkspace_DoesNotModifyEitherInputBuffer()
    {
        byte[] original = CreatePdf(100, 110);
        byte[] revised = CreatePdf(100, 110);
        byte[] originalSnapshot = original.ToArray();
        byte[] revisedSnapshot = revised.ToArray();

        var result = await PdfComparisonService.CompareAsync(original, revised, renderDpi: 72);

        Assert.Equal(originalSnapshot, original);
        Assert.Equal(revisedSnapshot, revised);
        Assert.Equal(0, result.ChangedPageCount);
    }

    [Fact]
    public async Task CompareWorkspace_HonorsCancellationBeforeStarting()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PdfComparisonService.CompareAsync(
                CreatePdf(100), CreatePdf(100), cancellationToken: cancellation.Token));
    }

    [Fact]
    public void BakeAnnotations_ChangingOneNativeWordKeepsNeighbouringTextPosition()
    {
        byte[] source = CreateTwoTextObjectPdf();
        var edit = new PageAnnotation
        {
            PageIndex = 0,
            Type = AnnotationType.EditedText,
            IsNativePdfTextEdit = true,
            PdfiumObjectIndex = 0,
            OriginalBounds = new RectPt(24, 28, 100, 18),
            X = 24,
            Y = 28,
            Width = 100,
            Height = 18,
            Text = "replacement",
            FontFamily = "Arial",
            FontSize = 12,
            OriginalNativeFontSize = 12,
            ColorHex = "#000000",
            OriginalNativeColorHex = "#000000"
        };

        byte[] result = PdfEditorService.BakeAnnotations(source, new[] { edit });
        using var originalPdf = PdfPigDocument.Open(new MemoryStream(source));
        using var editedPdf = PdfPigDocument.Open(new MemoryStream(result));
        var originalNeighbour = Assert.Single(originalPdf.GetPage(1).GetWords()
            .Where(word => word.Text == "NEIGHBOR"));
        var editedNeighbour = Assert.Single(editedPdf.GetPage(1).GetWords()
            .Where(word => word.Text == "NEIGHBOR"));
        Assert.Equal(originalNeighbour.BoundingBox.Left, editedNeighbour.BoundingBox.Left, 2);
        Assert.Equal(originalNeighbour.BoundingBox.Bottom, editedNeighbour.BoundingBox.Bottom, 2);
        Assert.Contains(editedPdf.GetPage(1).GetWords(), word => word.Text == "replacement");
        Assert.DoesNotContain(editedPdf.GetPage(1).GetWords(), word => word.Text == "old");
    }

    [Fact]
    public void BakeAnnotations_MovingOneNativeTextObjectKeepsNeighbouringTextPosition()
    {
        byte[] source = CreateTwoTextObjectPdf();
        var move = new PageAnnotation
        {
            PageIndex = 0,
            Type = AnnotationType.EditedText,
            IsNativePdfTextEdit = true,
            PdfiumObjectIndex = 0,
            OriginalBounds = new RectPt(24, 28, 100, 18),
            X = 64,
            Y = 28,
            Width = 100,
            Height = 18,
            Text = "old",
            FontFamily = "Arial",
            FontSize = 12,
            OriginalNativeFontSize = 12,
            ColorHex = "#000000",
            OriginalNativeColorHex = "#000000"
        };

        byte[] result = PdfEditorService.BakeAnnotations(source, new[] { move });
        Console.WriteLine($"DIAG move edited-object baseline: source={GetWordBottom(source, "old"):R}; PdfSharpNoOp={GetWordBottom(PdfSharpNoOpRoundTrip(source), "old"):R}; baked={GetWordBottom(result, "old"):R}");
        using var originalPdf = PdfPigDocument.Open(new MemoryStream(source));
        using var movedPdf = PdfPigDocument.Open(new MemoryStream(result));

        var originalText = Assert.Single(originalPdf.GetPage(1).GetWords().Where(word => word.Text == "old"));
        var movedText = Assert.Single(movedPdf.GetPage(1).GetWords().Where(word => word.Text == "old"));
        var originalNeighbour = Assert.Single(originalPdf.GetPage(1).GetWords().Where(word => word.Text == "NEIGHBOR"));
        var movedNeighbour = Assert.Single(movedPdf.GetPage(1).GetWords().Where(word => word.Text == "NEIGHBOR"));

        Assert.Equal(40, movedText.BoundingBox.Left - originalText.BoundingBox.Left, 2);
        Assert.Equal(originalText.BoundingBox.Bottom, movedText.BoundingBox.Bottom, 2);
        Assert.Equal(originalNeighbour.BoundingBox.Left, movedNeighbour.BoundingBox.Left, 2);
        Assert.Equal(originalNeighbour.BoundingBox.Bottom, movedNeighbour.BoundingBox.Bottom, 2);
    }

    [Fact]
    public void BakeAnnotations_ResizingOneNativeTextObjectKeepsNeighbouringTextPosition()
    {
        byte[] source = CreateTwoTextObjectPdf();
        var resize = new PageAnnotation
        {
            PageIndex = 0,
            Type = AnnotationType.EditedText,
            IsNativePdfTextEdit = true,
            PdfiumObjectIndex = 0,
            OriginalBounds = new RectPt(24, 28, 100, 18),
            X = 24,
            Y = 28,
            Width = 160,
            Height = 30,
            Text = "old",
            FontFamily = "Arial",
            FontSize = 12,
            OriginalNativeFontSize = 12,
            ColorHex = "#000000",
            OriginalNativeColorHex = "#000000"
        };

        byte[] result = PdfEditorService.BakeAnnotations(source, new[] { resize });
        Console.WriteLine($"DIAG resize edited-object baseline: source={GetWordBottom(source, "old"):R}; PdfSharpNoOp={GetWordBottom(PdfSharpNoOpRoundTrip(source), "old"):R}; baked={GetWordBottom(result, "old"):R}");
        using var originalPdf = PdfPigDocument.Open(new MemoryStream(source));
        using var resizedPdf = PdfPigDocument.Open(new MemoryStream(result));

        var originalText = Assert.Single(originalPdf.GetPage(1).GetWords().Where(word => word.Text == "old"));
        var resizedText = Assert.Single(resizedPdf.GetPage(1).GetWords().Where(word => word.Text == "old"));
        var originalNeighbour = Assert.Single(originalPdf.GetPage(1).GetWords().Where(word => word.Text == "NEIGHBOR"));
        var resizedNeighbour = Assert.Single(resizedPdf.GetPage(1).GetWords().Where(word => word.Text == "NEIGHBOR"));

        Assert.Equal(originalText.BoundingBox.Left, resizedText.BoundingBox.Left, 2);
        Assert.Equal(originalText.BoundingBox.Bottom, resizedText.BoundingBox.Bottom, 2);
        Assert.Equal(originalNeighbour.BoundingBox.Left, resizedNeighbour.BoundingBox.Left, 2);
        Assert.Equal(originalNeighbour.BoundingBox.Bottom, resizedNeighbour.BoundingBox.Bottom, 2);
    }

    [Theory]
    [InlineData(TextAlignMode.Center)]
    [InlineData(TextAlignMode.Right)]
    public void BakeAnnotations_AlignedNativeTextKeepsOriginalBaseline(TextAlignMode alignment)
    {
        byte[] source = CreateTwoTextObjectPdf();
        const double boxX = 24;
        const double boxWidth = 100;
        var edit = new PageAnnotation
        {
            PageIndex = 0,
            Type = AnnotationType.EditedText,
            IsNativePdfTextEdit = true,
            PdfiumObjectIndex = 0,
            OriginalBounds = new RectPt(24, 28, 100, 18),
            X = boxX,
            Y = 28,
            Width = boxWidth,
            Height = 18,
            Text = "replacement",
            FontFamily = "Arial",
            FontSize = 12,
            OriginalNativeFontSize = 12,
            ColorHex = "#000000",
            OriginalNativeColorHex = "#000000",
            TextAlign = alignment
        };

        byte[] result = PdfEditorService.BakeAnnotations(source, new[] { edit });
        using var originalPdf = PdfPigDocument.Open(new MemoryStream(source));
        using var editedPdf = PdfPigDocument.Open(new MemoryStream(result));
        var originalText = Assert.Single(originalPdf.GetPage(1).GetWords().Where(word => word.Text == "old"));
        var replacement = Assert.Single(editedPdf.GetPage(1).GetWords().Where(word => word.Text == "replacement"));

        Assert.Equal(originalText.BoundingBox.Bottom, replacement.BoundingBox.Bottom, 2);
        if (alignment == TextAlignMode.Center)
            Assert.Equal(boxX + boxWidth / 2, replacement.BoundingBox.Centroid.X, 1);
        else
            Assert.Equal(boxX + boxWidth, replacement.BoundingBox.Right, 1);
    }

    [Fact]
    public void BakeAnnotations_PreservesAllWordsWhenReplacingNativeTextWithSpaces()
    {
        byte[] source = CreateTextPdf("old");
        var edit = new PageAnnotation
        {
            PageIndex = 0,
            Type = AnnotationType.EditedText,
            IsNativePdfTextEdit = true,
            PdfiumObjectIndex = 0,
            OriginalBounds = new RectPt(18, 24, 100, 24),
            X = 18,
            Y = 24,
            Width = 180,
            Height = 28,
            Text = "first second third",
            FontFamily = "Arial",
            FontSize = 12,
            ColorHex = "#000000",
            BackgroundColorHex = "#FFFFFFFF"
        };

        byte[] result = PdfEditorService.BakeAnnotations(source, new[] { edit });

        using var parsed = PdfPigDocument.Open(new MemoryStream(result));
        string extractedText = parsed.GetPage(1).Text;
        Assert.Contains("first", extractedText);
        Assert.Contains("second", extractedText);
        Assert.Contains("third", extractedText);
        Assert.DoesNotContain("old", extractedText);
    }

    [Fact]
    public void SignWorkspace_BakesSignatureImageAsPageContent()
    {
        byte[] source = CreatePdf(100);
        byte[] signaturePng;
        using (var bitmap = new SKBitmap(24, 12))
        {
            bitmap.Erase(new SKColor(20, 40, 90));
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            signaturePng = encoded.ToArray();
        }

        var signature = new PageAnnotation
        {
            Type = AnnotationType.Signature,
            PageIndex = 0,
            X = 12,
            Y = 18,
            Width = 90,
            Height = 34,
            ImageBytes = signaturePng
        };
        byte[] signedAppearance = PdfEditorService.BakeAnnotations(source, new[] { signature });

        using var stream = new MemoryStream(signedAppearance);
        using var opened = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Single(opened.Pages);
    }

    [Fact]
    public void ExtractImages_ReturnsEmptyForPdfWithoutImagesAndLeavesSourceUnchanged()
    {
        byte[] source = CreatePdf(100);
        string folder = CreateTempFolder();
        try
        {
            byte[] original = source.ToArray();
            var extracted = PdfEditorService.ExtractImages(source, folder);
            Assert.Empty(extracted);
            Assert.Equal(original, source);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ExtractImages_ExportsEmbeddedPngAndReportsItsDimensions()
    {
        byte[] pngBytes;
        using (var bitmap = new SKBitmap(16, 12))
        {
            bitmap.Erase(new SKColor(30, 90, 160));
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            pngBytes = encoded.ToArray();
        }

        using var document = new PdfDocument();
        var page = document.AddPage();
        using (var imageStream = new MemoryStream(pngBytes, writable: false))
        using (var image = XImage.FromStream(imageStream))
        using (var graphics = XGraphics.FromPdfPage(page))
            graphics.DrawImage(image, 10, 10, 80, 60);
        using var pdfStream = new MemoryStream();
        document.Save(pdfStream, false);

        string folder = CreateTempFolder();
        try
        {
            var extracted = PdfEditorService.ExtractImages(pdfStream.ToArray(), folder);
            var item = Assert.Single(extracted);
            Assert.Equal(1, item.PageNumber);
            Assert.Equal(16, item.Width);
            Assert.Equal(12, item.Height);
            Assert.Equal("PNG", item.Format);
            Assert.True(File.Exists(item.FilePath));
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(item.FilePath).Take(4));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FormsWorkspace_RejectsFillWhenPdfHasNoAcroForm()
    {
        byte[] source = CreatePdf(100);

        Assert.Throws<InvalidOperationException>(() =>
            PdfFormService.FillFields(source, Array.Empty<PdfFormFieldViewModel>()));
    }

    [Fact]
    public void ProtectPdf_EncryptsDocumentAndAllowsOpeningWithUserPassword()
    {
        byte[] source = CreatePdf(100);
        byte[] originalSnapshot = source.ToArray();
        var options = new PdfProtectionOptions(
            "user-password-123", "owner-password-456",
            true, true, false, false, true, true, false);

        byte[] protectedBytes = PdfSecurityService.Protect(source, options);

        Assert.Equal(originalSnapshot, source);
        Assert.NotEqual(originalSnapshot, protectedBytes);
        using var stream = new MemoryStream(protectedBytes);
        using var opened = PdfReader.Open(stream, options.UserPassword, PdfDocumentOpenMode.Import);
        Assert.Single(opened.Pages);
    }

    [Fact]
    public void ProtectPdf_RejectsMissingOrIdenticalPasswordsBeforeWriting()
    {
        byte[] source = CreatePdf(100);
        var missingUser = new PdfProtectionOptions(
            "", "owner-password-456", true, true, false, false, false, false, false);
        var identical = new PdfProtectionOptions(
            "same-password", "same-password", true, true, false, false, false, false, false);

        Assert.Throws<ArgumentException>(() => PdfSecurityService.Protect(source, missingUser));
        Assert.Throws<ArgumentException>(() => PdfSecurityService.Protect(source, identical));
    }

    [Fact]
    public void BatchProtect_EncryptsEachOutputAndLeavesSourcesUntouched()
    {
        string root = Path.Combine(Path.GetTempPath(), "PdfEditorBatchProtectTests", Guid.NewGuid().ToString("N"));
        string output = Path.Combine(root, "output");
        Directory.CreateDirectory(root);
        try
        {
            string sourcePath = Path.Combine(root, "source.pdf");
            byte[] source = CreatePdf(100, 120);
            File.WriteAllBytes(sourcePath, source);
            var protection = new PdfProtectionOptions(
                "batch-user-123", "batch-owner-456",
                true, true, false, false, false, false, false);

            var result = Assert.Single(BatchPdfService.ProcessFiles(
                new[] { sourcePath }, output,
                new BatchPdfOptions(BatchPdfOperation.Protect, Protection: protection)));

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(source, File.ReadAllBytes(sourcePath));
            using var stream = File.OpenRead(result.OutputPath!);
            using var opened = PdfReader.Open(stream, protection.UserPassword, PdfDocumentOpenMode.Import);
            Assert.Equal(2, opened.PageCount);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CompressPdf_PreservesPageCountAndProducesReadablePdf()
    {
        byte[] source = CreatePdf(100, 110);
        byte[] compressed = PdfEditorService.CompressPdf(source, CompressionLevel.Low);

        using var stream = new MemoryStream(compressed);
        using var opened = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(2, opened.PageCount);
    }

    [Fact]
    public void FormsWorkspace_ReturnsEmptyFieldListForPdfWithoutAcroForm()
    {
        byte[] source = CreatePdf(100);

        var fields = PdfFormService.ReadFields(source);

        Assert.Empty(fields);
    }

    [Fact]
    public void ResizePagesPreserveContent_ChangesOnlySelectedPageDimensions()
    {
        byte[] source = CreatePdf(200, 240, 260);
        byte[] result = PdfEditorService.ResizePagesPreserveContent(source, new[] { 0, 2, 2 }, 612, 792);

        using var stream = new MemoryStream(result);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Equal(3, pdf.PageCount);
        Assert.Equal(612, pdf.Pages[0].Width.Point, 1);
        Assert.Equal(792, pdf.Pages[0].Height.Point, 1);
        Assert.Equal(240, pdf.Pages[1].Width.Point, 1);
        Assert.Equal(612, pdf.Pages[2].Width.Point, 1);
        Assert.Equal(792, pdf.Pages[2].Height.Point, 1);
    }

    [Fact]
    public void ResizePagesPreserveContent_PreservesNonZeroPageBoxOrigin()
    {
        using var sourceDocument = new PdfDocument();
        var sourcePage = sourceDocument.AddPage();
        sourcePage.MediaBox = new PdfRectangle(new XPoint(20, 30), new XPoint(220, 430));
        sourcePage.CropBox = sourcePage.MediaBox;
        using var sourceStream = new MemoryStream();
        sourceDocument.Save(sourceStream, false);

        byte[] result = PdfEditorService.ResizePagesPreserveContent(
            sourceStream.ToArray(), new[] { 0 }, 612, 792);

        using var resultStream = new MemoryStream(result);
        using var resized = PdfReader.Open(resultStream, PdfDocumentOpenMode.Import);
        var box = resized.Pages[0].MediaBox;
        Assert.Equal(20, box.X1, 1);
        Assert.Equal(30, box.Y1, 1);
        Assert.Equal(632, box.X2, 1);
        Assert.Equal(822, box.Y2, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResizePagesWithContentTransform_ScalesSelectedPageAndSetsTargetBounds(bool fill)
    {
        byte[] source = CreatePdf(400);
        byte[] result = PdfEditorService.ResizePagesWithContentTransform(
            source, new[] { 0 }, 595.2756, 841.8898, fill);

        using var stream = new MemoryStream(result);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.Single(pdf.Pages);
        Assert.Equal(595.2756, pdf.Pages[0].Width.Point, 1);
        Assert.Equal(841.8898, pdf.Pages[0].Height.Point, 1);
        var streams = pdf.Pages[0].Contents.ToList();
        Assert.Equal(2, streams.Count);
        var openingContent = (PdfDictionary)((PdfReference)streams[0]).Value;
        var closingContent = (PdfDictionary)((PdfReference)streams[1]).Value;
        string openingStream = System.Text.Encoding.ASCII.GetString(openingContent.Stream!.UnfilteredValue);
        string closingStream = System.Text.Encoding.ASCII.GetString(closingContent.Stream!.UnfilteredValue);
        Assert.Contains("cm", openingStream);
        Assert.Contains("Q", closingStream);
        Assert.Contains("\n", openingStream);
        Assert.Contains("\n", closingStream);
        Assert.DoesNotContain("\\n", openingStream);
        Assert.DoesNotContain("\\n", closingStream);
    }

    [Fact]
    public void ResizePagesWithContentTransform_RejectsRotatedPages()
    {
        using var sourceDocument = new PdfDocument();
        var page = sourceDocument.AddPage();
        page.Rotate = 90;
        using var sourceStream = new MemoryStream();
        sourceDocument.Save(sourceStream, false);

        Assert.Throws<InvalidOperationException>(() =>
            PdfEditorService.ResizePagesWithContentTransform(sourceStream.ToArray(), new[] { 0 }, 595, 842, false));
    }

    [Fact]
    public void ResizePagesPreserveContent_RejectsInvalidDimensionsAndPageSelection()
    {
        byte[] source = CreatePdf(200);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PdfEditorService.ResizePagesPreserveContent(source, new[] { 0 }, 0, 792));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PdfEditorService.ResizePagesPreserveContent(source, new[] { 2 }, 612, 792));
    }


    [Fact]
    public void FormsWorkspace_ValidationReportsRequiredTextAndTextLength()
    {
        var required = new PdfFormFieldViewModel(
            "customer", "Customer", "Text", value: "", isTextField: true, isRequired: true, maxLength: 5);
        var tooLong = new PdfFormFieldViewModel(
            "reference", "Reference", "Text", value: "123456", isTextField: true, maxLength: 5);

        var errors = PdfFormService.ValidateFields(new[] { required, tooLong });

        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, error => error.Contains("Customer", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("5 characters", StringComparison.Ordinal));
    }

    [Fact]
    public void FormsWorkspace_FillFieldsRejectsInvalidValuesAtServiceBoundary()
    {
        byte[] source = CreatePdf(100);
        var required = new PdfFormFieldViewModel(
            "customer", "Customer", "Text", value: "",
            isTextField: true, isRequired: true);

        var error = Assert.Throws<InvalidOperationException>(() =>
            PdfFormService.FillFields(source, new[] { required }));

        Assert.Contains("Customer", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FormsWorkspace_ValidationRequiresCheckedRequiredCheckboxAndIgnoresDisabledFields()
    {
        var uncheckedRequired = new PdfFormFieldViewModel(
            "consent", "Consent", "Checkbox", isCheckBox: true, isRequired: true);
        var disabledRequired = new PdfFormFieldViewModel(
            "legacy", "Legacy field", "Text", isTextField: true,
            isRequired: true, isEnabled: false);

        var errors = PdfFormService.ValidateFields(new[] { uncheckedRequired, disabledRequired });

        Assert.Single(errors);
        Assert.Contains("Consent", errors[0], StringComparison.Ordinal);
        Assert.DoesNotContain(errors, error => error.Contains("Legacy field", StringComparison.Ordinal));

        uncheckedRequired.IsChecked = true;
        Assert.Empty(PdfFormService.ValidateFields(new[] { uncheckedRequired, disabledRequired }));
    }

    [Fact]
    public void FormsWorkspace_ValidationRejectsUnknownNonEditableChoice()
    {
        var field = new PdfFormFieldViewModel(
            "status", "Status", "Dropdown", value: "Unknown",
            isChoiceField: true, options: new[] { "Open", "Closed" });

        var errors = PdfFormService.ValidateFields(new[] { field });

        Assert.Single(errors);
        Assert.Contains("available options", errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void FormsWorkspace_ValidationAllowsEditableChoiceAndIgnoresUnsupportedFields()
    {
        var editable = new PdfFormFieldViewModel(
            "custom", "Custom", "Dropdown", value: "Other",
            isChoiceField: true, isEditableChoice: true, options: new[] { "A", "B" });
        var unsupported = new PdfFormFieldViewModel(
            "radio", "Radio", "Radio group", isUnsupported: true, isRequired: true);

        Assert.Empty(PdfFormService.ValidateFields(new[] { editable, unsupported }));
    }

    [Fact]
    public void DocumentInfo_InspectsMetadataAndPageGeometryWithoutChangingSource()
    {
        using var document = new PdfDocument();
        document.Info.Title = "Quarterly Report";
        document.Info.Author = "Example Author";
        document.Info.Subject = "Metadata inspection";
        document.Info.Keywords = "quarterly, report";
        document.Info.Creator = "PDF EDITOR";
        var first = document.AddPage();
        first.Width = XUnit.FromPoint(612);
        first.Height = XUnit.FromPoint(792);
        var second = document.AddPage();
        second.Width = XUnit.FromPoint(842);
        second.Height = XUnit.FromPoint(595);
        second.Rotate = 90;
        using var output = new MemoryStream();
        document.Save(output, false);
        byte[] source = output.ToArray();

        var result = PdfDocumentInfoService.Inspect(source);

        Assert.Equal(source, output.ToArray());
        Assert.Equal("Quarterly Report", result.Title);
        Assert.Equal("Example Author", result.Author);
        Assert.Equal("Metadata inspection", result.Subject);
        Assert.Equal("quarterly, report", result.Keywords);
        Assert.Equal("PDF EDITOR", result.Creator);
        Assert.Equal(2, result.PageCount);
        Assert.Equal(2, result.Pages.Count);
        Assert.Equal(612, result.Pages[0].WidthPoints, 1);
        Assert.Equal(792, result.Pages[0].HeightPoints, 1);
        Assert.Equal(0, result.Pages[0].RotationDegrees);
        Assert.Equal(842, result.Pages[1].WidthPoints, 1);
        Assert.Equal(595, result.Pages[1].HeightPoints, 1);
        Assert.Equal(90, result.Pages[1].RotationDegrees);
    }

    [Fact]
    public void DocumentInfo_UpdatesStandardMetadataInNewBytesAndPreservesSource()
    {
        using var document = new PdfDocument();
        document.Info.Title = "Original title";
        document.Info.Author = "Original author";
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(612);
        page.Height = XUnit.FromPoint(792);
        using var originalStream = new MemoryStream();
        document.Save(originalStream, false);
        byte[] source = originalStream.ToArray();
        byte[] sourceSnapshot = source.ToArray();

        byte[] updated = PdfDocumentInfoService.UpdateMetadata(
            source, "  Revised title  ", "  New author ", " Updated subject ", " alpha, beta ");

        Assert.Equal(sourceSnapshot, source);
        Assert.NotEqual(sourceSnapshot, updated);
        var info = PdfDocumentInfoService.Inspect(updated);
        Assert.Equal("Revised title", info.Title);
        Assert.Equal("New author", info.Author);
        Assert.Equal("Updated subject", info.Subject);
        Assert.Equal("alpha, beta", info.Keywords);
        Assert.Single(info.Pages);
        Assert.Equal(612, info.Pages[0].WidthPoints, 1);
        Assert.Equal(792, info.Pages[0].HeightPoints, 1);
    }

    [Fact]
    public void PdfiumFlattening_NoAnnotationsReturnsUnchangedCopyAndPreservesSource()
    {
        byte[] source = CreatePdf(612, 420);
        byte[] snapshot = source.ToArray();

        var result = PdfiumFlatteningService.Flatten(source);

        Assert.Equal(snapshot, source);
        Assert.Equal(snapshot, result.PdfBytes);
        Assert.Equal(0, result.FlattenedPageCount);
    }

    [Fact]
    public void PdfiumFlattening_RejectsInvalidPdfWithoutChangingInput()
    {
        byte[] source = [1, 2, 3, 4, 5];
        byte[] snapshot = source.ToArray();

        Assert.Throws<InvalidDataException>(() => PdfiumFlatteningService.Flatten(source));
        Assert.Equal(snapshot, source);
    }

    [Fact]
    public void PdfAttachments_AddListAndRemovePreserveSourceAndPageGeometry()
    {
        string folder = CreateTempFolder();
        try
        {
            byte[] source = CreatePdf(612, 420);
            Assert.Equal(0, PdfAttachmentService.CountPageLevelFileAttachmentAnnotations(source));
            byte[] sourceSnapshot = source.ToArray();
            string attachmentPath = Path.Combine(folder, "notes.txt");
            File.WriteAllText(attachmentPath, "Attachment sample content");

            byte[] withAttachment = PdfAttachmentService.Add(source, new[] { attachmentPath });
            Assert.Equal(sourceSnapshot, source);

            var attachments = PdfAttachmentService.List(withAttachment);
            var attachment = Assert.Single(attachments);
            Assert.Equal("notes.txt", attachment.Name);
            Assert.True(attachment.IsDecoded);
            Assert.Equal("Attachment sample content".Length, attachment.SizeBytes);
            Assert.Equal("Attachment sample content", System.Text.Encoding.UTF8.GetString(attachment.Data));

            string extractedPath = Path.Combine(folder, "extracted.txt");
            PdfAttachmentService.Extract(attachment, extractedPath);
            Assert.Equal("Attachment sample content", File.ReadAllText(extractedPath));

            byte[] withoutAttachment = PdfAttachmentService.Remove(withAttachment, attachment.TreeKey);
            Assert.Empty(PdfAttachmentService.List(withoutAttachment));
            using var stream = new MemoryStream(withoutAttachment);
            using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
            Assert.Equal(2, pdf.PageCount);
            Assert.Equal(612, pdf.Pages[0].Width.Point, 1);
            Assert.Equal(420, pdf.Pages[1].Width.Point, 1);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void PdfAttachments_RejectOversizedFilesWithoutChangingSource()
    {
        string folder = CreateTempFolder();
        try
        {
            byte[] source = CreatePdf(612);
            byte[] snapshot = source.ToArray();
            string attachmentPath = Path.Combine(folder, "oversized.bin");
            using (var file = File.Create(attachmentPath))
                file.SetLength(25L * 1024 * 1024 + 1);

            Assert.Throws<InvalidDataException>(() =>
                PdfAttachmentService.Add(source, new[] { attachmentPath }));
            Assert.Equal(snapshot, source);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void DocumentInfo_RejectsEmptyInput()
    {
        Assert.Throws<InvalidDataException>(() => PdfDocumentInfoService.Inspect([]));
    }

    private static byte[] PdfSharpNoOpRoundTrip(byte[] source)
    {
        using var input = new MemoryStream(source);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private static double GetWordBottom(byte[] source, string text)
    {
        using var document = PdfPigDocument.Open(new MemoryStream(source));
        return Assert.Single(document.GetPage(1).GetWords().Where(word => word.Text == text)).BoundingBox.Bottom;
    }

    private static byte[] CreateTwoTextObjectPdf()
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
        {
            graphics.DrawString("old", new XFont("Arial", 12), XBrushes.Black, new XPoint(24, 40));
            graphics.DrawString("NEIGHBOR", new XFont("Arial", 12), XBrushes.Black, new XPoint(220, 40));
        }
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private static byte[] CreateTextPdf(string text)
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
        {
            graphics.DrawString(text, new XFont("Arial", 12), XBrushes.Black, new XPoint(24, 40));
        }
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static byte[] CreatePdf(params double[] pageWidths)
    {
        using var document = new PdfDocument();
        foreach (double width in pageWidths)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(400);
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private static byte[] CreateBookmarkedPdf()
    {
        using var document = new PdfDocument();
        var first = document.AddPage();
        var second = document.AddPage();
        var third = document.AddPage();
        document.Outlines.Add("Introduction", first, true);
        document.Outlines.Add("Appendix", third, true);
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private static string CreateTempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "UniversalPdfStudio_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
    [Fact]
    public async Task AtomicFileWriter_PreservesExistingDestinationWhenWriteIsCancelled()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_AtomicWrite_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string outputPath = Path.Combine(folder, "protected.pdf");
        byte[] existing = System.Text.Encoding.UTF8.GetBytes("existing-output");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        try
        {
            await File.WriteAllBytesAsync(outputPath, existing);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                AtomicFileWriter.WriteAllBytesAsync(outputPath, new byte[] { 1, 2, 3, 4 }, cancellation.Token));

            Assert.Equal(existing, await File.ReadAllBytesAsync(outputPath));
            Assert.Empty(Directory.GetFiles(folder, ".protected.*.tmp.pdf"));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task AtomicFileWriter_ReplacesDestinationOnlyAfterCompleteWrite()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"PdfEditor_AtomicWriteSuccess_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string outputPath = Path.Combine(folder, "protected.pdf");
        byte[] existing = System.Text.Encoding.UTF8.GetBytes("old-output");
        byte[] replacement = System.Text.Encoding.UTF8.GetBytes("complete-new-output");

        try
        {
            await File.WriteAllBytesAsync(outputPath, existing);
            await AtomicFileWriter.WriteAllBytesAsync(outputPath, replacement);

            Assert.Equal(replacement, await File.ReadAllBytesAsync(outputPath));
            Assert.Empty(Directory.GetFiles(folder, ".protected.*.tmp.pdf"));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

}
