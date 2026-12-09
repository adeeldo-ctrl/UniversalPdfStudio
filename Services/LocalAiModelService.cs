using System.IO;
using LLama;
using LLama.Common;
using LLama.Sampling;
using LLama.Transformers;

namespace UniversalPdfStudio.Services;

/// <summary>
/// Runs the bundled Qwen GGUF model in-process. CPU inference remains local and private. It does not start a server,
/// call an HTTP endpoint, or send prompts outside this computer.
/// </summary>
public static class LocalAiModelService
{
    public const string ModelFileName = "qwen2.5-1.5b-instruct-q4_k_m.gguf";
    private static readonly SemaphoreSlim InferenceGate = new(1, 1);
    private static readonly object LoadLock = new();
    private static LLamaWeights? _weights;

    public static string ModelPath => Path.Combine(AppContext.BaseDirectory, "Models", ModelFileName);

    public static bool IsModelAvailable => File.Exists(ModelPath);

    public static async Task<string> GenerateAsync(
        string systemPrompt,
        string userMessage,
        CancellationToken cancellationToken = default,
        IReadOnlyList<AiChatTurn>? history = null)
    {
        if (!IsModelAvailable)
        {
            throw new FileNotFoundException(
                "Offline AI model file missing. Reinstall the complete PDF EDITOR package; expected model: " + ModelPath,
                ModelPath);
        }

        await InferenceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parameters = new ModelParams(ModelPath)
            {
                ContextSize = 8192,
                GpuLayerCount = 0,
                BatchSize = 256
            };

            LLamaWeights weights;
            lock (LoadLock)
            {
                _weights ??= LLamaWeights.LoadFromFile(parameters);
                weights = _weights;
            }

            using var context = weights.CreateContext(parameters);
            var executor = new InteractiveExecutor(context);
            var chatHistory = new ChatHistory();
            chatHistory.AddMessage(AuthorRole.System, systemPrompt);
            if (history is not null)
            {
                foreach (var turn in history.TakeLast(12))
                {
                    if (string.IsNullOrWhiteSpace(turn.Content)) continue;
                    if (turn.Role == "user") chatHistory.AddMessage(AuthorRole.User, turn.Content);
                    else if (turn.Role == "assistant") chatHistory.AddMessage(AuthorRole.Assistant, turn.Content);
                }
            }

            var session = new ChatSession(executor, chatHistory)
                .WithHistoryTransform(new PromptTemplateTransformer(weights, withAssistant: true));
            var inference = new InferenceParams
            {
                MaxTokens = 1200,
                SamplingPipeline = new DefaultSamplingPipeline { Temperature = 0.1f },
                AntiPrompts = ["<|im_end|>", "<|im_start|>user"]
            };

            var output = new System.Text.StringBuilder();
            await foreach (var token in session.ChatAsync(
                new ChatHistory.Message(AuthorRole.User, userMessage),
                false,
                inference,
                cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                output.Append(token);
            }

            string answer = output.ToString().Trim();
            if (answer.Length == 0)
                throw new InvalidOperationException("Offline AI model returned an empty response. Please try a shorter request.");
            return answer;
        }
        finally
        {
            InferenceGate.Release();
        }
    }
}
