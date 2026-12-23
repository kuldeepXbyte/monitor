using Anthropic;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;

namespace dSecure.API.Ai;

public sealed class AiOptions
{
    public const string Section = "Ai";
    /// <summary>Claude API key. Empty = the assistant is off for everyone. Keep it in the environment, never in committed files.</summary>
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "claude-opus-5-6";
    public bool Configured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>The model call failed or gave no usable answer; the message is safe to show to users.</summary>
public sealed class AssistantException(string message, Exception? inner = null) : Exception(message, inner);

public interface IAssistantModel
{
    Task<string> AnswerAsync(string instructions, string input, CancellationToken ct);
}

public sealed class ClaudeAssistantModel(IOptionsMonitor<AiOptions> options) : IAssistantModel
{
    public async Task<string> AnswerAsync(string instructions, string input, CancellationToken ct)
    {
        var o = options.CurrentValue;
        using var client = new AnthropicClient { ApiKey = o.ApiKey, Timeout = TimeSpan.FromSeconds(120), MaxRetries = 1 };
        try
        {
            var response = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = o.Model,
                MaxTokens = 16000,
                System = instructions,
                OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
                // A declined request is retried server-side on the recommended fallback model.
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
                Messages = [new BetaUserMessageParam { Content = input }],
            }, ct);
            if (response.StopReason == "refusal") throw new AssistantException("The assistant declined to answer this question.");
            var text = new System.Text.StringBuilder();
            foreach (var block in response.Content)
                if (block.TryPickText(out var t)) text.Append(t.Text);
            if (response.StopReason == "max_tokens") text.Append("\n\n(The answer was cut short.)");
            return text.Length > 0 ? text.ToString() : throw new AssistantException("The assistant returned no answer. Try again.");
        }
        catch (Exception ex) when (ex is Anthropic.Exceptions.AnthropicException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new AssistantException("The assistant is not available right now. Try again shortly.", ex);
        }
    }
}
