# OCR Custom Font Reconstruction — Technical Design

## Goal

When OCR cannot identify a close installed font, PDF EDITOR should be able to create a document-specific font from the scanned page's own glyph samples. The generated font must be embedded in the output PDF and used by visible editable OCR text.

This is separate from choosing an installed Windows font. The current OCR pipeline compares OCR word-box width/height against locally installed Windows font metrics, then estimates size, weight, and color. It still does not synthesize a font.

## Required pipeline

1. **Collect samples** — render each OCR page at 300–600 DPI and retain the original page image. Collect character/word bounding boxes and OCR confidence.
2. **Segment glyphs** — segment words into individual glyph candidates using connected components, OCR character boxes where available, and line geometry. Do not split ligatures or joined scripts using naive whitespace rules.
3. **Cluster by character** — group samples by Unicode code point and script direction. Keep separate clusters for materially different styles (regular/bold/italic) and sizes.
4. **Build glyph outlines** — normalize glyph samples, remove background noise, trace contours, preserve counters/holes, and fit smooth vector curves. Keep the source bitmap as a fallback when tracing quality is poor.
5. **Build font metrics** — estimate baseline, advance width, side bearings, ascender/descender, kerning pairs, and Unicode cmap. Use conservative metrics when samples are sparse.
6. **Generate and validate font** — create a standards-compliant OpenType/TrueType font with a unique per-document family name, glyph IDs, cmap, metrics, and required tables. Validate table bounds and glyph outlines before use.
7. **Embed in PDF** — embed the generated font as a subset where supported. Preserve Unicode text mapping so search, copy, selection, and editing remain functional.
8. **Review and fallback** — show sample glyphs and a confidence report. If a character is missing or ambiguous, use the best installed fallback for that character and flag it; never silently substitute a visually unrelated glyph.
9. **Persist safely** — keep the generated font in a per-document temporary/cache location, associate it with the document fingerprint, and remove temporary files when no longer needed. Do not install it system-wide without explicit user consent.

## Important limitations

- A raster scan does not contain the original font's metadata. The generated font is an approximation reconstructed from visible glyph samples, not recovery of the original font file.
- A font cannot be reliably generated if the document does not contain enough clean examples of each character. Missing characters require a fallback.
- Joined/complex scripts (including Urdu/Arabic), ligatures, mathematical notation, handwriting, very low-resolution scans, and text over graphics require script-aware segmentation and shaping. They must not be passed through a Latin-only glyph segmentation algorithm.
- PDFsharp's current OCR drawing path uses installed XFont families. It does not currently expose a complete custom-font authoring pipeline. A real implementation therefore needs a validated OpenType font writer and an embedding/resolution integration, not merely a new family-name string.
- If font synthesis or embedding fails, preserve the original scan, keep OCR text searchable, and use the closest installed font only when the user accepts that fallback.

## Acceptance criteria

- A generated per-document font is a valid OpenType/TrueType font and opens in independent font validators.
- The font is embedded in the output PDF and remains available after the app closes.
- Text remains Unicode-selectable, searchable, copyable, and editable after save/reopen.
- Glyph shape, baseline, spacing, and line geometry are compared against the source scan.
- Test Latin, digits, punctuation, Urdu/Arabic shaping, mixed-script text, bold/italic samples, sparse glyph coverage, and noisy scans.
- No generated font is silently installed system-wide.
- The untouched source page remains recoverable, and failed synthesis falls back safely.

## Status

**Font synthesis: design only — not implemented or verified.** Installed-font metric matching is implemented in source, but the OCR service does not yet create a new font. Do not mark this feature complete until the font-generation, embedding, and save/reopen acceptance tests pass.