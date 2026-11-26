using System.Text.Json;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.Ai.Dictation;

namespace Mindflow.Api.Tests.Infrastructure;

/// <summary>Returns a prepared JSON instead of calling a provider and keeps everything the model would have seen.</summary>
public sealed class FakeDictationEngine : IDictationEngine
{
    private readonly object gate = new();
    private string reply = """{"transcript":"","summary":"","actions":[]}""";

    public AiProvider Provider => AiProvider.Gemini;
    public string? Transcript { get; set; }
    public string? LastPrompt { get; private set; }
    public int Calls { get; private set; }

    public void Respond(string json)
    {
        lock (gate) reply = json;
    }

    public Task<DictationEngineResult> RunAsync(AiCredentials credentials, DictationInput input, DictationContext context, IDictationPrompts prompts, CancellationToken ct)
    {
        lock (gate)
        {
            Calls++;
            LastPrompt = string.Join('\n',
                prompts.SystemInstruction(context, input.IsAudio),
                input.IsAudio ? prompts.AudioUserText : prompts.UserText(input.Text ?? ""),
                JsonSerializer.Serialize(prompts.GeminiSchema(context)),
                JsonSerializer.Serialize(prompts.OpenAiSchema(context)));
            return Task.FromResult(new DictationEngineResult(reply, input.IsAudio ? Transcript : null, credentials.Model));
        }
    }
}
