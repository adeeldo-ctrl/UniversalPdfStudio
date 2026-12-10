using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace UniversalPdfStudio.Services;

public sealed record PdfAttachmentInfo(string Name, long SizeBytes, string Description, byte[] Data, bool IsDecoded, string TreeKey, bool IsPageLevel = false, int PageNumber = 0, int AnnotationIndex = -1)
{
    public string DisplayName => $"{(IsPageLevel ? $"Page {PageNumber} · " : string.Empty)}{Name}  ·  {(IsDecoded ? FormatSize(SizeBytes) : "size/content unavailable")}";
    private static string FormatSize(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / 1024d / 1024d:0.##} MB"
        : bytes >= 1024 ? $"{bytes / 1024d:0.##} KB" : $"{bytes} bytes";
}

/// <summary>
/// Manages document-level embedded files and page-level FileAttachment annotations.
/// Operations return new PDF bytes; callers decide when to save the working document.
/// </summary>
public static class PdfAttachmentService
{
    private const long MaxAttachmentBytes = 25L * 1024 * 1024;
    private const long MaxTotalAddedBytes = 100L * 1024 * 1024;
    private const int MaxAttachmentCount = 250;
    private const int MaxNameTreeDepth = 32;
    private const int MaxNameTreeNodes = 2048;
    private const int MaxPageAnnotationEntries = 100_000;

    public static IReadOnlyList<PdfAttachmentInfo> List(byte[] pdfBytes)
    {
        ValidatePdf(pdfBytes);
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        var result = new List<PdfAttachmentInfo>();
        var root = document.Internals.Catalog.Names.Elements.GetDictionary("/EmbeddedFiles");
        if (root is not null)
        {
            int visitedNodes = 0;
            ReadNameTree(root, result, depth: 0, ref visitedNodes);
        }
        return result;
    }

    /// <summary>Lists page-level FileAttachment annotations without opening their payloads.</summary>
    public static IReadOnlyList<PdfAttachmentInfo> ListPageLevel(byte[] pdfBytes)
    {
        ValidatePdf(pdfBytes);
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        var result = new List<PdfAttachmentInfo>();
        int visitedAnnotations = 0;
        for (int pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            var annotations = document.Pages[pageIndex].Elements.GetArray("/Annots");
            if (annotations is null) continue;
            for (int annotationIndex = 0; annotationIndex < annotations.Elements.Count; annotationIndex++)
            {
                if (++visitedAnnotations > MaxPageAnnotationEntries)
                    throw new InvalidDataException($"The PDF exceeds the safe page-annotation scan limit ({MaxPageAnnotationEntries}).");
                var annotation = annotations.Elements.GetDictionary(annotationIndex);
                if (annotation?.Elements.GetName("/Subtype") != "/FileAttachment") continue;
                if (result.Count >= MaxAttachmentCount)
                    throw new InvalidDataException($"This PDF contains more than {MaxAttachmentCount} page-level attachments. The list was stopped for safety.");
                var fileSpec = annotation.Elements.GetDictionary("/FS");
                var embeddedFiles = fileSpec?.Elements.GetDictionary("/EF");
                var stream = embeddedFiles?.Elements.GetDictionary("/F")
                    ?? embeddedFiles?.Elements.GetDictionary("/UF");
                var parameters = stream?.Elements.GetDictionary("/Params");
                bool hasDeclaredSize = parameters?.Elements.ContainsKey("/Size") == true;
                long declaredSize = hasDeclaredSize ? parameters!.Elements.GetInteger("/Size") : 0;
                bool canDecode = hasDeclaredSize && declaredSize >= 0 && declaredSize <= MaxAttachmentBytes &&
                    stream?.Stream is not null && !stream.Elements.ContainsKey("/Filter");
                byte[] bytes = canDecode ? stream!.Stream!.Value : [];
                if (canDecode && bytes.LongLength != declaredSize)
                {
                    canDecode = false;
                    bytes = [];
                }
                string name = fileSpec?.Elements.GetString("/UF") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name)) name = fileSpec?.Elements.GetString("/F") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name)) name = $"Page {pageIndex + 1} attachment {annotationIndex + 1}";
                string description = fileSpec?.Elements.GetString("/Desc") ?? string.Empty;
                result.Add(new PdfAttachmentInfo(name, Math.Max(declaredSize, bytes.LongLength), description,
                    bytes, canDecode, string.Empty, IsPageLevel: true, PageNumber: pageIndex + 1,
                    AnnotationIndex: annotationIndex));
            }
        }
        return result;
    }

    /// <summary>Removes one page-level file annotation, preserving every other page annotation.</summary>
    public static byte[] RemovePageLevel(byte[] pdfBytes, int pageNumber, int annotationIndex)
    {
        ValidatePdf(pdfBytes);
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        if (pageNumber < 1 || pageNumber > document.Pages.Count)
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        var annotations = document.Pages[pageNumber - 1].Elements.GetArray("/Annots");
        if (annotations is null || annotationIndex < 0 || annotationIndex >= annotations.Elements.Count)
            throw new FileNotFoundException("The selected page attachment annotation was not found.");
        var annotation = annotations.Elements.GetDictionary(annotationIndex);
        if (annotation?.Elements.GetName("/Subtype") != "/FileAttachment")
            throw new InvalidOperationException("The selected page annotation is no longer a file attachment.");
        var fileSpecItem = annotation.Elements["/FS"];
        var page = document.Pages[pageNumber - 1];
        RemoveAssociatedFileReference(document.Internals.Catalog.Elements.GetArray("/AF"), fileSpecItem);
        RemoveAssociatedFileReference(page.Elements.GetArray("/AF"), fileSpecItem);
        annotations.Elements.RemoveAt(annotationIndex);
        if (annotations.Elements.Count == 0)
            page.Elements.Remove("/Annots");
        return SaveToBytes(document);
    }

    /// <summary>
    /// Counts page-level FileAttachment annotations without decoding or opening their payloads.
    /// These are intentionally reported separately from the document-level EmbeddedFiles name tree.
    /// </summary>
    public static int CountPageLevelFileAttachmentAnnotations(byte[] pdfBytes)
    {
        ValidatePdf(pdfBytes);
        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        int count = 0;
        int visitedAnnotations = 0;
        foreach (PdfPage page in document.Pages)
        {
            var annotations = page.Elements.GetArray("/Annots");
            if (annotations is null) continue;
            for (int index = 0; index < annotations.Elements.Count; index++)
            {
                if (++visitedAnnotations > MaxPageAnnotationEntries)
                    throw new InvalidDataException($"The PDF exceeds the safe page-annotation scan limit ({MaxPageAnnotationEntries}).");
                var annotation = annotations.Elements.GetDictionary(index);
                if (annotation?.Elements.GetName("/Subtype") == "/FileAttachment")
                    count++;
            }
        }
        return count;
    }

    public static byte[] Add(byte[] pdfBytes, IEnumerable<string> filePaths)
    {
        ValidatePdf(pdfBytes);
        var paths = filePaths.Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)).ToList();
        if (paths.Count == 0)
            throw new ArgumentException("Select at least one existing file to attach.", nameof(filePaths));

        var additions = new List<(string Name, byte[] Bytes)>();
        long totalBytes = 0;
        foreach (string path in paths)
        {
            string fileName = Path.GetFileName(path);
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length > MaxAttachmentBytes)
                throw new InvalidDataException($"{fileName} exceeds the 25 MB per-file attachment limit.");

            using var buffer = new MemoryStream();
            byte[] chunk = new byte[81920];
            long fileBytes = 0;
            int read;
            while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                fileBytes += read;
                totalBytes += read;
                if (fileBytes > MaxAttachmentBytes)
                    throw new InvalidDataException($"{fileName} grew beyond the 25 MB per-file attachment limit while being read.");
                if (totalBytes > MaxTotalAddedBytes)
                    throw new InvalidDataException("The selected attachments exceed the 100 MB total addition limit.");
                buffer.Write(chunk, 0, read);
            }
            additions.Add((fileName, buffer.ToArray()));
        }

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var existing = new HashSet<string>(List(pdfBytes).Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
        if (existing.Count + additions.Count > MaxAttachmentCount)
            throw new InvalidDataException($"A PDF can contain at most {MaxAttachmentCount} managed attachments.");

        foreach (var addition in additions)
        {
            string uniqueName = MakeUniqueName(addition.Name, existing);
            using var fileStream = new MemoryStream(addition.Bytes, writable: false);
#pragma warning disable CS0618
            document.AddEmbeddedFile(uniqueName, fileStream);
#pragma warning restore CS0618
            existing.Add(uniqueName);
        }

        return SaveToBytes(document);
    }

    public static byte[] Remove(byte[] pdfBytes, string treeKey)
    {
        ValidatePdf(pdfBytes);
        if (string.IsNullOrWhiteSpace(treeKey))
            throw new ArgumentException("Choose an attachment to remove.", nameof(treeKey));

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var root = document.Internals.Catalog.Names.Elements.GetDictionary("/EmbeddedFiles");
        int visitedNodes = 0;
        if (root is null || !RemoveFromNameTree(root, treeKey, document.Internals.Catalog, depth: 0, ref visitedNodes))
            throw new FileNotFoundException("The selected embedded attachment was not found.");

        return SaveToBytes(document);
    }

    public static string Extract(PdfAttachmentInfo attachment, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Choose an output file path.", nameof(outputPath));
        if (!attachment.IsDecoded || attachment.SizeBytes > MaxAttachmentBytes)
            throw new InvalidDataException("This attachment has no trusted size entry, exceeds the 25 MB extraction limit, or could not be safely decoded.");

        string safeName = Path.GetFileName(attachment.Name);
        if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..")
            throw new InvalidDataException("The attachment has an invalid file name.");

        string target = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, attachment.Data);
        return target;
    }

    private static void RemoveAssociatedFileReference(PdfArray? associatedFiles, PdfItem? fileSpecItem)
    {
        if (associatedFiles is null || fileSpecItem is null) return;
        for (int index = associatedFiles.Elements.Count - 1; index >= 0; index--)
        {
            var candidate = associatedFiles.Elements[index];
            bool sameReference = candidate is PdfReference candidateReference &&
                fileSpecItem is PdfReference fileSpecReference &&
                candidateReference.ObjectID.Equals(fileSpecReference.ObjectID);
            if (ReferenceEquals(candidate, fileSpecItem) || sameReference)
                associatedFiles.Elements.RemoveAt(index);
        }
    }

    private static void ReadNameTree(PdfDictionary node, List<PdfAttachmentInfo> result, int depth, ref int visitedNodes)
    {
        if (depth > MaxNameTreeDepth)
            throw new InvalidDataException($"The PDF attachment name tree exceeds the safe depth limit ({MaxNameTreeDepth}).");
        if (++visitedNodes > MaxNameTreeNodes)
            throw new InvalidDataException($"The PDF attachment name tree exceeds the safe node limit ({MaxNameTreeNodes}).");

        var names = node.Elements.GetArray("/Names");
        if (names is not null)
        {
            for (int index = 0; index + 1 < names.Elements.Count; index += 2)
            {
                if (result.Count >= MaxAttachmentCount)
                    throw new InvalidDataException($"This PDF contains more than {MaxAttachmentCount} document-level attachments. The list was stopped for safety.");

                string key = names.Elements.GetString(index);
                var specification = names.Elements.GetDictionary(index + 1);
                if (specification is null) continue;

                var embeddedFiles = specification.Elements.GetDictionary("/EF");
                var stream = embeddedFiles?.Elements.GetDictionary("/F")
                    ?? embeddedFiles?.Elements.GetDictionary("/UF");
                var parameters = stream?.Elements.GetDictionary("/Params");
                bool hasDeclaredSize = parameters?.Elements.ContainsKey("/Size") == true;
                long declaredSize = hasDeclaredSize ? parameters!.Elements.GetInteger("/Size") : 0;
                // Never inflate a filtered attachment stream here: a small declared size is not a
                // decompression bound and malformed PDFs can contain expansion bombs. Only expose
                // raw, unfiltered bytes when their actual length exactly matches trusted metadata.
                bool canDecode = hasDeclaredSize && declaredSize >= 0 && declaredSize <= MaxAttachmentBytes &&
                    stream?.Stream is not null && !stream.Elements.ContainsKey("/Filter");
                byte[] bytes = canDecode ? stream!.Stream!.Value : [];
                if (canDecode && bytes.LongLength != declaredSize)
                {
                    canDecode = false;
                    bytes = [];
                }
                string name = specification.Elements.GetString("/UF");
                if (string.IsNullOrWhiteSpace(name))
                    name = specification.Elements.GetString("/F");
                if (string.IsNullOrWhiteSpace(name))
                    name = key;
                string description = specification.Elements.GetString("/Desc");
                result.Add(new PdfAttachmentInfo(name, Math.Max(declaredSize, bytes.LongLength), description, bytes, canDecode, key));
            }
        }

        var kids = node.Elements.GetArray("/Kids");
        if (kids is not null)
        {
            for (int index = 0; index < kids.Elements.Count; index++)
            {
                var child = kids.Elements.GetDictionary(index);
                if (child is not null)
                    ReadNameTree(child, result, depth + 1, ref visitedNodes);
            }
        }
    }

    private static bool RemoveFromNameTree(PdfDictionary node, string treeKey, PdfCatalog catalog, int depth, ref int visitedNodes)
    {
        if (depth > MaxNameTreeDepth)
            throw new InvalidDataException($"The PDF attachment name tree exceeds the safe depth limit ({MaxNameTreeDepth}) during removal.");
        if (++visitedNodes > MaxNameTreeNodes)
            throw new InvalidDataException($"The PDF attachment name tree exceeds the safe node limit ({MaxNameTreeNodes}) during removal.");
        var names = node.Elements.GetArray("/Names");
        if (names is not null)
        {
            for (int index = 0; index + 1 < names.Elements.Count; index += 2)
            {
                string key = names.Elements.GetString(index);
                var specItem = names.Elements[index + 1];
                if (!string.Equals(key, treeKey, StringComparison.Ordinal))
                    continue;

                var associatedFiles = catalog.Elements.GetArray("/AF");
                if (associatedFiles is not null)
                {
                    for (int afIndex = associatedFiles.Elements.Count - 1; afIndex >= 0; afIndex--)
                    {
                        var associated = associatedFiles.Elements[afIndex];
                        if (ReferenceEquals(associated, specItem) ||
                            associated is PdfReference associatedReference &&
                            specItem is PdfReference specReference &&
                            associatedReference.ObjectID.Equals(specReference.ObjectID))
                            associatedFiles.Elements.RemoveAt(afIndex);
                    }
                }

                names.Elements.RemoveAt(index + 1);
                names.Elements.RemoveAt(index);
                return true;
            }
        }

        var kids = node.Elements.GetArray("/Kids");
        if (kids is not null)
        {
            for (int index = 0; index < kids.Elements.Count; index++)
            {
                var child = kids.Elements.GetDictionary(index);
                if (child is not null && RemoveFromNameTree(child, treeKey, catalog, depth + 1, ref visitedNodes))
                    return true;
            }
        }
        return false;
    }

    private static string MakeUniqueName(string name, HashSet<string> existing)
    {
        string safe = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(safe))
            safe = "attachment.bin";
        if (!existing.Contains(safe)) return safe;

        string extension = Path.GetExtension(safe);
        string stem = Path.GetFileNameWithoutExtension(safe);
        for (int suffix = 2; suffix < 10000; suffix++)
        {
            string candidate = $"{stem} ({suffix}){extension}";
            if (!existing.Contains(candidate)) return candidate;
        }
        throw new InvalidOperationException("Could not create a unique attachment name.");
    }

    private static byte[] SaveToBytes(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    private static void ValidatePdf(byte[] pdfBytes)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
            throw new InvalidDataException("The active PDF is empty.");
    }
}
