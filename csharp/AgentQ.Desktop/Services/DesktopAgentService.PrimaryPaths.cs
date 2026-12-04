using System.Text;
using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Tools;

namespace AgentQ.Desktop.Services;

// Deterministic Desktop primary paths that SendAsync tries before the model tool loop.
// Each method records its decision diagnostic, and returns the final turn output when it
// handled the turn or null when the model loop should run.
public sealed partial class DesktopAgentService
{
    private async Task<string?> TryRunLocalServerPrimaryAsync(
        ProviderConfiguration config,
        string userText,
        AgentWorkMode workMode,
        TurnContext turn,
        bool desktopPrimaryExecutionEnabled,
        IPermissionEnforcer enforcer,
        DesktopToolCallbacks? toolCallbacks,
        Action<string>? onDelta,
        StringBuilder builder,
        List<FileChangeRecord> fileChanges,
        List<string> executedCommands,
        List<ToolReplayEntry> replayEntries,
        int executedToolCount,
        CancellationToken ct)
    {
        var effectiveWorkspaceRoot = turn.EffectiveWorkspaceRoot;
        var turnTraceId = turn.TurnTraceId;
        var turnIntent = turn.TurnIntent;
        var taskContract = turn.TaskContract;
        var touchedLessonsCount = turn.TouchedLessons.Count;
        var shouldExecuteLocalServerDirectly = desktopPrimaryExecutionEnabled &&
            taskContract.IsActionable &&
            ShouldExecuteLocalServerDirectly(taskContract, workMode);
        RecordDiagnostic(
            "local_server_direct_decision",
            effectiveWorkspaceRoot,
            config,
            $"shouldExecute={shouldExecuteLocalServerDirectly}; desktopPrimaryExecutionEnabled={desktopPrimaryExecutionEnabled}; intent={turnIntent.Type}; concrete={turnIntent.IsConcreteEnough}; taskContract={taskContract.Intent}; actionable={taskContract.IsActionable}; workMode={workMode}");
        if (!shouldExecuteLocalServerDirectly)
        {
            return null;
        }

        toolCallbacks?.OnRunStep?.Invoke(
            AgentRunState.Planning,
            "Local server mode",
            "AgentQ Desktop will manage the local development server directly from the task contract.");
        var localServerSummary = string.Empty;
        var localServerSucceeded = false;
        if (taskContract.Intent == TaskContractIntent.StopLocalServer)
        {
            var stopResult = await _localServerService.StopAsync(
                effectiveWorkspaceRoot,
                enforcer,
                toolCallbacks,
                ct);
            localServerSucceeded = stopResult.Succeeded;
            localServerSummary = BuildLocalServerStopSummary(stopResult);
            toolCallbacks?.OnLocalServerChanged?.Invoke(new DesktopLocalServerState(
                IsRunning: false,
                Url: stopResult.Url,
                Command: string.Empty,
                ProcessId: stopResult.ProcessId,
                ReusedExisting: false,
                Message: stopResult.Message));
        }
        else
        {
            var localServerResult = await _localServerService.StartAsync(
                effectiveWorkspaceRoot,
                enforcer,
                toolCallbacks,
                ct);
            if (!string.IsNullOrWhiteSpace(localServerResult.Command))
            {
                executedCommands.Add(localServerResult.Command);
            }

            localServerSucceeded = localServerResult.Succeeded;
            localServerSummary = BuildLocalServerSummary(localServerResult);
            toolCallbacks?.OnLocalServerChanged?.Invoke(new DesktopLocalServerState(
                IsRunning: localServerResult.Succeeded,
                Url: localServerResult.Url,
                Command: localServerResult.Command,
                ProcessId: localServerResult.ProcessId,
                ReusedExisting: localServerResult.ReusedExisting,
                Message: localServerResult.Message));
        }

        builder.Clear();
        builder.Append(localServerSummary);
        onDelta?.Invoke(localServerSummary);
        _messages.Add(ChatMessage.AssistantText(localServerSummary));
        if (localServerSucceeded)
        {
            await _executionLessonMemoryService.RecordContractSuccessAsync(effectiveWorkspaceRoot, taskContract, ct);
        }
        else
        {
            await _executionLessonMemoryService.RecordContractFailureAsync(effectiveWorkspaceRoot, taskContract, userText, localServerSummary, ct);
        }

        ReportConfidence(
            builder.ToString(),
            executedToolCount,
            fileChanges,
            executedCommands,
            [],
            touchedLessonsCount,
            replayEntries,
            toolCallbacks);
        RecordDiagnostic(
            "turn_completed",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; path=local_server_direct; succeeded={localServerSucceeded}; outputPreview=\"{DesktopPromptBuilder.Truncate(builder.ToString().ReplaceLineEndings(" "), 900)}\"; executedCommands={executedCommands.Count}; fileChanges={fileChanges.Count}; replayEntries={replayEntries.Count}");
        await SaveReplayAsync(effectiveWorkspaceRoot, config, userText, replayEntries, toolCallbacks, ct);
        return builder.ToString();
    }

    private async Task<string?> TryRunSafeScaffoldPrimaryAsync(
        ProviderConfiguration config,
        string userText,
        AgentWorkMode workMode,
        TurnContext turn,
        bool desktopPrimaryExecutionEnabled,
        ToolRegistry toolRegistry,
        IPermissionEnforcer enforcer,
        DesktopToolCallbacks? toolCallbacks,
        Action<string>? onDelta,
        StringBuilder builder,
        List<FileChangeRecord> fileChanges,
        List<string> executedCommands,
        List<ToolReplayEntry> replayEntries,
        Dictionary<string, int> editFailureTracker,
        int executedToolCount,
        CancellationToken ct)
    {
        var effectiveWorkspaceRoot = turn.EffectiveWorkspaceRoot;
        var turnTraceId = turn.TurnTraceId;
        var turnIntent = turn.TurnIntent;
        var projectScaffoldPlan = turn.ProjectScaffoldPlan;
        var projectMemory = turn.ProjectMemory;
        var touchedLessonsCount = turn.TouchedLessons.Count;
        var shouldExecuteSafeScaffoldDirectly = desktopPrimaryExecutionEnabled &&
            turnIntent.AllowsDeterministicExecution &&
            ShouldExecuteSafeScaffoldDirectly(projectScaffoldPlan, workMode);
        RecordDiagnostic(
            "safe_scaffold_direct_decision",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; shouldExecute={shouldExecuteSafeScaffoldDirectly}; desktopPrimaryExecutionEnabled={desktopPrimaryExecutionEnabled}; intent={turnIntent.Type}; concrete={turnIntent.IsConcreteEnough}; greenfield={projectScaffoldPlan.IsGreenfieldRequest}; canProceed={projectScaffoldPlan.CanProceed}; planId={SafeValue(projectScaffoldPlan.PlanId)}; planHashPresent={!string.IsNullOrWhiteSpace(projectScaffoldPlan.PlanHash)}; workMode={workMode}");
        if (!shouldExecuteSafeScaffoldDirectly)
        {
            return null;
        }

        toolCallbacks?.OnRunStep?.Invoke(
            AgentRunState.Planning,
            "Safe scaffold mode",
            "Approved scaffold creation will be executed by AgentQ Desktop instead of relying on the model to call scaffold tools.");
        var scaffoldSummary = await ExecutePreparedProjectScaffoldPrimaryAsync(
            projectScaffoldPlan,
            toolRegistry,
            enforcer,
            toolCallbacks,
            effectiveWorkspaceRoot,
            workMode,
            fileChanges,
            executedCommands,
            replayEntries,
            editFailureTracker,
            ct);
        RecordDiagnostic(
            "safe_scaffold_primary_result",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; summary=\"{DesktopPromptBuilder.Truncate(scaffoldSummary.ReplaceLineEndings(" "), 600)}\"; fileChanges={fileChanges.Count}; executedCommands={executedCommands.Count}; replayEntries={replayEntries.Count}");
        builder.Clear();
        builder.Append(scaffoldSummary);
        onDelta?.Invoke(scaffoldSummary);
        _messages.Add(ChatMessage.AssistantText(scaffoldSummary));
        var verificationPlans = ReportVerificationPlans(fileChanges, executedCommands, projectMemory, toolCallbacks);
        ReportConfidence(
            builder.ToString(),
            executedToolCount,
            fileChanges,
            executedCommands,
            verificationPlans,
            touchedLessonsCount,
            replayEntries,
            toolCallbacks);
        toolCallbacks?.OnRunStep?.Invoke(
            AgentRunState.Done,
            "Run complete",
            "Safe scaffold mode finished after deterministic project creation.");
        RecordDiagnostic(
            "turn_completed",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; path=safe_scaffold_direct; outputPreview=\"{DesktopPromptBuilder.Truncate(builder.ToString().ReplaceLineEndings(" "), 900)}\"; executedCommands={executedCommands.Count}; fileChanges={fileChanges.Count}; replayEntries={replayEntries.Count}");
        await SaveReplayAsync(effectiveWorkspaceRoot, config, userText, replayEntries, toolCallbacks, ct);
        return builder.ToString();
    }
}
