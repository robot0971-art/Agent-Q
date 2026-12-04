using AgentQ.Desktop.Services;
using AgentQ.Desktop.ViewModels;
using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Providers.OpenAi;
using AgentQ.Tools;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace AgentQ.Tests;

public sealed partial class DesktopServiceTests
{
    [Fact]
    public void DesktopAgentService_TaskDecompositionStepAgentsShareParentServices()
    {
        using var httpClientFactory = new SequentialStubHttpClientFactory();
        var workspaceAnalysisService = new WorkspaceAnalysisService();
        var localServerService = new DesktopLocalServerService(httpClientFactory);
        var systemSkillService = new SystemSkillService();
        var diagnosticsService = new DesktopDiagnosticsService();
        var webSearchTool = new FakeWebSearchTool();
        var parent = new DesktopAgentService(
            httpClientFactory,
            new LinkContentFetcher(httpClientFactory),
            new ProjectMemoryService(workspaceAnalysisService),
            new WorkspaceIndexer(),
            new EmbeddingIndexStore(),
            new DesktopEmbeddingClientFactory(),
            new FileMutationSnapshotService(),
            new ToolReplayService(),
            new WorkspaceSymbolIndexService(),
            workspaceAnalysisService,
            localServerService,
            systemSkillService,
            diagnosticsService,
            webSearchTool);

        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var taskExecutor = Assert.IsType<TaskExecutor>(typeof(DesktopAgentService).GetField("_taskExecutor", flags)?.GetValue(parent));
        var createStepAgent = typeof(TaskExecutor).GetMethod("CreateStepAgent", flags);
        Assert.NotNull(createStepAgent);
        var stepAgent = Assert.IsType<DesktopAgentService>(createStepAgent.Invoke(taskExecutor, null));

        Assert.NotSame(parent, stepAgent);
        object? StepField(string name) => typeof(DesktopAgentService).GetField(name, flags)?.GetValue(stepAgent);
        Assert.Same(localServerService, StepField("_localServerService"));
        Assert.Same(systemSkillService, StepField("_systemSkillService"));
        Assert.Same(diagnosticsService, StepField("_diagnosticsService"));
        Assert.Same(webSearchTool, StepField("_webSearchTool"));
        Assert.Same(workspaceAnalysisService, StepField("_workspaceAnalysisService"));
    }

    [Fact]
    public void DesktopAgentService_SystemPrompt_PrioritizesSymbolSearchForCodeNavigation()
    {
        var field = typeof(DesktopAgentService).GetField("SystemPrompt", BindingFlags.NonPublic | BindingFlags.Static);
        var prompt = Assert.IsType<string>(field?.GetValue(null));

        Assert.Contains("prefer symbol_search first", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hybrid_search", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("semantic_search", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("grep_search", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("list_directory", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("confirmed facts", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("supporting files", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("For URL questions only", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("external URLs", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cannot remember previous conversations", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("thinking blocks", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("feasibility questions", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("workspace evidence would materially improve", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Text is not a check", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("patch-sized edits", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SerializeField", prompt, StringComparison.Ordinal);
        Assert.Contains("destructive restore", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopAgentService_BuildsExplicitJavaScriptStackOverride()
    {
        var context = DesktopAgentService.BuildExplicitStackPreferenceContext("\uC790\uBC14\uC2A4\uD06C\uB9BD\uD2B8\uB85C \uBD80\uD0C1");

        Assert.Contains("JavaScript was explicitly requested", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".js/.jsx", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do not choose TypeScript", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopAgentService_RetriesManualFallbackBeforeWorkspaceActions()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryManualFallback(
            "\uC544\uB798\uCC98\uB7FC \uC218\uC815\uD558\uC138\uC694.\n```csharp\nDeliberateAgentQCompileBreak();\n```",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesSessionMemoryDeflectionForConsultationQuestion()
    {
        var shouldRetry = DesktopAgentService.ShouldRetrySessionMemoryDeflection(
            "\uC7A5\uB974\uB97C \uBD88\uBB38\uD558\uACE0 \uBAA8\uB4E0 IT\uAC1C\uBC1C\uC790\uB4E4\uC774 \uC54C\uC544\uC57C \uD560 \uC6A9\uC5B4\uB97C \uBAA8\uC544\uB193\uC740 \uC6F9\uC740 \uC5B4\uB5E8\uAC00?",
            "\uBC29\uAE08 \uC804\uAE4C\uC9C0 \uC774 \uB300\uD654\uC5D0\uC11C \uC81C\uAC00 \uB530\uB85C \uB9D0\uC500\uB4DC\uB9B0 \uB0B4\uC6A9\uC740 \uC5C6\uC2B5\uB2C8\uB2E4. \uD639\uC2DC \uC774\uC804 \uC138\uC158\uC774\uB098 \uB2E4\uB978 \uCC3D\uC5D0\uC11C \uC81C\uAC00 \uB4DC\uB838\uB358 \uC751\uB2F5\uC744 \uB9D0\uC500\uD558\uC2DC\uB294 \uAC78\uAE4C\uC694?",
            TurnIntentType.Conversation);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesVisibleContextDeflectionEvenWhenUserMentionsMemory()
    {
        var shouldRetry = DesktopAgentService.ShouldRetrySessionMemoryDeflection(
            "\uB0B4\uAC00 \uC704\uC5D0\uC11C \uC598\uAE30 \uD588\uB294\uB370 \uC5B4\uB5A4 \uD504\uB85C\uC81D\uD2B8 \uC778\uC9C0 \uAE30\uC5B5\uC774 \uC548\uB098\uB098?",
            "\uC8C4\uC1A1\uD569\uB2C8\uB2E4. \uD604\uC7AC \uC774 \uB300\uD654\uC5D0\uC11C \uC774\uC804\uC5D0 \uD504\uB85C\uC81D\uD2B8\uC5D0 \uB300\uD574 \uC774\uC57C\uAE30\uD55C \uB0B4\uC6A9\uC774 \uBCF4\uC774\uC9C0 \uC54A\uC2B5\uB2C8\uB2E4. \uC9C0\uAE08 \uBC1B\uC740 \uBA54\uC2DC\uC9C0\uAC00 \uCCAB \uBC88\uC9F8 \uBA54\uC2DC\uC9C0\uC785\uB2C8\uB2E4.",
            TurnIntentType.Conversation);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_AllowsSessionMemoryAnswerWhenUserAskedAboutMemory()
    {
        var shouldRetry = DesktopAgentService.ShouldRetrySessionMemoryDeflection(
            "\uC774\uC804 \uB300\uD654 \uAE30\uC5B5\uD574?",
            "\uC774\uC804 \uC138\uC158\uC758 \uB0B4\uC6A9\uC740 \uC9C0\uAE08 \uBCF4\uC774\uB294 \uB300\uD654\uC5D0 \uC5C6\uC2B5\uB2C8\uB2E4.",
            TurnIntentType.Conversation);

        Assert.False(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_PreflightsBareNewProjectClarification()
    {
        var shouldClarify = DesktopAgentService.TryBuildPreflightClarification(
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature,
            out var message);

        Assert.True(shouldClarify);
        Assert.Contains("\uC5B4\uB5A4 \uC885\uB958\uC758 \uD504\uB85C\uC81D\uD2B8", message, StringComparison.Ordinal);
        Assert.Contains("Python", message, StringComparison.Ordinal);
        Assert.Contains("\uD3EC\uD2B8\uD3F4\uB9AC\uC624", message, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopAgentService_DoesNotPreflightConcreteProjectDirection()
    {
        var shouldClarify = DesktopAgentService.TryBuildPreflightClarification(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature,
            out var message);

        Assert.False(shouldClarify);
        Assert.Equal(string.Empty, message);
    }

    [Fact]
    public async Task DesktopAgentService_LlmIntentClassifier_UsesModelAsPrimaryJudgment()
    {
        const string responseBody =
            """
            {
              "id": "chatcmpl_intent",
              "model": "intent-test",
              "choices": [
                {
                  "index": 0,
                  "message": {
                    "role": "assistant",
                    "content": "{\"type\":\"Conversation\",\"confidence\":0.94,\"rationale\":\"The user asks what LOD means.\",\"actionKind\":\"\",\"requiresWrite\":false,\"requiresShell\":false,\"requiresNetwork\":false,\"isConcreteEnough\":false,\"clarifyingQuestion\":\"\"}"
                  },
                  "finish_reason": "stop"
                }
              ],
              "usage": { "prompt_tokens": 10, "completion_tokens": 5, "total_tokens": 15 }
            }
            """;
        using var httpClientFactory = new StubHttpClientFactory(responseBody, contentType: "application/json");
        var service = CreateDesktopAgentService(httpClientFactory);
        var rule = TurnIntentClassifier.Classify("LOD\uAC00 \uBB50\uC57C?");
        var runSteps = new List<string>();

        var result = await InvokeClassifyTurnIntentWithModelAsync(
            service,
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test"
            },
            "LOD\uAC00 \uBB50\uC57C?",
            rule,
            new DesktopToolCallbacks
            {
                OnRunStep = (_, title, detail) => runSteps.Add($"{title}: {detail}")
            });

        Assert.Equal(TurnIntentType.Conversation, result.Type);
        Assert.Equal(0.94, result.Confidence, precision: 2);
        Assert.NotNull(httpClientFactory.LastRequest);
        Assert.Contains("LLM primary intent classifier", result.Rationale, StringComparison.Ordinal);
        Assert.Contains(runSteps, step =>
            step.Contains("Rule safety:", StringComparison.Ordinal) &&
            step.Contains("LLM primary:", StringComparison.Ordinal) &&
            step.Contains("Effective:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DesktopAgentService_LlmIntentClassifier_RunsEvenWhenRuleLooksConfident()
    {
        const string responseBody =
            """
            {
              "id": "chatcmpl_intent_action",
              "model": "intent-test",
              "choices": [
                {
                  "index": 0,
                  "message": {
                    "role": "assistant",
                    "content": "{\"type\":\"Action\",\"confidence\":0.95,\"rationale\":\"The user asks AgentQ to run tests.\",\"actionKind\":\"shell\",\"requiresWrite\":false,\"requiresShell\":true,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"
                  },
                  "finish_reason": "stop"
                }
              ]
            }
            """;
        using var httpClientFactory = new StubHttpClientFactory(responseBody, contentType: "application/json");
        var service = CreateDesktopAgentService(httpClientFactory);
        var rule = TurnIntentClassifier.Classify("\uD14C\uC2A4\uD2B8 \uB3CC\uB824\uC918");

        var result = await InvokeClassifyTurnIntentWithModelAsync(
            service,
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test"
            },
            "\uD14C\uC2A4\uD2B8 \uB3CC\uB824\uC918",
            rule);

        Assert.Equal(TurnIntentType.Action, result.Type);
        Assert.Equal("shell", result.ActionKind);
        Assert.True(result.RequiresShell);
        Assert.NotNull(httpClientFactory.LastRequest);
    }

    [Fact]
    public async Task DesktopAgentService_LlmIntentClassifier_DoesNotExecuteRuleActionWhenModelJsonFails()
    {
        const string responseBody =
            """
            {
              "id": "chatcmpl_intent_invalid",
              "model": "intent-test",
              "choices": [
                {
                  "index": 0,
                  "message": {
                    "role": "assistant",
                    "content": "This looks like a website request, but not JSON."
                  },
                  "finish_reason": "stop"
                }
              ]
            }
            """;
        using var httpClientFactory = new StubHttpClientFactory(responseBody, contentType: "application/json");
        var service = CreateDesktopAgentService(httpClientFactory);
        var userText = "\uC7A5\uB974\uB97C \uBD88\uBB38\uD558\uACE0 \uBAA8\uB4E0 IT \uAC1C\uBC1C\uC790\uB4E4\uC774 \uC54C\uC544\uC57C \uD560 \uC6A9\uC5B4\uB4E4\uC744 \uBAA8\uC544\uB193\uC740 \uAC1C\uBC1C\uC6A9\uC5B4 \uB2E8\uC5B4\uC7A5 \uC6F9\uC0AC\uC774\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4";
        var rule = TurnIntentClassifier.Classify(userText);

        var result = await InvokeClassifyTurnIntentWithModelAsync(
            service,
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test"
            },
            userText,
            rule);

        Assert.Equal(TurnIntentType.Action, rule.Type);
        Assert.Equal(TurnIntentType.Ambiguous, result.Type);
        Assert.False(result.IsConcreteEnough);
        Assert.Contains("Model JSON parse failed", result.Rationale, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopAgentService_RetriesGenericGreetingAfterCodingTask()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uC790\uBC14\uC2A4\uD06C\uB9BD\uD2B8\uB85C \uB9CC\uB4E4\uC5B4\uC918",
            "\uC548\uB155\uD558\uC138\uC694! \uBB34\uC5C7\uC744 \uB3C4\uC640\uB4DC\uB9B4\uAE4C\uC694?",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesBroadClarificationAfterCodingTask()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uC790\uBC14\uC2A4\uD06C\uB9BD\uD2B8\uB85C \uB9CC\uB4E4\uC5B4\uC918",
            "\uD604\uC7AC \uD504\uB85C\uC81D\uD2B8\uB294 Next.js 14 + TypeScript\uB85C \uBCF4\uC785\uB2C8\uB2E4. \uAD6C\uCCB4\uC801\uC73C\uB85C \uC5B4\uB5A4 \uAE30\uB2A5\uC744 \uC6D0\uD558\uC2DC\uB294\uC9C0 \uC54C\uB824\uC8FC\uC2DC\uBA74 JavaScript(.js/.jsx)\uB85C \uAD6C\uD604\uD558\uACA0\uC2B5\uB2C8\uB2E4.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesNoRequestClaimAfterCodingTask()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uC1FC\uD551\uBAB0 \uC7A5\uBC14\uAD6C\uB2C8 \uAE30\uB2A5 \uC790\uBC14\uC2A4\uD06C\uB9BD\uD2B8\uB85C \uC218\uC815\uD574\uC918",
            "\uC694\uCCAD\uD558\uC2E0 \uB0B4\uC6A9\uC774 \uC5C6\uC5B4\uC11C \uAD6C\uD604 \uAC00\uB2A5\uD55C \uC8FC\uC694 \uAE30\uB2A5\uB4E4\uC744 \uC548\uB0B4\uD574 \uB4DC\uB9BD\uB2C8\uB2E4.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesGenericGreetingForConversationTurn()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryConversationGenericGreetingFallback(
            "\uC774 \uD3F4\uB354\uC5D0 \uC7A5\uB974\uB97C \uBD88\uBB38\uD558\uACE0 \uBAA8\uB4E0 IT \uAC1C\uBC1C\uC790\uB4E4\uC774 \uC54C\uC544\uC57C \uD560 \uC6A9\uC5B4\uB4E4\uC744 \uBAA8\uC544\uB193\uC740 \uC6F9\uC0AC\uC774\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4 \uC5B4\uB5BB\uAC8C \uD574\uC57C \uD560\uAE4C",
            "\uC548\uB155\uD558\uC138\uC694! \uBB34\uC5C7\uC744 \uB3C4\uC640\uB4DC\uB9B4\uAE4C\uC694?");

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesIdentityAndToolInventoryAfterCodingTask()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            "AgentQ\uB294 robot0971-art\uAC00 \uAC1C\uBC1C\uD55C Windows \uB370\uC2A4\uD06C\uD1B1 \uCF54\uB529 \uC5B4\uC2DC\uC2A4\uD134\uD2B8\uC785\uB2C8\uB2E4.\n\n### \uC81C\uAC00 \uAC00\uC9C4 \uD234 \uBAA9\uB85D\n- read_file\n- write_file\n- grep_search",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_ReplacesDocumentEmptyFinalAfterFileChanges()
    {
        var changes = new[]
        {
            new FileChangeRecord
            {
                Path = "C:/workspace/package.json",
                RelativePath = "package.json",
                Before = string.Empty,
                After = "{\"name\":\"portfolio\"}",
                ExistedBefore = false,
                DiffLines = [new DiffLine { Kind = DiffLineKind.Added, Text = "{\"name\":\"portfolio\"}" }]
            }
        };
        var assistantText = "문서 내용이 비어 있거나 불완전합니다.\n\n`# [ ]` 만 표시되어 있어 질문에 답변할 수 있는 실제 문서 내용이 없습니다.";

        var shouldReplace = DesktopAgentService.ShouldReplaceIrrelevantFinalAfterChanges(
            assistantText,
            changes,
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);
        var replacement = DesktopAgentService.BuildFileChangeCompletionSummary(
            changes,
            [],
            [
                new AgentVerificationPlan
                {
                    Title = "Focused verification",
                    Command = "npm run build",
                    Reason = "JavaScript files changed"
                }
            ]);

        Assert.True(shouldReplace);
        Assert.Contains("package.json", replacement, StringComparison.Ordinal);
        Assert.Contains("검증 명령은 기록되지 않았습니다", replacement, StringComparison.Ordinal);
        Assert.DoesNotContain("# [ ]", replacement, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopAgentService_ReplacesNewTopicFinalAfterFileChanges()
    {
        var changes = new[]
        {
            new FileChangeRecord
            {
                Path = "C:/workspace/src/App.jsx",
                RelativePath = "src/App.jsx",
                Before = string.Empty,
                After = "export default function App() {}",
                ExistedBefore = false,
                DiffLines = [new DiffLine { Kind = DiffLineKind.Added, Text = "export default function App() {}" }]
            }
        };

        var shouldReplace = DesktopAgentService.ShouldReplaceIrrelevantFinalAfterChanges(
            "좋습니다. 데스크톱 다이어트/칼로리/체중 트래킹 앱을 만들어드리겠습니다.\n\n먼저 워크스페이스를 확인하고 몇 가지 질문을 드리겠습니다.",
            changes,
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldReplace);
    }

    [Fact]
    public void DesktopAgentService_StopsAfterReadOnlyLoopGuardWhenFilesChanged()
    {
        var changes = new[]
        {
            new FileChangeRecord
            {
                Path = "C:/workspace/src/App.jsx",
                RelativePath = "src/App.jsx",
                Before = string.Empty,
                After = "export default function App() {}",
                ExistedBefore = false,
                DiffLines = [new DiffLine { Kind = DiffLineKind.Added, Text = "export default function App() {}" }]
            }
        };
        var toolResults = new[]
        {
            ChatContent.CreateToolResult(
                "tool-list-3",
                "Repeated read-only tool call detected for list_directory with the same input 3 times.",
                true)
        };

        Assert.True(DesktopAgentService.ShouldStopAfterReadOnlyLoopGuard(toolResults, changes));
        Assert.False(DesktopAgentService.ShouldStopAfterReadOnlyLoopGuard(toolResults, []));
        Assert.True(DesktopAgentService.ShouldStopAfterReadOnlyLoopGuard(toolResults, [], hasProceedableProjectScaffoldPlan: true));
    }

    [Fact]
    public void DesktopAgentService_RetriesSystemPromptSummaryAfterCodingTask()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            "\uC81C \uC2DC\uC2A4\uD15C \uD504\uB86C\uD504\uD2B8\uB294 \uB2E4\uC74C\uACFC \uAC19\uC740 \uB0B4\uC6A9\uC73C\uB85C \uAD6C\uC131\uB418\uC5B4 \uC788\uC2B5\uB2C8\uB2E4.\n\n**\uAE30\uBCF8 \uC815\uCCB4\uC131**\n- \uC800\uB294 AgentQ Desktop\uC785\uB2C8\uB2E4.\n\n**\uC0AC\uC6A9 \uAC00\uB2A5\uD55C \uB3C4\uAD6C**\n- list_directory\n- bash",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesAnyNoToolFeatureAnswerBeforeWorkspaceAction()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            "Create a Unity portfolio homepage with React JavaScript",
            "I will build a Vite + React + JavaScript portfolio with Hero, About, Projects, Skills, and Contact sections.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_BuildsSkillAwareNoToolRetryAndRejectMessages()
    {
        var retryInstruction = DesktopAgentService.BuildNoToolRetryInstruction(
            new ProjectScaffoldPlanningResult(),
            skillToolUseRequired: true);
        var rejectMessage = DesktopAgentService.BuildNoToolCompletionMessage(
            new ProjectScaffoldPlanningResult(),
            skillToolUseRequired: true);

        Assert.Contains("active AgentQ system skill requires tool use", retryInstruction, StringComparison.Ordinal);
        Assert.Contains("workspace/scaffold tools", retryInstruction, StringComparison.Ordinal);
        Assert.Contains("active AgentQ system skill required workspace/scaffold tool use", rejectMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopAgentService_RejectsNoToolCodingCompletionAfterRetry()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "Create a Unity portfolio homepage with React JavaScript",
            "I can create this as a Vite + React + JavaScript portfolio site.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_AllowsNoToolAnswerForGuardExplanationQuestion()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            "Coding task did not use workspace tools after retry, so AgentQ stopped this answer instead of showing an unsupported completion. 이렇게 나오는데",
            "이 메시지는 workspace task guard가 질문성 대화까지 코딩 작업으로 오판해서 나온 것입니다.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "Coding task did not use workspace tools after retry, so AgentQ stopped this answer instead of showing an unsupported completion. 이렇게 나오는데",
            "이 메시지는 workspace task guard가 질문성 대화까지 코딩 작업으로 오판해서 나온 것입니다.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.False(shouldRetry);
        Assert.False(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_AllowsNoToolAnswerForAnalysisOpinionQuestion()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "이 분석에 대해 어떻게 생각함",
            "분석 방향은 맞지만 plan provenance와 통합 검증은 아직 보강이 필요합니다.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.False(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_AllowsNoToolAnswerForDoneStatusQuestion()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "이제 다 된건가",
            "핵심 scaffold 루프는 완료됐고 남은 것은 수동 UX 검증과 정리입니다.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.False(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RetriesNoToolAnswerForConsultativeUnrealScriptQuestion()
    {
        var userText = "언리얼 엔진에 사용할 스크립트를 만들어 보고 싶은데 가능한가?";
        var assistantText = "가능합니다. 먼저 C++ 클래스, Blueprint 보조 스크립트, Python Editor Utility 중 어떤 용도인지 정하면 됩니다.";

        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            userText,
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            userText,
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RetriesNoToolAnswerForUnrealPlayerControllerFeasibilityQuestion()
    {
        var userText = "이 폴더에 언리얼 엔진에서 사용할 플레이어 컨트롤러 C++ 로직을 작성하려 한다 가능한가?";
        var assistantText = "가능합니다. 다만 Unreal 프로젝트인지 확인한 뒤 APlayerController 기반 .h/.cpp 파일 위치를 정해야 합니다.";

        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            userText,
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            userText,
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RetriesNoToolAnswerForCanYouWriteUnrealControllerQuestion()
    {
        var userText = "이 폴더에 언리얼 엔진에 사용할 C++로직을 작성하려고 한다 player가 wasd로 움직일수 있는 Player Controller 로직을 작성 해줄수 있나 ?";
        var assistantText = "가능합니다. Unreal 프로젝트라면 APlayerController 기반 .h/.cpp로 WASD 입력 바인딩을 작성할 수 있습니다.";

        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            userText,
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            userText,
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RetriesHalfValidFeasibilityGreetingWithoutTools()
    {
        var assistantText = "네, 가능합니다. 이 폴더가 언리얼 엔진 프로젝트인지 먼저 확인해야 정확한 경로에 파일을 작성할 수 있습니다.안녕하세요! 무엇을 도와드릴까요?";

        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            "이 폴더에 언리얼 엔진에 사용할 C++로직을 작성하려고 한다 player가 wasd로 움직일수 있는 Player Controller 로직을 작성 해줄수 있나 ?",
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "이 폴더에 언리얼 엔진에 사용할 C++로직을 작성하려고 한다 player가 wasd로 움직일수 있는 Player Controller 로직을 작성 해줄수 있나 ?",
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RetriesTextOnlyInspectionClaimWithoutTools()
    {
        var assistantText = "가능합니다. 이 폴더가 언리얼 엔진 프로젝트인지 먼저 확인해야 정확한 경로에 파일을 작성할 수 있습니다.";

        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            "이 폴더에 언리얼 엔진에 사용할 C++로직을 작성하려고 한다 player가 wasd로 움직일수 있는 Player Controller 로직을 작성 해줄수 있나 ?",
            assistantText,
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesWhenNoToolAnswerEndsWithGreeting()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "이 폴더에 언리얼 엔진에 사용할 C++로직을 작성하려고 한다 player가 wasd로 움직일수 있는 Player Controller 로직을 작성 해줄수 있나 ?",
            "네, 가능합니다. 무엇을 도와드릴까요?",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_StillRejectsNoToolAnswerForExplicitUnrealScriptCreation()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "언리얼 엔진에 사용할 스크립트를 바로 만들어줘",
            "Unreal Engine용 스크립트를 만들어 드리겠습니다.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RetriesFuturePromiseWithKoreanCreateWord()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            "\uD604\uC7AC \uC6CC\uD06C\uC2A4\uD398\uC774\uC2A4\uAC00 \uBE44\uC5B4 \uC788\uC73C\uBBC0\uB85C Vite + React + JavaScript \uC2A4\uD0C0\uD130 \uD504\uB85C\uC81D\uD2B8\uB97C \uC0DD\uC131\uD558\uACA0\uC2B5\uB2C8\uB2E4.",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_AllowsFocusedQuestionForBareNewProject()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryNoToolCodingFallback(
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            "\uC88B\uC2B5\uB2C8\uB2E4. \uC5B4\uB5A4 \uC885\uB958\uC758 \uD504\uB85C\uC81D\uD2B8\uB97C \uC6D0\uD558\uC2DC\uB098\uC694? \uC608: \uC6F9\uC0AC\uC774\uD2B8, Python \uB370\uC774\uD130 \uB3C4\uAD6C, API, \uAC8C\uC784, CLI \uB3C4\uAD6C",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            "\uC88B\uC2B5\uB2C8\uB2E4. \uC5B4\uB5A4 \uC885\uB958\uC758 \uD504\uB85C\uC81D\uD2B8\uB97C \uC6D0\uD558\uC2DC\uB098\uC694? \uC608: \uC6F9\uC0AC\uC774\uD2B8, Python \uB370\uC774\uD130 \uB3C4\uAD6C, API, \uAC8C\uC784, CLI \uB3C4\uAD6C",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.False(shouldRetry);
        Assert.False(shouldReject);
    }

    [Fact]
    public async Task DesktopAgentService_RetryPromptUsesTaskContractForNoToolCreateDirectoryAnswer()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ChatResponse("{\"type\":\"Action\",\"confidence\":0.95,\"rationale\":\"The user asked to create a folder.\",\"actionKind\":\"create\",\"requiresWrite\":true,\"requiresShell\":false,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"),
            StreamTextResponse("\uD3F4\uB354\uB97C \uB9CC\uB4E4 \uC218 \uC788\uC2B5\uB2C8\uB2E4."),
            StreamTextResponse("create_directory\uB97C \uD638\uCD9C\uD574\uC57C \uD569\uB2C8\uB2E4."));
        var service = CreateDesktopAgentService(httpClientFactory);

        await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding",
                DesktopMaxToolSteps = 3
            },
            "logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918",
            workspaceRoot: root,
            permissionEnforcer: new AllowAllPermissionEnforcer());

        Assert.True(httpClientFactory.RequestBodies.Count >= 3);
        Assert.Contains(httpClientFactory.RequestBodies, body => body.Contains("Current task contract", StringComparison.Ordinal) &&
                                                                 body.Contains("create_directory tool result", StringComparison.Ordinal));
        var retryRequestBody = httpClientFactory.RequestBodies[^1];
        Assert.Contains("create_directory", retryRequestBody, StringComparison.Ordinal);
        Assert.Contains("folder", retryRequestBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopAgentService_E2eCreatesDirectoryFromExplicitCommand()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ChatResponse("{\"type\":\"Action\",\"confidence\":0.95,\"rationale\":\"The user asked to create a folder.\",\"actionKind\":\"create\",\"requiresWrite\":true,\"requiresShell\":false,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"),
            StreamToolCallResponse("tool-create-dir", "create_directory", new Dictionary<string, object?> { ["path"] = "logs" }),
            StreamTextResponse("logs \uD3F4\uB354\uB97C \uC0DD\uC131\uD588\uC2B5\uB2C8\uB2E4."));
        var service = CreateDesktopAgentService(httpClientFactory);
        var runSteps = new List<string>();
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => throw new InvalidOperationException("Low-risk directory creation should not request approval."));

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding",
                DesktopMaxToolSteps = 3
            },
            "logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer,
            toolCallbacks: new DesktopToolCallbacks
            {
                OnRunStep = (_, title, detail) => runSteps.Add($"{title}: {detail}")
            });

        Assert.True(Directory.Exists(Path.Combine(root, "logs")));
        Assert.Empty(permissionEnforcer.RequestedTools);
        Assert.Contains("logs", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(runSteps, step => step.Contains("Contract evidence: CreateDirectory", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DesktopAgentService_LlmFirstRegressionRetriesFalseSuccessThenExecutesContractTool()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ChatResponse("{\"type\":\"Action\",\"confidence\":0.95,\"rationale\":\"The user asked to create a folder.\",\"actionKind\":\"create\",\"requiresWrite\":true,\"requiresShell\":false,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"),
            StreamTextResponse("logs \uD3F4\uB354\uB97C \uC0DD\uC131\uD588\uC2B5\uB2C8\uB2E4."),
            StreamToolCallResponse("tool-create-dir", "create_directory", new Dictionary<string, object?> { ["path"] = "logs" }),
            StreamTextResponse("logs \uD3F4\uB354\uB97C create_directory \uACB0\uACFC\uB85C \uC0DD\uC131\uD588\uC2B5\uB2C8\uB2E4."));
        var service = CreateDesktopAgentService(httpClientFactory);
        var runSteps = new List<string>();
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => throw new InvalidOperationException("Low-risk directory creation should not request approval."));

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding",
                DesktopMaxToolSteps = 4
            },
            "logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer,
            toolCallbacks: new DesktopToolCallbacks
            {
                OnRunStep = (_, title, detail) => runSteps.Add($"{title}: {detail}")
            });

        Assert.True(Directory.Exists(Path.Combine(root, "logs")));
        Assert.Empty(permissionEnforcer.RequestedTools);
        Assert.Contains("logs", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(runSteps, step => step.Contains("Task contract: retry", StringComparison.Ordinal));
        Assert.Contains(runSteps, step => step.Contains("Contract evidence: CreateDirectory", StringComparison.Ordinal));
        Assert.Contains(httpClientFactory.RequestBodies, body =>
            body.Contains("Latest user request priority", StringComparison.Ordinal) &&
            body.Contains("Current task contract", StringComparison.Ordinal));
        Assert.True(httpClientFactory.RequestBodies.Count >= 4);
    }

    [Fact]
    public async Task DesktopAgentService_E2eCreatesEmptyFileFromExplicitCommandWithoutApproval()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ChatResponse("{\"type\":\"Action\",\"confidence\":0.95,\"rationale\":\"The user asked to create a file.\",\"actionKind\":\"create\",\"requiresWrite\":true,\"requiresShell\":false,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"),
            StreamToolCallResponse("tool-write-file", "write_file", new Dictionary<string, object?> { ["path"] = "notes.md", ["content"] = "", ["overwrite"] = false }),
            StreamTextResponse("notes.md \uD30C\uC77C\uC744 \uC0DD\uC131\uD588\uC2B5\uB2C8\uB2E4."));
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => throw new InvalidOperationException("New empty file creation should not request approval."));

        var result = await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding",
                DesktopMaxToolSteps = 3
            },
            "notes.md \uD30C\uC77C \uD558\uB098 \uC0DD\uC131\uD574\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer);

        Assert.True(File.Exists(Path.Combine(root, "notes.md")));
        Assert.Equal(string.Empty, File.ReadAllText(Path.Combine(root, "notes.md")));
        Assert.Empty(permissionEnforcer.RequestedTools);
        Assert.Contains("notes.md", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopAgentService_E2eRunsVerificationCommandWithoutApproval()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ChatResponse("{\"type\":\"Action\",\"confidence\":0.95,\"rationale\":\"The user asked to run verification.\",\"actionKind\":\"shell\",\"requiresWrite\":false,\"requiresShell\":true,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"),
            StreamToolCallResponse("tool-bash", "bash", new Dictionary<string, object?> { ["command"] = "dotnet test --help", ["timeout"] = 30000 }),
            StreamTextResponse("\uD14C\uC2A4\uD2B8 \uBA85\uB839\uC744 \uC2E4\uD589\uD588\uC2B5\uB2C8\uB2E4."));
        var service = CreateDesktopAgentService(httpClientFactory);
        var runSteps = new List<string>();
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => throw new InvalidOperationException("Verification command should not request approval in Coding mode."));

        await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding",
                DesktopMaxToolSteps = 3
            },
            "\uD14C\uC2A4\uD2B8 \uB3CC\uB824\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer,
            toolCallbacks: new DesktopToolCallbacks
            {
                OnRunStep = (_, title, detail) => runSteps.Add($"{title}: {detail}")
            });

        Assert.Empty(permissionEnforcer.RequestedTools);
        Assert.Contains(runSteps, step => step.Contains("Contract evidence: RunVerification", StringComparison.Ordinal) &&
                                         step.Contains("dotnet test --help", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DesktopAgentService_AttachesSearchAndSummarizeEvidenceLimitContract()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ChatResponse("{\"type\":\"Hybrid\",\"confidence\":0.93,\"rationale\":\"The user asked to search and summarize reviews.\",\"actionKind\":\"search\",\"requiresWrite\":false,\"requiresShell\":false,\"requiresNetwork\":true,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"),
            StreamTextResponse("\uC77C\uBC18\uC801\uC73C\uB85C \uD6C4\uAE30\uB294 \uC88B\uC744 \uAC83\uC785\uB2C8\uB2E4."),
            StreamTextResponse("\uC6F9 \uAC80\uC0C9 \uB3C4\uAD6C\uAC00 \uC5C6\uC5B4 \uADFC\uAC70\uB97C \uD655\uC778\uD560 \uC218 \uC5C6\uC2B5\uB2C8\uB2E4."));
        var service = CreateDesktopAgentService(httpClientFactory);

        await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding",
                DesktopMaxToolSteps = 3
            },
            "\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918",
            workspaceRoot: root,
            permissionEnforcer: new AllowAllPermissionEnforcer());

        Assert.True(httpClientFactory.RequestBodies.Count >= 3);
        var allRequestBodies = string.Join("\n", httpClientFactory.RequestBodies);
        Assert.Contains("search", allRequestBodies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("summarize", allRequestBodies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("search/read/fetch evidence", allRequestBodies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("clear limitation report", allRequestBodies, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopAgentService_E2eUsesWebSearchForSearchAndSummarize()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new SequentialStubHttpClientFactory(
            ChatResponse("{\"type\":\"Hybrid\",\"confidence\":0.93,\"rationale\":\"The user asked to search and summarize reviews.\",\"actionKind\":\"search\",\"requiresWrite\":false,\"requiresShell\":false,\"requiresNetwork\":true,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"),
            StreamToolCallResponse("tool-web-search", "web_search", new Dictionary<string, object?> { ["query"] = "\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30", ["max_results"] = 3 }),
            StreamTextResponse("\uAC80\uC0C9 \uADFC\uAC70\uB97C \uBC14\uD0D5\uC73C\uB85C \uC815\uB9AC\uD588\uC2B5\uB2C8\uB2E4."));
        var service = CreateDesktopAgentService(httpClientFactory, new FakeWebSearchTool());
        var runSteps = new List<string>();
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => throw new InvalidOperationException("web_search should be allowed by Coding policy."));

        await service.SendAsync(
            new ProviderConfiguration
            {
                Provider = "openai",
                BaseUrl = "http://localhost/v1",
                Model = "intent-test",
                DesktopAutoAttachWorkspaceContext = false,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding",
                DesktopMaxToolSteps = 3
            },
            "\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918",
            workspaceRoot: root,
            permissionEnforcer: permissionEnforcer,
            toolCallbacks: new DesktopToolCallbacks
            {
                OnRunStep = (_, title, detail) => runSteps.Add($"{title}: {detail}")
            });

        Assert.Empty(permissionEnforcer.RequestedTools);
        Assert.Contains(runSteps, step => step.Contains("Evidence: web_search", StringComparison.Ordinal));
        Assert.Contains(runSteps, step => step.Contains("Contract evidence: SearchAndSummarize", StringComparison.Ordinal));
    }

    [Fact]
    public void DesktopAgentService_RejectsDeleteActionSelfDescriptionAfterReadOnlyLoop()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "test\uD30C\uC77C\uC744 \uC0AD\uC81C\uD574\uC918",
            "## AgentQ Desktop\uC774 \uBB34\uC5C7\uC778\uAC00\uC694? AgentQ Desktop\uC740 Windows \uB370\uC2A4\uD06C\uD1B1\uC5D0\uC11C \uB3D9\uC791\uD558\uB294 \uCF54\uB529 AI \uC2DC\uC2A4\uD15C\uC785\uB2C8\uB2E4.",
            executedToolCount: 4,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.General);

        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_AllowsPermissionDeniedReportForDeleteAction()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "test\uD30C\uC77C\uC744 \uC0AD\uC81C\uD574\uC918",
            "\uC0AD\uC81C \uAD8C\uD55C\uC774 \uAC70\uBD80\uB418\uC5B4 test \uD30C\uC77C\uC744 \uC0AD\uC81C\uD558\uC9C0 \uBABB\uD588\uC2B5\uB2C8\uB2E4.",
            executedToolCount: 1,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.General);

        Assert.False(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RejectsFuturePromiseAfterRetry()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "\uAC1C\uBC1C\uC790 \uAE30\uBCF8 \uB2E8\uC5B4\uC7A5 \uC6F9",
            "\uC5B4\uB5A4 \uC885\uB958\uC758 \uD504\uB85C\uC81D\uD2B8\uC778\uC9C0 \uBA85\uD655\uD574\uC84C\uB124\uC694. \uAC1C\uBC1C\uC790 \uAE30\uBCF8 \uB2E8\uC5B4\uC7A5 \uC6F9\uC744 Vite + React + JavaScript\uB85C \uB9CC\uB4E4\uC5B4 \uB4DC\uB9AC\uACA0\uC2B5\uB2C8\uB2E4.",
            executedToolCount: 1,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_RetriesGenericGreetingAfterReadOnlyToolUse()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uC0DD\uC131",
            "\uC548\uB155\uD558\uC138\uC694! \uBB34\uC5C7\uC744 \uB3C4\uC640\uB4DC\uB9B4\uAE4C\uC694?",
            executedToolCount: 1,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesGenericGreetingForPythonDataToolRequest()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uD30C\uC774\uC36C\uC73C\uB85C \uAC04\uB2E8\uD55C \uB370\uC774\uD130 \uBD84\uC11D \uB3C4\uAD6C\uB97C \uB9CC\uB4E4\uC5B4 \uBCF4\uC790",
            "\uC548\uB155\uD558\uC138\uC694! \uBB34\uC5C7\uC744 \uB3C4\uC640\uB4DC\uB9B4\uAE4C\uC694?",
            executedToolCount: 0,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesAgentQIdentityGreetingAfterWorkspaceLook()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uC5EC\uAE30\uC5D0 \uB0B4 \uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            "\uBA3C\uC800 \uC791\uC5C5 \uACF5\uAC04\uC744 \uC0B4\uD3B4\uBCF4\uACA0\uC2B5\uB2C8\uB2E4.\uB124, \uB9DE\uC2B5\uB2C8\uB2E4! \uC800\uB294 AgentQ Desktop\uC785\uB2C8\uB2E4. robot0971-art \uB2D8\uC774 \uAC1C\uBC1C\uD55C Windows \uB370\uC2A4\uD06C\uD1B1 \uCF54\uB529 \uC5B4\uC2DC\uC2A4\uD134\uD2B8\uC785\uB2C8\uB2E4.\n\n\uBB34\uC5C7\uC744 \uB3C4\uC640\uB4DC\uB9B4\uAE4C\uC694?",
            executedToolCount: 1,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RetriesGreetingForTerseKoreanProjectDirection()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryGenericGreetingFallback(
            "\uAC1C\uBC1C\uC790 \uAE30\uBCF8 \uB2E8\uC5B4\uC7A5 \uC6F9",
            "\uC548\uB155\uD558\uC138\uC694! AgentQ Desktop\uC785\uB2C8\uB2E4. \uBB34\uC5C7\uC744 \uB3C4\uC640\uB4DC\uB9B4\uAE4C\uC694?",
            executedToolCount: 1,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_RejectsNoChangeFeatureAnswerAfterReadOnlyToolUse()
    {
        var shouldReject = DesktopAgentService.ShouldRejectNoToolCodingCompletion(
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uC0DD\uC131",
            "\uD604\uC7AC \uD504\uB85C\uC81D\uD2B8\uB294 Vite + React \uAE30\uBC18\uC758 \uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uC571\uC73C\uB85C \uBCF4\uC785\uB2C8\uB2E4. \uC694\uCCAD\uD558\uC2E0 \uAE30\uB2A5\uC744 \uC54C\uB824\uC8FC\uC138\uC694.",
            executedToolCount: 2,
            fileChanges: [],
            AgentWorkMode.Coding,
            DesktopTaskKind.Feature);

        Assert.True(shouldReject);
    }

    [Fact]
    public void DesktopAgentService_DoesNotRetryManualFallbackAfterToolsRan()
    {
        var shouldRetry = DesktopAgentService.ShouldRetryManualFallback(
            "\uC544\uB798\uCC98\uB7FC \uC218\uC815\uD558\uC138\uC694.\n```csharp\nDeliberateAgentQCompileBreak();\n```",
            executedToolCount: 1,
            fileChanges: [],
            AgentWorkMode.Coding);

        Assert.False(shouldRetry);
    }

    [Fact]
    public void DesktopAgentService_TruncatedToolResultSavesFullOutputForInspection()
    {
        var root = CreateTempDirectory();
        var fullOutput = new string('x', 25000);

        var preview = DesktopAgentService.TruncateToolResult(
            fullOutput,
            root,
            out var wasTruncated,
            out var savedPath);

        Assert.True(wasTruncated);
        Assert.NotNull(savedPath);
        Assert.True(File.Exists(savedPath));
        Assert.StartsWith(Path.Combine(root, ".agentq", "tool-output"), savedPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fullOutput, File.ReadAllText(savedPath));
        Assert.Contains("[tool result truncated]", preview, StringComparison.Ordinal);
        Assert.Contains("Full output saved to:", preview, StringComparison.Ordinal);
        Assert.Contains("read_file with offset/limit", preview, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", 0, true)]
    [InlineData("   ", 0, true)]
    [InlineData("done", 0, false)]
    [InlineData("", 1, false)]
    public void DesktopAgentService_RetriesEmptyModelResponses(string text, int toolUseCount, bool expected)
    {
        Assert.Equal(expected, DesktopAgentService.ShouldRetryEmptyResponse(text, toolUseCount));
    }

    [Fact]
    public async Task DesktopAgentService_ContextForUnrealFeasibilityQuestionAvoidsSessionAndLinkDrift()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var userText = "이 폴더에 언리얼 엔진에서 사용할 플레이어 컨트롤러 C++ 로직을 작성하려 한다 가능한가?";
        var profile = DesktopPromptAssemblyService.BuildTaskProfile(userText);
        var projectScaffoldPlan = new ProjectScaffoldPlanner().Plan(userText, root);

        var context = await InvokeBuildContextOnlyAsync(
            service,
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            userText,
            root,
            new ProjectMemory { WorkspaceRoot = root },
            new ProjectAgentConfig(),
            profile,
            projectScaffoldPlan,
            []);

        Assert.Equal(DesktopTaskKind.Feature, profile.Kind);
        Assert.Contains("do not tell the user you lack previous conversation memory", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Answer the latest user request directly", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Link capability rule", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DesktopAgentService_ContextStartsWithLatestUserRequestPriority()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "Old context says analyze architecture.");
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var userText = "logs 폴더 만들어줘";
        var profile = DesktopPromptAssemblyService.BuildTaskProfile(userText);
        var projectScaffoldPlan = new ProjectScaffoldPlanner().Plan(userText, root);

        var context = await InvokeBuildContextOnlyAsync(
            service,
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            userText,
            root,
            new ProjectMemory
            {
                WorkspaceRoot = root,
                WorkspaceRules = ["Always analyze architecture before editing."]
            },
            new ProjectAgentConfig(),
            profile,
            projectScaffoldPlan,
            []);

        Assert.StartsWith("Latest user request priority:", context, StringComparison.Ordinal);
        Assert.Contains("- Latest user request: logs 폴더 만들어줘", context, StringComparison.Ordinal);
        Assert.Contains("Do not treat supplemental context", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("follow the latest user request and the current task contract", context, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            context.IndexOf("Latest user request priority:", StringComparison.Ordinal) <
            context.IndexOf("Current task contract", StringComparison.Ordinal),
            "Latest request priority should appear before the task contract and all supplemental context.");
        Assert.True(
            context.IndexOf("Current task contract", StringComparison.Ordinal) <
            context.IndexOf("Workspace context snapshot", StringComparison.Ordinal),
            "Task contract should appear before broad workspace snapshots.");
    }

    [Fact]
    public async Task DesktopAgentService_DoesNotRequestProjectWriteForConsultativeProjectQuestions()
    {
        const string actionClassifierResponse =
            """
            {
              "id": "chatcmpl_intent_action",
              "model": "intent-test",
              "choices": [
                {
                  "index": 0,
                  "message": {
                    "role": "assistant",
                    "content": "{\"type\":\"Action\",\"confidence\":0.97,\"rationale\":\"The user mentions making a project.\",\"actionKind\":\"create\",\"requiresWrite\":true,\"requiresShell\":false,\"requiresNetwork\":false,\"isConcreteEnough\":true,\"clarifyingQuestion\":\"\"}"
                  },
                  "finish_reason": "stop"
                }
              ]
            }
            """;
        var prompts = new[]
        {
            "\uADF8\uB7FC \uC6F9\uC0AC\uC774\uD2B8\uB294 \uC5B4\uB5A4\uAC78 \uB9CC\uB4E4\uC5B4 \uBCFC\uAE4C",
            "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uC0AC\uC774\uD2B8 \uB9CC\uB4E4\uAE4C \uD558\uB294\uB370 \uAD1C\uCC2E\uC744\uAE4C?",
            "\uC8FC\uC2DD \uBD84\uC11D \uC0AC\uC774\uD2B8\uB97C \uB9CC\uB4E4\uC5B4\uBCF4\uBA74 \uC5B4\uB5A8\uAE4C?",
            "\uAC1C\uBC1C\uC790 \uC6A9\uC5B4\uC9D1 \uC6F9\uC0AC\uC774\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uC740\uB370 \uC5B4\uB5A4 \uBC29\uD5A5\uC774 \uC88B\uC744\uAE4C?",
            "\uC1FC\uD551\uBAB0 \uB9CC\uB4E4\uC5B4\uBCFC\uAE4C \uD558\uB294\uB370 \uAE30\uB2A5\uC740 \uBB50\uAC00 \uC88B\uC744\uAE4C?",
            "\uAC1C\uBC1C\uC790\uB4E4\uC774 \uC54C\uC544\uC57C\uD560 IT\uC6A9\uC5B4 \uB2E8\uC5B4\uC7A5\uC744 \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4 \uC5B4\uB5A4 \uAE30\uC220\uC2A4\uD14D\uC774 \uC88B\uC744\uAE4C?"
        };
        var projectWriteRequests = 0;

        foreach (var prompt in prompts)
        {
            var root = CreateTempDirectory();
            using var httpClientFactory = new StubHttpClientFactory(actionClassifierResponse, contentType: "application/json");
            var service = CreateDesktopAgentService(httpClientFactory);
            var permissionEnforcer = new RecordingPermissionEnforcer(_ => true);

            var result = await service.SendAsync(
                new ProviderConfiguration
                {
                    Provider = "openai",
                    BaseUrl = "http://localhost/v1",
                    Model = "intent-test",
                    DesktopAutoAttachWorkspaceContext = false,
                    DesktopAutoFetchLinks = false,
                    DesktopWorkMode = "Coding"
                },
                prompt,
                workspaceRoot: root,
                permissionEnforcer: permissionEnforcer);

            projectWriteRequests += permissionEnforcer.RequestedTools.Count(tool => tool == "create_project_scaffold");
            Assert.False(File.Exists(Path.Combine(root, "package.json")));
            Assert.DoesNotContain("create_project_scaffold", permissionEnforcer.RequestedTools);
            Assert.NotEmpty(result);
        }

        Assert.Equal(0, projectWriteRequests);
    }

    [Fact]
    public async Task DesktopAgentService_StopsRepeatedReadOnlyToolCalls()
    {
        var root = CreateTempDirectory();
        var toolRegistry = new ToolRegistry();
        toolRegistry.Register(new ListDirectoryTool());
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var input = JsonSerializer.Serialize(new Dictionary<string, object?> { ["path"] = "." });
        var toolUses = new[]
        {
            ChatContent.CreateToolUse("tool-list-1", "list_directory", input),
            ChatContent.CreateToolUse("tool-list-2", "list_directory", input),
            ChatContent.CreateToolUse("tool-list-3", "list_directory", input)
        };
        var errorMessages = new List<string>();

        var results = await InvokeExecuteToolsAsync(
            service,
            toolUses,
            toolRegistry,
            new AllowAllPermissionEnforcer(),
            new DesktopToolCallbacks
            {
                OnToolError = (_, message) => errorMessages.Add(message)
            },
            root);

        Assert.Equal(3, results.Count);
        Assert.False(results[0].IsToolError);
        Assert.False(results[1].IsToolError);
        Assert.True(results[2].IsToolError);
        Assert.Contains("Repeated read-only tool call detected", results[2].ToolResult, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(errorMessages, message => message.Contains("Repeated read-only tool call detected", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DesktopAgentService_BlocksStateChangingToolForConversationIntentBeforePermission()
    {
        var root = CreateTempDirectory();
        var planRegistry = new ProjectScaffoldPlanRegistry();
        var toolRegistry = new ToolRegistry();
        toolRegistry.Register(new DesktopProjectScaffoldCreateTool(root, planRegistry: planRegistry));
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => true);
        var input = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["planId"] = "psc_missing",
            ["planHash"] = "hash"
        });

        var results = await InvokeExecuteToolsAsync(
            service,
            [ChatContent.CreateToolUse("tool-scaffold", "create_project_scaffold", input)],
            toolRegistry,
            permissionEnforcer,
            new DesktopToolCallbacks(),
            root,
            TurnIntentClassifier.Classify("\uC0C8 \uD504\uB85C\uC81D\uD2B8 \uB9CC\uB4E4\uC5B4 \uBCF4\uACE0 \uC2F6\uC740\uB370 \uC5B4\uB5BB\uAC8C \uC88B\uC744\uAE4C?"));

        var result = Assert.Single(results);
        Assert.True(result.IsToolError);
        Assert.Contains("Project scaffold planId is missing", result.ToolResult, StringComparison.Ordinal);
        Assert.Contains("create_project_scaffold", permissionEnforcer.RequestedTools);
        Assert.False(File.Exists(Path.Combine(root, "package.json")));
    }

    [Fact]
    public async Task DesktopAgentService_AttachesRelevantSystemSkillContext()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var userText = "포트폴리오 홈페이지 만들어줘";
        var profile = DesktopPromptAssemblyService.BuildTaskProfile(userText);
        var projectScaffoldPlan = new ProjectScaffoldPlanner().Plan(userText, root);
        var selectedSkills = new SystemSkillService().SelectRelevantSkills(userText, root, profile);
        var config = new ProviderConfiguration
        {
            DesktopAutoAttachWorkspaceContext = false,
            DesktopAutoFetchLinks = false,
            DesktopWorkMode = "Coding"
        };

        var context = await InvokeBuildContextOnlyAsync(
            service,
            config,
            userText,
            root,
            new ProjectMemory { WorkspaceRoot = root },
            new ProjectAgentConfig(),
            profile,
            projectScaffoldPlan,
            selectedSkills);

        Assert.Contains("Use this as supplemental runtime context", context, StringComparison.Ordinal);
        Assert.Contains("Skill active: tool use required for file-producing tasks.", context, StringComparison.Ordinal);
        Assert.Contains("Relevant AgentQ system skills:", context, StringComparison.Ordinal);
        Assert.Contains("[greenfield-project-scaffold] Greenfield Project Scaffold", context, StringComparison.Ordinal);
        Assert.True(
            context.IndexOf("Relevant AgentQ system skills:", StringComparison.Ordinal) <
            context.IndexOf("Project scaffold preflight plan:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DesktopAgentService_ContextForEmptyGreenfieldProjectBlocksWorkflowAnalysis()
    {
        var root = CreateTempDirectory();
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var userText = "\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uD648\uD398\uC774\uC9C0 \uB9CC\uB4E4\uC5B4\uC918";
        var profile = DesktopPromptAssemblyService.BuildTaskProfile(userText);
        var projectScaffoldPlan = new ProjectScaffoldPlanner().Plan(userText, root);
        var selectedSkills = new SystemSkillService().SelectRelevantSkills(userText, root, profile);

        var context = await InvokeBuildContextOnlyAsync(
            service,
            new ProviderConfiguration
            {
                DesktopAutoAttachWorkspaceContext = true,
                DesktopAutoFetchLinks = false,
                DesktopWorkMode = "Coding"
            },
            userText,
            root,
            new ProjectMemory { WorkspaceRoot = root },
            new ProjectAgentConfig(),
            profile,
            projectScaffoldPlan,
            selectedSkills);

        Assert.Equal(DesktopTaskKind.Feature, profile.Kind);
        Assert.Contains("Workspace state: empty greenfield workspace", context);
        Assert.Contains("Do not respond with workflow/codebase analysis", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Project scaffold preflight plan", context);
        Assert.Contains("create_project_scaffold", context);
    }

    [Fact]
    public async Task DesktopAgentService_AttachesTextDocumentContent()
    {
        var root = CreateTempDirectory();
        var documentPath = Path.Combine(root, "notes.md");
        await File.WriteAllTextAsync(documentPath, "# 실제 문서\n\nIT 용어: API, CDN, CORS");

        var message = await InvokeCreateUserMessageAsync(
            "이 문서 요약해줘",
            [
                new DesktopAttachment
                {
                    Path = documentPath,
                    FileName = "notes.md",
                    MediaType = "text/markdown"
                }
            ]);

        var combinedText = string.Join(
            "\n",
            message.Content
                .Where(content => content.Type == ContentType.Text)
                .Select(content => content.Text));

        Assert.Contains("Attached document: notes.md", combinedText, StringComparison.Ordinal);
        Assert.Contains("IT 용어: API, CDN, CORS", combinedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DesktopAgentService_DoesNotPromptForLowRiskDirectoryCreation()
    {
        var root = CreateTempDirectory();
        var registry = new ToolRegistry();
        registry.Register(new CreateDirectoryTool());
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var permissionEnforcer = new RecordingPermissionEnforcer(_ => throw new InvalidOperationException("Low-risk folder creation should not request approval."));

        var previousRoot = Environment.GetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT");
        Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", root);
        try
        {
            var results = await InvokeExecuteToolsAsync(
                service,
                [
                    ChatContent.CreateToolUse(
                        "tool-create-dir",
                        "create_directory",
                        new Dictionary<string, object?> { ["path"] = "test2" })
                ],
                registry,
                permissionEnforcer,
                new DesktopToolCallbacks(),
                root,
                new TurnIntentClassification
                {
                    Type = TurnIntentType.Action,
                    Confidence = 0.96,
                    ActionKind = "create",
                    RequiresWrite = true,
                    IsConcreteEnough = true
                });

            Assert.Empty(permissionEnforcer.RequestedTools);
            var toolResult = Assert.Single(results);
            Assert.False(toolResult.IsToolError, toolResult.ToolResult);
            using var document = JsonDocument.Parse(toolResult.ToolResult ?? "{}");
            var directoryPath = document.RootElement.GetProperty("directoryPath").GetString() ?? string.Empty;
            Assert.True(Directory.Exists(directoryPath), directoryPath);
            Assert.Equal(Path.GetFullPath(Path.Combine(root, "test2")), Path.GetFullPath(directoryPath));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", previousRoot);
        }
    }

    [Fact]
    public async Task DesktopAgentService_RecordsTaskContractEvidenceForCreateDirectory()
    {
        var root = CreateTempDirectory();
        var registry = new ToolRegistry();
        registry.Register(new CreateDirectoryTool());
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);
        var runSteps = new List<string>();

        var previousRoot = Environment.GetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT");
        Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", root);
        try
        {
            var results = await InvokeExecuteToolsAsync(
                service,
                [
                    ChatContent.CreateToolUse(
                        "tool-create-dir",
                        "create_directory",
                        new Dictionary<string, object?> { ["path"] = "logs" })
                ],
                registry,
                new AllowAllPermissionEnforcer(),
                new DesktopToolCallbacks
                {
                    OnRunStep = (_, title, detail) => runSteps.Add($"{title}: {detail}")
                },
                root,
                taskContract: UserIntentTranslator.Translate("logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918"));

            var toolResult = Assert.Single(results);
            Assert.False(toolResult.IsToolError, toolResult.ToolResult);
            Assert.Contains(runSteps, step =>
                step.Contains("Contract evidence: CreateDirectory", StringComparison.Ordinal) &&
                step.Contains("create_directory completed for logs", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", previousRoot);
        }
    }

    [Fact]
    public async Task DesktopAgentService_AllowsSafeReadToolWhenIntentIsConversation()
    {
        var root = CreateTempDirectory();
        var registry = new ToolRegistry();
        registry.Register(new ListDirectoryTool());
        using var httpClientFactory = new StubHttpClientFactory("{}");
        var service = CreateDesktopAgentService(httpClientFactory);

        var previousRoot = Environment.GetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT");
        Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", root);
        try
        {
            var results = await InvokeExecuteToolsAsync(
                service,
                [
                    ChatContent.CreateToolUse(
                        "tool-list-dir",
                        "list_directory",
                        new Dictionary<string, object?> { ["path"] = "." })
                ],
                registry,
                new AllowAllPermissionEnforcer(),
                new DesktopToolCallbacks(),
                root,
                new TurnIntentClassification
                {
                    Type = TurnIntentType.Conversation,
                    Confidence = 0.94,
                    ActionKind = "discuss",
                    IsConcreteEnough = true
                });

            var toolResult = Assert.Single(results);
            Assert.False(toolResult.IsToolError, toolResult.ToolResult);
            Assert.DoesNotContain("Turn intent is Conversation", toolResult.ToolResult, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTQ_WORKSPACE_ROOT", previousRoot);
        }
    }
}
