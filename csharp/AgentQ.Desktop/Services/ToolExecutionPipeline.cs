using System.IO;
using System.Text.Json;
using AgentQ.Core.Models;
using AgentQ.Tools;

namespace AgentQ.Desktop.Services;

/// <summary>
/// Mutable state one model turn's tool calls write into: what changed, which commands ran and
/// the replay log. The caller owns the lists and reads them after the turn.
/// </summary>
public sealed class ToolExecutionContext
{
    public required ToolRegistry Registry { get; init; }

    public required IPermissionEnforcer PermissionEnforcer { get; init; }

    public required string WorkspaceRoot { get; init; }

    public AgentWorkMode WorkMode { get; init; } = AgentWorkMode.Coding;

    public DesktopToolCallbacks? Callbacks { get; init; }

    public string TraceId { get; init; } = string.Empty;

    public List<FileChangeRecord> FileChanges { get; } = [];

    public List<string> ExecutedCommands { get; } = [];

    public List<ToolReplayEntry> ReplayEntries { get; } = [];
}

/// <summary>
/// Runs the tool calls of one model turn for the model-driven AgentLoop. Each call is checked
/// against the permission policy, file mutations are snapshotted and recorded, long output is
/// cut and saved to disk, and every outcome (including refusals) goes back to the model as a
/// tool result so it can decide what to do next. Unlike the legacy loop it applies no
/// intent, task-contract or repeat-call heuristics.
/// </summary>
public sealed class ToolExecutionPipeline
{
    private readonly FileMutationSnapshotService _snapshotService;
    private readonly DesktopDiagnosticsService _diagnostics;

    public ToolExecutionPipeline(FileMutationSnapshotService snapshotService, DesktopDiagnosticsService diagnostics)
    {
        _snapshotService = snapshotService;
        _diagnostics = diagnostics;
    }

    public async Task<List<ChatContent>> ExecuteAsync(
        IReadOnlyList<ChatContent> toolUses,
        ToolExecutionContext context,
        CancellationToken ct)
    {
        var results = new List<ChatContent>();
        using (new WorkspaceRootEnvironmentScope(context.WorkspaceRoot))
        {
            foreach (var toolUse in toolUses)
            {
                results.Add(await ExecuteOneAsync(toolUse, context, ct));
            }
        }

        return results;
    }

    private async Task<ChatContent> ExecuteOneAsync(ChatContent toolUse, ToolExecutionContext context, CancellationToken ct)
    {
        var toolName = toolUse.ToolName ?? string.Empty;
        var toolId = toolUse.ToolId ?? string.Empty;
        var callbacks = context.Callbacks;

        var tool = context.Registry.Get(toolName);
        if (tool == null)
        {
            return Refuse(context, toolName, toolId, "{}", "tool_lookup_failed", $"Tool not found: {toolName}");
        }

        if (!DesktopToolInputParser.TryParse(toolUse.ToolInput, out var input, out var parseError))
        {
            var rawInput = toolUse.ToolInput?.ToString() ?? string.Empty;
            return Refuse(context, tool.Name, toolId, rawInput, "tool_input_invalid", parseError);
        }

        var inputJson = JsonSerializer.Serialize(input, new JsonSerializerOptions { WriteIndented = true });
        Record(context, "tool_use_received", $"tool={tool.Name}; toolId={toolId}; inputPreview=\"{Preview(inputJson, 700)}\"");
        DesktopAgentService.TrackExecutedCommand(tool.Name, input, context.ExecutedCommands);
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(tool.Name, input, context.WorkspaceRoot);
        if (!string.IsNullOrWhiteSpace(evidence))
        {
            callbacks?.OnRunStep?.Invoke(AgentRunState.RunningTool, $"Evidence: {tool.Name}", evidence);
        }

        if (tool.RequiresPermission &&
            !await DesktopAgentService.RequestToolPermissionAsync(tool, inputJson, context.WorkMode, context.WorkspaceRoot, context.PermissionEnforcer, callbacks))
        {
            callbacks?.OnPermissionDenied?.Invoke(tool.Name);
            Record(context, "tool_permission_denied", $"tool={tool.Name}; workMode={context.WorkMode}");
            context.ReplayEntries.Add(DesktopAgentService.CreateReplayEntry(tool.Name, toolId, inputJson, "Permission denied by user", isError: true, DateTime.UtcNow));
            return ChatContent.CreateToolResult(toolId, "Permission denied by user", true);
        }

        callbacks?.OnToolExecution?.Invoke(tool.Name);
        var startedAt = DateTime.UtcNow;
        try
        {
            var snapshot = await DesktopAgentService.CaptureFileSnapshotAsync(tool.Name, input, context.WorkspaceRoot, ct);
            var result = await tool.ExecuteAsync(input, ct);
            result = await DesktopSearchRetryService.ApplySearchRetriesAsync(
                tool,
                input,
                result,
                detail => callbacks?.OnRunStep?.Invoke(AgentRunState.GatheringContext, "Evidence: search retry", detail),
                ct);
            Record(context, result.IsError ? "tool_execution_failed" : "tool_execution_completed", $"tool={tool.Name}; toolId={toolId}; resultPreview=\"{Preview(result.Content, 900)}\"");

            if (result.IsError)
            {
                callbacks?.OnToolError?.Invoke(tool.Name, result.Content);
            }
            else
            {
                callbacks?.OnToolOutput?.Invoke(tool.Name, result.Content);
                if (ShellVerificationResultDetector.TryCreate(tool.Name, input, result.Content, out var verification))
                {
                    callbacks?.OnVerificationResult?.Invoke(verification);
                    callbacks?.OnRunStep?.Invoke(AgentRunState.Verifying, $"Verification passed: {verification.Title}", verification.Summary);
                }

                var change = await BuildFileChangeRecordAsync(snapshot, context.WorkspaceRoot, ct);
                if (change != null)
                {
                    AddFileChange(context, tool.Name, change);
                }

                await RecordScaffoldFileChangesAsync(context, tool.Name, result.Content, ct);
            }

            var content = DesktopAgentService.TruncateToolResult(result.Content, context.WorkspaceRoot, out var wasTruncated, out var savedPath);
            if (wasTruncated)
            {
                var saved = string.IsNullOrWhiteSpace(savedPath) ? "Full output could not be saved." : $"Full output saved to {savedPath}.";
                callbacks?.OnToolOutput?.Invoke(tool.Name, $"Tool result was truncated to {DesktopAgentService.MaxToolResultChars} chars before being sent back to the model. {saved}");
            }

            context.ReplayEntries.Add(DesktopAgentService.CreateReplayEntry(tool.Name, toolId, inputJson, result.Content, result.IsError, startedAt));
            return ChatContent.CreateToolResult(toolId, content, result.IsError);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var message = $"Error: {ex.Message}";
            Record(context, "tool_execution_exception", $"tool={tool.Name}; toolId={toolId}; exception={ex.GetType().Name}; message=\"{Preview(ex.Message, 700)}\"");
            callbacks?.OnRunStep?.Invoke(AgentRunState.Failed, $"Tool failed: {tool.Name}", message);
            callbacks?.OnToolError?.Invoke(tool.Name, message);
            context.ReplayEntries.Add(DesktopAgentService.CreateReplayEntry(tool.Name, toolId, inputJson, message, isError: true, startedAt));
            return ChatContent.CreateToolResult(toolId, message, true);
        }
    }

    private ChatContent Refuse(ToolExecutionContext context, string toolName, string toolId, string inputJson, string eventType, string message)
    {
        Record(context, eventType, $"tool={toolName}; toolId={toolId}; message=\"{Preview(message, 500)}\"");
        context.Callbacks?.OnToolError?.Invoke(toolName, message);
        context.ReplayEntries.Add(DesktopAgentService.CreateReplayEntry(toolName, toolId, inputJson, message, isError: true, DateTime.UtcNow));
        return ChatContent.CreateToolResult(toolId, message, true);
    }

    private async Task<FileChangeRecord?> BuildFileChangeRecordAsync(FileSnapshot? snapshot, string workspaceRoot, CancellationToken ct)
    {
        if (snapshot == null)
        {
            return null;
        }

        var after = await DesktopAgentService.ReadSnapshotTextAsync(snapshot.FullPath, ct);
        if (string.Equals(snapshot.Before, after, StringComparison.Ordinal))
        {
            return null;
        }

        var relativePath = Path.GetRelativePath(workspaceRoot, snapshot.FullPath).Replace('\\', '/');
        var existsAfter = File.Exists(snapshot.FullPath) && !Directory.Exists(snapshot.FullPath);
        var snapshotPath = await _snapshotService.SaveAsync(
            new FileMutationSnapshot
            {
                WorkspaceRoot = workspaceRoot,
                Path = snapshot.FullPath,
                RelativePath = relativePath,
                ExistedBefore = snapshot.ExistedBefore,
                ExistsAfter = existsAfter,
                Before = snapshot.Before,
                After = after
            },
            ct);

        return new FileChangeRecord
        {
            Path = snapshot.FullPath,
            RelativePath = relativePath,
            ExistedBefore = snapshot.ExistedBefore,
            Before = snapshot.Before,
            After = after,
            SnapshotPath = snapshotPath,
            DiffLines = LineDiffBuilder.Build(snapshot.Before, after)
        };
    }

    // create_project_scaffold writes several files in one call; record each one it reports.
    private async Task RecordScaffoldFileChangesAsync(ToolExecutionContext context, string toolName, string toolResult, CancellationToken ct)
    {
        if (!string.Equals(toolName, "create_project_scaffold", StringComparison.Ordinal))
        {
            return;
        }

        foreach (var relativePath in DesktopAgentService.ExtractProjectScaffoldCreatedFiles(toolResult))
        {
            if (!DesktopAgentService.TryResolveWorkspaceFile(relativePath, context.WorkspaceRoot, out var fullPath) ||
                !File.Exists(fullPath) ||
                Directory.Exists(fullPath))
            {
                continue;
            }

            var change = await BuildFileChangeRecordAsync(new FileSnapshot(fullPath, false, string.Empty), context.WorkspaceRoot, ct);
            if (change != null)
            {
                AddFileChange(context, toolName, change);
            }
        }
    }

    private void AddFileChange(ToolExecutionContext context, string toolName, FileChangeRecord change)
    {
        context.FileChanges.Add(change);
        Record(context, "file_change_recorded", $"tool={toolName}; relativePath={change.RelativePath}; summary=\"{Preview(change.Summary, 500)}\"");
        context.Callbacks?.OnRunStep?.Invoke(AgentRunState.RecordingChanges, "Evidence: file changed", $"{change.RelativePath} ({change.Summary})");
        context.Callbacks?.OnFileChanged?.Invoke(change);
    }

    private void Record(ToolExecutionContext context, string eventType, string detail)
    {
        var trace = string.IsNullOrWhiteSpace(context.TraceId) ? "(none)" : context.TraceId;
        _diagnostics.Record(eventType, $"trace={trace}; {detail}", context.WorkspaceRoot, string.Empty, string.Empty);
    }

    private static string Preview(string value, int maxChars) =>
        DesktopPromptBuilder.Truncate(value.ReplaceLineEndings(" "), maxChars);
}
