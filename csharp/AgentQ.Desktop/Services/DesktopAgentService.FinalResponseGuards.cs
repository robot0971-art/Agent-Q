using System.Text;
using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Tools;

namespace AgentQ.Desktop.Services;

// Final-answer guards for a model turn that made no tool calls. They decide whether the
// candidate answer is retried (a corrective user message is queued and null is returned so
// the model loop runs another step), replaced (deterministic scaffold or change summary), or
// accepted as the final turn output.
public sealed partial class DesktopAgentService
{
    // The task-contract retry and the no-tool coding retry share one corrective retry per
    // SendAsync turn.
    private sealed class NoToolRetryState
    {
        public bool CorrectiveRetryUsed { get; set; }
    }

    private async Task<string?> HandleNoToolResponseAsync(
        DesktopAssistantTurn response,
        bool bufferTextUntilValidated,
        int step,
        ProviderConfiguration config,
        string userText,
        AgentWorkMode workMode,
        TurnContext turn,
        NoToolRetryState retryState,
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
        var projectMemory = turn.ProjectMemory;
        var taskProfile = turn.TaskProfile;
        var turnIntent = turn.TurnIntent;
        var taskContract = turn.TaskContract;
        var projectScaffoldPlan = turn.ProjectScaffoldPlan;
        var skillToolUseRequired = turn.SkillToolUseRequired;
        var touchedLessons = turn.TouchedLessons;
        var candidateText = bufferTextUntilValidated
            ? response.AssistantText
            : builder.ToString();
        RecordDiagnostic(
            "model_turn_no_tool_candidate",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; step={step}; intent={turnIntent.Type}; action={turnIntent.ActionKind}; concrete={turnIntent.IsConcreteEnough}; taskKind={taskProfile.Kind}; taskContract={taskContract.Intent}; executedTools={executedToolCount}; fileChanges={fileChanges.Count}; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 1000)}\"");
        if (response.ToolUses.Count == 0 && string.IsNullOrWhiteSpace(candidateText))
        {
            const string emptyResponseMessage = "Model response was empty. Please retry, or switch to a different model/provider if this repeats.";
            builder.Append(emptyResponseMessage);
            onDelta?.Invoke(emptyResponseMessage);
            _messages.Add(ChatMessage.AssistantText(emptyResponseMessage));
            ReportConfidence(
                emptyResponseMessage,
                executedToolCount,
                fileChanges,
                executedCommands,
                [],
                touchedLessons.Count,
                replayEntries,
                toolCallbacks);
            toolCallbacks?.OnRunStep?.Invoke(AgentRunState.Failed, "Empty model response", emptyResponseMessage);
            RecordDiagnostic(
                "turn_failed",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; reason=empty_model_response; step={step}; executedTools={executedToolCount}; fileChanges={fileChanges.Count}");
            await SaveReplayAsync(effectiveWorkspaceRoot, config, userText, replayEntries, toolCallbacks, ct);
            return emptyResponseMessage;
        }

        var shouldRetryNoToolCoding =
            turnIntent.Type != TurnIntentType.Conversation &&
            ShouldRetryNoToolCodingFallback(
                userText,
                candidateText,
                executedToolCount,
                fileChanges,
                workMode,
                taskProfile.Kind,
                skillToolUseRequired);

        if (!retryState.CorrectiveRetryUsed &&
            TaskContractCompletionChecker.ShouldRetry(taskContract, candidateText, executedCommands, workMode, replayEntries))
        {
            retryState.CorrectiveRetryUsed = true;
            builder.Clear();
            var retryInstruction = TaskContractCompletionChecker.BuildRetryInstruction(taskContract);
            await _executionLessonMemoryService.RecordContractFailureAsync(effectiveWorkspaceRoot, taskContract, userText, candidateText, ct);
            _messages.Add(ChatMessage.UserText(retryInstruction));
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                "Task contract: retry",
                BuildNoToolGuardDetail(
                    "retry",
                    $"Assistant answer did not satisfy task contract {taskContract.Intent}.",
                    userText,
                    candidateText,
                    executedToolCount,
                    fileChanges,
                    workMode,
                    taskProfile.Kind,
                    skillToolUseRequired));
            RecordDiagnostic(
                "guard_retry_task_contract",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; step={step}; taskContract={taskContract.Intent}; executedTools={executedToolCount}; fileChanges={fileChanges.Count}; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 700)}\"");
            return null;
        }

        if (TaskContractCompletionChecker.ShouldReject(taskContract, candidateText, executedCommands, workMode, replayEntries))
        {
            var message = $"The answer did not satisfy the current task contract ({taskContract.Intent}). Please retry; AgentQ should {taskContract.Goal}";
            await _executionLessonMemoryService.RecordContractFailureAsync(effectiveWorkspaceRoot, taskContract, userText, candidateText, ct);
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                "Task contract: warning",
                BuildNoToolGuardDetail(
                    "warning",
                    $"Assistant answer did not satisfy task contract {taskContract.Intent}.",
                    userText,
                    candidateText,
                    executedToolCount,
                    fileChanges,
                    workMode,
                    taskProfile.Kind,
                    skillToolUseRequired));
            RecordDiagnostic(
                "guard_warn_task_contract",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; step={step}; taskContract={taskContract.Intent}; message=\"{DesktopPromptBuilder.Truncate(message.ReplaceLineEndings(" "), 500)}\"; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 700)}\"");
        }

        if (!retryState.CorrectiveRetryUsed && shouldRetryNoToolCoding)
        {
            retryState.CorrectiveRetryUsed = true;
            builder.Clear();
            var retryInstruction = BuildNoToolRetryInstruction(projectScaffoldPlan, skillToolUseRequired);
            _messages.Add(ChatMessage.UserText(retryInstruction));
            var retryReason = HasProceedableProjectScaffoldPlan(projectScaffoldPlan)
                ? "Assistant answered without calling create_project_scaffold for a prepared scaffold plan."
                : skillToolUseRequired
                    ? "An active system skill requires workspace/scaffold tool use for this file-producing task."
                    : "Assistant answered a coding task without using workspace tools.";
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                "No-tool guard: retry",
                BuildNoToolGuardDetail(
                    "retry",
                    $"{retryReason} retryInstruction=\"{DesktopPromptBuilder.Truncate(retryInstruction.ReplaceLineEndings(" "), 500)}\"",
                    userText,
                    candidateText,
                    executedToolCount,
                    fileChanges,
                    workMode,
                    taskProfile.Kind,
                    skillToolUseRequired));
            RecordDiagnostic(
                "guard_retry_no_tool",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; step={step}; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 700)}\"");
            return null;
        }

        if (turnIntent.Type != TurnIntentType.Conversation &&
            ShouldRejectNoToolCodingCompletion(
                userText,
                candidateText,
                executedToolCount,
                fileChanges,
                workMode,
                taskProfile.Kind,
                skillToolUseRequired,
                HasSuccessfulMutationTool(replayEntries)))
        {
            var noToolCompletionMessage = BuildNoToolCompletionMessage(projectScaffoldPlan, skillToolUseRequired);
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                "No-tool guard: warning",
                BuildNoToolGuardDetail(
                    "warning",
                    "A coding task ended without tool use after retry.",
                    userText,
                    candidateText,
                    executedToolCount,
                    fileChanges,
                    workMode,
                    taskProfile.Kind,
                    skillToolUseRequired));
            RecordDiagnostic(
                "guard_warn_no_tool_completion",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; step={step}; message=\"{DesktopPromptBuilder.Truncate(noToolCompletionMessage.ReplaceLineEndings(" "), 500)}\"; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 700)}\"");
        }

        if (IsAllowedClarification(userText, candidateText.ToLowerInvariant()))
        {
            if (bufferTextUntilValidated)
            {
                builder.Append(candidateText);
                onDelta?.Invoke(candidateText);
            }

            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Clarifying,
                "Waiting for user answer",
                "The project request is underspecified, so AgentQ asked a focused project-type question.");
            RecordDiagnostic(
                "turn_completed",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; outcome=clarification; step={step}; intent={turnIntent.Type}; action={turnIntent.ActionKind}; preview=\"{DesktopPromptBuilder.Truncate(builder.ToString().ReplaceLineEndings(" "), 700)}\"");
            await SaveReplayAsync(effectiveWorkspaceRoot, config, userText, replayEntries, toolCallbacks, ct);
            return builder.ToString();
        }

        if (HasProceedableProjectScaffoldPlan(projectScaffoldPlan) &&
            workMode != AgentWorkMode.Readonly &&
            fileChanges.Count == 0)
        {
            var scaffoldText = await ExecutePreparedProjectScaffoldPrimaryAsync(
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
            if (!string.IsNullOrWhiteSpace(scaffoldText))
            {
                builder.Clear();
                builder.Append(scaffoldText);
                onDelta?.Invoke(scaffoldText);
                _messages.Add(ChatMessage.AssistantText(scaffoldText));
                RecordDiagnostic(
                    "turn_completed",
                    effectiveWorkspaceRoot,
                    config,
                    $"trace={turnTraceId}; outcome=scaffold_primary_from_no_tool; step={step}; fileChanges={fileChanges.Count}; executedCommands={executedCommands.Count}; preview=\"{DesktopPromptBuilder.Truncate(scaffoldText.ReplaceLineEndings(" "), 700)}\"");
                await SaveReplayAsync(effectiveWorkspaceRoot, config, userText, replayEntries, toolCallbacks, ct);
                return builder.ToString();
            }
        }

        if (bufferTextUntilValidated && turnIntent.Type != TurnIntentType.Conversation)
        {
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Done,
                "No-tool guard: allowed",
                BuildNoToolGuardDetail(
                    "allowed",
                    "Completion was shown even though no workspace tools or file changes were recorded.",
                    userText,
                    candidateText,
                    executedToolCount,
                    fileChanges,
                    workMode,
                    taskProfile.Kind,
                    skillToolUseRequired));
        }

        if (bufferTextUntilValidated)
        {
            builder.Append(candidateText);
            onDelta?.Invoke(candidateText);
        }

        if (ShouldRunProjectScaffoldVerificationFallback(
                projectScaffoldPlan,
                fileChanges,
                replayEntries,
                workMode))
        {
            await ExecutePreparedProjectScaffoldVerificationAsync(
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
        }

        var verificationPlans = ReportVerificationPlans(fileChanges, executedCommands, projectMemory, toolCallbacks);
        if (ShouldReplaceIrrelevantFinalAfterChanges(builder.ToString(), fileChanges, workMode, taskProfile.Kind))
        {
            var replacementText = BuildFileChangeCompletionSummary(fileChanges, executedCommands, verificationPlans);
            builder.Clear();
            builder.Append(replacementText);
            onDelta?.Invoke(replacementText);
            _messages.Add(ChatMessage.AssistantText(replacementText));
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Done,
                "Final answer guard: replaced",
                "The model's final answer did not match the recorded file changes, so AgentQ replaced it with a deterministic change summary.");
        }

        ReportConfidence(
            builder.ToString(),
            executedToolCount,
            fileChanges,
            executedCommands,
            verificationPlans,
            touchedLessons.Count,
            replayEntries,
            toolCallbacks);
        toolCallbacks?.OnRunStep?.Invoke(AgentRunState.Done, "Run complete", "Assistant finished without more tool calls.");
        RecordDiagnostic(
            "turn_completed",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; outcome=no_more_tool_calls; step={step}; intent={turnIntent.Type}; action={turnIntent.ActionKind}; executedTools={executedToolCount}; fileChanges={fileChanges.Count}; executedCommands={executedCommands.Count}; preview=\"{DesktopPromptBuilder.Truncate(builder.ToString().ReplaceLineEndings(" "), 700)}\"");
        await SaveReplayAsync(effectiveWorkspaceRoot, config, userText, replayEntries, toolCallbacks, ct);
        return builder.ToString();
    }
}
