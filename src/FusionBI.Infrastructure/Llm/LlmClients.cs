using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Application.Ai;
using FusionBI.Application.Common;
using FusionBI.Domain.Settings;
using Microsoft.Extensions.Logging;

namespace FusionBI.Infrastructure.Llm;

public sealed class LlmClientFactory(ISettingsStore settings, IHttpClientFactory httpFactory, ILoggerFactory loggerFactory, AzureTokenProvider tokens,
    FusionBI.Application.Uploads.IUserContext user) : ILlmClientFactory
{
    public async Task<ILlmClient?> CreateAsync(CancellationToken ct)
    {
        var s = Resolve((await settings.GetAsync(ct)).Llm);
        // 一般使用者用預設模型；報表管理員、系統管理員可以在 Copilot 切換（伺服器檢查能不能用，不能用就改用預設模型）
        var pick = LlmModels.Pick(s, user.RequestedModel, user.IsAdmin, user.IsReportAdmin);
        if (pick is null) return null;
        // 依使用者選的介面語言，請 AI 用同一種語言回答
        var client = Create(LlmModels.For(s, pick));
        // 事件紀錄：記下這個請求實際用的模型
        if (FusionBI.Application.Audit.AuditScope.Current is { } audit) audit.Model = client.DisplayName;
        return new LanguageAwareLlmClient(client);
    }

    /// <summary>
    /// 展開 ${ENV} 佔位符；金鑰留空時讀取標準環境變數（ANTHROPIC_API_KEY、OPENAI_API_KEY、AZURE_OPENAI_*）。
    /// 設定頁選「不使用」但環境變數有金鑰時，自動啟用對應的供應商（方便 demo）。
    /// </summary>
    public static LlmSettings Resolve(LlmSettings s)
    {
        var r = new LlmSettings
        {
            Provider = s.Provider,
            Temperature = s.Temperature,
            MaxOutputTokens = s.MaxOutputTokens,
            DesignGuide = s.DesignGuide,
            DefaultModel = s.DefaultModel,
            ReportAdminModels = s.ReportAdminModels ?? [],
            AzureOpenAi = new AzureOpenAiSettings
            {
                Endpoint = EnvExpander.ExpandOr(s.AzureOpenAi.Endpoint, "AZURE_OPENAI_ENDPOINT") ?? "",
                ApiKey = EnvExpander.ExpandOr(s.AzureOpenAi.ApiKey, "AZURE_OPENAI_API_KEY"),
                Deployment = EnvExpander.ExpandOr(s.AzureOpenAi.Deployment, "AZURE_OPENAI_DEPLOYMENT") ?? "",
                ApiVersion = EnvExpander.Expand(s.AzureOpenAi.ApiVersion) ?? "2024-10-21",
                ExtraModels = s.AzureOpenAi.ExtraModels ?? [],
            },
            Anthropic = new AnthropicSettings
            {
                ApiKey = EnvExpander.ExpandOr(s.Anthropic.ApiKey, "ANTHROPIC_API_KEY"),
                Model = EnvExpander.Expand(s.Anthropic.Model) ?? "claude-sonnet-5-5",
                BaseUrl = EnvExpander.Expand(s.Anthropic.BaseUrl) ?? "https://api.anthropic.com",
                ExtraModels = s.Anthropic.ExtraModels ?? [],
            },
            AzureFoundry = new AzureFoundrySettings
            {
                Endpoint = EnvExpander.ExpandOr(s.AzureFoundry?.Endpoint, "AZURE_FOUNDRY_ENDPOINT") ?? "",
                Protocol = s.AzureFoundry?.Protocol ?? FoundryProtocol.OpenAiV1,
                Model = EnvExpander.ExpandOr(s.AzureFoundry?.Model, "AZURE_FOUNDRY_MODEL") ?? "",
                AuthMode = s.AzureFoundry?.AuthMode ?? AzureAuthMode.ApiKey,
                ApiKey = EnvExpander.ExpandOr(s.AzureFoundry?.ApiKey, "AZURE_FOUNDRY_API_KEY"),
                TenantId = EnvExpander.Expand(s.AzureFoundry?.TenantId),
                ClientId = EnvExpander.Expand(s.AzureFoundry?.ClientId),
                ClientSecret = EnvExpander.Expand(s.AzureFoundry?.ClientSecret),
                TokenScope = EnvExpander.Expand(s.AzureFoundry?.TokenScope),
                ExtraModels = s.AzureFoundry?.ExtraModels ?? [],
            },
            OpenAi = new OpenAiSettings
            {
                ApiKey = EnvExpander.ExpandOr(s.OpenAi?.ApiKey, "OPENAI_API_KEY"),
                Model = EnvExpander.ExpandOr(s.OpenAi?.Model, "OPENAI_MODEL") ?? OpenAiSettings.DefaultModel,
                BaseUrl = EnvExpander.ExpandOr(s.OpenAi?.BaseUrl, "OPENAI_BASE_URL") ?? OpenAiSettings.DefaultBaseUrl,
                Organization = EnvExpander.ExpandOr(s.OpenAi?.Organization, "OPENAI_ORG_ID"),
                Project = EnvExpander.ExpandOr(s.OpenAi?.Project, "OPENAI_PROJECT_ID"),
                ExtraModels = s.OpenAi?.ExtraModels ?? [],
            },
        };
        if (r.Provider == LlmProvider.None)
        {
            if (r.Anthropic.IsConfigured) r.Provider = LlmProvider.Anthropic;
            else if (r.OpenAi.IsConfigured && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY"))) r.Provider = LlmProvider.OpenAi;
            else if (r.AzureOpenAi.IsConfigured) r.Provider = LlmProvider.AzureOpenAi;
            else if (r.AzureFoundry.IsConfigured && r.AzureFoundry.AuthMode == AzureAuthMode.ApiKey) r.Provider = LlmProvider.AzureFoundry;
        }
        return r;
    }

    public ILlmClient Create(LlmSettings raw)
    {
        var s = Resolve(raw);
        return s.Provider switch
        {
            LlmProvider.AzureOpenAi => new OpenAiChatClient(httpFactory.CreateClient("llm"), s,
                $"{s.AzureOpenAi.Endpoint.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(s.AzureOpenAi.Deployment)}/chat/completions?api-version={Uri.EscapeDataString(s.AzureOpenAi.ApiVersion)}",
                model: null, (req, _) => { req.Headers.Add("api-key", s.AzureOpenAi.ApiKey); return Task.CompletedTask; },
                $"Azure OpenAI（{s.AzureOpenAi.Deployment}）", "Azure OpenAI", loggerFactory.CreateLogger<OpenAiChatClient>()),
            LlmProvider.Anthropic => new AnthropicClient(httpFactory.CreateClient("llm"), s,
                $"{s.Anthropic.BaseUrl.TrimEnd('/')}/v1/messages", s.Anthropic.Model,
                (req, _) => { req.Headers.Add("x-api-key", s.Anthropic.ApiKey); return Task.CompletedTask; },
                $"Anthropic Claude（{s.Anthropic.Model}）", "Anthropic", loggerFactory.CreateLogger<AnthropicClient>()),
            LlmProvider.AzureFoundry => CreateFoundry(s),
            LlmProvider.OpenAi => new OpenAiChatClient(httpFactory.CreateClient("llm"), s,
                OpenAiUrl(s.OpenAi.BaseUrl), s.OpenAi.Model,
                (req, _) =>
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.OpenAi.ApiKey);
                    if (!string.IsNullOrWhiteSpace(s.OpenAi.Organization)) req.Headers.Add("OpenAI-Organization", s.OpenAi.Organization);
                    if (!string.IsNullOrWhiteSpace(s.OpenAi.Project)) req.Headers.Add("OpenAI-Project", s.OpenAi.Project);
                    return Task.CompletedTask;
                },
                $"OpenAI（{s.OpenAi.Model}）", "OpenAI", loggerFactory.CreateLogger<OpenAiChatClient>()),
            _ => throw new LlmNotConfiguredException(),
        };
    }

    private ILlmClient CreateFoundry(LlmSettings s)
    {
        var f = s.AzureFoundry;
        var root = FoundryRoot(f.Endpoint);
        Func<HttpRequestMessage, CancellationToken, Task> auth = f.AuthMode == AzureAuthMode.EntraId
            ? async (req, ct) => req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetTokenAsync(f, ct))
            : f.Protocol == FoundryProtocol.AnthropicMessages
                ? (req, _) => { req.Headers.Add("x-api-key", f.ApiKey); return Task.CompletedTask; }
                : (req, _) => { req.Headers.Add("api-key", f.ApiKey); return Task.CompletedTask; };
        var name = $"Azure AI Foundry（{f.Model}）";
        return f.Protocol == FoundryProtocol.AnthropicMessages
            ? new AnthropicClient(httpFactory.CreateClient("llm"), s, $"{root}/anthropic/v1/messages", f.Model, auth, name, "Azure AI Foundry", loggerFactory.CreateLogger<AnthropicClient>())
            : new OpenAiChatClient(httpFactory.CreateClient("llm"), s, $"{root}/openai/v1/chat/completions", f.Model, auth, name, "Azure AI Foundry", loggerFactory.CreateLogger<OpenAiChatClient>());
    }

    /// <summary>
    /// OpenAI 的 Chat Completions 網址。使用者可能貼上 https://api.openai.com、…/v1 或完整的 …/chat/completions。
    /// </summary>
    internal static string OpenAiUrl(string baseUrl)
    {
        var b = (string.IsNullOrWhiteSpace(baseUrl) ? OpenAiSettings.DefaultBaseUrl : baseUrl).Trim().TrimEnd('/');
        if (!Uri.TryCreate(b, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new LlmProviderException("OpenAI API 網址不是有效網址，例如 https://api.openai.com/v1");
        if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
        // 只填主機（https://api.openai.com）時補上 /v1
        if (uri.AbsolutePath is "" or "/") b += "/v1";
        return b + "/chat/completions";
    }

    /// <summary>
    /// 使用者可能貼上資源網址、/models、/openai/v1、/anthropic 或專案網址（/api/projects/…），一律取到資源根網址。
    /// </summary>
    internal static string FoundryRoot(string endpoint)
    {
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new LlmProviderException("Azure AI Foundry 端點不是有效網址，例如 https://contoso.services.ai.azure.com");
        return uri.GetLeftPart(UriPartial.Authority);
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

/// <summary>
/// OpenAI Chat Completions 協定（含 function calling）：Azure OpenAI 的 deployments 路由，
/// 以及 Foundry 的 /openai/v1（部署名稱放在 model 欄位）。
/// </summary>
public sealed class OpenAiChatClient(
    HttpClient http, LlmSettings settings, string url, string? model,
    Func<HttpRequestMessage, CancellationToken, Task> authorize, string displayName, string provider,
    ILogger<OpenAiChatClient> logger) : ILlmClient
{
    public string DisplayName => displayName;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct) =>
        await ForcedTool.CompleteAsync(request, model ?? displayName, SendAsync, logger, ct);

    private async Task<LlmResponse> SendAsync(LlmRequest request, bool forced, CancellationToken ct)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.System } };
        foreach (var m in request.Messages)
        {
            switch (m.Role)
            {
                case LlmRole.User when m.Images is { Count: > 0 }:
                    var parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = m.Text ?? "" } };
                    foreach (var img in m.Images)
                        parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = img.DataUrl, ["detail"] = "high" } });
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
                    break;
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
        if (model is not null) body["model"] = model;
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
            body["tool_choice"] = forced && request.ForceTool is not null
                ? new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = request.ForceTool } }
                : "auto";
        }
        if (settings.Temperature is double temp) body["temperature"] = temp;

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        await authorize(req, ct);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var json = await LlmHttp.PostAsync(http, req, provider, logger, ct);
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

/// <summary>Anthropic Messages 協定（含 tool use）：Anthropic 直連，以及 Foundry 上的 Claude（/anthropic/v1/messages）。</summary>
public sealed class AnthropicClient(
    HttpClient http, LlmSettings settings, string url, string model,
    Func<HttpRequestMessage, CancellationToken, Task> authorize, string displayName, string provider,
    ILogger<AnthropicClient> logger) : ILlmClient
{
    private const string ApiVersion = "2023-06-01";

    public string DisplayName => displayName;

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct) =>
        await ForcedTool.CompleteAsync(request, model, SendAsync, logger, ct);

    /// <summary>輸出長度用完（常見於會先思考的模型）時自動放寬到這個上限再試一次。</summary>
    private const int RaisedMaxTokens = 32000;

    private async Task<LlmResponse> SendAsync(LlmRequest request, bool forced, CancellationToken ct)
    {
        var response = await SendOnceAsync(request, forced, settings.MaxOutputTokens, ct);
        if (response.StopReason == "max_tokens" && response.ToolCalls.Count == 0 && settings.MaxOutputTokens < RaisedMaxTokens)
        {
            logger.LogInformation("模型 {Model} 的輸出長度用完（{Max} tokens），放寬到 {Raised} 再試一次", model, settings.MaxOutputTokens, RaisedMaxTokens);
            response = await SendOnceAsync(request, forced, RaisedMaxTokens, ct);
        }
        return response;
    }

    private async Task<LlmResponse> SendOnceAsync(LlmRequest request, bool forced, int maxTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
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
            body["tool_choice"] = forced && request.ForceTool is not null
                ? new JsonObject { ["type"] = "tool", ["name"] = request.ForceTool }
                : new JsonObject { ["type"] = "auto" };
        }
        if (settings.Temperature is double temp) body["temperature"] = temp;

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        await authorize(req, ct);
        req.Headers.Add("anthropic-version", ApiVersion);

        var json = await LlmHttp.PostAsync(http, req, provider, logger, ct);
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

        return new LlmResponse(text.Length == 0 ? null : text.ToString(), calls, json["stop_reason"]?.GetValue<string>(), usage,
            json["content"] is JsonArray raw ? (JsonArray)raw.DeepClone() : null);
    }

    /// <summary>轉成 Anthropic 格式：tool 結果放在 user 訊息；相鄰同角色訊息合併（API 要求 user / assistant 交替）。</summary>
    internal static JsonArray BuildMessages(IReadOnlyList<LlmMessage> messages)
    {
        var result = new List<(string Role, JsonArray Content)>();
        foreach (var m in messages)
        {
            var (role, blocks) = m.Role switch
            {
                LlmRole.User => ("user", UserBlocks(m)),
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

    private static JsonArray UserBlocks(LlmMessage m)
    {
        var blocks = new JsonArray();
        // 圖片放在文字前面（Anthropic 建議的順序）
        foreach (var img in m.Images ?? [])
            blocks.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = img.MediaType, ["data"] = img.Base64 },
            });
        blocks.Add(new JsonObject { ["type"] = "text", ["text"] = string.IsNullOrEmpty(m.Text) ? " " : m.Text });
        return blocks;
    }

    private static JsonArray AssistantBlocks(LlmMessage m)
    {
        if (m.Raw is { Count: > 0 }) return RawBlocks(m);
        var blocks = new JsonArray();
        if (!string.IsNullOrWhiteSpace(m.Text)) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
        foreach (var c in m.ToolCalls ?? [])
            blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = c.Arguments.DeepClone() });
        if (blocks.Count == 0) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = "…" });
        return blocks;
    }

    /// <summary>
    /// 原樣送回模型的回覆（思考區塊必須保留且排在最前面）。只留下有回覆結果的 tool_use；
    /// 由文字中的 JSON 轉成的工具呼叫（模型沒有真的呼叫）補成 tool_use 區塊。
    /// </summary>
    internal static JsonArray RawBlocks(LlmMessage m)
    {
        var ids = (m.ToolCalls ?? []).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var blocks = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in m.Raw!.OfType<JsonObject>())
        {
            var type = b["type"]?.GetValue<string>();
            if (type == "tool_use")
            {
                var id = b["id"]?.GetValue<string>() ?? "";
                if (!ids.Contains(id)) continue;
                seen.Add(id);
            }
            else if (type is not ("thinking" or "redacted_thinking" or "text")) continue;
            blocks.Add(b.DeepClone());
        }
        foreach (var c in (m.ToolCalls ?? []).Where(c => !seen.Contains(c.Id)))
            blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = c.Arguments.DeepClone() });
        if (blocks.Count == 0) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = "…" });
        return blocks;
    }
}

/// <summary>
/// 強制呼叫指定工具（tool_choice）的相容處理：有些模型（例如開啟延伸思考的 Claude、部分推理模型）不接受強制指定工具。
/// 被拒絕後記住這個模型，改用 auto，並在系統提示要求一定要呼叫；只回文字時再提醒一次。
/// </summary>
internal static class ForcedTool
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Unsupported = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsUnsupportedError(LlmProviderException ex) =>
        ex.Message.Contains("tool_choice", StringComparison.OrdinalIgnoreCase);

    public static async Task<LlmResponse> CompleteAsync(
        LlmRequest request, string model, Func<LlmRequest, bool, CancellationToken, Task<LlmResponse>> send, ILogger logger, CancellationToken ct)
    {
        if (request.ForceTool is null || request.Tools.Count == 0) return await send(request, false, ct);
        if (!Unsupported.ContainsKey(model))
        {
            try
            {
                return await send(request, true, ct);
            }
            catch (LlmProviderException ex) when (IsUnsupportedError(ex))
            {
                Unsupported[model] = true;
                logger.LogInformation("模型 {Model} 不支援強制指定工具，改用 auto 並在提示中要求呼叫 {Tool}", model, request.ForceTool);
            }
        }

        var nudged = request with { System = request.System + $"\n\n## 回覆方式\n你必須呼叫 {request.ForceTool} 工具提交結果，不要只用文字回答。" };
        var response = Recover(await send(nudged, false, ct), request.ForceTool);
        if (response.ToolCalls.Any(c => c.Name == request.ForceTool)) return response;
        var retry = nudged with
        {
            Messages = [.. nudged.Messages,
                new LlmMessage(LlmRole.Assistant, string.IsNullOrWhiteSpace(response.Text) ? "（沒有內容）" : response.Text, [], Raw: response.Raw),
                LlmMessage.User($"請呼叫 {request.ForceTool} 工具提交完整結果（用工具的參數，不要只用文字回答）。")],
        };
        return Recover(await send(retry, false, ct), request.ForceTool);
    }

    /// <summary>模型沒有呼叫工具、而是把結果寫成 JSON 文字時，把那段 JSON 當成工具參數。</summary>
    internal static LlmResponse Recover(LlmResponse response, string tool)
    {
        if (response.ToolCalls.Any(c => c.Name == tool) || string.IsNullOrWhiteSpace(response.Text)) return response;
        var text = response.Text;
        var fence = System.Text.RegularExpressions.Regex.Match(text, @"```(?:json)?\s*(\{[\s\S]*\})\s*```");
        var candidate = fence.Success ? fence.Groups[1].Value : null;
        if (candidate is null)
        {
            var start = text.IndexOf('{');
            var end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return response;
            candidate = text[start..(end + 1)];
        }
        try
        {
            if (JsonNode.Parse(candidate) is not JsonObject args || args.Count == 0) return response;
            var call = new LlmToolCall("toolu_text_" + Guid.NewGuid().ToString("N")[..16], tool, args);
            return response with { ToolCalls = [.. response.ToolCalls, call] };
        }
        catch (System.Text.Json.JsonException)
        {
            return response;
        }
    }

    /// <summary>測試用：清除記住的模型。</summary>
    internal static void Reset() => Unsupported.Clear();
}
