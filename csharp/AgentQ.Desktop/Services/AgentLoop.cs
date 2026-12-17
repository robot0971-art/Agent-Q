using System.Text;
using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Tools;

namespace AgentQ.Desktop.Services;

public enum AgentLoopStopReason
{
    Completed,
    MaxSteps,
    EmptyResponse,
    Cancelled
}

public sealed record AgentLoopRequest(
    ILlmProvider Provider,
    ProviderConfiguration Config,
    ToolRegistry Registry,
    string UserText,
    string WorkspaceRoot,
    AgentWorkMode WorkMode,
    IPermissionEnforcer PermissionEnforcer,
    DesktopToolCallbacks? Callbacks = null,
    Action<string>? OnDelta = null,
    int MaxSteps = AgentLoop.DefaultMaxSteps,
    string? ExtraInstructions = null,
    ChatMessage? UserMessage = null);

public sealed record AgentLoopResult(
    string FinalText,
    IReadOnlyList<FileChangeRecord> FileChanges,
    IReadOnlyList<string> ExecutedCommands,
    IReadOnlyList<ToolReplayEntry> ReplayEntries,
    AgentLoopStopReason StopReason);

/// <summary>
/// Model-driven agent loop: send the conversation, run the tool calls the model asks for, feed
/// the results back, and stop when the model answers without a tool call. There is no intent
/// classification, task contract or answer-text guard; the model decides what to do and the
/// ToolExecutionPipeline enforces permissions and records changes.
/// </summary>
public sealed class AgentLoop
{
    public const int DefaultMaxSteps = 40;
    public const string EmptyResponseMessage =
        "Model response was empty. Please retry, or switch to a different model/provider if this repeats.";

    private const int CompactionTokenBudget = 80_000;
    private const int StepExtension = 30;

    private readonly ToolExecutionPipeline _pipeline;
    private readonly ConversationCompactor _compactor;
    private readonly List<ChatMessage> _messages = [];

    public AgentLoop(ToolExecutionPipeline pipeline, ConversationCompactor? compactor = null)
    {
        _pipeline = pipeline;
        _compactor = compactor ?? new ConversationCompactor();
    }

    public IReadOnlyList<ChatMessage> Messages => _messages;

    public void ClearConversation() => _messages.Clear();

    public async Task<AgentLoopResult> RunAsync(AgentLoopRequest request, CancellationToken ct)
    {
        var context = new ToolExecutionContext
        {
            Registry = request.Registry,
            PermissionEnforcer = request.PermissionEnforcer,
            WorkspaceRoot = request.WorkspaceRoot,
            WorkMode = request.WorkMode,
            Callbacks = request.Callbacks,
            TraceId = Guid.NewGuid().ToString("N")[..8]
        };
        var callbacks = request.Callbacks;
        var systemPrompt = AgentSystemPrompt.Build(
            request.WorkspaceRoot,
            request.WorkMode,
            AgentSystemPrompt.LoadProjectInstructions(request.WorkspaceRoot),
            request.ExtraInstructions);
        var tools = request.Registry.GetToolDefinitions()
            .Select(tool => new ToolDefinition { Name = tool.Name, Description = tool.Description, InputSchema = tool.InputSchema })
            .ToList();

        var historyStart = _messages.Count;
        _messages.Add(request.UserMessage ?? ChatMessage.UserText(request.UserText));
        var maxSteps = Math.Max(1, request.MaxSteps);
        var finalText = new StringBuilder();

        try
        {
            for (var step = 1; ; step++)
            {
                if (step > maxSteps)
                {
                    if (callbacks?.OnRequestExtendSteps?.Invoke(maxSteps) == true)
                    {
                        maxSteps += StepExtension;
                    }
                    else
                    {
                        finalText.Append($"Reached the maximum of {maxSteps} tool steps. Ask me to continue if you want me to keep going.");
                        _messages.Add(ChatMessage.AssistantText(finalText.ToString()));
                        return Finish(context, finalText, AgentLoopStopReason.MaxSteps);
                    }
                }

                callbacks?.OnRunStep?.Invoke(AgentRunState.Generating, $"Model turn {step}", "Waiting for assistant output or tool calls.");
                var compacted = _compactor.Compact(_messages, CompactionTokenBudget);
                if (!ReferenceEquals(compacted, _messages))
                {
                    _messages.Clear();
                    _messages.AddRange(compacted);
                    historyStart = 0;
                }

                var turn = await StreamTurnAsync(request, systemPrompt, tools, ct);
                if (turn.AssistantContent.Count > 0)
                {
                    _messages.Add(new ChatMessage { Role = ChatRole.Assistant, Content = turn.AssistantContent });
                }

                if (turn.ToolUses.Count == 0)
                {
                    if (string.IsNullOrWhiteSpace(turn.Text))
                    {
                        finalText.Append(EmptyResponseMessage);
                        return Finish(context, finalText, AgentLoopStopReason.EmptyResponse);
                    }

                    finalText.Append(turn.Text);
                    return Finish(context, finalText, AgentLoopStopReason.Completed);
                }

                var results = await _pipeline.ExecuteAsync(turn.ToolUses, context, ct);
                _messages.Add(new ChatMessage { Role = ChatRole.User, Content = results });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Drop this run's partial messages so history never holds a tool call without its result.
            if (historyStart <= _messages.Count)
            {
                _messages.RemoveRange(historyStart, _messages.Count - historyStart);
            }

            return Finish(context, finalText, AgentLoopStopReason.Cancelled);
        }
    }

    private static AgentLoopResult Finish(ToolExecutionContext context, StringBuilder finalText, AgentLoopStopReason reason) =>
        new(finalText.ToString(), context.FileChanges, context.ExecutedCommands, context.ReplayEntries, reason);

    private async Task<LoopTurn> StreamTurnAsync(
        AgentLoopRequest request,
        string systemPrompt,
        List<ToolDefinition> tools,
        CancellationToken ct)
    {
        var chat = new ChatContext
        {
            Model = string.IsNullOrWhiteSpace(request.Config.Model) ? request.Provider.DefaultModel : request.Config.Model,
            SystemPrompt = systemPrompt,
            Messages = _messages.ToList(),
            MaxTokens = request.Config.MaxTokens == 0 ? 4096 : request.Config.MaxTokens,
            Stream = true,
            MaxSteps = request.MaxSteps
        };

        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        var toolUses = new List<ChatContent>();
        await foreach (var chunk in request.Provider.GenerateStreamAsync(chat, tools, ct))
        {
            if (!string.IsNullOrEmpty(chunk.TextDelta))
            {
                text.Append(chunk.TextDelta);
                request.OnDelta?.Invoke(chunk.TextDelta);
            }

            if (!string.IsNullOrEmpty(chunk.ReasoningDelta))
            {
                reasoning.Append(chunk.ReasoningDelta);
            }

            if (chunk.Usage != null)
            {
                request.Callbacks?.OnUsage?.Invoke(chunk.Usage);
            }

            if (chunk.ToolUseDelta?.IsComplete == true)
            {
                toolUses.Add(ChatContent.CreateToolUse(
                    chunk.ToolUseDelta.ToolId,
                    chunk.ToolUseDelta.ToolName,
                    chunk.ToolUseDelta.PartialInput ?? "{}"));
            }
        }

        if (reasoning.Length > 0)
        {
            foreach (var toolUse in toolUses)
            {
                toolUse.ReasoningContent = reasoning.ToString();
            }
        }

        var content = new List<ChatContent>();
        if (text.Length > 0)
        {
            content.Add(ChatContent.CreateText(text.ToString()));
        }

        content.AddRange(toolUses);
        return new LoopTurn(text.ToString(), content, toolUses);
    }

    private sealed record LoopTurn(string Text, List<ChatContent> AssistantContent, List<ChatContent> ToolUses);
}
