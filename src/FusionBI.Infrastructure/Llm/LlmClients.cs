using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Common;
using FusionBI.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Llm;

public sealed class LlmClientFactory(ISettingsStore settings, IHttpClientFactory httpFactory, ILoggerFactory loggerFactory) : ILlmClientFactory
{
    public async Task<ILlmClient?> CreateAsync(CancellationToken ct)
    {
        var s = Resolve((await settings.GetAsync(ct)).Llm);
        return s.Provider switch
        {
            LlmProvider.AzureOpenAi when s.AzureOpenAi.IsConfigured => Create(s),
            LlmProvider.Anthropic when s.Anthropic.IsConfigured => Create(s),
            _ => null,
        };
    }

    /// <summary>
    /// 展開 ${ENV} 佔位符；金鑰留空時讀取標準環境變數（ANTHROPIC_API_KEY、AZURE_OPENAI_*）。
    /// 設定頁選「不使用」但環境變數有金鑰時，自動啟用對應的供應商（方便 demo）。
    /// </summary>
    public static LlmSettings Resolve(LlmSettings s)
    {
        var r = new LlmSettings
        {
            Provider = s.Provider,
            Temperature = s.Temperature,
            MaxOutputTokens = s.MaxOutputTokens,
            AzureOpenAi = new AzureOpenAiSettings
            {
                Endpoint = EnvExpander.ExpandOr(s.AzureOpenAi.Endpoint, "AZURE_OPENAI_ENDPOINT") ?? "",
                ApiKey = EnvExpander.ExpandOr(s.AzureOpenAi.ApiKey, "AZURE_OPENAI_API_KEY"),
                Deployment = EnvExpander.ExpandOr(s.AzureOpenAi.Deployment, "AZURE_OPENAI_DEPLOYMENT") ?? "",
                ApiVersion = EnvExpander.Expand(s.AzureOpenAi.ApiVersion) ?? "2024-10-21",
            },
            Anthropic = new AnthropicSettings
            {
                ApiKey = EnvExpander.ExpandOr(s.Anthropic.ApiKey, "ANTHROPIC_API_KEY"),
                Model = EnvExpander.Expand(s.Anthropic.Model) ?? "claude-sonnet-5-5",
                BaseUrl = EnvExpander.Expand(s.Anthropic.BaseUrl) ?? "https://api.anthropic.com",
            },
        };
        if (r.Provider == LlmProvider.None)
        {
            if (r.Anthropic.IsConfigured) r.Provider = LlmProvider.Anthropic;
            else if (r.AzureOpenAi.IsConfigured) r.Provider = LlmProvider.AzureOpenAi;
        }
        return r;
    }

    public ILlmClient Create(LlmSettings raw)
    {
        var s = Resolve(raw);
        return s.Provider switch
        {
            LlmProvider.AzureOpenAi => new AzureOpenAiClient(httpFactory.CreateClient("llm"), s, loggerFactory.CreateLogger<AzureOpenAiClient>()),
            LlmProvider.Anthropic => new AnthropicClient(httpFactory.CreateClient("llm"), s, loggerFactory.CreateLogger<AnthropicClient>()),
            _ => throw new LlmNotConfiguredException(),
        };
    }
}

internal static class LlmHttp
{
    public static async Task<JsonObject> PostAsync(HttpClient http, HttpRequestMessage req, string provider, ILogger logger, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var clone = await CloneAsync(req);
            using var resp = await http.SendAsync(clone, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);

            // 429 / 5xx 退避重試（最多 3 次）
            if (((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500) && attempt < 3)
            {
                var delay = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                logger.LogWarning("{Provider} 回應 {Status}，{Delay} 後重試", provider, (int)resp.StatusCode, delay);
                await Task.Delay(delay, ct);
                continue;
            }

            if (!resp.IsSuccessStatusCode)
                throw new LlmProviderException($"{provider} 回應 HTTP {(int)resp.StatusCode}：{(text.Length > 800 ? text[..800] : text)}");

            return JsonNode.Parse(text) as JsonObject ?? throw new LlmProviderException($"{provider} 回應不是 JSON。");
        }
    }

    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage req)
    {
        var clone = new HttpRequestMessage(req.Method, req.RequestUri);
        foreach (var h in req.Headers) clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
        if (req.Content is not null)
        {
            var body = await req.Content.ReadAsStringAsync();
            clone.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        return clone;
    }

    public static JsonObject ParseArguments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
        try { return JsonNode.Parse(json) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject { ["_raw"] = json }; }
    }
}

/// <summary>Azure OpenAI Chat Completions（含 function calling）。</summary>
public sealed class AzureOpenAiClient(HttpClient http, LlmSettings settings, ILogger<AzureOpenAiClient> logger) : ILlmClient
{
    private readonly AzureOpenAiSettings _s = settings.AzureOpenAi;

    public string DisplayName => $"Azure OpenAI（{_s.Deployment}）";

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.System } };
        foreach (var m in request.Messages)
        {
            switch (m.Role)
            {
                case LlmRole.User:
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = m.Text ?? "" });
                    break;
                case LlmRole.Assistant:
                    var msg = new JsonObject { ["role"] = "assistant", ["content"] = m.Text };
                    if (m.ToolCalls is { Count: > 0 })
                    {
                        msg["tool_calls"] = new JsonArray(m.ToolCalls.Select(c => (JsonNode)new JsonObject
                        {
                            ["id"] = c.Id,
                            ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments.ToJsonString() },
                        }).ToArray());
                    }
                    messages.Add(msg);
                    break;
                case LlmRole.Tool:
                    messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["content"] = m.Text ?? "" });
                    break;
            }
        }

        var body = new JsonObject { ["messages"] = messages };
        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.InputSchema.DeepClone(),
                },
            }).ToArray());
            body["tool_choice"] = request.ForceTool is null
                ? "auto"
                : new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = request.ForceTool } };
        }
        if (settings.Temperature is double temp) body["temperature"] = temp;

        var url = $"{_s.Endpoint.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(_s.Deployment)}/chat/completions?api-version={Uri.EscapeDataString(_s.ApiVersion)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("api-key", _s.ApiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var json = await LlmHttp.PostAsync(http, req, "Azure OpenAI", logger, ct);
        var choice = json["choices"]?[0];
        var message = choice?["message"];
        var calls = (message?["tool_calls"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(c => new LlmToolCall(
                c["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N"),
                c["function"]?["name"]?.GetValue<string>() ?? "",
                LlmHttp.ParseArguments(c["function"]?["arguments"]?.GetValue<string>())))
            .ToList();

        var usage = json["usage"] is JsonObject u
            ? new LlmUsage(u["prompt_tokens"]?.GetValue<int>() ?? 0, u["completion_tokens"]?.GetValue<int>() ?? 0)
            : null;

        return new LlmResponse(message?["content"]?.GetValue<string>(), calls, choice?["finish_reason"]?.GetValue<string>(), usage);
    }
}

/// <summary>Anthropic Claude Messages API（含 tool use）。</summary>
public sealed class AnthropicClient(HttpClient http, LlmSettings settings, ILogger<AnthropicClient> logger) : ILlmClient
{
    private const string ApiVersion = "2023-06-01";
    private readonly AnthropicSettings _s = settings.Anthropic;

    public string DisplayName => $"Anthropic Claude（{_s.Model}）";

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = _s.Model,
            ["max_tokens"] = settings.MaxOutputTokens,
            ["system"] = request.System,
            ["messages"] = BuildMessages(request.Messages),
        };
        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["input_schema"] = t.InputSchema.DeepClone(),
            }).ToArray());
            body["tool_choice"] = request.ForceTool is null
                ? new JsonObject { ["type"] = "auto" }
                : new JsonObject { ["type"] = "tool", ["name"] = request.ForceTool };
        }
        if (settings.Temperature is double temp) body["temperature"] = temp;

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_s.BaseUrl.TrimEnd('/')}/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("x-api-key", _s.ApiKey);
        req.Headers.Add("anthropic-version", ApiVersion);

        var json = await LlmHttp.PostAsync(http, req, "Anthropic", logger, ct);
        var text = new StringBuilder();
        var calls = new List<LlmToolCall>();
        foreach (var block in (json["content"] as JsonArray ?? []).OfType<JsonObject>())
        {
            switch (block["type"]?.GetValue<string>())
            {
                case "text":
                    text.Append(block["text"]?.GetValue<string>());
                    break;
                case "tool_use":
                    calls.Add(new LlmToolCall(
                        block["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N"),
                        block["name"]?.GetValue<string>() ?? "",
                        block["input"] as JsonObject is { } input ? (JsonObject)input.DeepClone() : new JsonObject()));
                    break;
            }
        }

        var usage = json["usage"] is JsonObject u
            ? new LlmUsage(u["input_tokens"]?.GetValue<int>() ?? 0, u["output_tokens"]?.GetValue<int>() ?? 0)
            : null;

        return new LlmResponse(text.Length == 0 ? null : text.ToString(), calls, json["stop_reason"]?.GetValue<string>(), usage);
    }

    /// <summary>轉成 Anthropic 格式：tool 結果放在 user 訊息；相鄰同角色訊息合併（API 要求 user / assistant 交替）。</summary>
    internal static JsonArray BuildMessages(IReadOnlyList<LlmMessage> messages)
    {
        var result = new List<(string Role, JsonArray Content)>();
        foreach (var m in messages)
        {
            var (role, blocks) = m.Role switch
            {
                LlmRole.User => ("user", new JsonArray { new JsonObject { ["type"] = "text", ["text"] = string.IsNullOrEmpty(m.Text) ? " " : m.Text } }),
                LlmRole.Tool => ("user", new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = m.ToolCallId,
                        ["content"] = m.Text ?? "",
                        ["is_error"] = m.IsError,
                    },
                }),
                _ => ("assistant", AssistantBlocks(m)),
            };

            if (result.Count > 0 && result[^1].Role == role)
            {
                foreach (var b in blocks.ToList())
                {
                    blocks.Remove(b);
                    result[^1].Content.Add(b);
                }
            }
            else
            {
                result.Add((role, blocks));
            }
        }

        return new JsonArray(result.Select(r => (JsonNode)new JsonObject { ["role"] = r.Role, ["content"] = r.Content }).ToArray());
    }

    private static JsonArray AssistantBlocks(LlmMessage m)
    {
        var blocks = new JsonArray();
        if (!string.IsNullOrWhiteSpace(m.Text)) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
        foreach (var c in m.ToolCalls ?? [])
            blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = c.Arguments.DeepClone() });
        if (blocks.Count == 0) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = "…" });
        return blocks;
    }
}
