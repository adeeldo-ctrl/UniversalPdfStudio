# Virtual AI Expert setup

## Local model (Ollama-compatible)

1. Install Ollama for Windows and download a model supported by its OpenAI-compatible API.
2. Start Ollama so its local API is available.
3. In PDF EDITOR, open **Virtual AI → AI Provider Settings**.
4. Set endpoint to `http://localhost:11434/v1`.
5. Enter the exact model name installed in Ollama (the default is `qwen2.5:7b`).
6. Leave the API key blank for a local Ollama endpoint.
7. Select **Save AI Settings**, then **Test AI Connection**.

The model must already be installed locally. Model speed and quality depend on the PC's memory, processor and GPU.

## Cloud model

1. Open **Virtual AI → AI Provider Settings**.
2. Enter the provider's OpenAI-compatible API base URL (normally ending in `/v1`) and exact model identifier.
3. Enter the provider API key and select **Save AI Settings**.
4. Select **Test AI Connection**.

Before a request to a non-local endpoint, PDF EDITOR asks permission and discloses what will be sent. Requests include up to 12 recent chat turns plus the file name, page count, current page, workspace, selected-object indicator and active tool. The **Include PDF text context** setting is off by default. When enabled, the app extracts up to 12 pages / 24,000 characters (page 1, pages near the current page, and query-relevant pages where found) and sends that text excerpt to the configured provider. Long documents are searched for query terms across up to 300 pages to choose relevant excerpts. Page images are never sent. Scanned pages need OCR before their text can be included.

API keys entered in the settings panel are stored in the current Windows user's Credential Manager, not in `settings.json` or source code. **Clear Stored API Key** removes the saved credential. Environment variables `PDF_EDITOR_AI_ENDPOINT`, `PDF_EDITOR_AI_MODEL`, and `PDF_EDITOR_AI_API_KEY` override saved settings.

## Current implementation boundaries

- The model produces structured action plans; PDF EDITOR validates every action against the typed registry before execution.
- A plan may contain up to 8 ordered actions. Registered destructive actions require confirmation.
- The current registry exposes 64 PDF/workspace actions, including page operations, conversions, forms, OCR, protection, search, compare, printing, and navigation.
- By default, the model receives document metadata only. If the user explicitly enables Include PDF text context, it can answer questions from a bounded, page-labeled text excerpt. It does not receive page images or visually inspect page layout; scanned pages need OCR first.
- Conversion fidelity, OCR recognition and font reconstruction still depend on the source PDF and installed engines/fonts; the AI does not remove those limitations.
- Runtime/provider tests and final release verification remain required. This setup document does not indicate that the AI integration has been runtime-verified.


## Verification status — 2026-12-09

The current branch passed its Windows x64 compile/test workflow with **40/40 automated tests** (run #48260992491). This verifies provider-adapter behavior and deterministic service/registry tests; it does not verify a live provider connection or interactive WPF execution. Configure a local Ollama-compatible model or a cloud provider in the application and use **Test AI Connection** before relying on live model responses. The application has not been manually accepted end-to-end yet.
