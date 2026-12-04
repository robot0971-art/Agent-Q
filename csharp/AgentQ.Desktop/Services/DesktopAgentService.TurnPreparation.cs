using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Tools;

namespace AgentQ.Desktop.Services;

// Turn preparation for SendAsync: classifies intent, translates the task contract,
// plans scaffolding, selects skills and builds context. It either asks a clarifying
// question (and records it in the history) or returns the TurnContext the rest of
// the turn runs on.
public sealed partial class DesktopAgentService
{
    private sealed record TurnContext(
        string EffectiveWorkspaceRoot,
        string TurnTraceId,
        ProjectMemory ProjectMemory,
        DesktopTaskProfile TaskProfile,
        TurnIntentClassification TurnIntent,
        TaskContract TaskContract,
        ProjectScaffoldPlanningResult ProjectScaffoldPlan,
        bool SkillToolUseRequired,
        string TransientContext,
        IReadOnlyList<ProjectMemoryLesson> TouchedLessons);

    private sealed record TurnPreparation(TurnContext? Context, string? ClarificationResponse)
    {
        public static TurnPreparation Ready(TurnContext context) => new(context, null);

        public static TurnPreparation Clarify(string clarification) => new(null, clarification);
    }

    private async Task<TurnPreparation> PrepareTurnAsync(
        ProviderConfiguration config,
        string userText,
        IReadOnlyList<DesktopAttachment>? attachments,
        string? workspaceRoot,
        AgentWorkMode workMode,
        Action<string>? onDelta,
        DesktopToolCallbacks? toolCallbacks,
        CancellationToken ct)
    {
        toolCallbacks?.OnRunStep?.Invoke(AgentRunState.Planning, "Run started", "Preparing provider and workspace context.");
        var effectiveWorkspaceRoot = ResolveWorkspaceRoot(workspaceRoot);
        _diagnosticsService.SetActiveWorkspace(effectiveWorkspaceRoot);
        var turnTraceId = Guid.NewGuid().ToString("N")[..12];
        RecordDiagnostic(
            "turn_started",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; workMode={workMode}; attachments={attachments?.Count ?? 0}; prompt=\"{DesktopPromptBuilder.Truncate(userText.ReplaceLineEndings(" "), 500)}\"");
        toolCallbacks?.OnRunStep?.Invoke(AgentRunState.GatheringContext, "Gathering context", effectiveWorkspaceRoot);
        var projectMemory = await _projectMemoryService.LoadOrDiscoverAsync(effectiveWorkspaceRoot, ct);
        var projectConfig = ProjectAgentConfigService.LoadLocal(effectiveWorkspaceRoot);
        var taskProfile = DesktopPromptAssemblyService.BuildTaskProfile(userText);
        toolCallbacks?.OnRunStep?.Invoke(AgentRunState.Planning, "Task profile", taskProfile.Label);
        var ruleTurnIntent = TurnIntentClassifier.Classify(userText);
        RecordIntentDiagnostic(
            "turn_intent_rule",
            effectiveWorkspaceRoot,
            config,
            ruleTurnIntent,
            $"taskKind={taskProfile.Kind}; workMode={workMode}; prompt=\"{DesktopPromptBuilder.Truncate(userText.ReplaceLineEndings(" "), 240)}\"");
        var turnIntent = await ClassifyTurnIntentWithModelAsync(config, userText, ruleTurnIntent, toolCallbacks, ct);
        RecordIntentDiagnostic(
            "turn_intent_effective",
            effectiveWorkspaceRoot,
            config,
            turnIntent,
            $"rule={ruleTurnIntent.Type}; taskKind={taskProfile.Kind}; workMode={workMode}");
        toolCallbacks?.OnRunStep?.Invoke(
            AgentRunState.Planning,
            $"Turn intent: {turnIntent.Type}",
            $"{turnIntent.Rationale} action={turnIntent.ActionKind}; confidence={turnIntent.Confidence:0.00}; concrete={turnIntent.IsConcreteEnough}");
        var taskContract = UserIntentTranslator.Translate(userText);
        RecordDiagnostic(
            "task_contract_translated",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; intent={taskContract.Intent}; actionable={taskContract.IsActionable}; goal=\"{DesktopPromptBuilder.Truncate(taskContract.Goal.ReplaceLineEndings(" "), 360)}\"");
        if (taskContract.IsActionable)
        {
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Planning,
                $"Task contract: {taskContract.Intent}",
                taskContract.Goal);
        }

        var shouldAttemptProjectScaffoldPlan =
            turnIntent.Type is TurnIntentType.Action or TurnIntentType.Hybrid ||
            ShouldAttemptProjectScaffoldRecovery(ruleTurnIntent, turnIntent, workMode, taskProfile.Kind);
        var projectScaffoldPlan = shouldAttemptProjectScaffoldPlan
            ? _projectScaffoldPlanRegistry.Register(_projectScaffoldPlanner.Plan(userText, effectiveWorkspaceRoot), effectiveWorkspaceRoot)
            : new ProjectScaffoldPlanningResult
            {
                IsGreenfieldRequest = false,
                CanProceed = false,
                Reasons = [$"Turn intent is {turnIntent.Type}, so scaffold planning was skipped before execution."]
            };
        if (ShouldRecoverProjectScaffoldIntent(ruleTurnIntent, turnIntent, projectScaffoldPlan, workMode, taskProfile.Kind))
        {
            var previousTurnIntent = turnIntent;
            turnIntent = ruleTurnIntent with
            {
                Rationale =
                    $"{ruleTurnIntent.Rationale} LLM intent classification was unavailable, but deterministic project scaffold planning produced a registered greenfield plan, so AgentQ recovered the intent for the safe scaffold primary path.",
                Confidence = Math.Min(ruleTurnIntent.Confidence, 0.82),
                IsConcreteEnough = true
            };
            RecordDiagnostic(
                "turn_intent_scaffold_recovered",
                effectiveWorkspaceRoot,
                config,
                $"previous={previousTurnIntent.Type}; recovered={turnIntent.Type}; rule={ruleTurnIntent.Type}; planId={SafeValue(projectScaffoldPlan.PlanId)}; projectType={SafeValue(projectScaffoldPlan.Intent?.ProjectType)}; framework={SafeValue(projectScaffoldPlan.Intent?.Framework)}");
            RecordIntentDiagnostic(
                "turn_intent_effective",
                effectiveWorkspaceRoot,
                config,
                turnIntent,
                $"rule={ruleTurnIntent.Type}; recoveredFrom={previousTurnIntent.Type}; taskKind={taskProfile.Kind}; workMode={workMode}");
        }
        RecordProjectScaffoldDiagnostic(
            "project_scaffold_plan",
            effectiveWorkspaceRoot,
            config,
            projectScaffoldPlan,
            $"effectiveIntent={turnIntent.Type}; allowsDeterministic={turnIntent.AllowsDeterministicExecution}; workMode={workMode}");
        var selectedSystemSkills = _systemSkillService.SelectRelevantSkills(userText, effectiveWorkspaceRoot, taskProfile, projectConfig);
        var skillToolUseRequired =
            turnIntent.Type is TurnIntentType.Action or TurnIntentType.Hybrid &&
            SystemSkillService.RequiresToolUseForFileProducingTask(selectedSystemSkills, userText, taskProfile);
        RecordDiagnostic(
            "system_skills_selected",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; count={selectedSystemSkills.Count}; requiresToolUse={skillToolUseRequired}; skills=\"{DesktopPromptBuilder.Truncate(string.Join(", ", selectedSystemSkills.Select(skill => string.IsNullOrWhiteSpace(skill.Title) ? skill.Id : skill.Title)), 500)}\"");
        if (turnIntent.Type == TurnIntentType.Ambiguous)
        {
            var clarification = string.IsNullOrWhiteSpace(turnIntent.ClarifyingQuestion)
                ? "Please clarify the target and desired result before AgentQ executes anything."
                : turnIntent.ClarifyingQuestion;
            _messages.Add(await CreateUserMessageAsync(userText, attachments ?? [], ct));
            _messages.Add(ChatMessage.AssistantText(clarification));
            onDelta?.Invoke(clarification);
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Clarifying,
                "Waiting for user answer",
                turnIntent.Rationale);
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Clarifying,
                "Ambiguous clarification",
                $"question=\"{DesktopPromptBuilder.Truncate(clarification.ReplaceLineEndings(" "), 360)}\"; intent={turnIntent.Type}; action={(string.IsNullOrWhiteSpace(turnIntent.ActionKind) ? "none" : turnIntent.ActionKind)}; concrete={turnIntent.IsConcreteEnough}; reason=\"{DesktopPromptBuilder.Truncate(turnIntent.Rationale.ReplaceLineEndings(" "), 360)}\"");
            RecordDiagnostic(
                "turn_clarification_returned",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; source=intent; intent={turnIntent.Type}; action={turnIntent.ActionKind}; concrete={turnIntent.IsConcreteEnough}; question=\"{DesktopPromptBuilder.Truncate(clarification.ReplaceLineEndings(" "), 360)}\"");
            return TurnPreparation.Clarify(clarification);
        }

        if (workMode != AgentWorkMode.Readonly &&
            taskProfile.Kind == DesktopTaskKind.Feature &&
            projectScaffoldPlan.IsGreenfieldRequest &&
            !projectScaffoldPlan.CanProceed)
        {
            var clarification = string.IsNullOrWhiteSpace(projectScaffoldPlan.ClarifyingQuestion)
                ? "What kind of project would you like to create? (어떤 종류의 프로젝트를 원하시나요?) Examples: portfolio website, Python data analysis tool, game, API server, wordbook web app."
                : projectScaffoldPlan.ClarifyingQuestion;
            _messages.Add(await CreateUserMessageAsync(userText, attachments ?? [], ct));
            _messages.Add(ChatMessage.AssistantText(clarification));
            onDelta?.Invoke(clarification);
            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.Clarifying,
                "Waiting for user answer",
                string.Join(" ", projectScaffoldPlan.Reasons.DefaultIfEmpty("The project request is underspecified, so AgentQ asked a focused project-type question before calling a provider.")));
            RecordDiagnostic(
                "turn_clarification_returned",
                effectiveWorkspaceRoot,
                config,
                $"trace={turnTraceId}; source=project_scaffold_plan; intent={turnIntent.Type}; greenfield={projectScaffoldPlan.IsGreenfieldRequest}; canProceed={projectScaffoldPlan.CanProceed}; question=\"{DesktopPromptBuilder.Truncate(clarification.ReplaceLineEndings(" "), 360)}\"");
            return TurnPreparation.Clarify(clarification);
        }

        var rolePlan = MultiAgentRolePlanner.Build(taskProfile);
        toolCallbacks?.OnRunStep?.Invoke(
            AgentRunState.Planning,
            "Multi-agent roles",
            string.Join(" -> ", rolePlan.Steps.Select(step => step.Role.ToString())));
        var routingRecommendation = DesktopModelRoutingAdvisor.Recommend(userText, taskProfile, config, workMode);
        toolCallbacks?.OnRunStep?.Invoke(
            AgentRunState.Planning,
            $"Model route: {routingRecommendation.Label}",
            routingRecommendation.CurrentModelMatches
                ? $"Current model matches route. {routingRecommendation.DisplayText}"
                : $"Suggested route differs from current model. {routingRecommendation.DisplayText}");
        var transientContext = await BuildContextOnlyAsync(config, userText, effectiveWorkspaceRoot, projectMemory, projectConfig, taskProfile, projectScaffoldPlan, selectedSystemSkills, ct);
        RecordDiagnostic(
            "transient_context_built",
            effectiveWorkspaceRoot,
            config,
            $"trace={turnTraceId}; chars={transientContext.Length}; hasContext={!string.IsNullOrWhiteSpace(transientContext)}; preview=\"{DesktopPromptBuilder.Truncate(transientContext.ReplaceLineEndings(" "), 700)}\"");
        var touchedLessons = await _projectMemoryService.TouchRelevantLocalLessonsAsync(effectiveWorkspaceRoot, userText, ct);
        if (touchedLessons.Count > 0)
        {
            var errorHistoryLessons = touchedLessons
                .Where(lesson => lesson.Tags.Any(tag => tag.Equals("error-history", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (errorHistoryLessons.Count > 0)
            {
                toolCallbacks?.OnRunStep?.Invoke(
                    AgentRunState.GatheringContext,
                    "Evidence: previous failure memory",
                    string.Join(", ", errorHistoryLessons.Select(lesson => string.IsNullOrWhiteSpace(lesson.Title) ? lesson.Id : lesson.Title)));
            }

            toolCallbacks?.OnRunStep?.Invoke(
                AgentRunState.GatheringContext,
                "Evidence: project memory",
                string.Join(", ", touchedLessons.Select(lesson => string.IsNullOrWhiteSpace(lesson.Title) ? lesson.Id : lesson.Title)));
        }

        return TurnPreparation.Ready(new TurnContext(
            effectiveWorkspaceRoot,
            turnTraceId,
            projectMemory,
            taskProfile,
            turnIntent,
            taskContract,
            projectScaffoldPlan,
            skillToolUseRequired,
            transientContext,
            touchedLessons));
    }
}
