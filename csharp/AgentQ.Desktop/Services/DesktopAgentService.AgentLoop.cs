using System.IO;
using AgentQ.Core.Providers;
using AgentQ.Tools;

namespace AgentQ.Desktop.Services;

public sealed partial class DesktopAgentService
{
    private AgentLoop? _agentLoop;

    public static bool UsesAgentLoopEngine(ProviderConfiguration config) =>
        string.Equals(config.DesktopAgentEngine, "Loop", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs one user turn with the model-driven AgentLoop instead of the legacy SendAsync path.
    /// Returns the final assistant text; file changes, tool output and run steps reach the UI
    /// through the same <see cref="DesktopToolCallbacks"/> as the legacy path.
    /// </summary>
    public async Task<string> SendWithAgentLoopAsync(
        ProviderConfiguration config,
        string userText,
        IReadOnlyList<DesktopAttachment>? attachments = null,
        string? workspaceRoot = null,
        AgentWorkMode workMode = AgentWorkMode.Coding,
        Action<string>? onDelta = null,
        IPermissionEnforcer? permissionEnforcer = null,
        DesktopToolCallbacks? toolCallbacks = null,
        CancellationToken ct = default)
    {
        var effectiveWorkspaceRoot = Path.GetFullPath(
            string.IsNullOrWhiteSpace(workspaceRoot) ? Directory.GetCurrentDirectory() : workspaceRoot);
        var provider = CreateProvider(config, toolCallbacks);
        var registry = CreateToolRegistry(config, effectiveWorkspaceRoot);
        var userMessage = await CreateUserMessageAsync(userText, attachments ?? [], ct);
        _agentLoop ??= new AgentLoop(new ToolExecutionPipeline(_fileMutationSnapshotService, _diagnosticsService), _compactor);

        var result = await _agentLoop.RunAsync(
            new AgentLoopRequest(
                provider,
                config,
                registry,
                userText,
                effectiveWorkspaceRoot,
                workMode,
                permissionEnforcer ?? new DenyByDefaultPermissionEnforcer(),
                toolCallbacks,
                onDelta,
                ResolveMaxToolSteps(config, workMode),
                UserMessage: userMessage),
            ct);

        RecordDiagnostic(
            "agent_loop_completed",
            effectiveWorkspaceRoot,
            config,
            $"stop={result.StopReason}; fileChanges={result.FileChanges.Count}; commands={result.ExecutedCommands.Count}; textChars={result.FinalText.Length}");
        if (result.ReplayEntries.Count > 0)
        {
            await SaveReplayAsync(effectiveWorkspaceRoot, config, userText, result.ReplayEntries.ToList(), toolCallbacks, ct);
        }

        return result.FinalText;
    }
}
