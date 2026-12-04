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
    // Each retry kind is used at most once per SendAsync turn.
    private sealed class NoToolRetryState
    {
        public bool ManualFallbackRetryUsed { get; set; }
        public bool GenericGreetingRetryUsed { get; set; }
        public bool EmptyResponseRetryUsed { get; set; }
        public bool SessionMemoryDeflectionRetryUsed { get; set; }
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
        if (ShouldRetryEmptyResponse(candidateText, response.ToolUses.Count))
        {
            if (!retryState.EmptyResponseRetryUsed)
            {
                retryState.EmptyResponseRetryUsed = true;
                builder.Clear();
                _messages.Add(ChatMessage.UserText(skillToolUseRequired
                    ? "Your previous assistant turn was empty and used no tools. Retry now. An active AgentQ system skill requires tool use for this file-producing task; call the appropriate workspace/scaffold tools instead of answering in prose."
                    : "Your previous assistant turn was empty and used no tools. Retry now. Use workspace tools when this is a coding task; otherwise give a concise answer. Do not return an empty response."));
                toolCallbacks?.OnRunStep?.Invoke(
                    AgentRunState.Generating,
                    "Retrying empty response",
                    "The model returned no text and no tool calls.");
                RecordDiagnostic(
                    "guard_retry_empty_response",
                    effectiveWorkspaceRoot,
                    config,
                    $"trace={turnTraceId}; step={step}; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 500)}\"");
                return null;
            }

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

        if (!retryState.ManualFallbackRetryUsed &&
            ShouldRetryManualFallback(candidateText, executedToolCount, fileChanges, workMode))
        {
            retryState.ManualFallbackRetryUsed = true;
            builder.Clear();
            var retryInstruction =
                "Your previous answer gave manual code or copy/paste style instructions without using available tools. " +
                "Use the available workspace tools now: inspect the relevant files, apply the smallest safe edit, run focused verification when useful, then give a concise changed-files/root-cause/action/verification summary.";
            _messages.Add(ChatMessage.UserText(retryInstruction));
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                "Retrying with tools",
                "Manual fallback detected before any workspace action.");
            RecordDiagnostic(
                "guard_retry_manual_fallback",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; step={step}; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 700)}\"");
            return null;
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
        var shouldRetryGenericGreeting =
            turnIntent.Type != TurnIntentType.Conversation &&
            ShouldRetryGenericGreetingFallback(
                userText,
                candidateText,
                executedToolCount,
                fileChanges,
                workMode,
                taskProfile.Kind);
        var shouldRetryConversationGenericGreeting =
            turnIntent.Type == TurnIntentType.Conversation &&
            ShouldRetryConversationGenericGreetingFallback(
                userText,
                candidateText);

        if (!retryState.GenericGreetingRetryUsed &&
            TaskContractCompletionChecker.ShouldRetry(taskContract, candidateText, executedCommands, workMode, replayEntries))
        {
            retryState.GenericGreetingRetryUsed = true;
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

        if (!retryState.SessionMemoryDeflectionRetryUsed &&
            ShouldRetrySessionMemoryDeflection(userText, candidateText, turnIntent.Type))
        {
            retryState.SessionMemoryDeflectionRetryUsed = true;
            builder.Clear();
            const string retryInstruction =
                "Your previous answer incorrectly talked about prior conversations, sessions, windows, memory, or missing context. " +
                "The user did not ask about memory. Retry now in Korean and answer the latest user question directly. " +
                "Do not mention previous conversations, sessions, other windows, memory, or missing context.";
            _messages.Add(ChatMessage.UserText(retryInstruction));
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                "Conversation guard: retry",
                "The assistant deflected to session/memory context instead of answering the user's consultation question.");
            RecordDiagnostic(
                "guard_retry_session_memory_deflection",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; step={step}; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 700)}\"");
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

        if (!retryState.GenericGreetingRetryUsed &&
            (shouldRetryNoToolCoding || shouldRetryGenericGreeting || shouldRetryConversationGenericGreeting))
        {
            retryState.GenericGreetingRetryUsed = true;
            builder.Clear();
            var retryInstruction = shouldRetryConversationGenericGreeting
                ? BuildConversationRetryInstruction()
                : BuildNoToolRetryInstruction(projectScaffoldPlan, skillToolUseRequired);
            _messages.Add(ChatMessage.UserText(retryInstruction));
            var retryReason = HasProceedableProjectScaffoldPlan(projectScaffoldPlan)
                ? "Assistant answered without calling create_project_scaffold for a prepared scaffold plan."
                : skillToolUseRequired
                    ? "An active system skill requires workspace/scaffold tool use for this file-producing task."
                    : shouldRetryConversationGenericGreeting
                        ? "Assistant reset into a generic greeting instead of answering the consultation turn."
                        : "Assistant answered with a generic greeting before using workspace tools.";
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                shouldRetryConversationGenericGreeting || shouldRetryGenericGreeting ? "Greeting guard: retry" : "No-tool guard: retry",
                BuildNoToolGuardDetail(
                    "retry",
                    $"{retryReason} triggerNoTool={shouldRetryNoToolCoding}; triggerGenericGreeting={shouldRetryGenericGreeting}; retryInstruction=\"{DesktopPromptBuilder.Truncate(retryInstruction.ReplaceLineEndings(" "), 500)}\"",
                    userText,
                    candidateText,
                    executedToolCount,
                    fileChanges,
                    workMode,
                    taskProfile.Kind,
                    skillToolUseRequired));
            RecordDiagnostic(
                shouldRetryConversationGenericGreeting || shouldRetryGenericGreeting ? "guard_retry_greeting" : "guard_retry_no_tool",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; step={step}; triggerNoTool={shouldRetryNoToolCoding}; triggerGenericGreeting={shouldRetryGenericGreeting}; triggerConversationGenericGreeting={shouldRetryConversationGenericGreeting}; candidatePreview=\"{DesktopPromptBuilder.Truncate(candidateText.ReplaceLineEndings(" "), 700)}\"");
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
