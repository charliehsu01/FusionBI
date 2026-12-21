using System.Text.Json.Nodes;
using FusionBI.Application.Abstractions;
using FusionBI.Infrastructure.Llm;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FusionBI.UnitTests;

public class ForcedToolTests
{
    private static readonly LlmRequest Request = new("系統", [LlmMessage.User("做報表")],
        [new LlmToolDefinition("submit_report", "提交", new JsonObject { ["type"] = "object" })], ForceTool: "submit_report");

    private static LlmResponse Text(string t) => new(t, [], "end_turn", null);
    private static LlmResponse Call() => new(null, [new LlmToolCall("c1", "submit_report", new JsonObject())], "tool_use", null);

    [Fact]
    public async Task FallsBackWhenModelRejectsForcedTool()
    {
        var calls = new List<(bool Forced, string System, int Messages)>();
        var replies = new Queue<Func<LlmResponse>>([
            () => throw new LlmProviderException("Anthropic 回應 HTTP 400：tool_choice: type \"tool\" and \"any\" are not supported for this model."),
            () => Text("我先說明一下…"),   // 用 auto 時只回文字
            Call,                          // 提醒後呼叫了工具
        ]);
        Task<LlmResponse> Send(LlmRequest r, bool forced, CancellationToken _)
        {
            calls.Add((forced, r.System, r.Messages.Count));
            return Task.FromResult(replies.Dequeue()());
        }

        var model = "claude-test-" + Guid.NewGuid().ToString("N");
        var result = await ForcedTool.CompleteAsync(Request, model, Send, NullLogger.Instance, CancellationToken.None);

        Assert.Single(result.ToolCalls);
        Assert.Equal(3, calls.Count);
        Assert.True(calls[0].Forced);
        Assert.False(calls[1].Forced);
        Assert.Contains("你必須呼叫 submit_report", calls[1].System);
        Assert.Equal(3, calls[2].Messages); // 原本的 + 模型的文字 + 提醒

        // 第二次：記得這個模型不支援，直接用 auto，不再白白失敗一次
        calls.Clear();
        replies.Enqueue(Call);
        await ForcedTool.CompleteAsync(Request, model, Send, NullLogger.Instance, CancellationToken.None);
        Assert.Single(calls);
        Assert.False(calls[0].Forced);
    }

    [Fact]
    public async Task OtherErrorsAreNotSwallowed()
    {
        Task<LlmResponse> Send(LlmRequest r, bool forced, CancellationToken _) => throw new LlmProviderException("HTTP 401：invalid x-api-key");
        await Assert.ThrowsAsync<LlmProviderException>(() => ForcedTool.CompleteAsync(Request, "m-" + Guid.NewGuid(), Send, NullLogger.Instance, CancellationToken.None));
    }

    [Fact]
    public async Task ForcedToolStillUsedWhenSupported()
    {
        var forcedFlags = new List<bool>();
        Task<LlmResponse> Send(LlmRequest r, bool forced, CancellationToken _) { forcedFlags.Add(forced); return Task.FromResult(Call()); }
        await ForcedTool.CompleteAsync(Request, "gpt-" + Guid.NewGuid(), Send, NullLogger.Instance, CancellationToken.None);
        Assert.Equal([true], forcedFlags.ToArray());
    }

    [Fact]
    public void JsonInTextBecomesToolCall()
    {
        var r = ForcedTool.Recover(Text("好的，以下是規格：\n```json\n{\"id\":\"r1\",\"title\":\"報表\"}\n```"), "submit_report");
        Assert.Single(r.ToolCalls);
        Assert.Equal("r1", r.ToolCalls[0].Arguments["id"]!.GetValue<string>());
        Assert.Empty(ForcedTool.Recover(Text("我需要更多資訊"), "submit_report").ToolCalls);
        Assert.Empty(ForcedTool.Recover(Text("例如 {壞掉的 json"), "submit_report").ToolCalls);
    }

    [Fact]
    public void ThinkingBlocksAreSentBackFirstAndUnchanged()
    {
        var raw = new JsonArray(
            new JsonObject { ["type"] = "thinking", ["thinking"] = "先想想版面", ["signature"] = "sig-123" },
            new JsonObject { ["type"] = "text", ["text"] = "提交規格" },
            new JsonObject { ["type"] = "tool_use", ["id"] = "t1", ["name"] = "submit_report", ["input"] = new JsonObject() },
            new JsonObject { ["type"] = "tool_use", ["id"] = "t2", ["name"] = "other", ["input"] = new JsonObject() });
        var msg = new LlmMessage(LlmRole.Assistant, "提交規格", [new LlmToolCall("t1", "submit_report", new JsonObject())], Raw: raw);
        var blocks = AnthropicClient.RawBlocks(msg);
        Assert.Equal(["thinking", "text", "tool_use"], blocks.Select(b => b!["type"]!.GetValue<string>()).ToArray());
        Assert.Equal("sig-123", blocks[0]!["signature"]!.GetValue<string>());

        // 從文字轉來的工具呼叫（模型沒有真的呼叫）：補一個 tool_use，思考區塊仍在最前面
        var synthetic = new LlmMessage(LlmRole.Assistant, "x", [new LlmToolCall("toolu_text_1", "submit_report", new JsonObject { ["id"] = "r" })], Raw: raw);
        var b2 = AnthropicClient.RawBlocks(synthetic);
        Assert.Equal("thinking", b2[0]!["type"]!.GetValue<string>());
        Assert.Equal("toolu_text_1", b2[^1]!["id"]!.GetValue<string>());
        Assert.Empty(b2.Where(b => b!["id"]?.GetValue<string>() is "t1" or "t2"));
    }
}
