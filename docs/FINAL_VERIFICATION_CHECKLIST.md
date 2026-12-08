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

- [ ] PDF → Excel editable mode: verify extracted text, numeric cells, inferred widths, and borders.
- [ ] PDF → Excel visual mode: verify every selected page appears on its own worksheet at the intended aspect ratio and image quality.
- [ ] PDF → Word and PDF → PowerPoint: compare page-image output with source pages.
- [ ] PDF → JPEG/PNG: verify DPI, page range, and output dimensions.
- [ ] Excel/Word/PowerPoint → PDF: verify native Office conversion, LibreOffice fallback, and the built-in fallback warning when neither is available.
- [ ] Open exported files in their target applications and verify package integrity.

## Organize and combine

- [ ] Organize Pages: multi-select, rotate, delete, extract, duplicate, insert, replace, drag reorder, undo, and save/reopen.
- [ ] Combine Files: add files, reject duplicates, remove, move up/down, drag reorder, merge to a new PDF, append to the active PDF, and undo.
- [ ] Verify source files remain unchanged.

## Home and workspace regression

- [ ] Verify pinned documents and recent-file timestamps persist after restarting the app.
- [ ] Verify Home filters for PDF, Office, and image files and the no-results state.
- [ ] Verify navigation between Home, View PDF, Edit PDF, Organize Pages, Combine Files, Forms, Export, Create, OCR, Sign, Protect, and Settings.
- [ ] Recheck existing PDF editing, annotations, save ordering, OCR, signatures, protection, printing, and default-app integration.

## Final release gate

- [ ] Complete source review and consolidated static checks.
- [ ] User confirms all requested work is complete.
- [ ] Ask the user for explicit approval to create the single final Windows x64 Release build and installer.
- [ ] Only after approval: run one consolidated Windows x64 Release build/publish and the focused verification suite.
- [ ] Report actual results and provide the final artifact only if the build and verification succeed.
