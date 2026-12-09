namespace UniversalPdfStudio.Services;

/// <summary>
/// Curated, implementation-aware knowledge for the Virtual AI. Keep this catalogue aligned
/// with real workflows; it deliberately documents conversion limitations rather than promising
/// pixel-perfect reconstruction for every source PDF.
/// </summary>
public static class AiCapabilityCatalog
{
    public const string Version = "1.1.0";
    public const string Knowledge = """
    PDF EDITOR CAPABILITY GUIDE

    VIEW PDF
    - Open PDF documents, navigate pages, use Fit Page/Fit Width and zoom controls.
    - Search document text, inspect document summary, and print through print preview.

    EDIT PDF
    - Select existing text or image objects, edit supported text, move objects, add text,
      place images, highlight, draw supported shapes, and create/place signatures.
    - Inline text edits are committed when leaving the editor; the app prompts about unsaved
      changes and supports save, discard, or continue editing.
    - Scanned pages are detected when entering Edit PDF. OCR is optional and must be approved.
      OCR quality, font matching and reconstructed layout depend on scan quality and installed
      Windows OCR language packs/fonts. Custom font synthesis/embedding is not implemented yet;
      when no close installed font is available, the selected installed fallback is reported.

    ORGANIZE PAGES
    - Reorder, rotate, duplicate, insert blank pages, insert pages from another PDF, replace
      the current page from another PDF, delete pages, and extract selected pages.
    - Destructive deletion/replacement should always be confirmed.

    COMBINE AND SPLIT
    - Add PDFs to a merge queue, reorder the queue, and combine files.
    - Split a PDF using the split options and an output folder.

    FORMS, SECURITY AND DOCUMENT TOOLS
    - Detect/fill supported interactive form fields. Some advanced form types (for example
      XFA-only, radio groups, multi-select lists, password fields and signature controls)
      may be read-only or unsupported.
    - Create signatures, compare PDFs, add watermarks, page numbers, compress PDFs, and
      protect PDFs with password/permission settings.

    CONVERSION
    - PDF to Word creates editable text, separate images, explicit Title/Heading styles,
      and heuristic editable tables from consecutive aligned rows.
      Complex multi-column layouts, unusual fonts, vector artwork, and ambiguous table-like
      layouts may not reproduce exactly; inspect the exported document.
    - PDF to PowerPoint creates editable text boxes and separate images. Some page artwork
      may be represented by a rasterized background to preserve visual appearance.
    - PDF to Excel extracts editable worksheet content and table-like structure. Check
      headings, merged cells and complex layouts after export.
    - Word, Excel, PowerPoint and images can be converted to PDF where the relevant source
      format and conversion engine are supported.

    VIRTUAL AI SAFETY AND LIMITS
    - The AI can invoke only tools registered in AiToolRegistry. It must never execute code,
      shell commands, scripts, or arbitrary model-generated instructions.
    - Ask before destructive actions. For text formatting, require an existing selected text
      object and validate font size, installed font family and color.
    - Every request includes the user's prompt, up to 12 recent chat turns, and app metadata
      (filename, page count, current page, selected-object indicator, active workspace/tool,
      edit mode and unsaved state).
    - The Include PDF text context option is off by default. When explicitly enabled, the app
      extracts a bounded text-only excerpt (up to 12 pages and 24,000 characters) from the
      current PDF. It includes page labels and scope/truncation notes. For longer PDFs, the
      extractor searches up to 300 pages for query-relevant text and includes nearby/current
      pages. Only extracted text is sent; page images and original PDF bytes are never sent
      to the AI provider. Pages without a text layer require the user to run OCR first.
    - Remote endpoints require HTTPS and a per-request consent prompt. Local loopback HTTP
      endpoints are allowed. API keys are stored in Windows Credential Manager.
    - If no model endpoint is configured/reachable, the assistant cannot provide model-backed
      natural-language understanding. Local Ollama or a compatible cloud endpoint is required.
    - The model does not visually inspect the rendered PDF page. Text excerpts do not preserve
      visual geometry, table cell boundaries, font appearance or image context; use the normal
      PDF viewer/editor for visual inspection and confirm all proposed document edits.
    - Never claim to have inspected document content, verified a conversion, or completed an
      action unless the app confirms it.
    """;
}
