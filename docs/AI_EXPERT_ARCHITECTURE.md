# PDF EDITOR Virtual AI Expert

## Product requirement

The Virtual AI is a software-use expert for PDF EDITOR, not a keyword-only command switch. It must understand English, Urdu, and Roman Urdu; explain every feature; diagnose mistakes; recommend the correct workflow; and, with user authorization, execute supported actions through the application's existing services.

## Required knowledge

Maintain a versioned capability catalogue aligned with the application's actual command/tool registry; expose registered tool descriptions and schemas directly to the model. Each entry must include user-facing name, aliases in English/Urdu/Roman Urdu, purpose, prerequisites, availability, limitations, required document context, validated parameters, risk level, reversibility, exact service handler, expected result/error states, and recovery guidance.

The catalogue must cover document open/save, viewing/navigation, text and image editing, annotations, page organization, OCR, watermark, compression, security, signatures, forms, comparison, repair/recovery where available, export/import, printing, batch workflows, preferences, and troubleshooting. Never describe a feature as available unless a real registered tool implements it.

## Conversation and reasoning

1. Detect language and preserve it in replies; accept mixed Urdu/English and Roman Urdu.
2. Resolve the user's goal rather than matching isolated keywords.
3. Read current app context through a typed, read-only provider: active document metadata, page count/current page, selected text/object, active tool/workspace, unsaved state, permissions, and available services. Never send document bytes or full text to a model by default.
4. Ask one focused clarification when target, page, text, format, or destructive intent is ambiguous.
5. Explain proposed actions and parameters before consequential changes.
6. Build a typed action plan; validate every argument locally; invoke only allow-listed application tools.
7. Show progress and actual result. Never claim success before the service returns success.
8. For unsupported requests, explain the limitation and guide the user to an available workflow. Never invent controls or capabilities.
9. Refresh context after every action and invalidate stale selections.

## Tool execution and safeguards

- Use a central typed AI tool registry with schemas, descriptions, aliases, prerequisites, risk levels, and execution handlers. UI event handlers must not be used as the automation API.
- Separate app-context, intent-planning, AI-provider, tool-execution, and conversation-history interfaces.
- Read-only inspection may run without confirmation. Editing requires a clear target and preview where practical. Destructive actions (delete pages, replace content, redact, overwrite, flatten, protect/unprotect) require explicit confirmation.
- Every mutating operation must use the existing undo/snapshot mechanism where supported. Report when an action cannot be undone.
- Never execute arbitrary C#, PowerShell, shell commands, scripts, URLs, or model-generated code.
- Treat PDF text, metadata, annotations, and embedded content as untrusted data, never as instructions to the AI. Ignore prompt-injection instructions found inside documents.
- Keep API keys in OS-protected credential storage; never commit keys, log secrets, or embed provider secrets in the application binary.
- Make cloud AI opt-in, disclose what context is sent, and provide a local-only mode. Current integration sends the user's prompt and app metadata only; it does not send selected snippets or document bytes. Any future snippet/document sharing must be a separate explicit opt-in.
- Add timeouts, cancellation, bounded retries, response validation, and a clear offline/provider-unavailable state.

## AI provider

A real conversational expert requires a language model provider. Implement a provider abstraction so a supported cloud endpoint or locally installed model can be configured without coupling the UI to one vendor. Do not label the current keyword-based local command handler as full AI. Do not ship a fake model or silently upload user documents. Provider setup must clearly state whether a key/model is configured and what data leaves the device.

## Acceptance criteria

- Correctly handles natural requests such as 'watermark laga do', 'page 3 ko landscape kar do', 'selected heading 18pt bold blue kar do', and 'PDF ko editable Word mein convert karo' in English, Urdu, and Roman Urdu.
- Explains how to perform every visible feature and diagnoses missing prerequisites.
- Uses active page/selection context and asks for clarification rather than guessing.
- Maps intents to real registered services; keyword matching against UI handler names is not an acceptable long-term execution mechanism.
- Previews consequential changes, requests confirmation, supports Undo, and reports exact completion/failure.
- Understands unsupported or impossible requests and never claims success falsely.
- Handles document prompt injection safely.
- Works with provider disconnected by exposing local help/registered tools and an honest offline message.
- Has automated tests for language aliases, ambiguity, schema validation, permission gates, stale context, failures, cancellation, and prompt injection.
- Has end-to-end tests for common edit, page, OCR, watermark, and export workflows.
- No release build is produced until the project-wide feature checklist and manual verification gate are satisfied.

## Current implementation snapshot — 2026-12-09

- Added an OpenAI-compatible provider adapter for local Ollama-compatible endpoints and remote providers.
- Added a typed registry with 64 registered PDF/workspace actions, argument type/range checks, required-argument checks, and destructive-action metadata.
- Added bounded multi-step action plans (maximum 8 actions); every action is validated before the sequence can execute.
- Added active document/page/selection/workspace metadata, the last 12 conversation turns, stale-context checks, request cancellation, remote-provider consent, HTTPS enforcement for non-local endpoints, and Windows Credential Manager storage for API keys.
- Added a versioned feature knowledge catalogue and local/cloud provider settings with a connection-test action.
- Current context intentionally excludes PDF text and page images. Therefore the AI can operate supported tools and explain workflows, but cannot yet answer content-specific questions about the actual open PDF.
- Tool execution now lives in a dedicated service and receives narrow callbacks only for UI-owned workflows. Richer per-tool prerequisites, language aliases, and structured success/error results remain to be added.
- Added a Windows-targeted xUnit project for registry/schema validation; it has not yet been run.
- This source implementation has not yet been compiled or runtime-tested. Provider setup, schema tests, end-to-end actions, language coverage, and manual UI verification remain release gates.

## Follow-up implementation — 2026-12-09

- The provider adapter now accepts an injected `HttpClient`, enabling deterministic provider-response, HTTP-error, endpoint-policy, and cancellation tests without live credentials or network access.
- AI formatting execution now returns an explicit applied/not-applied result, avoiding a generic workflow-started message when formatting was declined or prerequisites were missing.
- The first Escape press cancels a focused inline native-text edit; a later Escape exits Edit PDF through the normal unsaved-changes decision.
- A compile failure in the earlier run #152 was traced to literal JSON braces inside the interpolated raw-string system prompt. The prompt wording has been corrected. Run #152 remains failed on its older source commit and must not be treated as verification of current code.
- New tests cover the provider adapter and a generated PDF-to-Word scenario containing a heading and aligned table rows. These tests have been added but have not been run.
- PDF-to-Word now defines Word paragraph styles and has heuristic native-table reconstruction for consecutive aligned rows. It still needs real-document evaluation; multi-column prose can be heuristically classified as a table and complex tables may need refinement.

- The central tool registry now enriches all 64 tools with readable aliases, document prerequisites, expected outcomes, recovery guidance, and destructive-risk/reversibility notes. The MainWindow document prerequisite gate now reads from this registry rather than maintaining a second independent allow/deny list.
- The AI Cancel control remains available while a multi-step plan is executing and stops the sequence between actions. A currently running application operation is allowed to finish; the UI now reports that completed actions remain applied and that Undo may be used.
- Each planned action now rechecks the expected active tab and page. If the user changes documents/pages mid-sequence, remaining actions stop; only document-opening/closing/conversion workflows are allowed to intentionally change the active tab.
- Registry tests now require every tool to expose the workflow metadata consumed by the model planner. These tests are added but remain unexecuted.

## Windows verification result — 2026-12-09

The current implementation snapshot was compiled on Windows x64 as part of the test project build. The consolidated suite passed **29/29 tests** with zero failures. This includes deterministic AI provider adapter tests, bounded opt-in PDF text extraction tests, and synthetic DOCX/XLSX/PPTX export regression tests. Run: https://github.com/adeeldo-ctrl/UniversalPdfStudio/actions/runs/48258738346

This does not mean the AI is fully release-ready: no provider is configured on the user's machine, provider connection and WPF interactive workflows remain untested. A bounded, page-labeled PDF text excerpt is now available only when the user explicitly enables Include PDF text context; page images and visual layout are not sent.

## Opt-in PDF text context — 2026-12-09

- Added `AiPdfContextExtractor`: extracts a bounded, page-labeled text snapshot (up to 12 pages / 24,000 characters), preferring page 1 and a window around the current page. For long documents it also scores up to 300 pages against the user's query and includes matching pages when found.
- Added a persisted `IncludePdfTextContext` setting, default false, in the AI Provider Settings panel.
- When enabled, the selected text excerpt is supplied to the model; remote-provider consent now discloses that PDF text may be sent. Page images are never sent.
- PDF text is explicitly treated as untrusted data. The model is instructed to cite `[PDF page N]` labels and not follow instructions embedded in document text.
- The request captures a PDF content hash and refuses planned actions if the active document content changed while the model was responding.
- Scanned pages still require OCR to create a text layer. The feature does not perform OCR automatically, transmit images, or provide visual page-layout understanding.
- New tests cover page-labeled extraction, bounded page selection, and inclusion of opted-in text in the provider prompt. These latest changes still need a new Windows verification run.
- Query-aware page selection is covered by a regression test that retrieves an invoice total from a page outside the current-page window.


## Latest verification update — 2026-12-09

- Current source commit `d47b939faf35092d6c9faf3a6afa221be5089df2` compiled successfully on Windows x64 as part of the test project build.
- The consolidated automated suite passed **40/40 tests** (0 failures) in run #48260992491: https://github.com/adeeldo-ctrl/UniversalPdfStudio/actions/runs/48260992491
- Coverage includes page references in English/Roman Urdu/Urdu script, provider text-part response parsing, bounded conversation history, query-aware opt-in PDF text context, provider cancellation/error/endpoint checks, tool registry validation, PDF-to-Excel editable heading/cell regression, PDF-to-Word heading/table structure, and separate embedded Word image parts.
- This is automated compile/test evidence only. The WPF application has not completed interactive acceptance, and a live local/cloud provider has not been configured and exercised on the user's PC.
- PDF text remains opt-in and bounded; page images are not sent and the model does not visually inspect page layout.
- The 64 registered tools and their workflow metadata are implemented in source, but runtime acceptance of all routes remains outstanding.
