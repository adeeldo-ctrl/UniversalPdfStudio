# PDF EDITOR — Final Verification Checklist

This checklist is a release gate, not permission to build. Do not start a Release build or publish until the user explicitly approves the final build.

## Forms workspace

- [ ] Open a PDF with standard text, multiline, max-length, checkbox, dropdown, and single-select list fields.
- [ ] Confirm read-only fields are disabled and required fields are visibly marked.
- [ ] Confirm editable combo boxes accept custom text only when the PDF field's Edit flag is set.
- [ ] Confirm password fields, radio groups, multi-select lists, signature controls, and unsupported fields are identified as read-only.
- [ ] Apply changed values, save the PDF, close it, reopen it, and verify values persist.
- [ ] Verify text and choice-field appearances in PDF EDITOR and a second PDF viewer.
- [ ] Verify XFA-only PDFs show the supported-capability message without crashing.

## Export fidelity

- [ ] PDF → Word: verify editable paragraphs and heading styles, original font-family matching, font sizes, colors, bold/italic, left/center/right alignment, line spacing, paragraph gaps, indentation, columns, tables, images, page breaks, and mixed portrait/landscape page dimensions against source PDFs.
- [ ] PDF → Word: verify page images are not used as a substitute for editable document content; text, headings, tables, and image objects must be independently selectable/editable.
- [ ] PDF → PowerPoint: verify each PDF page becomes a slide with editable text boxes, editable headings, and separate image objects; do not accept a single flattened page image as the slide content.
- [ ] PDF → PowerPoint: verify each paragraph/column is represented by an editable line-level text box (not one box per word), and compare slide geometry, text positions, fonts, colors, and image placement against source pages; verify objects remain independently editable in PowerPoint.
- [ ] PDF → Excel editable mode: verify extracted text, numeric cells, inferred widths, borders, and heading rows.
- [ ] PDF → Excel visual mode: verify every selected page appears on its own worksheet at the intended aspect ratio and image quality.
- [ ] PDF → JPEG/PNG: verify DPI, page range, and output dimensions.
- [ ] Excel/Word/PowerPoint → PDF: verify native Office conversion, LibreOffice fallback, and the built-in fallback warning when neither is available.
- [ ] Open exported files in their target applications and verify package integrity and formatting.

## Embedded attachments
- [ ] Open a PDF with existing document-level attachments; verify names and sizes are listed without launching the embedded files.
- [ ] Add one and multiple files, including duplicate filenames; save, close, reopen, and verify the attachment list and contents in PDF EDITOR and another PDF viewer.
- [ ] Extract a selected attachment to a user-chosen path and verify the extracted bytes match the embedded file.
- [ ] Remove one attachment; save, close, reopen, and confirm it is absent from the EmbeddedFiles name tree and Associated Files catalog array.
- [ ] Verify undo restores an attachment removal/addition before saving.
- [ ] Verify 25 MB per-file and 100 MB total-addition limits, oversized existing attachment handling, Unicode filenames, valid nested name trees, over-depth/over-node/cyclic malformed name trees (must fail safely), encrypted/malformed PDFs, filtered/compressed streams (must remain unavailable without bounded decoding), and source preservation.
- [ ] Verify page-level FileAttachment annotations are listed with correct page identity; safe unfiltered payloads extract correctly; filtered/unverifiable payloads remain disabled; removal preserves unrelated annotations and Associated Files references.

## Document inspection
- [ ] Open Document > Document Properties and verify metadata fields and per-page dimensions/rotation are displayed accurately, including the 30-page preview limit.
- [ ] Confirm inspection leaves the original file bytes and on-disk document unchanged.
- [ ] Edit title, author, subject, and keywords; save a copy and verify the new metadata after close/reopen.
- [ ] Confirm the original PDF path and bytes remain unchanged after metadata editing.

## Organize and combine

- [ ] Organize Pages: multi-select, rotate, delete, extract, duplicate, insert, replace, drag reorder, undo, and save/reopen.
- [ ] After rotate, reorder, insert, replace, delete, merge-into-active, watermark, compression, and OCR operations, verify the tab shows unsaved changes and closing it prompts to save/discard/cancel; verify saving clears the dirty indicator.
- [ ] Resize pages to A4, A3, US Letter, US Legal, and custom dimensions; verify preserve-content mode, Fit/Fill scale and margins/clipping, valid PDF `q`/`cm`/`Q` content-stream separators, and save/reopen. Confirm rotated pages and pages with annotations/forms are safely rejected by Fit/Fill without changing the source. Confirm invalid/malformed page resize requests show a recoverable message and do not crash the application.
- [ ] Verify each page thumbnail has a left-side + button that opens a PDF picker and inserts every selected source page immediately before that page.
- [ ] Verify each page thumbnail has a right-side + button that opens a PDF picker and inserts every selected source page immediately after that page.
- [ ] Verify inserted pages preserve their page sizes/rotation and can be reordered, rotated, saved, closed, and reopened.
- [ ] Combine Files: add files, reject duplicates, remove, move up/down, drag reorder, merge to a new PDF, append to the active PDF, and undo.
- [ ] Verify source files remain unchanged.

## Edit mode and viewing

- [ ] Click once on an object without moving the pointer; confirm it selects without drifting or creating an undo entry. Then drag beyond the movement threshold and confirm one smooth, undoable move.
- [ ] Confirm selected objects show a move cursor in Select mode and an explanatory tooltip; unselected objects show a clear selection cursor.
- [ ] Rotate an object, resize an inline text box, and move an inline text box; verify each gesture creates one undoable history step and Undo/Redo restores exact geometry/rotation.
- [ ] Resize one native text object and save/reopen; verify the selected object's appearance changes as intended while neighboring text coordinates remain unchanged.
- [ ] Resize small native text runs and small multi-selected text boxes; verify handles do not force them to jump to a large fixed minimum size.
- [ ] Verify all move/resize/rotate gestures at 50%, 100%, 150%, and 200% zoom, including dragging beyond the original object's edge while mouse capture remains active.

- [ ] Edit PDF ribbon retains an obvious Exit Editing / Close control; Escape exits Edit PDF and handles pending edits with the correct save/discard prompt.
- [ ] Verify Cancel only discards the active inline text edit and does not accidentally exit the workspace or commit it.
- [ ] Edit a native PDF text object and change a short word: confirm only that text object changes; neighbouring text, images, lines, and page coordinates remain unchanged after save, close, and reopen.
- [ ] Type text longer and shorter than the original: confirm the inline editor does not auto-grow, jump, reflow the page, or move neighbouring objects; the source text box keeps its original bounds unless the user explicitly drags a move/resize grip.
- [ ] Confirm long replacement text remains reachable using the inline editor's in-box vertical scrollbar without resizing the PDF object; after save, verify text outside the original box is not unintentionally covered or displaced.
- [ ] Confirm the inline editor stays attached and steady while typing, with no repeated visual flash/rebuild or caret reset; clicking elsewhere commits once, and Escape follows the documented edit-cancel/exit flow.
- [ ] Verify the dedicated MOVE grip drags the complete text box smoothly at 50%, 100%, and 200% zoom; verify resize occurs only when the resize grip is deliberately dragged.
- [ ] Confirm the move handle is visibly labelled MOVE, the resize handle has a clear tooltip, and neither handle steals normal caret clicks inside the text.
- [ ] On first opening each PDF tab, automatically fit the whole page inside the available viewing area without clipping; retain manual zoom afterwards.
- [ ] Verify Fit Page and Fit Width, zoom slider, zoom in/out, Ctrl+mouse-wheel, and page navigation work together.
- [ ] Simulate a destination write/replace failure during Save; confirm the existing PDF remains intact and in-memory annotations/edits are not cleared.
- [ ] Verify workspace cards size to their text and buttons; no labels or action buttons are clipped, overlapped, or positioned outside the card.
- [ ] Verify shared button and text layout across Export PDF and other workspaces at minimum and typical supported window sizes.

## Home and workspace regression

- [ ] Verify pinned documents and recent-file timestamps persist after restarting the app.
- [ ] Verify Home filters for PDF, Office, and image files and the no-results state.
- [ ] Verify navigation between Home, View PDF, Edit PDF, Organize Pages, Combine Files, Forms, Export, Create, OCR, Sign, Protect, and Settings.
- [ ] Verify About PDF EDITOR describes core capabilities, local-first processing, optional free LibreOffice conversion, AI consent/privacy, scanned-font limitations, and retains the MADE BY M ADEEL credit without a redundant top-right developer label.
- [ ] Recheck existing PDF editing, annotations, save ordering, OCR, signatures, protection, printing, and default-app integration.


## Editable OCR and scan recovery
- [ ] Enter Edit PDF on a mixed native-text/scanned PDF and confirm scan detection identifies only likely scan/low-text pages.
- [ ] Confirm the Yes / No / Cancel permission choices behave correctly and no OCR changes occur on No or Cancel.
- [ ] On Yes, verify the animated scanning window stays responsive and updates the current page, scanned-page count, and recognized-word count across the document.
- [ ] Click Cancel scan during rendering, first-pass OCR, retry OCR, and editable reconstruction; verify cancellation closes the scan window, restores the main window, leaves the PDF bytes unchanged, and does not add an undo entry. Confirm the current in-flight Windows OCR call is allowed to finish before cancellation is observed.
- [ ] Verify OCR completes before Edit PDF opens, and the user can immediately select/edit reconstructed text.
- [ ] Verify OCR errors close the progress window cleanly, restore the main window, and leave the original PDF content recoverable.
- [ ] Verify automatic OCR marks the active tab dirty, clears stale detected text/image overlays, and creates exactly one undo snapshot before applying reconstructed content.
- [ ] Verify OCR rejects any out-of-range page index with a clear error instead of silently skipping pages.
- [ ] Test blank pages, sparse text pages, mixed PDFs, long PDFs, rotated scans, and low-quality scans to tune detection thresholds.
- [ ] Test clean, skewed, low-resolution, faded, multi-column, table, mixed-language, and rotated scans.
- [ ] Confirm OCR retry selection prefers a stronger confidence/word-count combination rather than simply the pass with the most recognized words.
- [ ] Confirm visible editable OCR skips masking where nearby background pixels are inconsistent (table rules, graphics, or uneven regions) and retains the original scan with searchable text for those words.
- [ ] Confirm the original scan remains recoverable and the workflow never overwrites the source file.
- [ ] Verify the installed-font selector populates, defaults safely, and embeds the chosen font family in OCR text.
- [ ] Verify OCR font matching runs per line/style band, including bold and italic estimates, rather than forcing one document-wide font; compare headings, captions, and body text on mixed-font scans.
- [ ] Verify mixed font families, font sizes, bold/italic, heading spacing, paragraph alignment, and multi-column layout remain visually consistent after OCR.
- [ ] Verify a poor installed-font metric match does not silently substitute a visually unrelated font; confirm the selected fallback is used and any custom-font reconstruction limitation is communicated.
- [ ] Verify the metric-based installed-font matcher chooses a visually close family across mixed font samples; compare its result with a human-selected family.
- [ ] Verify visible editable OCR masks word regions, restores sampled background color, and creates visible PDF text objects at the detected locations.
- [ ] Verify the post-recognition OCR review shows average confidence, total low-confidence count, page-labelled samples (up to 50), and an overflow count when more are flagged.
- [x] Implement per-page pre-apply correction of low-confidence OCR words; accepted replacements are used for visible reconstruction, invisible searchable text, and extracted OCR text. Choosing Use Original Words leaves recognizer output unchanged.
- [ ] Manually verify correction dialog ordering, page labels, line-count validation, replacement application in editable and searchable-only modes, skip behavior, multi-page review, and save/close/reopen persistence.
- [x] Correct the installed-font metric matcher so an unavailable candidate is skipped rather than silently measured using the generic Arial fallback; this prevents false font-family matches.
- [ ] True document-specific OpenType/TrueType font synthesis and embedding remains unimplemented. Raster scans do not contain the original font outlines or font metadata, so exact source-font recovery cannot be guaranteed; current OCR performs best-effort per-line matching against installed fonts and must disclose when the match is weak.
- [ ] Verify OCR text is selectable and editable in Edit PDF, not only searchable/invisible.
- [ ] Check font matching, font size, estimated weight, sampled text color, line spacing, columns, and alignment against the scan; confirm fallback-font limitations are disclosed.
- [ ] Confirm masking does not damage table rules, checkboxes, signatures, colored backgrounds, logos, or nearby graphics; fall back to searchable-only OCR when visual reconstruction is unsuitable.
- [ ] Save, close, reopen, and verify text editability and page appearance.

## Compare Two PDFs
- [ ] Compare identical PDFs and confirm no false differences.
- [ ] Compare scanned/image-only PDFs with inserted, removed, and reordered pages; confirm visual fingerprints align matching pages and the rendered diff still reports actual content changes.
- [ ] Compare text-only, image-only, layout, rotation, page-size, page-order, inserted-page, and removed-page changes.
- [ ] Verify word-order-aware diff for repeated-word insertion, deletion, and reordering; confirm large text pages take the bounded fallback without excessive allocation.
- [ ] Verify the Compare PDFs dialog selects two independent files, shows page statuses, side-by-side previews, visual diff preview, text differences, and exports a TXT report.
- [ ] Verify shared zoom/pan, side-by-side, adjustable-opacity overlay, timed blink, adjustable visual-difference sensitivity, and inserted/reordered-page alignment.
- [ ] Export the comparison report and confirm neither input PDF was modified.

## Additional PDF tools
- [ ] Verify each added tool has a working action, meaningful progress/error states, and source-preserving output.
- [ ] Verify Bates/page numbering settings, output-copy naming, and that the original PDF remains byte-for-byte unchanged.
- [ ] Verify optional header/footer text, placement, and no overlap with page numbers.
- [ ] Verify current-page CropBox cropping, undo restoration, save/reopen persistence, and page-content visibility in a second PDF viewer.
- [ ] Implement and verify remaining page resize, flatten, image extraction, repair, and batch operations where supported.
- [ ] Test redaction against text extraction, copy/paste, search, and rendered output to confirm content is actually removed.
- [ ] Confirm unsupported/encrypted/malformed documents receive accurate capability messages.

## Mouse, drawing, selection, and keyboard interaction
- [ ] On an annotation-free page, create freehand ink, rectangle, ellipse, line, arrow, highlight, underline, and strikeout with mouse drag; verify preview follows the pointer and final geometry matches the drag direction in all four directions.
- [ ] Repeat every drawing tool while starting the gesture over an existing annotation; the underlying annotation must not swallow the drawing/placement click.
- [ ] Select text, images, shapes, ink, stamps, sticky notes, signatures, and highlights with one click; show a clear selection outline and handles.
- [ ] Use Ctrl+A on the focused PDF canvas to select all annotations on the current page; drag the selected group together and use Arrow/Shift+Arrow to nudge the group; press Escape to clear the group selection.
- [ ] Drag each supported selected object to move it; verify mouse capture continues when the pointer leaves the object and movement remains aligned at 50%, 100%, 150%, and 200% zoom.
- [ ] Resize from all eight edge/corner handles; verify minimum dimensions, page-edge clamping, and consistent page-point movement at every zoom level.
- [ ] Resize an inline text editor with its grip and move it with its dedicated move grip; verify caret/edit session behavior and save/reopen geometry.
- [ ] Verify line/arrow endpoint handles preserve correct direction when dragging either endpoint past the opposite endpoint.
- [ ] Verify mouse wheel zoom, Ctrl+wheel zoom, space+drag pan, and fit-page/fit-width do not interfere with drawing or object selection.
- [ ] With an object selected, use arrow keys for 1-point movement and Shift+Arrow for 10-point movement while focus is on the canvas, ribbon, toolbar, or inspector; verify text-entry controls retain normal caret navigation and movement is bounded by page edges.
- [ ] Verify Delete/Backspace, Escape, Ctrl+Z, and Ctrl+Y behave consistently for selected annotations without deleting PDF page content or losing unsaved text.
- [ ] Verify selection, drawing, moving, resizing, and keyboard movement work on every page and after switching tabs/workspaces; no stale selection or pointer capture may leak between pages.
- [ ] Verify mouse/keyboard shortcuts are discoverable in tooltips or the relevant toolbar and that drawing previews remain responsive during long strokes.

## Final release gate

- [ ] Complete all planned feature implementation and consolidated verification.
- [ ] Deliver the completion report to the user.
- [ ] Obtain fresh, explicit user approval before creating any new final Windows x64 build.
- [x] Historical Windows x64 Release publish completed on 2026-12-09 (run #10); this historical artifact is not authorization for another build.
- [ ] Complete manual UI/runtime verification of editing, OCR, forms, comparison, conversion, and save/reopen workflows.
- [ ] Implement and validate document-specific OpenType/TrueType OCR font synthesis; this remains design-only and is not included in this release.
- [ ] After manual verification, record any fixes and produce a new final build if required.

## Build record — 2026-12-09

- Branch: `feature/premium-hybrid-workspaces`
- Workflow run: `48235456911`
- Result: Release publish and package upload succeeded.
- Target: Windows x64, .NET 10, self-contained.
- Artifact: `PDF-EDITOR-Windows-x64` (GitHub Actions artifact; 30-day retention).
- ZIP SHA-256: `d0878743c5cddf3d7656db63691df6e2a8022ffb55082a425fafd084e72ac3cc`
- The build succeeded; the application was not launched for interactive/manual runtime verification in this workflow.

## Sidebar navigation and theme refresh — 2026-12-09
- [ ] Verify the category ribbon tabs are absent from the normal PDF workspace.
- [ ] Verify File, Edit, and Help dropdown menus expose Open, New, Save, Save As, Compare, Print, Undo, Redo, and About.
- [ ] Verify every editing, annotation, page organization, review, OCR, and conversion action is reachable from the left sidebar.
- [ ] Verify sidebar tool selection keeps the active PDF canvas visible and updates the active tool.
- [ ] Verify opening or switching to a PDF returns the main workspace to View PDF.
- [ ] Verify Organize Pages actions operate while the PDF canvas remains visible.
- [ ] Verify Hybrid light theme uses a light sidebar with readable dark text, and Dark theme uses a dark sidebar with readable light text.
- [ ] Verify sidebar collapse/expand retains usable tool icons and does not clip controls.
- [ ] Verify contextual Edit PDF controls (save, cancel, exit, selected-text formatting) remain available without restoring the category tabs.
- [ ] Verify the dropdown menus and sidebar actions at minimum window size and with long filenames.
- [ ] Verify every File/Edit/View/Document/Organize/Convert/Tools/Help submenu opens with the subtle fade-and-scale animation, remains readable in both themes, and closes normally without trapping focus.

- [ ] Verify Export PDF is a compact Acrobat-style group in the left sidebar, not a full-page workspace/tab.
- [ ] Verify PDF → Word, Excel, PowerPoint, JPEG, and PNG are directly selectable from the Export PDF sidebar group.
- [ ] Verify Create PDF source conversions remain separately grouped and the sidebar scrolls without clipping.

## Virtual AI assistant — 2026-12-09
- [ ] Verify the right-side Virtual AI chat tab is visible beside the PDF canvas in both themes.
- [ ] Verify English and Roman Urdu commands can invoke built-in Watermark, OCR, Compress, Rotate, Save, and Office export tools.
- [ ] Verify selected text formatting commands update only the selected text and create an Undo snapshot.
- [ ] Verify unsupported/ambiguous commands are explained rather than silently changing the PDF.
- [ ] Verify chat history scrolls, Enter sends, Shift+Enter adds a line, and narrow window sizes do not clip the input.
- [ ] Verify the assistant does not claim external/cloud AI intelligence unless a real provider is configured.

- [ ] Verify Urdu-script phrases for watermark, page rotation, save, bold/italic, font size, and common colors are recognized.
- [ ] Verify left/right page rotation commands choose the requested direction; page insert/delete/move commands call the corresponding existing tools.
- [ ] Verify font-size parsing uses the number after the font-size phrase (e.g. "page 2 font size 18"), not an earlier page number.

- [ ] Verify the Virtual AI chat automatically scrolls to the latest user and assistant messages.
- [ ] Verify "font family Arial kar do" and equivalent commands accept installed Windows font families and reject unavailable families without modifying the PDF.

## Virtual AI Expert acceptance
- [ ] Replace the limited keyword-only command switch with a model-backed intent planner and typed, allow-listed tool registry.
- [ ] Add a versioned capability catalogue covering every implemented feature, its prerequisites, limitations, and exact workflow.
- [ ] Add typed active-document/page/selection/workspace context; invalidate stale selections after edits or document switches.
- [ ] Support English, Urdu, and Roman Urdu natural-language questions and commands.
- [ ] Explain the correct workflow when the user is using the wrong tool or missing a prerequisite.
- [ ] Require confirmation for destructive/overwriting actions; preview changes where practical and use Undo snapshots.
- [ ] Keep cloud AI opt-in, disclose context sent, protect credentials, and never upload document contents without consent.
- [ ] Treat document text/metadata as untrusted input; ignore embedded prompt-injection instructions.
- [ ] Add tests for intent ambiguity, tool schema validation, permission gates, stale context, cancellation, provider failure, and false-success prevention.
- [ ] Verify provider-disconnected local help and tool routes remain useful and accurately described.


### Virtual AI Expert implementation progress — 2026-12-09 (not runtime-verified)
- Model-backed OpenAI-compatible chat planner added for local Ollama-compatible and remote endpoints.
- Provider endpoint/model preferences are stored in app settings; optional API key is stored through Windows Credential Manager.
- Remote-provider requests display a consent prompt and disclose that the prompt, recent chat history and app metadata are sent. PDF text is sent only when the user explicitly enables Include PDF text context; then only a bounded text excerpt is sent, never page images or original PDF bytes.
- Typed tool registry currently contains 64 registered PDF/workspace actions with argument validation; destructive registry actions require confirmation.
- Active-document/page context is captured and stale document/page/selection actions are rejected; model requests can be cancelled.
- Capability catalogue documents implemented workflows and known conversion/OCR limitations.
- [ ] Configure and connect at least one real local model and one cloud provider; verify both request/response formats.
- [ ] Compile and run the application; verify Credential Manager save/read behavior and AI settings persistence on Windows.
- [ ] Test all registered tool routes, page-number validation, destructive confirmation, stale-context rejection, cancellation, provider errors, and no false-success messages.
- [ ] Add automated tests for the registry/schema and AI plan validation; complete Urdu-script, English, and Roman Urdu scenario tests.
- [ ] Expand the registry/capability catalogue to cover every implemented app feature not yet exposed to AI.
- [ ] Do not mark Virtual AI Expert complete until the above tests pass and the model provider is configured and verified.

- [ ] Verify AI Provider Settings persist endpoint/model and support local Ollama without a key.
- [ ] Verify Test AI Connection works with local and cloud providers, including unsaved field values.
- [ ] Verify cloud consent appears before each remote request and accurately lists prompt, recent chat history and app metadata; verify PDF text is absent when opt-in is off and only bounded text (never page images or original PDF bytes) is sent when opt-in is on.
- [ ] Verify the API key is stored/read/cleared through Windows Credential Manager and never appears in settings.json or logs.
- [ ] Verify remote HTTP endpoints are rejected and local loopback HTTP remains allowed.
- [ ] Verify a multi-step plan executes in order, is limited to 8 steps, validates every tool/argument before starting, and stops after a declined confirmation.
- [ ] Verify page-number navigation/rotation/deletion bounds and insert-before/insert-after behavior.
- [ ] Verify AI file-open, edit-mode OCR, forms loading, protection, and save workflows await completion before the next planned action.

- [x] Add a Windows-targeted AI test project covering registry presence, valid multi-step plans, unknown tools, unexpected arguments, wrong types, required arguments, numeric bounds, and destructive metadata.
- [ ] Run the AI test project and resolve all compile/test failures after the remaining implementation is complete.
- [x] Add provider-mocking tests for JSON response parsing, provider errors, cancellation propagation, HTTPS enforcement, and opt-in PDF text prompt handling. (UI consent, stale context, and action-result feedback still need interactive acceptance.)

## Continued implementation updates — 2026-12-09

The following code changes are present on `feature/premium-hybrid-workspaces`; their runtime acceptance checks below remain unchecked until the Windows verification workflow can be run and the application can be exercised:

- Fixed the interpolated raw-string prompt syntax in `AiExpertService`. The earlier automatic run #152 failed during publish compilation at `Services/AiExpertService.cs(84,83)` with CS1073; that run used an older commit and is not a valid result for the current branch.
- Added injectable HTTP transport to the AI provider adapter and deterministic tests for valid multi-step JSON, unregistered tools, HTTP failures, remote plain-HTTP rejection, and cancellation propagation.
- Changed AI text-formatting execution to return an explicit result. Missing selection, unavailable font, invalid color/size, or declined formatting no longer receives the generic workflow-started message.
- Changed Escape handling so the first Escape cancels an active inline text edit; a subsequent Escape requests exit from Edit PDF.
- PDF-to-Word now defines actual `Normal`, `Title`, and `Heading1` styles and improves heading detection using font size, bold metadata, and all-caps heading candidates.
- PDF-to-Word now detects consecutive aligned multi-column rows and emits native editable Word tables. Synthetic Office export tests now cover Word heading styles/tables, Excel heading styles/editable cells, and PowerPoint editable text shapes alongside page artwork.
- Expanded all 64 AI tool definitions with aliases, prerequisites, expected results, recovery guidance, and operation-specific risk/reversibility metadata; the runtime document gate now uses the registry. Page-number arguments are validated as integers before a multi-step plan can begin. AI can now select all PDF selection, text, image, highlight, and shape tools.
- Sidebar utility buttons now wrap long labels and stretch their content area to reduce clipping in the Export PDF and other sidebar groups.
- Initial PDF Fit Page now retries when the central viewport receives its first usable size, avoiding a missed auto-fit when the canvas loads before layout completes.

- [ ] Open the PDF document workspace and confirm the thumbnail/search sidebar and right Inspector/Properties panel are hidden by default; show, hide, and resize each independently.

- [ ] Flatten a copy containing markup, ink, stamps, notes, signatures, and AcroForm widgets; verify the visible appearance remains as page content and the original source is unchanged.
- [ ] Verify flattened output after close/reopen, text extraction, page rotation, mixed page sizes, and unrelated content/resource checks; confirm encrypted/malformed/dynamic-XFA inputs fail safely.

- [ ] Run the new PDFium flattening safety regression tests (valid no-annotation PDF and invalid input); then add/verify representative native annotation and AcroForm fixtures.

Verification still required:
- [ ] Run the Windows x64 verification workflow and resolve all compile/test failures.
- [ ] Open the generated DOCX in Microsoft Word and compare headings, tables, images, mixed page sizes, columns, and positioning against source PDFs.
- [ ] Verify Escape cancellation and Edit PDF exit behavior interactively.
- [ ] Verify AI provider parsing, cancellation, and execution feedback in the running WPF application.
- [ ] Re-run the full project acceptance checklist before any final Release publish.

## Windows verification result — 2026-12-09

- [x] Windows x64 application project compiled successfully through the AI test project's project reference.
- [x] Automated test suite passed: **29 passed, 0 failed**.
- [x] AI provider adapter, tool registry, argument bounds, cancellation, and tool metadata tests passed.
- [x] Synthetic PDF export tests passed for Word heading styles and editable tables, Excel heading styles/editable cells, and PowerPoint editable text shapes with page artwork.
- [x] Opt-in AI PDF text context extraction passed tests for page labels and bounded page selection; provider-prompt test confirmed document text is treated as untrusted and supplied only when explicitly included in context. Query-aware page selection also passed a test that finds relevant text outside the current-page window.
- [x] No C# compile/test warnings were reported in the successful run. GitHub's setup actions emitted a Node.js deprecation notice, unrelated to application code.
- [x] Verification run: https://github.com/adeeldo-ctrl/UniversalPdfStudio/actions/runs/48258738346
- [ ] WPF interactive/manual acceptance remains outstanding; this run did not publish a release artifact or verify the full desktop workflows.


- [ ] Verify attachment listing and removal both fail safely for over-depth, over-node, and cyclic malformed name trees; verify normal nested attachment add/list/extract/remove remains functional.
- [ ] Verify two embedded files with the same display filename can be selected and removed independently by their underlying name-tree keys.

## Latest consolidated verification — 2026-12-09 (authoritative for current source)

- [x] Current branch commit `d47b939faf35092d6c9faf3a6afa221be5089df2` compiled successfully on Windows x64 through the test-project application reference.
- [x] GitHub Actions run #48260992491 completed successfully.
- [x] Automated suite: **40 passed, 0 failed**.
- [x] PDF-to-Excel regression test passed, including heading style and separate editable cells after same-baseline text segments were recombined into visual rows.
- [x] PDF-to-Word heading/table structure test passed.
- [x] PDF-to-Word embedded-image regression test passed; the image is stored as a separate Word image part.
- [x] AI provider, page-reference parsing, bounded PDF text context, and action-registry tests are included in the 40-test suite.
- [ ] Manual WPF acceptance remains outstanding. CI compilation/tests do not verify actual UI interactions, save/reopen, OCR visual quality, Office application rendering, or live provider connection.
- [ ] OCR document-specific OpenType/TrueType font synthesis and PDF embedding remain design-only; no generated font is produced by the current OCR service.
- [ ] Word/Excel/PowerPoint fidelity must still be checked in their target desktop applications using representative real-world files.
- [ ] No new final Release build has been produced from this commit. The earlier run #10 artifact is historical and is not evidence for the current source revision.
- [ ] Do not mark the product release-ready until the remaining manual/runtime and custom-font gates above are resolved.

Run: https://github.com/adeeldo-ctrl/UniversalPdfStudio/actions/runs/48260992491

- [ ] Crop one page and multiple selected pages; use **Restore Full Page (Reset Crop)** on a selection and confirm all selected pages restore; verify undo restores the previous crop state.


## Office-to-PDF fallback acceptance — pending

- [ ] With Microsoft Excel/Word/PowerPoint installed, confirm native export is attempted first and produces a valid PDF for representative workbooks, documents, and presentations.
- [ ] Simulate or reproduce a native Office automation failure and confirm LibreOffice is attempted next when installed.
- [ ] With neither Office nor LibreOffice available, confirm Excel and Word use their built-in fallbacks and that limitations are communicated; PowerPoint reports the missing conversion engine clearly.
- [ ] Confirm user cancellation during LibreOffice conversion is propagated and does not silently continue to a lower-fidelity fallback.
- [ ] Confirm failures from multiple conversion engines are retained in the final error details and source Office files remain unchanged.

- [ ] Document > Bookmarks: list existing outline entries with page destinations, add a bookmark to the selected page, rename/remove top-level entries, preserve nested entries, and verify Undo plus save/close/reopen in a PDF reader. Confirm unsupported action-based destinations are shown without corrupting the source.

## Annotation interaction additions — 2026-12-12

- [ ] Ctrl+click individual annotations to add/remove them from the current-page selection group; confirm the primary selection remains valid.
- [ ] Drag any selected group member and confirm all selected annotations move together without selection loss.
- [ ] Delete a multi-selection and confirm all selected annotations are removed/covered in one Undo step; Undo restores the complete group.
- [ ] Confirm ordinary click clears an unrelated group and selects one annotation; Escape clears the group.
- [ ] Verify group selection, movement, nudging, and deletion with mixed text, images, shapes, and replacement annotations at multiple zoom levels.
- [ ] Verify submenu fade/scale opening in both themes and keyboard navigation; confirm menu styles do not regress.

- [ ] Rotate a text, image, signature, stamp, and shape annotation using the on-object rotation handle; confirm selection and resize handles remain easy to use.
- [ ] Save, close, and reopen a PDF containing rotated annotations; verify the rotation remains visible and matches the editor preview.
- [ ] Verify rotation is baked into the exported PDF for native text replacements as well as ordinary annotations.
- [ ] Confirm toolbar button hover motion is subtle, smooth, and does not shift surrounding layout in Hybrid, Light, and Dark themes.

- [ ] Ctrl+click a mixed set of annotations and resize from each side/corner of the shared group frame; confirm relative spacing is preserved and no item crosses page bounds.
- [ ] Confirm group resize works at several zoom levels and with text, image, signature, and shape annotations; verify text retains a usable minimum size.
- [ ] After group resize and group drag, confirm the selection frame follows the new union bounds and keyboard nudging still moves the entire group.

- [ ] Move, resize, and rotate a single overlay annotation, then Undo/Redo; confirm each gesture is one coherent history action.
- [ ] Move and resize a multi-selection, then Undo/Redo; confirm the entire group returns together without partial history entries.

- [ ] Verify submenu closing uses a matching soft fade and does not leave a popup, focus trap, or ghost menu surface behind.
- [ ] Verify canvas help tooltip and multi-selection status guidance are readable in all three themes and do not obscure active controls.


## Navigation and dismissal usability — 2026-12-12

- [x] Escape closes open ComboBox dropdowns and context menus; explicitly close open WPF MenuItem submenus as well.
- [x] Escape leaves a dedicated workspace for Home after active drawing gestures, popups, and non-default tools have been dismissed; existing Forms/Edit unsaved-change confirmation remains in control.
- [x] Clear the sidebar search after choosing a workspace so hidden navigation entries do not remain inaccessible.
- [x] Keep the collapsed navigation rail fully visible and usable if the sidebar search is invoked before collapse.
- [ ] Manually verify Escape from Home, View PDF, Organize Pages, Combine Files, Forms (with and without unapplied changes), Settings, and every modal/dialog; verify focus returns to the expected control and no popup remains visible.
- [ ] Verify the sidebar search can be cleared and every navigation destination remains reachable in expanded and collapsed modes.


- [x] Mark Cancel buttons in Compare, Print Preview, Signature, Tool Options, and Watermark dialogs as Escape-cancellable; the Compare dialog now closes when idle and its close path cancels an active comparison.
- [ ] Manually verify Escape closes each of those dialogs, that Cancel never applies pending changes, and that closing an active comparison stops its background work without leaving the owner window disabled.

- [x] Allow Escape to request safe cancellation from the animated OCR scanning window; route keyboard and button cancellation through one idempotent handler.
- [ ] Verify Escape during OCR stops processing safely, restores the main window's enabled state, preserves the original document until OCR is successfully applied, and does not leave the scan animation running.

## Modal dialog escape and cancellation usability

- [ ] Open each modal tool dialog, open a combo-box dropdown, press Escape once, and confirm only the dropdown closes.
- [ ] Press Escape again and confirm the dialog closes without applying its pending changes.
- [ ] Verify Compare, Print Preview, Signature, Tool Options, Watermark, Bookmarks, Page Number, and About dialogs.
- [ ] Confirm dialog-specific Cancel buttons and successful Apply/OK paths still behave normally.
- [ ] Confirm Escape while typing in a text field closes the dialog only when no picker/menu is open; verify no accidental document edits are committed.

- [ ] PDF → Excel: confirm duplicate selected page indices produce unique worksheets and invalid/empty page selections show a clear error before creating an output file.
- [ ] PDF → Excel: verify both editable-cell and visual/image export modes in Microsoft Excel and LibreOffice Calc.

- [ ] Edited-text overlay clipping: replace a word with text wider and taller than its original bounds; verify saved output clips replacement ink to the editable box and never paints over neighbouring objects. Deliberately resize the box and verify the newly exposed area is available; verify Added Text remains unaffected.

- [ ] In native text formatting, move focus from Size to Color and back without ending the inline edit; verify typed text, caret position, and pending formatting survive until focus leaves the entire toolbar, then save/reopen and verify the selected object only changed.


## Editing interaction implementation update — 2026-12-12 (code changed; runtime verification pending)

- [x] Add context-sensitive move/select cursors and plain-language hover guidance for placed objects.
- [x] Ignore sub-3-DIP pointer jitter before beginning a drag, preventing a simple click from nudging an object without an undo snapshot.
- [x] Capture undo history for rotation and dedicated inline text move/resize gestures.
- [x] Reduce fixed minimum dimensions that could force small native text objects to expand during individual/group resize.
- [ ] Manually verify caret placement, no-flash typing, pointer smoothness, zoom consistency, undo/redo, and save/reopen against representative PDFs.


## Seven-point PDF editing usability polish — 2026-12-12

Implementation status (source changes committed; Windows GUI/runtime verification remains pending):
- [x] Make ordinary selection distinct from movement: hand/select and move cursors, clear tooltips, and a dedicated labelled MOVE grip for inline text.
- [x] Make object dragging deliberate: ignore small pointer jitter, use page-coordinate movement, capture the mouse during drags, and avoid undo entries when page-edge clamping prevents any movement.
- [x] Keep the inline editor stable while typing: retain the live TextBox/caret through annotation refreshes and formatting-toolbar focus changes; keep the original text bounds fixed while typing.
- [x] Make text-box movement/resizing explicit: dedicated move and resize grips, cumulative thresholded drag offsets, and continued Edit PDF mode after moving a text box.
- [x] Keep unrelated content stable: preserve independent annotation geometry, clip edited-text overlays to their object bounds, and add a native-text move regression test checking neighboring word coordinates.
- [x] Make transformations undoable: capture one pre-change snapshot for object/group movement, resize, rotation, and keyboard nudging; avoid duplicate native-text snapshots during a live edit session, including mixed native/overlay groups.
- [x] Polish object controls: avoid forced large minimum text dimensions, keep transforms bounded to page edges, use zoom-aware page-point deltas, and suppress no-op clicks/gestures.
- [ ] Run the automated regression suite and Windows GUI acceptance once after implementation is complete; verify caret placement, visual flicker, smooth movement at 50/100/150/200% zoom, group transforms, Undo/Redo, and save/close/reopen. No build or tests have been run for this update.
