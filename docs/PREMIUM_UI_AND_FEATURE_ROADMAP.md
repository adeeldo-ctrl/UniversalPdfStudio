# PDF EDITOR — Premium UI & Feature Update Roadmap

## Non-negotiable delivery rules

- Do not create, publish, or trigger any build during implementation.
- Do not merge the existing conversion pull request without review and explicit approval.
- Do not merge this update into `main` without the user's approval.
- Do not create the final Release x64 build until every planned feature is implemented and consolidated verification is complete.
- Before creating the final build, present the completion report and ask the user for explicit permission. No response or implied approval is not permission.
- Preserve existing PDF open/view/edit/save, multi-tab, annotation, page manipulation, print, OCR, watermark, and conversion behavior.
- Keep changes on a feature branch and make focused commits; do not commit generated `bin`, `obj`, or publish output.

## Approved visual direction

**Default: Hybrid**
- Deep navy navigation rail/sidebar with white labels and icons.
- Bright, low-glare document workspace in white and soft grey.
- Professional blue accent for active navigation, primary actions, selection, and focus.
- Clear typography hierarchy, consistent spacing, restrained rounded corners, subtle borders and shadows.
- Smooth, short transitions; no distracting motion.
- Collapsible navigation and inspector panels; retain the existing thumbnail/search panel as a separate document-navigation surface.
- In the PDF document-view workspace, the page thumbnail/search sidebar and right Properties/Inspector panel start hidden by default; each can be shown independently from View or the workspace toolbar. The main application navigation rail remains available.
- Dark theme remains available as an optional mode. Hybrid is the default for new installations.

## Information architecture

### Main navigation
1. Home
2. View PDF
3. Edit PDF
4. Organize Pages
5. Export PDF
6. Create PDF
7. Combine Files
8. Scan & OCR
9. Sign PDF
10. Protect PDF
11. Forms
12. Settings

### Workspace behavior
- Each navigation item opens a dedicated, purpose-built workspace, not a generic list of text links.
- Contextual toolbars show only the controls relevant to the selected workspace.
- The document canvas, page thumbnails, search, and inspector remain available where relevant.
- Home is a polished dashboard with recent files, pinned/recent activity, open/create actions, and prominent quick-action cards.
- Export uses visually distinct format cards, source/output details, conversion options, progress, completion state, and clear limitations.
- Organize Pages uses page thumbnails, multi-select, drag-and-drop reorder, selection count, contextual actions, and clear undo/confirmation behavior.
- Edit PDF retains its existing dedicated text/image/move tools and formatting inspector.
- Every placed or copied page object (text, images, signatures, stamps, circles/ellipses, rectangles, lines, arrows, highlights, ink, and notes) can be selected and repositioned by dragging with the mouse in Select mode; arrow keys move the selected object by 1 PDF point and Shift+Arrow by 10 points. Text editing keeps arrow keys for caret navigation.
- Saving now writes the completed PDF to a same-directory temporary file and replaces the destination only after the write succeeds; annotation overlays are cleared from the open document only after the replacement succeeds.
- Existing detected PDF text and images can also be selected in Select mode and converted into editable/movable overlays; the source region is preserved as a replacement area when the edit is saved.
- Navigation must support collapsed icon-only mode, tooltips, keyboard focus, and selected/hover/pressed/disabled states.

## Free and local resource strategy

Use the free/open-source components already present in the project wherever they are suitable:
- [PDFsharp](https://docs.pdfsharp.net/) for PDF page operations, metadata, and password encryption.
- [PDFiumCore](https://www.nuget.org/packages/PDFiumCore) and [PDFtoImage](https://www.nuget.org/packages/PDFtoImage) for local PDF rendering and page images.
- [PdfPig](https://github.com/UglyToad/PdfPig) for local text extraction.
- [Open XML SDK](https://github.com/dotnet/Open-XML-SDK) for DOCX/XLSX/PPTX package reading and writing.
- [SkiaSharp](https://github.com/mono/SkiaSharp) for local raster and image processing.
- Windows OCR APIs for locally installed Windows recognition language packs.
- Optional [LibreOffice](https://www.libreoffice.org/) installation for higher-fidelity local Office-to-PDF conversion when Microsoft Office is not installed. It is detected if present; it is not silently downloaded or bundled.

No paid cloud conversion API, subscription SDK, or user-document upload service is planned. When a local engine is missing, PDF EDITOR must explain the fallback and its fidelity limits instead of pretending the output is identical.

## Workstreams and acceptance criteria

### A. Shell and design system
- Hybrid palette, typography scale, spacing scale, icon treatment, reusable cards, buttons, navigation item styles, empty states, dialogs, and progress states.
- Main shell reorganized into top title/quick-action area, left application navigation, document tabs, contextual workspace toolbar, central workspace, and optional inspector.
- Preserve branding: PDF EDITOR — MADE BY M ADEEL.
- Responsive behavior at minimum supported window size and high-DPI scaling.
- Light/dark/hybrid theme behavior and persisted preference.

### B. Home dashboard
- Recent documents with filename, file type, last-opened metadata when available, and open action.
- Open file, create blank PDF, combine files, convert/export quick actions.
- Helpful empty state for first launch; no fabricated recent-file entries.
- Drag-and-drop entry point and clear supported-file messaging.

### C. Document workspaces
- View PDF: page navigation, thumbnails, bookmarks where supported, search, zoom, fit modes, print.
- Edit PDF: existing text, image, move, add text/image, shapes, highlight, signature placement, formatting, save/cancel/exit. Inline text editing preserves the source object's page bounds while typing; long replacements remain reachable through an in-box vertical scrollbar, and moving/resizing requires deliberate drag handles. Native single-object word replacement is covered by a regression test asserting a neighbouring text object's coordinates remain unchanged. The saved overlay fallback now clips edited replacement text to its explicit box, so overflow cannot paint across neighbouring content; users can intentionally enlarge the box with the resize grip. Manual visual, save/reopen, and zoom-level verification is still required.
- Organize Pages: reorder, rotate, delete, insert blank page, insert from another PDF, extract, split, replace, duplicate, select all/range, multi-select, undo/redo.
- Keep page order, annotations, document tabs, save state, and selection synchronized.

### D. File workflows
- Export PDF: Word, Excel, PowerPoint, JPEG, PNG; output location, quality/page range and relevant format settings.
- Create PDF: blank, images, Word, Excel, PowerPoint, scanner/import; preserve source content/layout as far as supported.
- Combine Files: multi-file queue, file ordering, remove/reorder, output naming and clear failure recovery.
- Scan & OCR: OCR language selection, searchable text layer, page selection, and progress/error states.
- Sign PDF: create/draw/type/import signature, place, resize, reuse locally with user control.
- Protect PDF: password protection, permissions, and clear explanation of supported security features.
- Forms: detect/fill supported AcroForm fields; form creation only where the PDF library supports it reliably.

### E. Conversion and fidelity
- Excel → PDF: prefer installed Excel native PDF export for print area, page setup, scaling, fonts, borders, formulas and workbook layout; retain a documented fallback.
- Word → PDF: prefer installed Word native export for layout, headers/footers, tables, fonts and pagination; retain a documented fallback.
- PowerPoint → PDF: prefer installed PowerPoint native export for slide fidelity; explain dependency.
- PDF → Word: current fidelity-first export embeds each rendered PDF page as a high-resolution image; add a separate editable-text mode later and label the trade-off clearly.
- PDF → Excel: offer editable table extraction with inferred column widths, grid borders, readable Aptos typography, and invariant numeric values, plus a visual-preservation mode that places each high-resolution PDF page image on its own worksheet.
- PDF → PowerPoint: current fidelity-first export uses one rendered page image per slide; add editable reconstruction only where reliable and label limitations.
- PDF → JPEG/PNG: page range, resolution/DPI, quality, output naming, and batch export.
- Never claim exact formatting preservation when the conversion engine cannot guarantee it.

### F. Quality and regression protection
- Maintain a feature inventory mapping each visible control to a real action.
- No decorative/inert buttons.
- Verify existing features are still reachable after navigation changes.
- Focused tests for conversion service logic, page ordering, settings/theme persistence, and file workflows.
- One consolidated verification pass after implementation; no repetitive build/test cycles during small changes.
- Final Windows x64 Release build only after the user explicitly authorizes it.

## Latest UI implementation note — 13 December 2026

The long application quick-tools list is now grouped into four collapsible sections (Edit & Annotate, Organize Pages, Review & Optimize, Create PDF). Existing actions and handlers were retained. Full compact navigation, pinned/recent shortcuts, contextual enablement, and complete tool-search coverage remain pending. See `docs/PENDING_WORK.md` for the consolidated outstanding work register.

## Implementation sequence

1. Shell/theme/navigation foundation.
2. Home dashboard and document opening flow.
3. View/Edit/Organize dedicated workspaces.
4. Export/Create/Combine workspaces.
5. OCR/Sign/Protect/Forms workspaces and capability checks.
6. Conversion fidelity upgrades and clear fallback paths.
7. Polish, accessibility, keyboard shortcuts, empty/error/progress states.
8. Consolidated regression verification and documentation.
9. Completion report; ask user before final build.


### Unsaved document state tracking
- [x] Mark page rotation, page reordering, page insertion, page replacement, page deletion, merge-into-active, watermark updates, compression, and automatic/manual OCR as unsaved document changes.
- [x] Ensure automatic editable OCR clears stale page text/image detection caches and retains an undo snapshot before replacing the in-memory PDF bytes.
- [x] Reject out-of-range OCR page selections instead of silently skipping them.
- [ ] Manually verify dirty indicators, close-tab Save / Don't Save / Cancel prompts, Undo restoration, and save-close-reopen persistence for every operation above.

### Document attachment management
- [x] List document-level embedded files from the PDF attachment name tree, including nested name-tree nodes.
- [x] Add files to the active PDF with duplicate-safe names and per-file / total size limits.
- [x] Extract a selected embedded file to a user-chosen path; never auto-open embedded content.
- [x] Remove a selected document-level attachment from both the EmbeddedFiles name tree and catalog Associated Files array.
- [x] Keep changes in the active in-memory PDF with undo support; the user explicitly saves the document to persist them.
- [x] Bound attachment decoding and extraction; only raw unfiltered streams with an exact, trusted `/Params /Size` match are exposed. Filtered streams are left unavailable rather than inflated, avoiding unbounded decompression of untrusted embedded files.
- [x] Bound attachment name-tree traversal to 32 levels, 2,048 visited nodes, and 250 listed files so deeply nested or cyclic/malformed trees cannot recurse indefinitely or grow the result list without limit.
- [ ] Verify attachment add/list/extract/remove after save-close-reopen in PDF EDITOR and a second PDF viewer; test Unicode names, nested name trees, duplicate names, and malformed/encrypted PDFs. Regression tests are added but have not been run.
- [x] Detect and count page-level FileAttachment annotations without decoding their payloads.
- [x] List page-level FileAttachment annotations separately from document-level EmbeddedFiles, with page number and safe filename/description metadata; malformed entries remain visible with a fallback label so they can be removed safely.
- [x] Extract page-level attachment payloads only when unfiltered bytes match a trusted bounded /Params /Size value; filtered or unverifiable streams remain unavailable.
- [x] Remove a selected page-level FileAttachment annotation by page and annotation identity while preserving all other annotations on that page and removing matching catalog/page Associated Files references.
- [x] Bound page-annotation inspection to 100,000 entries so malformed PDFs cannot force unbounded annotation scans.
- [ ] Verify page-level attachment listing/extraction/removal, duplicate names, malformed references, and save-close-reopen behavior in PDF EDITOR and a second PDF viewer.

### H. Form input validation
- [x] Validate required AcroForm values before applying changes.
- [x] Enforce text-field maximum lengths and reject unknown values in non-editable choice fields.
- [x] Keep editable choice fields and explicitly unsupported field types from being incorrectly rejected.
- [x] Add focused regression tests for required fields, text limits, choice values, and unsupported fields. Tests are added but have not yet been run.
- [x] Enforce the same validation again inside the PDF form service boundary so callers outside the UI cannot bypass it.
- [x] Add a regression test proving invalid required values are rejected by the service API before writing.

### G. Scanned-document recovery and editable OCR
- [x] Detect textless / very-low-text-density pages when the user enters Edit PDF and ask permission before automatic OCR.
- [x] On approval, show an animated scan window with current PDF page, scan-page progress, and recognized-word count; OCR likely scanned pages and rebuild visible editable text before opening the editor.
- [x] Mark automatically reconstructed OCR content as unsaved, clear stale detected text/image caches, and preserve one undo snapshot before applying the result.
- [x] Reject out-of-range OCR page selections explicitly instead of silently ignoring invalid page indices.
- [x] Add a low-resolution visual-content check to avoid triggering OCR on genuinely blank pages when the text layer is missing.
- [ ] Validate detection thresholds against mixed native-text/scanned PDFs, faint scans, and blank pages; tune false positives/false negatives.
- [ ] Verify the animation and OCR workflow on long PDFs, mixed language scans, rotated pages, and failure/retry scenarios.
- [ ] Implement custom document-specific OpenType/TrueType font synthesis and PDF embedding; the current font selection only uses installed Windows fonts.
- Add a dedicated **Editable OCR** workflow alongside the existing searchable-text OCR mode; never silently replace the original scan.
- [x] Manual Scan & OCR now shows page/word progress and supports cancellation before applying the completed OCR result; cancellation leaves the active PDF bytes and undo history unchanged.
- Keep an untouched page-image backup layer so the user can revert to the original scan.
- OCR each selected page with word/line bounding boxes and confidence values; allow language selection and page-range selection.
- Reconstruct selectable/editable text at the detected page positions, retaining line breaks, alignment, columns, and approximate spacing.
- Estimate font size, weight, slant, and text color from the scan where practical; match against locally available fonts and show the selected match before applying.
- If no installed font is a close match, add a document-specific OpenType/TrueType font synthesis pipeline: segment OCR glyph samples, trace outlines, infer Unicode mappings and font metrics, validate the generated font, and embed it in the PDF. Keep missing/low-confidence glyphs on a clearly disclosed fallback.
- Do not claim exact original-font recovery: raster scans contain no original font metadata. Generated fonts are visual approximations and require enough clean examples of each character.
- Handle Urdu/Arabic joining, ligatures, right-to-left shaping, and mixed scripts with script-aware segmentation and shaping; never use a Latin-only glyph segmentation fallback for these scripts.
- Preserve the original page size, rotation, margins, graphics, tables, and non-text regions. Avoid painting over neighboring content when masking scanned text.
- [x] Add a per-page pre-apply OCR review for low-confidence words. Users can edit one word per line, apply corrections to visible editable text and invisible searchable text, or continue with the original recognizer output. The untouched scan remains the source page image.
- Clearly explain that an exact original font cannot always be recovered from a raster scan; use the closest available font and retain the original page image as the visual reference.
- Acceptance: edit OCR text in Edit PDF, save, close, reopen, and verify text remains editable/searchable and the page layout remains legible.

### H. Compare Two PDFs
- Add a dedicated **Compare PDFs** workspace with two independent file selectors and clear Original / Revised labels.
- Support different page counts and page sizes; align matching pages and report inserted, removed, reordered, and changed pages.
- Provide side-by-side synchronized page viewing and an overlay/blink comparison mode.
- Highlight visual differences with adjustable sensitivity and text differences with added/removed/changed wording.
- Produce a comparison summary and exportable report; do not modify either source PDF.
- Acceptance: compare identical files, text-only edits, image/layout edits, added/removed pages, rotated pages, and PDFs with different page dimensions.

### I. Additional practical PDF tools
- Add only tools that have a real action, clear output, and safe undo/source-preservation behavior.
- [x] Add Bates/page numbering with prefix, suffix, zero-padding, optional total-page count, font size, and top/bottom alignment.
- [x] Add optional per-page header and footer text in the same source-preserving export workflow.
- [x] Add reversible current-page cropping through a validated CropBox workflow; underlying page content and MediaBox remain intact, with undo support.
- [x] Add a current-page **Restore Full Page (Reset Crop)** action that restores the visible CropBox to the original MediaBox without discarding content.
- [x] Extend crop and crop-reset operations to multiple selected pages in Organize Pages, with a single margin dialog and one undo snapshot.
- [x] Process multi-page rotation in one PDF document pass, validate page selections and right-angle increments, and cover the behavior with regression tests.
- Evaluate and implement remaining high-value tools where supported: page resize, flatten annotations/forms, extract images, redact sensitive content, repair/recover readable pages, and batch operations. PDF compression and page split/merge are already available.
- Redaction must permanently remove selected content from the saved output (not merely draw a black rectangle); provide a confirmation and preserve the untouched source.
- Add clear capability messages for unsupported, encrypted, malformed, XFA, and image-only documents. Do not expose decorative or nonfunctional buttons.
- Keep tools local/offline where practical and document any required Windows capability or optional installed application.

### Acrobat Pro capability-gap roadmap (prioritized)

The comparison target is workflow coverage and reliability, not copying Adobe branding or promising identical proprietary behavior.

- [x] **Page organization:** selected-page delete works from the visible Delete page(s) action with current-page fallback; multi-select, reorder, insert, duplicate, replace, extract, rotate, and undo are wired. Multi-page rotation now validates selections and updates all selected pages in one document pass. Remaining consolidated verification is still pending.
- [x] **Page geometry — crop:** add numeric-margin CropBox cropping for the current page; the underlying page content remains recoverable through undo or by clearing the crop.
- [ ] **Page geometry — resize:** standard/custom size presets and selected-page UX are implemented. Preserve-content resize keeps drawing coordinates and non-zero MediaBox origins. Proportional Fit and Fill to A4 and custom dimensions are now wired into Organize Pages: Fit keeps all page content with possible margins; Fill covers the target and clips overflow. Both use a PDF content-stream transform rather than rasterizing the page, create an undo snapshot, and explicitly reject rotated pages and pages with annotations/form fields until those independent coordinate systems can be transformed safely. Regression coverage has been added; consolidated verification remains pending.
- [x] **Review & comments:** visual highlight, underline, strikeout, freehand ink, sticky notes, and text stamps are implemented as page annotations and baked into saved PDFs. Sticky notes can be placed, edited in-place, moved, and resized. The Inspector includes a Comments tab grouped by page; selecting an item jumps to its page and selects the annotation. Stamp presets include Approved, Draft, Confidential, Reviewed, Rejected, and Copy. Freehand ink stores page-relative stroke points, renders in the canvas, and is included when annotations are saved.
- [ ] **Redaction:** implement true content removal (text, vector and image regions), sanitize metadata/hidden content, preview and confirm, and preserve the untouched source. Never substitute a black overlay.
- [ ] **Document cleanup:** add page labels and bookmarks/outlines editing. Annotation/form flattening, embedded image extraction, and attachment management are implemented; consolidated verification remains pending.
- [ ] **Accessibility & quality:** inspect document metadata, reading order, tagged-PDF status, font embedding, and common accessibility issues; provide actionable checks rather than a decorative score.
- [ ] **Batch workflows:** apply rotate, watermark, page numbering, OCR, compression, and protection to multiple files with per-file results and safe failure handling.
- [ ] **Sidebar redesign:** add live search across workspaces/tools, clearer groups (Workspace, Organize, Edit & Review, Convert, Protect & Sign), compact icon mode, recent/pinned shortcuts, and contextual enable/disable states. Keep all actions discoverable without a long unstructured list.
- [ ] **Capability honesty:** certificate-backed signing, secure redaction, accessibility tagging, and advanced OCR must be explicitly identified by their actual implementation level; never label a visual signature stamp as a certificate signature.

### Current implementation status

- [x] User approved Hybrid as the default theme.
- [x] Feature branch created from the existing conversion work branch.
- [x] Automatic GitHub Actions build triggers disabled on the new feature branch; workflow is manual-dispatch only so implementation pushes do not create builds.
- [x] Hybrid palette added and set as the startup theme for new installations.
- [x] Premium navy navigation shell, collapsible icon-only mode, and workspace host added.
- [x] Functional Home, Export, Create, Combine, OCR, Sign, and Settings action-card workspaces added as the first navigation layer.
- [x] Add password-protected PDF export with separate open/owner passwords and configurable permissions.
- [x] Implement standard AcroForm field detection and editing for text, checkboxes, dropdowns, and single-selection list boxes; radio groups and unsupported fields are identified read-only, and XFA-only PDFs are identified.
- [ ] Verify form filling and save/reopen behavior against representative real-world PDFs; investigate edge cases in PDFsharp's limited AcroForm support and evaluate safe radio-group editing.
- [x] Add persistent recent-file history (up to 12 existing files) and actionable recent-document cards to Home.
- [x] Add persisted pinned documents with quick pin/unpin actions on Home; show file size and last-modified metadata on recent and pinned cards.
- [x] Persist and show last-opened timestamps for recent and pinned files, alongside file type, size, and modified date.
- [x] Add Home file-type filters for PDF, Office, and images, with an empty state when no documents match.
- [x] Add a persisted Home activity timeline for opening, pinning, unpinning, combining, and filling PDF forms.
- [x] Add dedicated Organize Pages workspace with larger thumbnails, drag-to-reorder, and page action toolbar.
- [x] Add multi-select rotate, delete, and extract page operations.
- [x] Add duplicate page, insert first page from another PDF, and replace current page from another PDF.
- [x] Add initial Export/Create workspaces with real conversion actions.
- [x] Build a Combine Files queue with add/remove/clear, move buttons, drag-and-drop ordering, file metadata, and merge-to-new or append-to-current actions.
- [x] Add optional free LibreOffice headless fallback for Word/Excel/PowerPoint to PDF when installed (no bundled runtime or paid service).
- [x] Add a dedicated Bates / Page Numbers action to the Optimize & Review toolbar, including optional header/footer text.
- [x] Build a dedicated Forms workspace with live field search, empty states, change indicators, text length/multiline constraints, Apply / Save actions, and safeguards against accidental loss of pending edits.
- [x] Add PDF-to-Excel visual-preservation export mode with one high-resolution page image per worksheet alongside editable-cell extraction.
- [x] Complete Forms workspace UI polish: required-field markers/validation, password and unsupported-field safeguards, editable combo support, field search, and unsaved-change prompts.
- [ ] Continue conversion fidelity improvements and validate the visual Excel workbook package in Excel/LibreOffice.
- [x] Add an initial local PDF comparison engine for ordinal page-by-page text and rendered-pixel differences; expose per-page diff images and added/removed text tokens.
- [x] Use a bounded longest-common-subsequence word diff for ordinary page text so repeated-word insertions and word reordering are reported in sequence; retain a multiset fallback when the page text exceeds the safe comparison bound. Regression cases added; execution remains pending.
- [x] Add a dedicated Compare PDFs dialog with independent Original/Revised selectors, page status list, rendered difference preview, side-by-side and adjustable-opacity overlay views, sensitivity control, moved-page labels, and TXT report export.
- [x] Add text-fingerprint sequence alignment for inserted/removed pages, a moved-page matching pass, page-size-aware image normalization, and an adjustable pixel-difference sensitivity control.
- [x] Add side-by-side page previews and adjustable-opacity overlay mode. Image-only scanned pages still use same-position fallback; moved-page fingerprinting is strongest when pages contain extractable text.
- [x] Add compact visual fingerprints for textless scanned pages so inserted and moved image-only pages can participate in page alignment; consolidated acceptance testing remains pending.
- [x] Add shared zoom and common scroll/pan behavior for side-by-side and overlay previews, plus a timed 650 ms blink mode.
- [x] Add low-quality scan preprocessing (300 DPI render, grayscale conversion, percentile-based contrast stretch) and a second Otsu-threshold OCR retry when the first pass recognizes very little text; the source PDF page itself remains available beneath editable reconstruction.
- [x] Rank low-quality OCR retry candidates using both recognized-word count and Windows OCR word-confidence scores, reducing the chance that a noisy thresholded pass wins only by producing more words.
- [x] Add an OCR font-family preference populated from locally installed Windows fonts and embed OCR text using the selected family.
- [x] Compare OCR word-box width/height against installed Windows font metrics and select the closest available family for visible editable reconstruction.
- [x] Add an optional visible editable OCR reconstruction mode: mask recognized word regions using sampled nearby background color, then place editable PDF text using OCR word geometry, estimated text color/weight, and the selected local font.
- [x] Guard visible OCR masking with a nearby-background consistency check; when the word boundary is uneven (for example near table rules or graphics), preserve the scan and add searchable invisible text for that word instead of painting over the region.
- [ ] Validate visible reconstruction on plain scans, skewed/faded scans, tables, ruled forms, colored paper, and mixed graphics; add safer fallback when masking would damage page elements.
- [x] Add pre-apply low-confidence OCR word correction; accepted edits update the generated OCR text layers. Font-style matching and raster-font limitations still need validation.
- [ ] Implement document-specific OpenType/TrueType font synthesis and PDF embedding when installed-font matching is inadequate (design: docs/OCR_CUSTOM_FONT_RECONSTRUCTION.md).
- [x] Extract embedded PDF images to a selected folder (PNG/JPEG output; unsupported encoded image streams are skipped without modifying the source PDF).
- [x] Remove document-level embedded attachments by their exact PDF name-tree key rather than display filename, so duplicate filenames cannot cause the wrong attachment to be removed.
- [x] Bound both embedded-file name-tree listing and removal traversal to 32 levels and 2,048 visited nodes, so malformed/deep/cyclic structures fail safely in either operation.
- [ ] Safely flatten native PDF annotations and AcroForm widgets while preserving their visible appearances; do not use page rasterization as a silent substitute.
- [ ] Consolidated verification (tracked in `docs/FINAL_VERIFICATION_CHECKLIST.md`).
- [ ] User approval for final build.


## Remaining work — ordered implementation steps

This is the execution checklist for completing the remaining scope. Work in this order, keep changes on `feature/premium-hybrid-workspaces`, preserve existing behavior, and do not create builds or run verification until the implementation checklist is complete.

### Step 1 — Complete object movement and persistence
- [ ] Review Select-mode selection and drag handling for every placed/copied object type.
- [ ] Ensure arrow keys move the selected object by 1 PDF point and Shift+Arrow by 10 points, without stealing text-caret navigation.
- [ ] Ensure detected native PDF text and images become movable/editable overlays without losing the source replacement region.
- [ ] Verify selection, focus, bounds, z-order, undo/redo, and page-coordinate conversion.
- [ ] Verify moved objects survive save, close, and reopen.

### Step 2 — Safe annotation and form flattening
- [ ] Inspect the current PDFsharp/PDFium APIs and existing save pipeline for annotation appearance and AcroForm widget support.
- [ ] Implement flattening by preserving each annotation/widget's visible appearance as page content; do not rasterize whole pages.
- [ ] Cover text markup, ink, stamps, notes, signatures, form text, checkboxes, dropdowns, and supported button appearances.
- [ ] Preserve page geometry, rotation, resources, and unrelated content.
- [ ] Handle encrypted, malformed, XFA, unsupported, and read-only documents with explicit capability messages.
- [ ] Keep the original source untouched and provide a separate flattened output or reversible workflow.
- [ ] Add focused tests for appearance preservation and source preservation.

### Step 3 — Finish OCR detection and scan recovery
- [ ] Tune text-density and visual-content thresholds using native-text, mixed, faint, blank, rotated, and low-quality scans.
- [x] Implement a Cancel scan action with cooperative cancellation checks during page rendering, Windows OCR passes, retries, and editable reconstruction. Cancelled automatic OCR does not replace the working PDF or create an undo snapshot.
- [ ] Manually verify the permission prompt, scan animation, page progress, cancellation responsiveness, failure/retry behavior, long documents, and mixed-language documents without blocking the UI.
- [ ] Preserve an untouched original page-image layer and never silently replace the source scan.

### Step 4 — Improve editable OCR reconstruction
- [x] Add aggregate OCR confidence reporting and a page-labelled list of the first 50 words below 50% confidence to the post-recognition review.
- [x] Add editable in-place correction of low-confidence recognized words before reconstruction is applied; accepted corrections flow into extracted, visible editable, and invisible searchable OCR text.
- [ ] Improve line/word geometry, spacing, columns, alignment, font size, weight, slant, and color estimation.
- [ ] Add safer masking fallback for tables, ruled forms, colored backgrounds, and graphics so neighboring content is not erased.
- [ ] Implement script-aware Urdu/Arabic right-to-left shaping, joining, and ligature handling.
- [ ] Compare against installed fonts and disclose approximate matches; never promise recovery of original font metadata from a raster scan.
- [ ] Implement and validate document-specific OpenType/TrueType font generation and embedding only where adequate glyph samples exist; otherwise use a disclosed fallback.
- [ ] Verify edit, save, close, reopen, search, and visual layout retention.

### Step 5 — Complete Compare PDFs
- [x] Replace frequency-only text comparison with bounded ordered word diff; repeated insertions, deletions, and reordering are covered by regression tests (execution remains pending).\n- [ ] Validate identical files and text-only, image-only, layout, page-size, rotation, insertion, deletion, and reorder changes.
- [x] Add bounded visual fingerprints to help match scanned/image-only pages and moved pages; alignment and moved-page matching now observe cancellation between rows/pages.
- [x] Add a Cancel action to Compare PDFs and propagate cancellation through input loading, fingerprinting, page alignment, moved-page matching, and rendering.
- [ ] Improve matching quality for low-contrast scans, visually similar pages, and moved/cropped scans.
- [ ] Verify side-by-side, synchronized pan/zoom, overlay opacity, blink, sensitivity, and page status.
- [ ] Verify the exported report is accurate and neither source document is modified.

### Step 6 — Implement secure redaction
- [ ] Design region selection and preview for text, vector graphics, images, and overlapping content.
- [ ] Remove selected underlying content from the output; never use a black rectangle as a substitute.
- [ ] Sanitize metadata and hidden content where supported.
- [ ] Require confirmation, preserve the untouched original, and clearly report unsupported cases.
- [ ] Add tests that inspect extracted text/content after redaction, not just its visual appearance.

### Step 7 — Finish page geometry and document cleanup
- [x] Provide A4, A3, US Letter, US Legal, custom dimensions, and proportional Fit/Fill page resizing. Fit/Fill rejects rotated pages and pages containing annotations or form fields rather than silently misplacing those objects.
- [x] Correct PDF content-stream line separators in Fit/Fill transforms; regression assertions now reject literal backslash-n sequences (test execution remains pending).
- [ ] Extend Fit/Fill to rotated pages and annotations/form widgets with explicit coordinate transformations; until then, retain the safe rejection behavior.
- [ ] Verify Fit and Fill transforms preserve vector/text content and expected clipping/margins.
- [ ] Add page labels editing; standard PDF bookmarks/outlines are now listable, addable, renameable, and removable through the Document > Bookmarks manager. Nested bookmark trees are preserved; only top-level entries are editable in the current dialog.
- [x] Add a read-only metadata/page-geometry inspection service (title, author, subject, keywords, creator, producer, page count, page dimensions, and rotation); it opens in import mode and does not save or alter the source.
- [x] Expose Document Properties from the Document menu, including a bounded page-geometry summary for long PDFs.
- [x] Add editable title, author, subject, and keywords with a separate Save Copy workflow; preserve the original file and open the saved copy in a new tab.
- [x] Add document-level and page-level attachment management.
- [x] Add attachment management and expose document metadata inspection in the interface.
- [ ] Verify embedded image extraction and unsupported image-stream reporting.

### Step 8 — Finish forms, protection, and signatures
- [ ] Validate standard AcroForm fill, apply, save, close, and reopen workflows.
- [ ] Implement radio-group editing only if the chosen library supports it safely; otherwise keep it explicitly read-only.
- [ ] Validate password protection, permissions, and encrypted-file error handling.
- [ ] Distinguish visual signature placement from certificate-backed digital signing; do not claim certificate signing unless implemented and validated.
- [ ] Verify XFA and unsupported field messaging.

### Step 9 — Improve conversion fidelity
- [ ] Validate Excel-to-PDF using native Excel when installed, including print area, page setup, scaling, formulas, fonts, and borders.
- [ ] Validate Word-to-PDF headers/footers, tables, fonts, and pagination.
- [ ] Validate PowerPoint-to-PDF slide fidelity.
- [ ] Validate PDF-to-Excel editable tables and visual-preservation workbook mode in Excel/LibreOffice.
- [ ] Validate PDF-to-Word and PDF-to-PowerPoint modes and label image-based versus editable output accurately.
- [ ] Validate JPEG/PNG page ranges, DPI, quality, naming, and batch output.
- [ ] Make every fallback and fidelity limitation visible; never claim exact preservation without evidence.

### Step 10 — Add batch workflows and accessibility inspection
- [ ] Add multi-file batch rotate, watermark, page numbering, OCR, compression, and protection with per-file results.
- [ ] Add metadata, font embedding, tagged-PDF, reading-order, and common accessibility checks with actionable findings.
- [ ] Ensure failures are isolated per file and source files remain unchanged.

### Step 11 — Finish interface and control audit
- [ ] Add searchable sidebar/tool navigation and clear Workspace, Organize, Edit & Review, Convert, and Protect & Sign groups.
- [ ] Verify compact navigation, tooltips, keyboard focus, shortcuts, high-DPI/minimum-window behavior, and theme persistence.
- [ ] Audit every visible button/menu item for a real action, correct enablement, progress, error, confirmation, and undo behavior.
- [ ] Confirm all existing PDF open/view/edit/save, tabs, print, OCR, watermark, conversion, and page operations remain reachable.

### Step 12 — Consolidated verification (only after Steps 1–11)
- [ ] Update and execute `docs/FINAL_VERIFICATION_CHECKLIST.md` once as a consolidated pass.
- [ ] Run the complete relevant automated test suite and one final Release x64 build only when authorized by the user.
- [ ] Perform GUI acceptance checks for movement, save/reopen, OCR, compare, forms, flattening, redaction, conversions, and core regression paths.
- [ ] Record actual commands, outcomes, limitations, and any unverified manual checks; never report a pass without evidence.
- [ ] Update roadmap/status documentation and prepare the completion report.

### Step 13 — Final delivery approval
- [ ] Present the completion report and remaining known limitations.
- [ ] Wait for the user's explicit instruction **"Ab build banao"** before creating the final Release x64 build.
- [ ] Do not merge into `main` unless the user separately approves it.

**Execution rule:** Finish implementation Steps 1–11 first. Do not create intermediate builds or run repeated mini-verification cycles. Step 12 is one consolidated verification pass after implementation. Step 13 requires explicit user approval.

## Modal dialog escape consistency

- [x] Add shared Escape handling for modal dialogs: the first Escape dismisses an open combo-box, context menu, or submenu; the next Escape closes the dialog without applying pending changes.
- [x] Apply the behavior to About, Compare PDFs, Bookmarks, Page Number, Print Preview, Signature, Tool Options, Watermark, Crop, Protect PDF, and Resize Page dialogs.
- [x] Keep the OCR scanning window's existing Escape-to-cancel request behavior.
- [ ] Manually verify cancellation, Apply/OK, and unsaved-change behavior in every dialog before release.


## PDF editing interaction polish — 2026-12-12

Code changes on `feature/premium-hybrid-workspaces`:
- [x] Keep the live inline editor attached during active typing and formatting-toolbar focus changes to avoid caret loss and unnecessary visual rebuilds.
- [x] Keep replacement text inside its original editable bounds; only explicit grips change geometry.
- [x] Provide a dedicated labelled move grip and resize grip for inline text editing, with movement measured in PDF page coordinates at the current zoom.
- [x] Make placed objects discoverable in Select mode with move/select cursors and clear tooltips.
- [x] Ignore tiny pointer jitter before starting an object drag so a selection click cannot accidentally nudge content.
- [x] Ensure rotation and inline text move/resize gestures request undo snapshots before changing geometry.
- [x] Avoid fixed large minimum dimensions that made small native text objects jump larger during resize.
- [ ] Complete real GUI testing of mouse smoothness, caret placement, flicker, zoom scaling, group operations, Undo/Redo, and save/reopen. No build or runtime verification has been performed for this update.


## Seven-point PDF editing usability completion — 2026-12-12

The requested editing-only polish has been implemented in source on `feature/premium-hybrid-workspaces`:

1. **Selection clarity:** context-sensitive select/move cursors, object help tooltips, and a labelled MOVE grip.
2. **Mouse movement:** page-coordinate dragging, mouse capture, a deliberate 3-DIP threshold, no jitter movement, and no empty undo entry when page-edge constraints prevent movement.
3. **Stable typing:** preserve the active inline TextBox/caret across annotation refreshes and formatting toolbar focus changes; typing never auto-resizes the source object.
4. **Explicit transforms:** dedicated text move/resize grips, thresholded cumulative offsets, small-object-friendly resize limits, and remaining in Edit PDF mode after a text-box move.
5. **Content isolation:** preserve neighboring objects, clip replacement text to its own bounds, and add regression tests that verify moving or resizing one native text object leaves a neighboring text object's coordinates unchanged.
6. **Undo/Redo:** take snapshots before real movement, resize, rotation, and arrow-key nudging; keep one coherent snapshot for group operations and avoid duplicate native-text snapshots during a live edit session.
7. **Control polish:** page-edge clamping, zoom-aware transform deltas, no-op gesture suppression, clear resize/rotate cursors and tooltips, and documented manual acceptance scenarios.

**Remaining release gate:** no build, test run, or WPF GUI session has been performed for this update. The automated native-text movement and resize-isolation regression tests have been added but are not yet executed. The seven implementation items are code-complete; visual smoothness, flicker, real mouse feel, undo/redo, and save/reopen must be confirmed in the consolidated Windows verification pass. No export/conversion code was changed and no build artifact was generated.
