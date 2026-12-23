// WSL Container Desktop - a WinUI 3 manager for WSL containers.
// Copyright (C) 2026 Michael Hacker
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>
/// AI provider for OpenAI-compatible chat completion endpoints, including OpenAI and local compatible runtimes.
/// </summary>
public sealed class OpenAiProvider(AiHttpClient http, ISettingsService settings, IAiCredentialStore credentials,
    IAiCapabilityService? capabilities = null) : IAiProvider, IAiChatProvider
{
    /// <inheritdoc/>
    public AiProviderKind Kind => AiProviderKind.OpenAi;

    /// <summary>Base URL used when the user has not configured one.</summary>
    public const string DefaultEndpoint = "https://api.openai.com/v1";

    /// <inheritdoc/>
    public string DisplayName => Kind.DisplayName();

    /// <inheritdoc/>
    public Task<AiDiagnosis> CompleteAsync(AiPromptRequest request, CancellationToken ct) =>
        CompleteAsync(request, AiConversationContext.Capture(settings, Kind), ct);

    /// <inheritdoc/>
    public async Task<AiDiagnosis> CompleteAsync(AiPromptRequest request, AiChatConfiguration configuration, CancellationToken ct)
    {
        var content = await SendAsync(request, "Diagnosis", configuration, ct).ConfigureAwait(false);
        return AiProviderJson.ParseDiagnosis(content);
    }

    /// <inheritdoc/>
    public async Task<string> TestAsync(CancellationToken ct)
    {
        _ = await SendAsync(new AiPromptRequest("Return JSON only.", "Return {\"summary\":\"ok\",\"likelyCause\":\"configured\",\"evidenceCited\":[],\"suggestedFix\":{\"description\":\"none\",\"commands\":[],\"fileEdits\":[]},\"confidence\":1}"), "Provider test", AiConversationContext.Capture(settings, Kind), ct).ConfigureAwait(false);
        return $"OpenAI-compatible provider responded from {ChatCompletionsUri()} using model '{settings.AiOpenAiModel}'.";
    }

    private async Task<string> SendAsync(AiPromptRequest request, string operation, AiChatConfiguration configuration, CancellationToken ct)
    {
        if (configuration.Kind != Kind)
            throw new ArgumentException("The request configuration belongs to a different AI provider.", nameof(configuration));
        if (string.IsNullOrWhiteSpace(configuration.Model))
        {
            throw MissingModel(operation);
        }

        var uri = BuildUri(configuration.Endpoint, "chat/completions");
        using var message = new HttpRequestMessage(HttpMethod.Post, uri);
        ApplyAuthorization(message);
        var payload = new Dictionary<string, object>
        {
            ["model"] = configuration.Model.Trim(),
            ["temperature"] = 0.2,
            ["messages"] = new[]
            {
                new { role = "system", content = request.SystemPrompt },
                new { role = "user", content = AiTextSanitizer.Sanitize(request.UserPrompt, AiTextSanitizer.DiagnosticLimit) },
            },
        };
        if (capabilities?.GetCached(configuration).StructuredJson.Support == AiSupport.Supported)
            payload["response_format"] = new { type = "json_object" };
        message.Content = JsonContent.Create(payload);

        using var response = await http.SendAsync(message, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw AiProviderException.FromHttpFailure(Kind, operation, response.StatusCode, uri.ToString(), configuration.Model, body);
        }

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
    }

    /// <inheritdoc/>
    public async Task<string> RunTurnAsync(
        IReadOnlyList<AiChatMessage> history,
        IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<string>> invokeToolAsync,
        CancellationToken ct)
        => (await RunTurnAsync(new AiChatRequest(AiConversationContext.Capture(settings, Kind), history),
            tools, invokeToolAsync, ct).ConfigureAwait(false)).FinalText;

    /// <inheritdoc/>
    public async Task<AiChatTurnResult> RunTurnAsync(
        AiChatRequest request,
        IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<string>> invokeToolAsync,
        CancellationToken ct)
    {
        if (request.Configuration.Kind != Kind)
            throw new ArgumentException("The request configuration belongs to a different AI provider.", nameof(request));
        credentials.TryReadSecret(Kind, out var key);
        return await RunTurnCoreAsync(http, request, tools, invokeToolAsync, capabilities, key, ct).ConfigureAwait(false);
    }

    // Shared wire transport, not shared provider configuration or credentials. Foundry supplies
    // its own restricted client, no key, and a guard rechecked before every request/tool callback.
    /// <summary>Shared implementation for OpenAI-compatible chat turns, including tool-call loops.</summary>
    internal static async Task<AiChatTurnResult> RunTurnCoreAsync(
        AiHttpClient http, AiChatRequest request, IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<string>> invokeToolAsync,
        IAiCapabilityService? capabilities, string? key, CancellationToken ct,
        Func<CancellationToken, Task>? guard = null, Action? beforeSend = null)
    {
        var configuration = request.Configuration;
        var isFoundry = configuration.Kind == AiProviderKind.FoundryLocal;
        // Select once from this configuration's observed capabilities, never retry a failed stream.
        var useStreaming = request.Progress != null &&
            (isFoundry
                ? capabilities?.GetCached(configuration).Streaming.Support == AiSupport.Supported
                : capabilities?.GetCached(configuration).Streaming.Support != AiSupport.Unsupported);
        if (string.IsNullOrWhiteSpace(configuration.Model))
        {
            throw MissingModel("Assistant chat");
        }

        var uri = isFoundry
            ? FoundryLocalEndpoint.BuildUri(configuration.Endpoint, "v1/chat/completions")
            : BuildUri(configuration.Endpoint, "chat/completions");
        AiHttpClient.RequireSecureCredentialEndpoint(uri, key);
        var messages = request.History.Select(AiTextSanitizer.SanitizeMessage).ToList();
        var transcript = new List<AiChatMessage>();
        var seenIds = request.History.SelectMany(m => m.ToolCalls).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < 8; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (guard is not null) await guard(ct).ConfigureAwait(false);
            messages = AiConversationContext.Prepare(messages, tools, configuration).ToList();
            using var message = new HttpRequestMessage(HttpMethod.Post, uri);
            if (!isFoundry && !string.IsNullOrWhiteSpace(key))
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var payload = new Dictionary<string, object>
            {
                ["model"] = configuration.Model.Trim(),
                ["temperature"] = 0.2,
                ["messages"] = messages.Select(ToOpenAiMessage).ToList(),
            };
            if (tools.Count > 0)
            {
                payload["tools"] = tools.Select(ToOpenAiTool).ToList();
                payload["tool_choice"] = "auto";
            }
            if (request.Progress != null) payload["stream"] = useStreaming;
            message.Content = JsonContent.Create(payload);

            AiToolTurn turn;
            if (request.Progress != null || isFoundry)
            {
                turn = await AiHttpStreaming.SendAsync(http, message, request, tools, seenIds, ct, useStreaming,
                    beforeSend).ConfigureAwait(false);
            }
            else
            {
                beforeSend?.Invoke();
                using var response = await http.SendAsync(message, ct).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!response.IsSuccessStatusCode)
                    throw AiProviderException.FromHttpFailure(configuration.Kind, "Assistant chat", response.StatusCode, uri.ToString(), configuration.Model, body);

                using var doc = JsonDocument.Parse(body);
                turn = ParseToolTurn(doc.RootElement.GetProperty("choices")[0].GetProperty("message"));
            }
            if (turn.ToolCalls.Count == 0)
            {
                var finalText = string.IsNullOrWhiteSpace(turn.AssistantText) ? "Done." : AiTextSanitizer.Sanitize(turn.AssistantText!);
                transcript.Add(new AiChatMessage { Role = "assistant", Content = finalText });
                return new AiChatTurnResult(finalText, transcript.ToArray());
            }

            // The execution calls stay original; only redacted copies enter conversation history.
            var assistant = AiTextSanitizer.SanitizeMessage(new AiChatMessage { Role = "assistant", Content = turn.AssistantText, ToolCalls = turn.ToolCalls });
            messages.Add(assistant);
            transcript.Add(assistant);
            foreach (var call in turn.ToolCalls)
            {
                ct.ThrowIfCancellationRequested();
                if (guard is not null) await guard(ct).ConfigureAwait(false);
                var toolResult = await invokeToolAsync(call, ct).ConfigureAwait(false);
                var outcome = new AiChatMessage
                {
                    Role = "tool",
                    ToolCallId = call.Id,
                    ToolName = call.Name,
                    Content = AiTextSanitizer.Sanitize(toolResult),
                };
                messages.Add(outcome);
                transcript.Add(outcome);
            }
        }

        throw new AssistantIterationLimitException("Stopped because the assistant reached the tool-iteration limit.");
    }

    private void ApplyAuthorization(HttpRequestMessage message)
    {
        // Local OpenAI-compatible servers (Ollama /v1, LM Studio, llama.cpp, vLLM) usually accept
        // no auth at all, so the key is optional: only send the header when one is saved.
        if (credentials.TryReadSecret(AiProviderKind.OpenAi, out var key) && !string.IsNullOrWhiteSpace(key))
        {
            AiHttpClient.RequireSecureCredentialEndpoint(message.RequestUri!, key);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
    }

    private static AiProviderException MissingModel(string operation) => new(
        AiProviderKind.OpenAi,
        operation,
        "Choose an OpenAI-compatible model in Settings first.",
        AiFailureKind.Configuration);

    private Uri ChatCompletionsUri() => BuildUri(settings.AiOpenAiEndpoint, "chat/completions");

    /// <summary>
    /// Resolves a user-supplied OpenAI-compatible base URL into an absolute endpoint for
    /// <paramref name="relativePath"/>, defaulting to the public OpenAI endpoint when blank.
    /// </summary>
    public static Uri BuildUri(string? endpoint, string relativePath)
    {
        var baseUrl = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
        var trimmed = baseUrl.TrimEnd('/');

        // Tolerate a base URL that already points at the chat-completions route.
        const string ChatSuffix = "/chat/completions";
        if (trimmed.EndsWith(ChatSuffix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^ChatSuffix.Length];
        }

        var candidate = trimmed + "/" + relativePath;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"The OpenAI-compatible endpoint '{baseUrl}' is not a valid absolute http(s) URL. " +
                "Example: http://localhost:11434/v1");
        }

        return uri;
    }

    /// <summary>Converts a provider-neutral chat message into the JSON shape expected by OpenAI-compatible APIs.</summary>
    internal static object ToOpenAiMessage(AiChatMessage message)
    {
        message = AiTextSanitizer.SanitizeMessage(message);
        if (message.Role == "tool")
        {
            return new
            {
                role = "tool",
                tool_call_id = message.ToolCallId,
                name = message.ToolName,
                content = message.Content ?? string.Empty,
            };
        }

        if (message.ToolCalls.Count > 0)
        {
            return new
            {
                role = "assistant",
                content = message.Content,
                tool_calls = message.ToolCalls.Select(c => new
                {
                    id = c.Id,
                    type = "function",
                    function = new { name = c.Name, arguments = c.ArgumentsJson },
                }).ToList(),
            };
        }

        return new { role = message.Role, content = message.Content ?? string.Empty };
    }

    /// <summary>Converts an app tool definition into an OpenAI-compatible tool declaration.</summary>
    internal static object ToOpenAiTool(AiToolDefinition tool)
    {
        tool = AiTextSanitizer.SanitizeDefinition(tool);
        using var schema = JsonDocument.Parse(tool.JsonSchemaParameters);
        return new
        {
            type = "function",
            function = new
            {
                name = tool.Name,
                description = tool.Description,
                parameters = schema.RootElement.Clone(),
            },
        };
    }

    /// <summary>Parses tool-call requests from an OpenAI-compatible assistant message.</summary>
    internal static AiToolTurn ParseToolTurn(JsonElement message)
    {
        var text = message.TryGetProperty("content", out var content) && content.ValueKind != JsonValueKind.Null
            ? content.GetString()
            : null;
        var calls = new List<AiToolCall>();
        if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in toolCalls.EnumerateArray())
            {
                if (!call.TryGetProperty("function", out var function))
                {
                    continue;
                }

                var name = function.GetProperty("name").GetString();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                calls.Add(new AiToolCall
                {
                    Id = call.TryGetProperty("id", out var id) ? id.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N"),
                    Name = name,
                    ArgumentsJson = function.TryGetProperty("arguments", out var args) ? args.GetString() ?? "{}" : "{}",
                });
            }
        }

        return new AiToolTurn { AssistantText = text, ToolCalls = calls };
    }
}
