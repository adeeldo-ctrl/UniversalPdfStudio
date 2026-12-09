# PDF EDITOR Virtual AI — Offline mode

## How it works

PDF EDITOR includes an in-process local inference runtime powered by LLamaSharp and a bundled Qwen2.5-1.5B-Instruct GGUF model (Q4_K_M). The model is loaded directly by the Windows application. It does not require Ollama, a localhost server, an API key, an internet connection, or a cloud provider.

The release workflow obtains the model from the official Qwen Hugging Face model repository during packaging. The model is included in the published application under `Models/`; after the package has been downloaded and extracted, inference works offline. The GGUF model is Apache-2.0 licensed; its license is included beside the model.

## Using Virtual AI

1. Extract the complete PDF EDITOR Windows x64 package.
2. Open PDF EDITOR and select the **Virtual AI** tab.
3. Open **Offline AI Settings** and select **Test Offline AI Model** once.
4. Type a question or command in English, Urdu, or Roman Urdu.
5. For commands, keep the relevant PDF open. The assistant creates a plan from the registered application tools; the application validates it and asks for confirmation for destructive operations.

The model runs on CPU for compatibility. Response speed depends on the PC's CPU, available RAM, and prompt size. The first request loads the model into memory and may take longer than later requests.

## PDF content privacy

By default, the model receives document metadata only. The **Include PDF text context** option is off by default. If enabled, PDF text extracted by the app is passed directly to the local model in memory; it is not uploaded. Scanned pages need OCR before their text can be included. Page images are not interpreted by this text-only model.

## Limitations

- This is a compact 1.5B-parameter model intended to run on ordinary Windows PCs. It is less capable than large cloud models and may misunderstand complex or ambiguous instructions.
- The model proposes actions; only the existing allow-listed PDF EDITOR tool registry can execute them. It cannot run arbitrary shell commands or generated code.
- The model is text-only. It cannot visually inspect PDF page images.
- If the model file is missing, reinstall or re-extract the complete release package. Do not install Ollama or configure an endpoint.
- Do not remove the `Models` folder from the extracted application package.

## Verification

Automated compile and test results are recorded by the Windows verification workflow. A successful compile alone does not prove model inference works; the release workflow also checks that the full model file is present in the published package. Runtime acceptance requires launching the packaged application and running **Test Offline AI Model** on a Windows PC.
