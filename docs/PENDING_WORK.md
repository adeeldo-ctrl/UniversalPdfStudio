# PDF EDITOR — Pending Work Register

Last reviewed: 14 December 2026  
Repository: `adeeldo-ctrl/UniversalPdfStudio`  
Working branch: `feature/premium-hybrid-workspaces`

This is the consolidated working list. It groups the unchecked items in the UI scope, premium roadmap, and final verification checklist so implementation can proceed in sensible phases without repeatedly polishing one small area while other workflows remain unfinished.

## Delivery rules

- Do not create or trigger a build, EXE, installer, or publish output during implementation.
- Ask for explicit permission before the final Release x64 build.
- Do not merge into `main` without separate approval.
- Preserve working conversion engines and existing PDF open/view/edit/save, tabs, printing, OCR, annotations, and page operations.
- Use free/local resources where practical. Do not claim a feature is complete without source evidence and appropriate verification.
- One consolidated test/build pass only after implementation is complete and the user authorizes it.

## Performance and stability implementation

Reviewed and updated 13 December 2026:
- [x] Render only the current/visible PDF pages plus a one-page buffer instead of rasterizing every page during document reload.
- [x] Generate thumbnails on demand in a bounded window around the current page.
- [x] Limit concurrent PDF rasterization globally to two operations.
- [x] Cancel queued/offscreen rendering when switching tabs, reloading a document, or closing a tab; reject results for replaced page models/document bytes.
- [x] Release full-resolution page images and distant thumbnails outside the retained viewport windows.
- [x] Bound undo and redo history to 25 snapshots and 64 MiB per stack (one newest snapshot is retained even if it alone exceeds the budget).
- [x] Use a recycling VirtualizingStackPanel in the main PDF viewer. Virtualization is temporarily disabled during the dedicated Edit PDF session so live inline editors and pointer interactions are not unloaded; page rasterization remains lazy in both modes.
- [ ] Profile real RAM/CPU use and run long-document/multi-tab stress tests on Windows. Source changes alone cannot confirm the hang is eliminated.
- [x] Avoid an extra full-PDF copy for each discard baseline by retaining the original immutable byte-array reference; edit operations replace the working byte array rather than mutating it.

Implementation commits: `0d00128`, `129720e`, `feff615`, `b2047cf`, `bd4f3ac`, `c3d5881`, `ca01eaf`, `b7a2072`, `3214503`, `6f52725`, `181b3d5`, `8b4ac91`, `04d2ec5`, `f62c4ec`, `92b381e`, `8bd977c`, `898d355`. No build or runtime verification was performed.

## UI work

### 1. Navigation and application shell
- [x] Group the long quick-tools list into collapsible Edit & Annotate, Organize Pages, Review & Optimize, and Create PDF sections.
- [x] Implement the dedicated left navigation shell with Home/All Tools and PDF workspaces, live tool search, recent/pinned file shortcuts, collapsible groups, compact icon mode, and animated expand/collapse (source-reviewed; Windows runtime acceptance remains pending).
- [ ] Finish sidebar acceptance and polish: verify contextual enabled/disabled states, active-document preservation while switching workspaces, keyboard/focus behavior, responsive resizing, and remove any remaining duplicate entry points.
- [x] Compact icon mode: hide brand text and expandable quick tools, center the mark, retain workspace destinations/tooltips, and keep expanded width aligned with the animation target (source-only; runtime check pending).
- [ ] Ensure collapsing/expanding navigation preserves active document, selected workspace, and tool state.
- [ ] Remove remaining duplicate or confusing entry points while keeping every supported action reachable.
- [ ] Improve frequently used actions so they are not buried in deep menus.
- [ ] Review Home, All Tools, Settings, and every workspace for consistent hierarchy and plain-language labels.

### 2. Home and file entry
- [ ] Complete Home dashboard: Open File, recent documents, pinned/favourite tools, common task shortcuts, and useful first-launch empty state.
- [x] Improve first-launch/filtered empty-state wording so a new user sees a clear Browse files action instead of an inaccurate “No matching documents” message.
- [x] Reduce workspace card minimum height to make the dashboard and tool grids more compact.
- [ ] Show recent-file name, location, last-opened metadata, and missing-file recovery clearly.
- [ ] Improve drag/drop and browse-to-open affordances and supported-file messaging.
- [ ] Make the route between Home and an already-open PDF obvious.

### 3. Workspace consistency
- [ ] Finish dedicated contextual toolbars for View, Edit, Organize, Export & Convert, Create, Combine, OCR, Compare, Review, Forms, Protect, Sign, and Accessibility.
- [ ] Keep contextual options visible only when relevant; put advanced settings behind optional sections.
- [ ] Make primary, secondary, destructive, and disabled actions visually distinct.
- [ ] Standardize spacing, typography, icons, button sizes, borders, radii, shadows, focus, hover, pressed, selected, and disabled states.
- [ ] Complete empty, loading, progress, success, warning, error, and no-results states.
- [ ] Make dialogs consistent, understandable, and safe around unsaved changes.

### 4. Organize Pages
- [ ] Finish clear page-range entry and selection summaries for bulk operations.
- [ ] Ensure rotate, delete, insert, extract, replace, move, duplicate, crop, split, and combine are discoverable without clutter.
- [ ] Make destructive-operation scope and confirmation clear.
- [ ] Add deeper view-model regression coverage for context-menu target selection, multi-page annotation/page-index integrity, and insert-before/after workflows.
- [ ] Complete runtime acceptance for multi-select, right-click menus, drag/drop reorder, undo/redo, and large-document responsiveness.

### 5. Edit PDF and Properties/Inspector
- Text-edit interaction visuals: detected-text and detected-image outlines/fills, selected-object/group frames, resize/rotate handles, inline resize grip, and move-grip border/fill are transparent; drag hit targets and move/resize handlers remain in place. The inline editor retains its opaque white text surface to mask source glyphs while typing. Windows GUI confirmation is still pending.
- [x] Keep text edits as unsaved in-memory preview annotations until explicit Ctrl+S; do not rewrite the in-memory PDF page on Enter or LostFocus (source change committed; Windows runtime/save-close-reopen acceptance pending).
- [x] Mask the original glyphs beneath pending EditedText previews so the source text and replacement are not displayed together before save (source change committed; non-white/complex page backgrounds need real-file validation).
- [ ] Verify that Enter/LostFocus only finishes the inline editor, Ctrl+S writes the pending edits, and closing without saving follows the unsaved-changes prompt.
- [ ] Verify text position/baseline remains stable before save and after save-close-reopen on representative PDFs; no runtime claim until tested.
- [ ] Keep Select, Edit Text, Add Text, Image, Link, and object tools in a predictable contextual toolbar.
- [ ] Show formatting controls only for compatible selections.
- [ ] Make selection bounds, handles, move/resize/rotate actions, and keyboard shortcuts clear.
- [ ] Keep the right Properties/Inspector panel synchronized with object, page, document, and tool selection.
- [ ] Allow panel hide/show/restore without losing selection.
- [ ] Preserve current caret, typing, movement, resize, rotation, and undo/redo behavior.
- [ ] Complete Select-mode review for every placed/copied object type, including keyboard movement and page-coordinate conversion.
- [ ] Verify detected native text/images can be moved or edited as overlays and survive save-close-reopen.

### 6. Compare and Review
- [ ] Improve Compare PDF matching for low-contrast, visually similar, moved, and cropped pages.
- [x] Add a source-buffer immutability regression test for PDF comparison (authored; not executed).
- [x] Implement side-by-side comparison with a shared scroll viewport, shared zoom transform, overlay opacity/blink, sensitivity control, page status, and selectable per-page difference navigation (source implemented; real-file/GUI acceptance pending).
- [ ] Make text, image, and layout differences distinguishable where supported.
- [ ] Verify comparison reports and ensure neither source PDF is modified.
- [x] Add TXT and Excel-friendly CSV comparison report export with quoted cells, UTF-8 BOM, invariant numeric formatting, and spreadsheet-formula-injection protection (real-file export verification still pending).
- [ ] Group highlight, underline, strikeout, note, drawing, stamps, and review markup in a clear Review workspace.
- [ ] Make comments/annotations easy to show, hide, select, and navigate.

### 7. Export, Create, and conversion UI
- [ ] Separate Export from PDF and Create PDF from other files with clear format cards and descriptions.
- [ ] Present source/target format, page range, output path, file name, and format-specific options in a consistent order.
- [ ] Show editable-content versus visual/page-image output expectations accurately.
- [ ] Provide progress, current file/page, safe cancellation where supported, output path, completion summary, and per-file errors.
- [ ] Keep working conversion services intact unless a specific defect is demonstrated.
- [x] Strengthen the PDF→Excel heading regression test to assert black font and no decorative fill (authored; not executed).
- [ ] Validate PDF→Excel monochrome heading correction with representative black-and-white PDFs in Excel/LibreOffice.
- [ ] Validate Excel→PDF, Word→PDF, PowerPoint→PDF, PDF→Word, PDF→Excel, PDF→PowerPoint, JPEG, and PNG outputs, including fidelity limitations, naming, ranges, DPI, and quality.

### 8. Themes, motion, accessibility, and responsiveness
- [ ] Finish hybrid/light/dark theme contrast and semantic color consistency.
- [ ] Add consistent short transitions for navigation, workspaces, panels, dialogs, and tool selection.
- [ ] Ensure animations are interruptible, do not steal focus or break mouse capture, and respect reduced-motion settings.
- [ ] Complete keyboard-only navigation, visible focus, accessible names/tooltips, and consistent shortcuts.
- [ ] Verify minimum window size, resizing, scrollable panels, and 100–200% Windows DPI scaling.
- [ ] Keep labels understandable for non-technical users and explain advanced options plainly.

## Functional feature work

### 9. OCR and scanned-document editing
- [ ] Tune scan detection for mixed native/scanned PDFs, faint scans, and blank pages.
- [x] Add a mixed-document regression test covering native-text, image-only, and blank pages (authored; not executed).
- [ ] Verify permission prompt, scan animation, page progress, cancellation, retry/failure, long PDFs, rotated pages, and mixed languages.
- [ ] Improve line/word geometry, spacing, columns, alignment, font size, weight, slant, and color estimation.
- [ ] Add safer masking for tables, ruled forms, colored backgrounds, and graphics.
- [ ] Implement Urdu/Arabic right-to-left shaping, joining, and ligatures.
- [ ] Explore document-specific font synthesis/embedding where adequate glyph samples exist; otherwise disclose installed-font approximation.
- [ ] Verify edit, save, close, reopen, search, and visual layout retention.

### 10. Forms, Protect, Sign, and flattening
- [ ] Validate standard AcroForm fill/apply/save/close/reopen workflows on real PDFs.
- [ ] Keep unsupported XFA and radio-group behavior explicitly disclosed/read-only where necessary.
- [x] Add regression coverage that protected PDFs reopen with the user password, preserve the input buffer, and reject missing/identical passwords (authored; not executed).
- [ ] Validate password permissions and encrypted-file error handling on real-world PDFs.
- [ ] Clearly distinguish visual signature placement from certificate-backed digital signing.
- [ ] Safely flatten supported annotations and AcroForm widgets while preserving appearance and page geometry; do not rasterize whole pages as a silent substitute.
- [ ] Test encrypted, malformed, unsupported, and read-only documents with clear capability messages.

### 11. Secure redaction and document tools
- [ ] Implement true redaction that removes underlying text, vector, and image content; never substitute a black overlay.
- [ ] Add preview, confirmation, metadata/hidden-content sanitization where supported, and untouched-source preservation.
- [ ] Test redaction by inspecting extracted content, not only its appearance.
- [ ] Add page labels editing.
- [ ] Verify bookmarks/outlines editing, attachment management, embedded image extraction, and flattening.
- [ ] Add actionable accessibility checks for metadata, reading order, tagged-PDF status, and font embedding.

### 12. Batch workflows
- [x] Multi-file rotate, watermark, page numbering, OCR, compression, and password protection are implemented in the batch service and dialog.
- [x] Show per-file success/failure results and isolate a failed file so later files can continue.
- [x] Preserve source files and write outputs to collision-safe names without overwriting existing files.
- [x] Reserve output filenames atomically with `FileMode.CreateNew`; concurrent batch jobs now retry the next suffix when another job reserves the same name.
- [ ] Run concurrent batch, cancellation, disk-full, locked-file, and Windows GUI acceptance tests.

## Verification and release

- [ ] Verify dirty indicators, Save / Don't Save / Cancel prompts, undo restoration, and save-close-reopen persistence in Windows GUI (source now guards app X and menu/tab close routes; runtime acceptance remains pending).
- [ ] Verify document attachments and page-level attachments, including Unicode/duplicate names and malformed/encrypted PDFs.
- [ ] Verify page geometry Fit/Fill transforms; extend to rotated pages and annotations/forms only with safe coordinate transforms.
- [ ] Audit every visible button/menu item for a real action, correct enablement, validation, progress, cancellation, error, confirmation, and undo behavior.
- [ ] Confirm all existing open/view/edit/save, multi-tab, print, OCR, watermark, conversion, and page workflows remain reachable.
- [ ] Review every workspace at normal/compact window sizes, common DPI settings, and all themes.
- [ ] Run the complete relevant automated test suite once after implementation.
- [ ] Perform one consolidated Windows GUI acceptance pass and one final Release x64 build only after explicit user approval.
- [ ] Record actual commands, results, and limitations. No manual GUI or runtime pass is implied by source-only changes.
- [ ] Prepare the completion report and wait for the user's explicit instruction: **"Ab build banao"**.
- [ ] Do not merge into `main` or create an installer/release without separate approval.

## Atomic PDF-to-Office output protection (14 December 2026)

- PDF-to-Word, editable PDF-to-Excel, visual PDF-to-Excel, and PDF-to-PowerPoint now write to a unique temporary file in the destination folder.
- The final path is replaced only after the Office package has been fully written, closed, and confirmed non-empty. Failed conversions clean up their own temporary output and leave an existing destination untouched.
- Added a regression test that injects a mid-conversion progress failure into all four exporters and checks that an existing destination remains byte-for-byte unchanged and no temporary files remain.
- Regression tests are authored but have **not** been executed; Office package validity, replacement behavior on Windows, and locked-destination handling still need runtime verification.

## Native text edit success-state correction (14 December 2026)

- Separates the PDF-byte update from the optional detected-content inspection refresh. If re-inspection fails after the PDF edit has already been baked, the app now keeps the successful edit and reports that only the editable-content map needs retrying.
- This avoids a misleading “text edit not applied” warning after the document bytes have already changed.
- Source-level correction; verify with malformed/unsupported page content and a normal native-text edit in the Windows GUI.

## Edited-page render queue recovery (14 December 2026)

- A native text edit cancels in-flight tab renders because they may have captured the previous PDF byte snapshot. The edit refresh now remembers the last viewport page set and re-queues that full set after the edited page's new raster and inspection are ready.
- This prevents an in-flight render cancellation from leaving other simultaneously visible pages blank until the user scrolls again.
- Source-level change only; validate with a multi-page low-zoom document while editing text and switching tabs during rendering.

## Viewport-safe page focus refinement (14 December 2026)

- Page focus now updates the current page index without starting a render pass from a single page index.
- The scroll/viewport handler remains the source of the complete visible-page range; this avoids trimming other pages that are simultaneously visible at reduced zoom.
- This is a source-level correction. Multi-page viewport behavior at low zoom, tab switching, and high-DPI layouts still require Windows GUI acceptance.

## Current UI change in this continuation

The application navigation's previously long, always-expanded quick-tools list is now grouped into four collapsible sections: Edit & Annotate, Organize Pages, Review & Optimize, and Create PDF. Existing control names, click handlers, and radio-tool tags were retained. Static source inspection found 83 named controls with no duplicate names, 119 unique event-handler references with no missing method names, and balanced opening/closing Expander tags. This is not a XAML compilation or runtime GUI test.

Commit: `26672695807cffd50c47465110f06b1a20d02969`.


## Navigation and close-flow safety refinement (13 December 2026)

- Wired the main-window Closing event so the top-right X pauses closing, commits active inline text edits, and asks Save / Don't Save / Cancel for each modified open PDF. Cancel or a failed/cancelled Save As leaves the application open; successful saves are performed against the corresponding tab.
- The File > Close Current Tab route now commits active inline text and waits for the pending canvas update before invoking the existing tab Save / Don't Save / Cancel flow.
- Source-level checks confirm the XAML event hookup, close re-entrancy guard, per-document prompt, save-failure abort, and both tab-close routes. Windows runtime behavior and multi-document manual acceptance remain pending.

Commits: `65e051b6347a77b682c56ceee2c4dd2f859bc245` (XAML), `91d6c7ab7ee864b40f84e1f93104f99fc73a90bf` (code).

## Sidebar compact-mode refinement (13 December 2026)

- The compact navigation rail now hides the brand text and the entire expandable quick-tools stack, centers the brand mark, and keeps the primary workspace destinations visible with their icon tooltips. This prevents quick-tool labels and Expander contents from overflowing the narrow rail.
- Expanded navigation now starts at the same 236 px width used by the expand animation, avoiding the previous first-toggle width jump.
- Quick tools remain available in expanded mode and through All Tools/workspace entry points. The active document and selected workspace are not reset by this visual collapse/expand operation.
- Source-only change; XAML compilation, runtime, keyboard, DPI, and Windows GUI acceptance remain pending.


### Compact sidebar source review

- Static check after the compact-mode update: 87 named XAML controls, no duplicate `x:Name` values, 120 unique event-handler references, no handler names missing from `MainWindow.xaml.cs`, and balanced XAML element tags.
- These checks validate source structure and handler naming only. They do not prove WPF/XAML compilation or interactive behavior. The final Windows GUI pass remains intentionally deferred until the consolidated implementation is complete and the user authorizes the final build.
- Relevant source commits: `a8728bbfec42e69e5cd5a8261678ef3930fc97e1` (XAML), `fca9fd5b430b03e0e0f8c60e1d73dfd59ec63c04` (compact behavior), `c1518dd84efc284f9adf9b5b8c72bc8456fc3bbf` (category caption handling).

 
### Home dashboard refinement (13 December 2026)

- Home now distinguishes a genuinely new/empty workspace from a file-type filter that currently has no matches. Both states provide a clear Browse files action and explain the next step.
- Workspace cards use a more compact minimum height (196 px instead of 224 px) while retaining content-driven sizing.
- Source-only change; actual layout, keyboard focus, and high-DPI behavior remain unverified until the approved Windows GUI pass.


### Compare & Review export refinement (13 December 2026)

- Comparison reports can now be saved as either a readable TXT report or a CSV spreadsheet that opens in Excel for sorting/filtering.
- CSV cells are quoted and embedded quotation marks are escaped; line breaks are normalized within cells, and visual-difference percentages use invariant decimal formatting.
- Report writing is wrapped in error handling and uses UTF-8 with BOM for better compatibility with spreadsheet applications.
- This improves report export only; comparison matching accuracy, synchronized viewport behavior, and real-PDF correctness still require dedicated regression/GUI verification.


### CSV report safety refinement

- Comparison CSV export treats extracted PDF text as untrusted data. Cells beginning with spreadsheet formula trigger characters are prefixed with an apostrophe before CSV quoting to reduce formula-injection risk when opened in spreadsheet software.
- The export remains source-preserving; the comparison dialog writes only the chosen report file.


### Compare workspace source review

- Side-by-side images share one horizontal/vertical ScrollViewer, so panning the view keeps both pages in the same viewport position. All preview modes receive the same zoom transform.
- Overlay opacity and 650 ms blink modes, sensitivity threshold, per-page status list, and selectable difference navigation are already wired in the comparison dialog.
- TXT/CSV report export is now available, with spreadsheet formula-injection protection for CSV cells.
- These are source-level findings only. Actual alignment quality and viewport feel still require Windows GUI testing with representative PDFs, including rotated, cropped, low-contrast, and scanned pages.


### Batch processing foundation (13 December 2026)

- Added a reusable batch-processing service for rotate, page numbering, and compression using the existing PDF operation engines.
- Batch processing deduplicates repeated input paths, preserves source files, writes into a separate chosen output directory, creates outputs exclusively without overwriting existing files, and adds numeric suffixes to avoid filename collisions.
- Per-file failures are recorded without stopping later files; cancellation is checked between files and before writing each result; progress reports completed count and current filename.
- Added regression tests for source preservation, all-page rotation, duplicate input handling, progress reporting, and continuing after a missing-file failure.
- This is the processing layer only. Batch workspace UI, file queue, operation settings, progress/cancel controls, and Windows acceptance remain pending.


- Batch processing now also supports applying a supplied enabled text/image watermark through the existing tagged-watermark engine, preserving editability/removal metadata rather than flattening it into the source page.


### Batch PDF workspace continuation (13 December 2026)

- Added a Batch PDF Processing dialog and exposed it from All Tools.
- Supports multi-file rotation, page numbering, compression, and text watermarking. Users can add multiple PDFs, remove selected files, clear the queue, choose an output folder, and monitor progress.
- Processing runs off the UI thread. Cancellation stops between files; completed outputs remain, while original PDFs are never modified.
- The service creates new output files without overwriting existing files and reports individual file failures. The dialog provides an output-folder picker, live progress, a per-file result list with successful output paths and failures, and a success/failure summary.
- Source-only implementation. No build, automated tests, or Windows GUI run has been performed; OCR/protection batch actions and a detailed successful-output list remain pending.


## Sidebar search correctness continuation (13 December 2026)

- Search now expands tool groups temporarily so matching actions inside collapsed groups are discoverable.
- Search-empty feedback now checks both workspace/tool radio buttons and ordinary tool buttons, avoiding a false “no matches” state when a button-only result exists.
- Clearing search restores each tool group's previous expanded/collapsed state rather than forcing a new default.
- Collapsing the application navigation during an active search restores all navigation entries and tool-group state; expanding the rail reapplies any retained query consistently.
- Source-level checks only. No WPF build, automated test run, or Windows GUI acceptance was performed.

Commits: `c69c015038bc901e255df2055d554d183e559508` (search matching and group state), `724ba6442f04adb321afab1e4feb95cbfc16a5d1` (compact-rail restoration).


## Home recent-file recovery refinement (13 December 2026)

- Home's recent and pinned lists now retain saved file paths even when the file is no longer present at its previous location.
- This allows the existing Home metadata/recovery UI to explain that a file was moved or deleted and lets the user remove the stale entry, rather than silently dropping it on application startup.
- Newly recorded/opened files are still required to exist; this change only preserves previously saved entries for recovery.
- Source-only change; persistence and Windows GUI behavior remain pending final acceptance.

Commit: `78f13e1dba04d223cfb6abe2767ec33d07571576`.


## Unapplied form-change lifecycle protection (13 December 2026)

- Added one shared Save / Discard / Cancel decision for modified interactive form fields.
- Switching document tabs while Forms is open now resolves unapplied form changes before changing the active document, preventing the active-tab change from reloading and silently replacing the form editor's values.
- Closing the active tab through its tab button or File menu now resolves pending form changes first.
- Closing the application also resolves pending form changes before asking about dirty PDF documents. If the user applies form values, the updated PDF is then included in the ordinary document Save / Don't Save / Cancel flow.
- Failed validation or a cancelled form action keeps the current workspace/document open.
- Source-level checks only; WPF compilation and Windows GUI acceptance remain pending.

Commits: `df45727835203547eaf0ce368d36f0bbf8bc1e69` (shared resolver, tab switching, tab close and app close), `dbf12625bd45bb287818a5fd852fea6f4df7b620` (active-tab File menu close).


### Batch dialog cancellation and close safety

- Closing the batch-processing window with the title-bar X or Close button while work is running now requests cancellation instead of silently dismissing the dialog and leaving an unobserved background operation.
- The dialog remains open until the batch worker returns; already completed output files are retained and the source PDFs remain untouched. Cancellation is still observed between files, not in the middle of a single PDF rewrite.
- Source inspection only; no build, automated test, or Windows GUI runtime verification was run.

Commit: `e2e23fe63c275cbe8914d25b0f3d63ef523d7209`.


### Shared Forms navigation guard

- Workspace navigation now uses the same `ResolvePendingFormChangesAsync` decision path as app close and tab switching. This keeps Yes=apply, No=discard, and Cancel=stay behavior consistent and retains the apply-validation check in one place.
- Source inspection only; no build or Windows GUI runtime verification was run.

Commit: `bea59012a26e822f063c04bb6eddb5585ca11aee`.


### Batch PDF password protection

- Added a Password protect PDFs operation to the existing batch processor, using the existing `PdfSecurityService` rather than a second encryption implementation.
- The dialog requires separate open and owner passwords, rejects blank or identical values, uses password-entry controls, and clears both controls when processing ends. Passwords are not written to settings or output metadata by this UI.
- Each protected PDF is written to a new collision-safe output path; source PDFs remain unchanged. The batch service isolates per-file failures and supports the existing between-file cancellation behavior.
- Added a regression test that checks batch output opens with the user password and that the source bytes remain unchanged. Test is authored but has not been executed.
- Batch OCR remains pending; this change does not imply OCR batching or verification of PDF encryption compatibility across third-party readers.

Commits: `c93a17569b73f56850245f50f70194e4d86fd44c`, `4cdb3e5380db5c39abed483fea2a55dc7c38f665`, `61e211e24a1559571e075ddf7b073b8384261a33`.

### Edit PDF native-window close safeguard

- The main-window title-bar close route now calls the same Edit PDF exit workflow used by Escape and the explicit Exit button before processing the generic dirty-document prompts. This ensures the edit-session Save / Discard / Continue Editing decision cannot be bypassed by closing the application window.
- If the user chooses Continue Editing, the native close is cancelled and the Edit PDF session remains open. Save/discard decisions complete before the ordinary multi-document close flow proceeds.
- Source inspection only; no build or Windows GUI runtime verification was run.

Commit: `82371e163b08511ce2d4982271363a65dcfb007b`.

### Batch OCR continuation

- Added an asynchronous batch OCR operation to the existing batch processor. Each input PDF is checked for scanned/image-only pages; detected pages are passed through the existing Windows OCR engine. The user can choose a searchable text layer that retains original page imagery, or optional visible-text reconstruction that masks recognized word areas and places new PDF text.
- Added a language selector populated from installed Windows OCR recognizers, with the Windows preferred-language profile as the automatic option.
- The batch status now reports OCR stage, current document page, detected-page progress, and recognized-word count. Per-file failures remain isolated; cancellation is checked during detection/OCR and before output writing; source files remain unchanged.
- Important limitations: visible-text reconstruction is optional and approximate; font matching, baseline placement, RTL/complex-script shaping, columns, tables, and scan artifacts may not reproduce the source exactly. It is not a promise of same-font recovery. OCR quality depends on installed Windows language packs and scan quality. Review output before relying on it.
- Added regression tests for the empty-input failure path/source preservation, async-only API contract, and editable-reconstruction option binding. The OCR path has not been compiled, executed, or validated against real scanned/mixed-language PDFs; the tests are authored but have not been run.

### Recent-file history correctness refinement

- External file paths are now added to Recent only after the corresponding PDF is successfully opened or converted. A cancelled Office-fallback confirmation or a failed conversion no longer leaves an entry that looks like a successfully opened document.
- Successfully opened existing PDF tabs still refresh their recent-file entry; converted image inputs and Office source files are recorded after the output PDF has been created and opened.
- Source-only review; automated tests, compilation, and Windows GUI acceptance remain pending.

Commit: `3c28f023e89115ac0ef0887070e1687dfc02cf63`.

### OCR right-to-left safety refinement

- Visible OCR reconstruction is now disabled per page when recognized text contains Arabic, Urdu, Hebrew, or related RTL-script code points. Those pages retain their original scan appearance and receive the existing searchable text layer instead of having glyphs replaced with potentially unshaped or visually reversed text.
- Added a regression test for Urdu, Arabic, Hebrew, Latin-only, empty, and null input detection.
- This is a protective fallback, not completed RTL visible editing. Proper bidirectional layout, contextual shaping, ligatures, and page-level acceptance remain pending until a shaping engine is integrated and tested.
- No test execution, compilation, or Windows GUI verification was performed.

Commit: `bca8a2e197fbb2a48f2afc53ce8e57d2f1316ce0`.
- The OCR dialog now explains the right-to-left fallback before users choose visible reconstruction, and the Edit PDF automatic-OCR completion status reports when RTL text was kept searchable-only.
- Follow-up UI commits: `04771e2ca020b6309c4c4e021ade0ee2639abd71` and `6d08b1b9bee6bd659dc3cca96b01886c052b3b75`.


## Batch output collision hardening (14 December 2026)

- Replaced the non-atomic `File.Exists` then `FileMode.CreateNew` naming sequence with an atomic reservation loop for both synchronous operations and asynchronous OCR.
- If another process or batch job reserves the same output name first, the current job retries the next numeric suffix rather than incorrectly reporting a failed file.
- The output stream is created before writing; write/cancellation failures remove only the partial output created by that operation. Existing files are never opened for overwrite.
- Added a regression test that runs two same-source batch jobs concurrently and checks both succeed with distinct output paths while the source remains unchanged.
- Source changes are committed, but the test has **not** been run; no compile, Windows GUI test, or build was performed.

Commits: `d3a1bc9` (atomic output writing), `08be1a3` (write-failure cleanup), `e0c6bcb` (concurrency regression test).


## Cross-workflow regression coverage (14 December 2026)

Additional tests authored across independent workflows rather than concentrating only on one feature:

- OCR detection: mixed document with native selectable text, an image-only scanned page, and a blank page; expects only the scanned page to be selected for OCR.
- Compare: verifies the original and revised input byte buffers remain unchanged after comparison.
- Protect: verifies the source byte buffer remains unchanged, the protected output opens with the user password, and missing or identical passwords are rejected.
- PDF→Excel: verifies the heading style uses black text and a no-fill background, preventing the earlier unwanted colored heading treatment.
- These are source-level regression tests only. None were executed; PDFium/Windows OCR/Office GUI behavior and representative customer files remain unverified.


## Cross-workflow continuation review (14 December 2026)

- Organize Pages source review confirms that the thumbnail grid accepts multi-page drag selections, calculates insertion before/after the hovered card, auto-scrolls near the viewport edge, rejects invalid/self-target drops before animation, and animates the committed reflow. Dropping PDF files into the grid inserts them at the computed position. This is implementation evidence only; mouse/keyboard behavior, large-document performance, and undo/redo still need Windows GUI acceptance.
- Forms validation coverage now also includes required checkboxes and confirms disabled legacy fields do not block submission. The regression test is authored but has not been executed.
- Existing form limitations remain intentional: password fields, radio groups, and multi-select list boxes are shown read-only rather than pretending to support them. XFA is not claimed as supported.
- Compare remains source-preserving with text/visual matching and a bounded ordinal fallback for very large page-pair matrices. Accuracy for difficult scans, moved/cropped pages, and low-contrast changes still needs representative-document review.
- Secure redaction remains deliberately unimplemented until underlying text, vector, image, annotation, metadata, and hidden-content removal can be demonstrated. A visual black overlay is not an acceptable substitute.
- No build, compile, automated test, Windows GUI test, Office application test, EXE, installer, or release was run/created in this continuation.

## Native PDF text edit: page-local refresh (14 December 2026)

- Fixed the native-text edit completion path that previously called `ReloadTabPagesAsync`, clearing and recreating every page view-model after each committed text edit.
- Native text edits now preserve all existing page view-models and their current page images, invalidate only the edited page's render, and replace that page bitmap only after the new render completes. Other pages remain visually intact.
- Only the edited page's detected text/image inspection and thumbnail are refreshed. The update deliberately avoids invoking the viewport-trimming render routine with a single page index, which could otherwise evict another page that is simultaneously visible at the current zoom.
- Render results remain guarded by the source-byte snapshot and page-model identity checks; cancellation does not force a full-document reload.
- Source inspection only. This change has not been compiled or run; confirm on Windows that the edited page updates without a whole-document flash, that scroll position is stable, and that neighbouring pages and edits remain intact.



## Sidebar tool-group presentation (14 December 2026)

- Replaced the basic expander presentation for sidebar tool groups with bordered rounded sections, distinct content surfaces, hover/focus feedback, and a chevron that changes direction when expanded.
- Tool actions and existing command wiring are unchanged; this is a presentation-only refinement.
- XAML source was updated, but the WPF window has not yet been built or visually checked on Windows.

## Safe repeated image extraction (14 December 2026)

- PDF image extraction now reserves a unique destination name with numeric suffixes instead of overwriting a file from an earlier extraction.
- Each extracted image is written through the shared atomic file writer; the destination is replaced only after the complete image bytes have been flushed and verified.
- Failed writes remove only the empty reservation owned by that extraction attempt. If a later image fails, outputs created earlier in the same extraction run are also cleaned up; pre-existing files are untouched.
- Added a regression test that extracts the same embedded image twice into one folder and checks that both output files remain present with distinct names.
- Source and test changes are committed; automated tests and Windows execution remain unverified.

## PDF edit overlay and page-refresh refinement (14 December 2026)

- Replaced the large opaque blue MOVE badge with a compact 16×16 transparent move grip. The drag affordance and tooltip remain, but the document text is no longer hidden by a wide filled label.
- Native PDF inline text editor keeps its opaque backing so the original glyphs beneath it are not drawn twice; its outline is lighter, while the separate move grip is transparent and compact. Existing text-entry padding is retained to avoid changing glyph alignment without a real sample PDF.
- Edit refresh no longer clears the edited page's thumbnail before its replacement is ready. The page bitmap was already assigned only after the new render completed; keeping both old images visible avoids an unnecessary blank interval.
- Widened the primary workspace navigation from 236px to 260px and added a clear divider so the workspace/tool navigation reads as a dedicated side panel. Updated both animated and reduced-motion expand paths to use the same 260px width; previously the collapse toggle would silently restore the old 236px width.
- Existing organizer code uses a WrapPanel, horizontal drag-threshold detection, a pointer-following drag adorner, left/right drop indicators, and reflow animation. Fixed an adjacent-page edge case: if the pointer's retained grab offset lands on the no-op half of the next/previous card, the drop handler now tries the opposite insertion edge so dragging a page onto its immediate neighbor can actually reorder it. Windows GUI verification is still required.
- The reported post-edit text baseline/left-shift issue is not claimed fixed. The inline editor currently commits the TextBox text through `AnnotationChanged` and rebuilds the annotation layer; the source alone cannot establish whether the shift is caused by the source PDF text matrix, font substitution metrics, page rotation/coordinate mapping, or the PDFSharp fallback baseline. A reproducible source PDF and before/after output are required to isolate the geometry. Do not change original geometry or suppress validation speculatively.
- Source review of `PushNativeTextEditUndoSnapshot`, `Undo`, `Redo`, `RestoreSnapshotAsync`, `CloseTab`, and `SaveActiveDocument` confirms that native text edit hosts are excluded from the pre-edit undo snapshot, pending annotations are carried in undo/redo snapshots, closing a dirty tab offers Save/Discard/Cancel, and Ctrl+S bakes pending annotations before replacing the destination. This is code-path review only; add automated view-model tests and verify the full keyboard/save/reopen sequence on Windows.
- Automatic font fallback is not present in the current `PdfiumTextEditingService.ApplyEdits` implementation on this branch: it still throws when `ReadObjectText` does not exactly match the requested replacement. The separate `BakeAnnotations` path supports cover-and-redraw for multi-word or moved/resized native edits, but it is not a general unsupported-glyph fallback. Do not describe automatic fallback as implemented until code and save/reopen tests prove it.
- Source changes only; no build, automated test, or Windows GUI validation has been run.

## Atomic protected-PDF saving (14 December 2026)

- Added a reusable same-directory atomic file writer that writes and flushes a temporary file, verifies its byte length, and replaces the destination only after the write is complete.
- Protect PDF now uses the atomic writer instead of writing directly to the selected destination, preserving an existing file if the save is cancelled or fails before replacement. The Add Page Numbers output path now uses the same writer.
- Added regression tests for cancelled writes preserving existing bytes and successful complete replacement.
- Source changes only; tests and Windows locked-file behavior have not been run or verified.

## Atomic PDF-to-image output protection (14 December 2026)

- PDF page image export (PNG, JPEG, WebP, and BMP) now renders to a unique temporary file in the destination directory.
- The destination is replaced only after rendering completes and a non-empty output is confirmed. A rendering failure leaves any existing destination untouched.
- Temporary output is cleaned up without masking the original rendering/replacement exception.
- Added a regression test that injects an invalid page index and checks that the existing destination bytes remain unchanged and no temporary file remains.
- Added success-path coverage for all four supported image formats (PNG, JPEG, BMP, and WebP), asserting each produces a non-empty file.
- PDF-to-image page selection now removes duplicate page indices so one requested page cannot overwrite its own output repeatedly; tests cover duplicate and entirely invalid page selections.
- Multi-page image export now reserves collision-safe filenames (`(2)`, `(3)`, etc.) instead of silently overwriting existing user files; failed renders remove only their own empty reservation. A regression test checks that an existing file remains unchanged.
- A later-page/render/progress failure now removes image files created earlier in that same batch, while leaving pre-existing files untouched. A mid-batch injected-failure regression test covers this cleanup.
- PDF-to-Word now also deduplicates repeated page indices, matching the other Office export paths; a regression test asserts a repeated page selection produces one document section.
- Source changes only; the regression test has not been run. Windows file-lock/replacement behavior and real image output integrity remain part of the authorized verification pass.
