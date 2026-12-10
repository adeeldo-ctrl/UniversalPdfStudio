using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace UniversalPdfStudio.Services;

public sealed record PdfProtectionOptions(
    string UserPassword,
    string OwnerPassword,
    bool AllowPrinting,
    bool AllowFullQualityPrinting,
    bool AllowCopying,
    bool AllowEditing,
    bool AllowAnnotations,
    bool AllowFormFilling,
    bool AllowPageAssembly);

public static class PdfSecurityService
{
    public static byte[] Protect(byte[] sourcePdf, PdfProtectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(sourcePdf);
        ArgumentNullException.ThrowIfNull(options);
        if (sourcePdf.Length == 0) throw new InvalidDataException("The source PDF is empty.");
        if (string.IsNullOrWhiteSpace(options.UserPassword))
            throw new ArgumentException("An open password is required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.OwnerPassword))
            throw new ArgumentException("An owner password is required.", nameof(options));
        if (string.Equals(options.UserPassword, options.OwnerPassword, StringComparison.Ordinal))
            throw new ArgumentException("The open and owner passwords must be different.", nameof(options));

        using var input = new MemoryStream(sourcePdf, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);

        var security = document.SecuritySettings;
        security.UserPassword = options.UserPassword;
        security.OwnerPassword = options.OwnerPassword;
        security.PermitPrint = options.AllowPrinting;
        security.PermitFullQualityPrint = options.AllowFullQualityPrinting;
        security.PermitExtractContent = options.AllowCopying;
        security.PermitModifyDocument = options.AllowEditing;
        security.PermitAnnotations = options.AllowAnnotations;
        security.PermitFormsFill = options.AllowFormFilling;
        security.PermitAssembleDocument = options.AllowPageAssembly;

        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }
}
