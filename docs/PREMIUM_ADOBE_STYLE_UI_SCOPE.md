# Premium Adobe-Style PDF Editor UI — Implementation Scope

**Target branch:** `feature/premium-hybrid-workspaces`  
**Status:** Implementation integrated on the feature branch; final runtime acceptance is pending the user's approval to build/test.  
**Reference direction:** Adobe Acrobat Pro-style information architecture and workflow clarity, without copying Adobe branding or assets.

## Product goals

- Make PDF EDITOR feel like a polished professional desktop application.
- Keep common tasks discoverable in one or two clear actions.
- Organize tools by user intent instead of exposing long, confusing menus.
- Preserve existing PDF editing, document handling, and working export/conversion behavior.
- Use free/open-source resources where practical; avoid paid dependencies and unnecessary bloat.
- Keep the interface responsive on the supported Windows display sizes and DPI settings.

## Global tool-exit and view-restoration rule

Every document tool must have a predictable exit path. Pressing **Escape** cancels an in-progress drawing gesture and exits the active tool in the same action (unless an open popup is being dismissed or an Edit PDF unsaved-changes decision is still pending). The app then clears stale tool-radio states, restores the default **Select** tool, releases temporary space-pan/mouse capture and override-cursor state owned by the window, and returns to the normal document view. If no document is open, it returns to Home. Tool exit must not discard committed edits or bypass the existing unsaved-edit confirmation. Dialogs and modal workspaces must also expose a clear Cancel/Close route.

## Work packages

### 1. Global application shell and navigation
- [ ] Introduce a consistent Home/Tools workspace shell with a compact left navigation rail and expandable tool panel.
- [ ] Group tools into clear categories: Home, All Tools, Edit, Export & Convert, Organize Pages, Create, Comment & Review, Scan & OCR, Protect & Sign, Forms, Compare, and Accessibility.
- [x] Add a searchable tool finder with live filtering, category labels, Enter-to-open first matching workspace, Escape-to-clear, and a clear no-results state.
- [ ] Keep File, Edit, View, Window, and Help commands predictable; move frequently used actions out of deep menus.
- [x] Provide clear active-workspace indication, selected tool state, tooltips, and shortcut hints.
- [ ] Support collapsing/expanding the navigation without losing the current document or workspace state.

### 2. Home and document start experience
- [ ] Create a useful Home screen with Open File, recent documents, pinned/favourite tools, and common task shortcuts.
- [ ] Show recent-file name, location, last-opened date, and missing-file state without exposing unnecessary clutter.
- [ ] Add clear drag-and-drop and browse-to-open affordances.
- [ ] Provide a clean empty-document state and a clear route back to the open PDF.
- [x] Keep recent-file actions safe: open, reveal in folder, remove from recent list; never delete the source file from a recent-list action.

### 3. Export & Convert workspace — high priority
- [ ] Give Export & Convert its own prominent navigation entry and dedicated workspace.
- [ ] Split actions into intuitive directions: Export from PDF and Create PDF from other files.
- [ ] Present format tiles for Word, Excel, PowerPoint, JPEG, PNG, and other currently supported formats, with short plain-language descriptions.
- [ ] Show source format, target format, page/range selection, output location, file naming, and relevant format options in a consistent order.
- [ ] Use contextual options: only show settings relevant to the chosen format; place advanced options behind an optional Advanced section.
- [ ] Make fidelity expectations explicit (editable content vs page-image/visual output); do not promise exact layout preservation where the format or source cannot support it.
- [ ] Show a clear progress state, current file/page, cancellation where safe, completion summary, output path, and per-file errors for batch operations.
- [ ] Keep the current working export/conversion service paths and defaults intact unless a specific defect is demonstrated.
- [ ] Add regression coverage for each existing export direction before changing its UI wiring.

### 4. Organize Pages workspace
- [ ] Provide a visual page-thumbnail grid/filmstrip with multi-select and clear selected-page count.
- [ ] Make rotate, delete, insert, extract, replace, move, duplicate, crop, split, and combine easy to discover.
- [ ] Support drag-to-reorder with visible insertion feedback and undoable operations.
- [ ] Provide clear page-range entry and selection summaries for bulk operations.
- [ ] Confirm destructive operations and make their scope explicit before applying.
- [ ] Preserve page order, page boxes, bookmarks, and document integrity wherever supported.

### Organize Pages — dedicated Adobe-style interaction redesign
- [x] Remove the large, crowded Organize Pages command-button strip from the workspace header.
- [x] Remove the per-thumbnail **Before** and **After** buttons; page cards are now clean and focused on the preview and page number.
- [x] Make the thumbnail itself the main interaction surface, with a right-click context menu for page-specific actions.
- [x] Add right-click actions for blank-page insertion before/after, importing another PDF before/after, duplicate, replace, rotate, crop/reset crop, resize, extract, delete, select all, and clear selection.
- [x] Add a blank-canvas context menu for inserting a blank page or PDF at the end.
- [x] Make right-clicking an unselected page select it before opening its menu; right-clicking a page already in a multi-selection preserves the group selection. Ctrl/Shift click selection is preserved for multi-page selection.
- [x] Add a shared insert-at-index operation for blank pages so context-menu insertion works at the chosen position and retains undo/annotation page-index handling.
- [x] Keep drag-to-reorder and multi-select as the primary page arrangement workflow; accept dropped PDF files in the organizer.
- [x] Add a visible leading/trailing insertion marker on the hovered thumbnail; pointer half determines before/after insertion, including after the final page.
- [x] Add a lifted source-card state and a semi-transparent page preview adorner that follows the pointer during drag.
- [x] Animate the page cards into their new grid positions after a successful reorder; restore the dragged source card with a short settle animation after a drop or cancellation. Escape cancels the drag and clears the insertion marker.
- [x] Add edge-triggered auto-scroll while dragging through the organizer thumbnail list, including when the pointer is over empty grid space; clear stale insertion markers when leaving a page card; validate the final insertion target before running reflow animation; respect Reduce motion for decorative lift/settle effects.
- [x] Add contextual keyboard shortcuts: Ctrl+A select all, Delete remove, Ctrl+D duplicate one page, Ctrl+Shift+N blank page, Ctrl+Shift+I insert PDF, Ctrl+Shift+E extract, and Ctrl+Shift+Left/Right rotate.\n- [x] Add clear live selection feedback, empty-selection recovery text, and accessible page-card names/help text for assistive technology.
- [x] Add service-level regression coverage for multi-page reorder order, blank-page insertion at a requested index, source-byte immutability, and invalid reorder maps.\n- [ ] Add deeper view-model regression coverage for context-menu target selection, multi-page annotation/page-index integrity, and end-to-end insert-before/after workflows.
- [ ] Complete runtime acceptance for selection, right-click menus, drag/drop, undo/redo, and large-document responsiveness after the user authorizes a build.

### 5. Edit PDF workspace
- [ ] Keep Select, Edit Text, Add Text, Image, Link, and object tools grouped in a predictable contextual toolbar.
- [ ] Show contextual formatting controls only when a compatible object is selected.
- [ ] Make selection boundaries, handles, move/resize/rotate actions, and keyboard shortcuts visually clear.
- [ ] Keep the properties panel synchronized with the current selection and avoid changing unrelated objects.
- [ ] Keep existing caret, typing, movement, resize, rotation, and undo/redo work intact.
- [ ] Make OCR-on-scan prompts and scanning progress clear, cancellable, and non-blocking where practical.

### 6. Comment, review, compare, and collaboration tools
- [ ] Group highlight, underline, strikeout, note, drawing, stamps, and review markup in one workspace.
- [ ] Make Compare PDFs discoverable, with a clear two-file selection flow and readable difference summary.
- [ ] Provide page navigation between differences and distinguish text, image, and layout changes where the comparison engine supports them.
- [ ] Make comments/annotations easy to show, hide, select, and navigate.

### 7. Create, forms, protect, sign, and document tools
- [ ] Group create-from-blank, images-to-PDF, combine, and supported file-to-PDF actions.
- [ ] Give form field editing/filling a dedicated and clearly labelled area.
- [ ] Group password protection, permissions, signature placement, and certificate-backed signing separately; accurately distinguish visual signatures from digital certificate signing.
- [ ] Place metadata, bookmarks, attachments, page numbering, watermark, flattening, and document properties under clear document tools.
- [ ] Show unsupported PDF features with an explanation rather than silently implying full support.

### 8. Contextual right properties panel
- [ ] Use one consistent right panel for selected object properties, page properties, document information, and tool options.
- [ ] Change panel contents according to the active selection/workspace; avoid unrelated always-visible controls.
- [ ] Provide sensible grouping, labels, units, defaults, validation, and reset actions.
- [ ] Let users hide/show the panel and restore it without losing their current selection.

### 9. Visual design system
- [ ] Standardize spacing, typography, icon sizes, button heights, corner radii, borders, shadows, and focus states.
- [ ] Establish clear hierarchy between primary, secondary, tertiary, destructive, and disabled actions.
- [ ] Use consistent iconography and concise labels; avoid ambiguous icon-only controls unless tooltips and accessible names are present.
- [ ] Polish light and dark/hybrid themes with consistent contrast and semantic colors.
- [ ] Ensure empty, loading, disabled, error, warning, success, and no-results states look intentional.
- [ ] Keep branding restrained and professional; do not imitate Adobe logos, names, or proprietary artwork.

### 10. Motion and micro-interactions
- [ ] Add subtle, consistent transitions for workspace changes, navigation expansion, panels, dialogs, tool selection, and page-thumbnail interactions.
- [ ] Use short easing-based animations; avoid long delays, excessive bounce, flashing, or motion that slows down work.
- [ ] Add clear hover, pressed, selected, focus, drag-over, drop-target, and disabled feedback.
- [ ] Animate progress only when work is genuinely running; show determinate progress when available and an honest indeterminate state otherwise.
- [ ] Keep animations interruptible and avoid starting duplicate storyboards during rapid navigation.
- [ ] Respect Windows reduced-motion/accessibility preferences where available and provide a way to reduce decorative motion.
- [ ] Ensure animation does not steal keyboard focus, break mouse capture, or cause layout jumps/flicker.

### 11. Usability, accessibility, and responsive layout
- [ ] Make all important workflows keyboard accessible with visible focus and consistent shortcuts.
- [x] Add a centralized Escape path for active document tools: cancel a live gesture, restore Select mode, clear stale tool toggles, release temporary pan/capture/cursor state, and return to the normal PDF view (source integration committed; runtime test pending).
- [ ] Add accessible names/tooltips to icon controls and maintain readable contrast.
- [ ] Handle minimum window size, resizing, high-DPI scaling, and 100–200% display scaling without clipped controls.
- [ ] Use scrollable tool panels and adaptive compact layouts instead of hiding actions off-screen.
- [ ] Keep labels understandable for non-technical users and explain advanced settings in plain language.

### 12. Reliability, performance, and regression protection
- [ ] Audit every visible action for a real command, correct enablement, validation, progress, cancellation, error handling, and undo behavior.
- [ ] Avoid UI-thread blocking for long-running OCR, comparison, conversion, and batch operations.
- [ ] Preserve source files; write outputs safely and avoid accidental overwrite.
- [ ] Add UI/view-model tests for navigation state, tool search, workspace switching, panel visibility, and export option selection where testable.
- [ ] Add export regression tests for existing supported formats and directions; do not refactor working conversion engines as part of a visual-only pass.
- [ ] Verify no workspace switch loses unsaved document edits or the active tab.

### 13. Consolidated acceptance and delivery
- [ ] Review every workspace at normal and compact window sizes and common Windows DPI settings.
- [ ] Verify light and dark/hybrid themes, keyboard-only navigation, focus order, and reduced-motion behavior.
- [ ] Verify export/convert workflows against representative PDFs and Office/image files, including output naming, page ranges, progress, errors, and fidelity messaging.
- [ ] Verify Organize, Edit, Compare, OCR, forms, Protect & Sign, and Home navigation without regressions.
- [ ] Run the relevant automated tests and one consolidated Release x64 build only after implementation is complete and the user explicitly authorizes the build.
- [ ] Record actual test/build results and known limitations; do not claim visual or runtime verification without performing it.
- [ ] Do not merge into `main` or create a release installer without separate user approval.

## Follow-up source review — December 2026

A further pass found that the earlier Organize Pages cleanup was incomplete in the document's left **Thumbnails** sidebar: its legacy page template still showed separate **Add PDF before** and **Add PDF after** buttons on every page. These controls have now been removed from that legacy thumbnail template as well. The sidebar thumbnails now show only the page preview and page number, with right-click/context-menu and drag interactions retained. Page insertion remains available through the dedicated Organize Pages context menus and blank-canvas insertion actions.

The OCR implementation was inspected beyond the UI entry point. It uses Windows OCR, image enhancement/retry passes, low-confidence word review, and can rebuild recognized words as visible editable PDF text. For visible reconstruction it estimates line size and bold/italic style, then compares representative word-width/height metrics against installed Windows font families to select a closest installed match per visual style band. The automatic Edit PDF path supplies Arial as the preferred fallback, not as a forced font for every line. When no close installed match is found, the app reports that a fallback was used. This is a meaningful font-matching implementation, but it cannot recover the exact original typeface from every raster scan or synthesize an exact font from glyph shapes. Exact same-font reconstruction remains an improvement target; matching confidence and the limits of metric-based selection should remain clear to users.

The PDF-to-Office export UI path has now been improved without changing the conversion service: PDF→Word, PDF→PowerPoint, and both PDF→Excel modes snapshot the active PDF on the UI thread, then run the existing PdfPig/PDFium-Skia/Open XML conversion methods on a worker task. Their progress callbacks are marshalled back through the UI synchronization context, so the main window can continue processing progress/status updates while export is running. This removes the previous synchronous dispatcher block from these three export paths. The conversion engine implementations themselves were not changed.

Cancellation is still not implemented inside these three synchronous conversion service methods, so the UI cannot safely stop an export midway yet. Output cleanup after an interrupted operation and cancellation-aware service loops remain follow-up work. The PDF-to-Office and Office-to-PDF command handlers were also inspected. Office input handlers open files into the document workflow, and some output conversions run through existing synchronous dispatcher paths. A fully cancellable, determinate-progress export workflow is not yet established by source review. The conversion engine was intentionally left unchanged in this follow-up because the existing user-reported working export behavior must be preserved. Office input handlers open files into the document workflow, and some output conversions run through existing synchronous dispatcher paths. A fully responsive, cancellable, determinate-progress export workflow is not yet established by source review. The conversion engine was intentionally left unchanged in this follow-up because the existing user-reported working export behavior must be preserved.

Existing native PDF text formatting controls intentionally disable Bold, Italic, Underline, and Alignment where the current PDFium text-object API path does not support changing those attributes. These are known capability limits; the UI must not imply those controls are functional.

No build, automated test execution, or Windows GUI test was performed for this follow-up. The source change is committed, but runtime behavior still requires later authorized verification.

## PDF-to-Excel monochrome heading correction — December 2026

The user reported that PDF-to-Excel was adding colored heading styling even when the source PDF was black and white. The cause was confirmed in the generated workbook stylesheet: heading cells used a dark-blue font and a pale-blue solid fill. The stylesheet now keeps heading emphasis bold but uses black text and the same no-fill/white worksheet background as ordinary cells. The PDF-to-Excel conversion flow and text extraction logic were not changed. This is a focused style correction; it has not yet been compiled or tested against the user's sample PDF in Excel.

## Sidebar quick-tools grouping — 13 December 2026

The application navigation's long quick-tools list has been reorganized into four collapsible groups: Edit & Annotate, Organize Pages, Review & Optimize, and Create PDF. Existing named controls, event handlers, and radio-tool tags were retained. The four groups keep the same actions while reducing the amount of always-visible sidebar content. Static source checks found no duplicate named controls and no missing event-handler method names. XAML compilation and Windows GUI behavior have not yet been verified. Full sidebar redesign remains pending: compact icon mode, recent/pinned shortcuts, contextual states, and complete live-search coverage.

## Latest source review — December 2026

The following code-level items were completed after the initial scope pass:

- Home recent-file cards now provide a right-click menu with **Show in folder** and **Remove from recent**. Removing a recent entry updates the persisted recent-file list only; it never deletes the original document. Home cards also show the containing folder and last-opened information; stale paths are labelled unavailable and opening them gives a safe explanation instead of attempting to open a missing file.
- The application minimum window size was reduced from 1050×660 to 900×600 so the workspace can be opened in a more compact window. Full 100–200% DPI and compact-layout acceptance still requires a Windows GUI review.
- The tool finder now shows a no-results message, Enter opens the first visible match, and Escape clears the active search without unexpectedly leaving the current workspace.
- Fixed the Organize Pages **Ctrl+D** shortcut so page duplication runs only when exactly one page is selected. Previously, missing braces allowed the duplicate command to run even when the selection count was not one.
- Recent-file menu construction now uses a local context-menu reference and displays normal newline formatting in error messages.

### Follow-up source consistency check

After the thumbnail cleanup, the main window XAML was scanned again against its code-behind:
- 276 XAML event attributes and 131 unique handler names were found.
- **0 missing event-handler methods** and **0 duplicate method names** were found by the same source-level scan.
- The only remaining “Add PDF before/after” labels are the two intended page-specific context-menu actions in Organize Pages; no per-thumbnail buttons remain in either thumbnail list.
- OCR source inspection confirmed per-style font metric matching against installed Windows fonts, plus an explicit preferred-font fallback status. This is approximate matching, not exact original-font recovery.
- These are static source checks only. No build, test execution, or Windows GUI acceptance was performed.

### Static consistency review

Latest source review fetched the current branch versions of `MainWindow.xaml`, `MainWindow.xaml.cs`, `ViewModels/MainViewModel.cs`, `Dialogs/ComparePdfsDialog.xaml.cs`, and `tests/PdfWorkspaceRegressionTests.cs`.

- Main window: 272 XAML event attributes scanned; 126 unique handler names found; **0 missing handler methods**. Compare dialog: 10 event attributes scanned; 10 unique handler names found; **0 missing handler methods**.
- **0 duplicate method names** found by the source-level declaration scan.
- Compare workspace source includes cancellation, changed/added/removed page summary, text-difference details, and page-difference selection navigation.
- Home recent-file actions and the guarded Ctrl+D selection condition are present.
- The test source contains 52 `[Fact]` / `[Theory]` declarations in total. This is a source count, **not a test-run result**.

### Remaining acceptance boundary

The source review does not prove WPF runtime behavior. Automated tests, compilation, manual UI interaction, theme contrast, keyboard-only navigation, 100–200% DPI, large-document responsiveness, and export regression tests remain unverified. No build, EXE, installer, or merge was produced. Final Release build and runtime acceptance remain gated on the user's explicit approval.

## Implementation progress

The current feature-branch implementation reuses existing PDF EDITOR capabilities and adds a more coherent workspace layer around them. This is a code-integration report, not a claim of successful runtime verification.

| Package | Current implementation status |
|---|---|
| 1. Global shell/navigation | Added dedicated **All Tools**, **Export & Convert**, **Compare**, **Comment & Review**, and **Accessibility** navigation entries. Improved tool-finder synonyms for common tasks and formats; search results now hide category captions for a cleaner result list. Existing collapsible sidebar and active-workspace routing are retained. |
| 2. Home/start experience | Existing Home dashboard, open-file action, recent files, pinned files, and file-type filter retained. |
| 3. Export & Convert | Added a prominent dedicated navigation entry that opens the existing format-card workspace. Existing PDF→Word/Excel/PowerPoint/JPEG/PNG and Word/Excel/PowerPoint/images→PDF command handlers remain the action targets; conversion engines were not refactored. |
| 4. Organize Pages | Replaced the crowded organizer command strip and per-thumbnail Before/After buttons with a clean thumbnail grid, page-specific right-click menus, blank-canvas insertion menu, right-click-aware multi-selection, and insert-at-index blank-page support. Drag-to-reorder now includes a cursor-follow preview adorner clamped to the active thumbnail viewport, lifted source card, visible insertion marker, edge auto-scroll (including blank grid space), Escape cancellation, and settle-back animation. The same drag lifecycle now uses the active thumbnail ListBox rather than hard-coding the Organizer list, so the document thumbnail pane and Organize Pages grid share correct selection, preview, scrolling, and reflow coordinates. Ctrl/Shift selection is reread after WPF applies the click selection, including when the pre-click selection was empty. The insertion marker clears when leaving page cards, drag hover feedback does not overwrite selected/hover border states, and invalid/no-op destinations are rejected before reflow. ViewModel reorder now reports explicit success only after PDF rewrite and page reload complete; the UI animates only on success, and undo snapshots are pushed only after the PDF rewrite succeeds. Multi-selection continues to be passed as one reorder operation. Runtime acceptance and deeper view-model annotation/selection regression coverage remain pending. |
| 5. Edit PDF | Existing contextual edit workspace and seven editing-interaction improvements retained. |
| 6. Comment/review/compare | Added a dedicated review landing page with highlight, sticky note, freehand drawing, stamp, find, and compare entry points; added a dedicated Compare navigation entry connected to the existing two-PDF comparison dialog. |
| 7. Create/forms/protect/sign/document | All Tools hub now surfaces Create PDF, Combine Files, Forms, Protect PDF, Sign PDF, OCR, metadata, bookmarks, attachments, watermark, page numbers, image extraction, flattening, and compression through existing command handlers. |
| 8. Properties panel | Existing hide/show inspector and contextual property controls retained. |
| 9. Visual design system | Existing shared theme resources, button styles, navigation styles, and workspace cards retained; workspace cards now provide a restrained accent-border hover state. |
| 10. Motion | Added short easing-based workspace fade and sidebar-width transitions, plus subtle card hover movement. The session-level **Reduce motion** option now also disables left/right panel animations. |
| 11. Usability/accessibility | Added a keyboard-shortcut guide, fit-page/theme/reduced-motion actions, keyboard-focus outline for navigation, accessible workspace-card names/help text, common synonym matching in tool search, and centralized Escape-based tool exit/view restoration. Existing keyboard commands, tooltips, collapsible navigation, and scrollable panels retained. |
| 12. Reliability/regression | Existing PDF editing regression tests and command handlers retained. Escape now clears stale tool state and window-owned transient input capture; reduced-motion navigation avoids duplicate workspace transitions. No export/conversion engine changes were made. Runtime and export regression tests have not been run in this implementation pass. |
| 13. Acceptance/delivery | This progress report is recorded here. No build, EXE, installer, merge, or release has been generated. Final runtime acceptance remains pending user authorization. |

### Organize Pages interaction redesign commits\n\n- `c23d263` — replace the crowded organizer toolbar and per-page Before/After buttons with a clean page-thumbnail workspace and right-click action menus.\n- `8cbc1a5` — add right-click page selection and context-menu insertion handlers.\n- `9d9e86d` — bind page context menus to their corresponding page model.\n- `caf96bc` — support inserting blank pages at an explicit page index.\n- `ee3faa1` — improve drag feedback and support horizontal thumbnail-grid reordering.\n- `f5ec16a` — wire visible drop-target feedback to page cards.\n- `6873afd` — allow page reordering to append after the final page.\n- `0548b73` — preserve Ctrl/Shift multi-page selection while preparing drag operations.\n- `e393f72` and `8d2f473` — add contextual organizer keyboard shortcuts using existing page operations.\n- `2e1fe00` and `3458a33` — show shortcut hints and improve page-card accessibility labels.\n- `4ad46c0` — add regression tests for page reorder, insertion, invalid order maps, and source-byte immutability.\n- `14278cd` — improve selection feedback and screen-reader announcements.\n\n### Commits in this UI implementation pass

- `a3e8a977` — dedicated Export, Compare, Review, and Accessibility navigation.
- `c706c9a` — workspace routing and task landing pages.
- `8c5f6eb` — workspace and navigation transitions.
- `6f3e2e1` — All Tools workspace navigation.
- `5b37303` — All Tools hub and reduced-motion option.
- `dba281d` — workspace-card hover feedback.
- `73426df` — tool-finder synonyms, reduced-motion panel behavior, and accessible card labels.
- `e38b2fa` — expanded All Tools and Comment & Review workspaces.
- `22d2ef7` — refined filtered results and Compare navigation.
- `82c909e` — keyboard-focus outline for navigation items.
- `4c563f6` — Escape exits active tools, cancels live gestures, and restores Select/document view.
- `19922fa` — avoid duplicate Accessibility workspace transitions when toggling reduced motion.
- `d1378b6` — apply the same transient-input and tool-radio cleanup to every Edit PDF exit path.

### Verification boundary

The changes above were committed to the feature branch through GitHub. Source-level consistency was checked for navigation/workspace handlers and the Escape exit path. **No compilation, automated test run, manual GUI test, export test, or visual DPI/theme acceptance has been performed.** The application must not be described as runtime-verified until those checks are authorized and completed.

## Implementation rules

1. Implement the whole scope in cohesive work packages; do not spend the entire phase polishing one isolated button.
2. Preserve existing working export/conversion behavior. UI reorganization must call the existing proven commands unless tests demonstrate a defect.
3. Prefer free/open-source assets and dependencies; keep the app offline-capable and avoid telemetry or external service requirements.
4. Do not add decorative animations that compromise responsiveness, accessibility, or editing precision.
5. Do not generate builds, EXEs, installers, or run a final build until the user explicitly approves after implementation.
6. Keep the existing seven PDF editing interaction improvements intact.


### Compact navigation behavior refinement — 13 December 2026

The compact rail is now a true icon-first mode: brand text and the expandable quick-tools section are hidden while compact, the logo is centered, primary workspace destinations remain available with tooltips, and the expanded width matches the animation target. The WORK WITH FILES category caption is also suppressed in compact mode. The quick-tools panel remains available in expanded mode. Runtime visual verification is still pending.

 
### Home and compact-navigation refinement — 13 December 2026

- The collapsed app-navigation rail hides the brand copy and quick-tools group, centers the logo, retains the main workspace destinations with tooltips, and uses the same width as its expand animation.
- Home distinguishes a first-launch empty state from a file-type filter with no matching recent/pinned entries; both guide the user to Browse files.
- Workspace cards now use a lower minimum height for a denser, less scroll-heavy dashboard.
- Source checks: 87 named controls, no duplicate names, 120 unique event handler references with no missing handler method names, and balanced XAML tags. No WPF build or Windows GUI test was run.
