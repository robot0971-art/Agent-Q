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
    public void MainWindow_DoesNotExposeStaticErrorLegendInStatusPanel()
    {
        var xaml = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "MainWindow.xaml"));

        Assert.DoesNotContain("Text=\"ERROR\"", xaml);
    }

    [Fact]
    public void MainWindow_ExposesRunPermissionStatusAndResetAction()
    {
        var xaml = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "MainWindow.xaml"));
        var codeBehind = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("RunPermissionStatusText", xaml, StringComparison.Ordinal);
        Assert.Contains("CanClearRunPermissions", xaml, StringComparison.Ordinal);
        Assert.Contains("ResetRunPermissions_OnClick", xaml, StringComparison.Ordinal);
        Assert.Contains("ClearRunPermissions", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void RunTimelinePanel_WrapsLongEvidenceTextWithoutHorizontalScroll()
    {
        var xaml = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Views", "RunTimelinePanel.xaml"));

        Assert.Contains("ScrollViewer.HorizontalScrollBarVisibility=\"Disabled\"", xaml, StringComparison.Ordinal);
        Assert.Contains("TextWrapping=\"WrapWithOverflow\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopClipboardService_ReportsClipboardFailureWithoutThrowing()
    {
        var viewModel = new MainViewModel();
        var service = new DesktopClipboardService(_ => throw new InvalidOperationException("clipboard is busy"));

        var exception = Record.Exception(() => service.CopyMessage(
            viewModel,
            new ChatMessageViewModel
            {
                Role = "AgentQ",
                Content = "hello"
            }));

        Assert.Null(exception);
        Assert.Contains("Clipboard copy failed", viewModel.StatusText);
    }

    [Fact]
    public void DesktopClipboardService_RetriesTransientClipboardFailure()
    {
        var viewModel = new MainViewModel();
        var attempts = 0;
        var service = new DesktopClipboardService(_ =>
        {
            attempts++;
            if (attempts < 3)
            {
                throw new InvalidOperationException("clipboard is busy");
            }
        });

        service.CopyText(viewModel, "hello", "copied");

        Assert.Equal(3, attempts);
        Assert.Equal("copied", viewModel.StatusText);
    }

    [Fact]
    public void DesktopClipboardService_ReportsNothingToCopyForEmptyMessage()
    {
        var viewModel = new MainViewModel();
        var service = new DesktopClipboardService(_ => throw new InvalidOperationException("should not copy"));

        service.CopyMessage(
            viewModel,
            new ChatMessageViewModel
            {
                Role = "AgentQ",
                Content = string.Empty
            });

        Assert.Equal("Nothing to copy", viewModel.StatusText);
    }

    [Theory]
    [InlineData(AgentWorkMode.Readonly, 20)]
    [InlineData(AgentWorkMode.Coding, 50)]
    [InlineData(AgentWorkMode.FullAgent, 50)]
    public void MainViewModel_ToConfiguration_SetsDesktopToolStepBudget(AgentWorkMode workMode, int expectedMaxToolSteps)
    {
        var viewModel = new MainViewModel
        {
            WorkMode = workMode
        };

        var config = viewModel.ToConfiguration();

        Assert.Equal(expectedMaxToolSteps, config.DesktopMaxToolSteps);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MainViewModel_ToConfiguration_PersistsAutoFetchLinks(bool enabled)
    {
        var viewModel = new MainViewModel
        {
            AutoFetchLinks = enabled
        };

        var config = viewModel.ToConfiguration();

        Assert.Equal(enabled, config.DesktopAutoFetchLinks);
    }

    [Fact]
    public void MainViewModel_ToConfiguration_PersistsEmbeddingSettingsSeparately()
    {
        var viewModel = new MainViewModel
        {
            Provider = "opencode-go",
            ApiKey = "chat-key",
            EmbeddingProvider = "openai",
            EmbeddingModel = "text-embedding-3-small",
            EmbeddingBaseUrl = "https://api.openai.test/v1",
            EmbeddingApiKey = "embedding-key"
        };

        var config = viewModel.ToConfiguration();

        Assert.Equal("opencode-go", config.Provider);
        Assert.Equal("chat-key", config.ApiKey);
        Assert.Equal("openai", config.EmbeddingProvider);
        Assert.Equal("text-embedding-3-small", config.EmbeddingModel);
        Assert.Equal("https://api.openai.test/v1", config.EmbeddingBaseUrl);
        Assert.Equal("embedding-key", config.EmbeddingApiKey);
    }

    [Fact]
    public void MainViewModel_StatusAccentBrush_HighlightsErrorStatus()
    {
        var viewModel = new MainViewModel
        {
            StatusText = "Embedding index failed: model not found"
        };

        Assert.Equal("#F87171", viewModel.StatusAccentBrush);
    }

    [Fact]
    public void MainViewModel_ShowsBaseUrlOnlyForCustomProviders()
    {
        var viewModel = new MainViewModel();

        viewModel.Provider = "opencode-go";
        viewModel.EmbeddingProvider = "openai";
        Assert.False(viewModel.ShowBaseUrlSettings);
        Assert.True(viewModel.ShowEmbeddingSettings);
        Assert.False(viewModel.ShowEmbeddingBaseUrlSettings);

        viewModel.Provider = "custom";
        viewModel.EmbeddingProvider = "custom";
        Assert.True(viewModel.ShowBaseUrlSettings);
        Assert.True(viewModel.ShowEmbeddingSettings);
        Assert.True(viewModel.ShowEmbeddingBaseUrlSettings);

        viewModel.EmbeddingProvider = "none";
        Assert.False(viewModel.ShowEmbeddingSettings);
    }

    [Fact]
    public void MainViewModel_ApplyProviderModels_SelectsFirstModelWhenCurrentIsUnavailable()
    {
        var viewModel = new MainViewModel
        {
            Model = "old-model"
        };

        viewModel.ApplyProviderModels(["new-model", "new-model-mini"], preserveCurrentModel: true);

        Assert.Equal("new-model", viewModel.Model);
        Assert.Equal(["new-model", "new-model-mini"], viewModel.AvailableModels);
    }

    [Fact]
    public void MainViewModel_ToConfiguration_PersistsDesktopUiLanguage()
    {
        var viewModel = new MainViewModel
        {
            UiLanguage = "\uD55C\uAD6D\uC5B4"
        };

        var config = viewModel.ToConfiguration();

        Assert.Equal("\uD55C\uAD6D\uC5B4", config.DesktopUiLanguage);
    }

    [Fact]
    public void MainViewModel_ApplyConfiguration_RestoresDesktopUiLanguage()
    {
        var viewModel = new MainViewModel();

        viewModel.ApplyConfiguration(new ProviderConfiguration
        {
            Provider = "opencode-go",
            Model = "kimi-k2.6",
            BaseUrl = ProviderConfiguration.OpenCodeGoDefaultBaseUrl,
            DesktopUiLanguage = "\uD55C\uAD6D\uC5B4"
        });

        Assert.Equal("\uD55C\uAD6D\uC5B4", viewModel.UiLanguage);
        Assert.Equal("\uC124\uC815", viewModel.SettingsHeaderText);
        Assert.Equal("\uD559\uC2B5 \uD6C4\uBCF4", viewModel.LearningCandidatesText);
        Assert.Equal(DesktopLocalizer.UiText(DesktopText.SettingsHeader, useKoreanUi: true), viewModel.SettingsHeaderText);
        Assert.Equal(DesktopLocalizer.UiText(DesktopText.LearningCandidates, useKoreanUi: true), viewModel.LearningCandidatesText);
        Assert.Equal("Learning candidates", new MainViewModel().LearningCandidatesText);
        Assert.Equal("File", new MainViewModel().MenuFileText);
    }

    [Fact]
    public void MainViewModel_KoreanUiSnapshot_CoversPrimaryDesktopBindings()
    {
        var viewModel = new MainViewModel
        {
            UiLanguage = "\uD55C\uAD6D\uC5B4"
        };

        var snapshot = new Dictionary<string, string>
        {
            [nameof(viewModel.MenuFileText)] = viewModel.MenuFileText,
            [nameof(viewModel.SettingsHeaderText)] = viewModel.SettingsHeaderText,
            [nameof(viewModel.ProjectHeaderText)] = viewModel.ProjectHeaderText,
            [nameof(viewModel.ProjectFolderText)] = viewModel.ProjectFolderText,
            [nameof(viewModel.ChatHeaderText)] = viewModel.ChatHeaderText,
            [nameof(viewModel.AttachFilesText)] = viewModel.AttachFilesText,
            [nameof(viewModel.CodeBlockText)] = viewModel.CodeBlockText,
            [nameof(viewModel.SendText)] = viewModel.SendText,
            [nameof(viewModel.StatusPanelText)] = viewModel.StatusPanelText,
            [nameof(viewModel.RunLogText)] = viewModel.RunLogText,
            [nameof(viewModel.ChangePreviewText)] = viewModel.ChangePreviewText,
            [nameof(viewModel.EvidenceTrailText)] = viewModel.EvidenceTrailText,
            [nameof(viewModel.EvalDashboardText)] = viewModel.EvalDashboardText,
            [nameof(viewModel.LearningCandidatesText)] = viewModel.LearningCandidatesText,
            [nameof(viewModel.SavedMemoryText)] = viewModel.SavedMemoryText,
            [nameof(viewModel.SessionSummaryText)] = viewModel.SessionSummaryText,
            [nameof(viewModel.GitStatusText)] = viewModel.GitStatusText,
            [nameof(viewModel.WorkspaceProjectType)] = viewModel.WorkspaceProjectType,
            [nameof(viewModel.EvalDashboardSummary)] = viewModel.EvalDashboardSummary
        };

        Assert.Equal("\uD30C\uC77C", snapshot[nameof(viewModel.MenuFileText)]);
        Assert.Equal("\uC124\uC815", snapshot[nameof(viewModel.SettingsHeaderText)]);
        Assert.Equal("\uD504\uB85C\uC81D\uD2B8", snapshot[nameof(viewModel.ProjectHeaderText)]);
        Assert.Equal("\uD504\uB85C\uC81D\uD2B8 \uD3F4\uB354", snapshot[nameof(viewModel.ProjectFolderText)]);
        Assert.Equal("\uC0C8 \uB300\uD654", snapshot[nameof(viewModel.ChatHeaderText)]);
        Assert.Equal("\uCCA8\uBD80", snapshot[nameof(viewModel.AttachFilesText)]);
        Assert.Equal("\uCF54\uB4DC \uBE14\uB85D", snapshot[nameof(viewModel.CodeBlockText)]);
        Assert.Equal("\uC804\uC1A1\nCtrl+Enter", snapshot[nameof(viewModel.SendText)]);
        Assert.Equal("\uC0C1\uD0DC \uD328\uB110", snapshot[nameof(viewModel.StatusPanelText)]);
        Assert.Equal("\uC791\uC5C5 \uB85C\uADF8", snapshot[nameof(viewModel.RunLogText)]);
        Assert.Equal("\uBCC0\uACBD \uBBF8\uB9AC\uBCF4\uAE30", snapshot[nameof(viewModel.ChangePreviewText)]);
        Assert.Equal("\uADFC\uAC70 \uD750\uB984", snapshot[nameof(viewModel.EvidenceTrailText)]);
        Assert.Equal("\uD3C9\uAC00", snapshot[nameof(viewModel.EvalDashboardText)]);
        Assert.Equal("\uD559\uC2B5 \uD6C4\uBCF4", snapshot[nameof(viewModel.LearningCandidatesText)]);
        Assert.Equal("\uC800\uC7A5\uB41C \uBA54\uBAA8\uB9AC", snapshot[nameof(viewModel.SavedMemoryText)]);
        Assert.Equal("\uC138\uC158 \uC694\uC57D", snapshot[nameof(viewModel.SessionSummaryText)]);
        Assert.Contains("\uC0C1\uD0DC", snapshot[nameof(viewModel.GitStatusText)]);
        Assert.Contains("\uBD84\uC11D", snapshot[nameof(viewModel.WorkspaceProjectType)]);
        Assert.Contains("\uC0C8\uB85C\uACE0\uCE68", snapshot[nameof(viewModel.EvalDashboardSummary)]);
    }

    [Fact]
    public void DesktopAgentRunWorkflowService_RemoveThinkingPlaceholder_RemovesPendingAssistantMessage()
    {
        var viewModel = new MainViewModel();
        viewModel.Messages.Add(new ChatMessageViewModel { Role = "User", Content = "hello" });
        viewModel.Messages.Add(new ChatMessageViewModel { Role = "AgentQ", Content = "\uC0DD\uAC01\uC911..." });

        DesktopAgentRunWorkflowService.RemoveThinkingPlaceholder(viewModel);

        Assert.Single(viewModel.Messages);
        Assert.Equal("User", viewModel.Messages[0].Role);
    }

    [Fact]
    public void DesktopAgentRunWorkflowService_RemoveThinkingPlaceholder_KeepsStartedAssistantMessage()
    {
        var viewModel = new MainViewModel();
        viewModel.Messages.Add(new ChatMessageViewModel { Role = "AgentQ", Content = "partial response" });

        DesktopAgentRunWorkflowService.RemoveThinkingPlaceholder(viewModel);

        Assert.Single(viewModel.Messages);
        Assert.Equal("partial response", viewModel.Messages[0].Content);
    }

    [Fact]
    public void MainViewModel_SetPlanApprovalPreview_RequiresApprovalForHighRiskPlan()
    {
        var viewModel = new MainViewModel();
        var preview = new WorkerPlanPreviewBuilder().Build(
            new WorkerPlan
            {
                Goal = "Add auth migration",
                Steps =
                [
                    new WorkerPlanStep
                    {
                        Kind = WorkerPlanStepKind.CreateFile,
                        Path = "db/migrations/001_auth.sql",
                        ExpectedChange = "Add auth session table.",
                        RequiresApproval = true
                    }
                ],
                VerificationCommands = ["cmd /c test.cmd"]
            },
            CreateTempDirectory());

        viewModel.SetPlanApprovalPreview(preview);

        Assert.True(viewModel.HasPendingPlanApproval);
        Assert.True(viewModel.CanApprovePlan);
        Assert.Contains("Plan approval required", viewModel.PlanApprovalStateText);
        Assert.Contains("db/migrations/001_auth.sql", viewModel.PlanApprovalPreviewText);

        viewModel.ApprovePlan();

        Assert.False(viewModel.HasPendingPlanApproval);
        Assert.Equal("Plan approved", viewModel.PlanApprovalStateText);
    }

    [Fact]
    public void MainViewModel_SetRunPermissionApprovals_UpdatesStatusAndResetState()
    {
        var viewModel = new MainViewModel();

        viewModel.SetRunPermissionApprovals([PermissionRiskLevel.VerificationCommand]);

        Assert.Equal("Run permissions: build/test", viewModel.RunPermissionStatusText);
        Assert.True(viewModel.CanClearRunPermissions);

        viewModel.ClearRunPermissionStatus();

        Assert.Equal("Run permissions: none", viewModel.RunPermissionStatusText);
        Assert.False(viewModel.CanClearRunPermissions);
    }

    [Fact]
    public void AgentRunStep_LocalizesTimelineTitleAndLabelForKoreanUi()
    {
        var step = new AgentRunStep
        {
            State = AgentRunState.WaitingForApproval,
            Title = "Permission: Blocked",
            Detail = "",
            UseKoreanUi = true
        };

        Assert.Equal("\uC2B9\uC778", step.TimelineLabel);
        Assert.Equal("\uAD8C\uD55C: \uCC28\uB2E8\uB428", step.DisplayTitle);
        Assert.Equal("\uCD94\uAC00 \uC138\uBD80 \uC815\uBCF4 \uC5C6\uC74C.", step.TimelineDetail);
    }

    [Fact]
    public void MainViewModel_AddRunStep_UsesCurrentUiLanguageForTimelineItems()
    {
        var viewModel = new MainViewModel
        {
            UiLanguage = "\uD55C\uAD6D\uC5B4"
        };

        viewModel.AddRunStep(AgentRunState.RunningTool, "Evidence: bash");

        var step = Assert.Single(viewModel.RunSteps);
        Assert.True(step.UseKoreanUi);
        Assert.Equal("\uADFC\uAC70: bash", step.DisplayTitle);
    }

    [Fact]
    public void AgentRunStep_LocalizesClarifyingState()
    {
        var step = new AgentRunStep
        {
            State = AgentRunState.Clarifying,
            Title = "Waiting for user answer",
            Detail = "",
            UseKoreanUi = true
        };

        Assert.Equal("\uC9C8\uBB38", step.TimelineLabel);
        Assert.Equal("\uC0AC\uC6A9\uC790 \uB2F5\uBCC0 \uB300\uAE30", step.DisplayTitle);
        Assert.Equal("\uC9C8\uBB38 \uB300\uAE30", step.StateText);
    }

    [Fact]
    public void RunSummaryViewModel_LocalizesBusyApprovalState()
    {
        var summary = new RunSummaryViewModel();

        summary.Update(
            AgentRunState.WaitingForApproval,
            "Approval needed",
            [],
            [],
            [],
            isBusy: true,
            useKoreanUi: true);

        Assert.Equal("\uC2B9\uC778 \uB300\uAE30", summary.Phase);
        Assert.Equal("\uC694\uCCAD\uB41C \uB3C4\uAD6C \uC791\uC5C5\uC744 \uAC80\uD1A0\uD558\uC138\uC694.", summary.NextAction);
        Assert.Equal("\uAC80\uC99D \uC548 \uB428", summary.VerificationStatus);
        Assert.Equal("\uBCC0\uACBD 0\uAC1C", summary.ChangedFilesText);
    }

    [Fact]
    public void RunSummaryViewModel_ShowsClarifyingNextAction()
    {
        var summary = new RunSummaryViewModel();

        summary.Update(
            AgentRunState.Clarifying,
            "Waiting for user answer",
            [],
            [],
            [],
            isBusy: false,
            useKoreanUi: true);

        Assert.Equal("\uB2F5\uBCC0 \uB300\uAE30", summary.Phase);
        Assert.Equal("AgentQ\uC758 \uC9C8\uBB38\uC5D0 \uB2F5\uD558\uBA74 \uC774\uC5B4\uC11C \uC9C4\uD589\uD569\uB2C8\uB2E4.", summary.NextAction);
        Assert.Equal("\uAC80\uC99D \uC548 \uB428", summary.VerificationStatus);
    }

    [Fact]
    public void DesktopSessionSummaryBuilder_PreservesPendingClarificationAsNextStep()
    {
        var summary = DesktopSessionSummaryBuilder.Build(
            "C:\\work",
            "Waiting for answer",
            [
                new AgentRunStep
                {
                    State = AgentRunState.Clarifying,
                    Title = "Waiting for user answer",
                    Detail = "What type of project do you want to create?"
                }
            ],
            [],
            [],
            [],
            [
                new ChatMessageViewModel
                {
                    Role = "AgentQ",
                    Content = "What type of project do you want to create?",
                    CreatedAt = DateTime.Now
                }
            ]);

        Assert.StartsWith("Waiting for answer:", summary.Title, StringComparison.Ordinal);
        var nextStep = Assert.Single(summary.NextSteps);
        Assert.Contains("Answer AgentQ's pending question", nextStep, StringComparison.Ordinal);
        Assert.Contains("What type of project", nextStep, StringComparison.Ordinal);
        Assert.Contains("Answer AgentQ's pending question", summary.DisplayText, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectPanelViewModel_ApplyAnalysis_BuildsReadyDashboard()
    {
        var viewModel = new ProjectPanelViewModel();

        viewModel.ApplyAnalysis(new WorkspaceAnalysis
        {
            ProjectType = "C#",
            Framework = "WPF",
            GitBranch = "main",
            FileCount = 42,
            DirectoryCount = 7,
            SymbolCount = 120,
            DependencyEdgeCount = 18,
            VerificationCommands = ["dotnet test"],
            ProjectMap = ["UI Layer - csharp/AgentQ.Desktop"],
            KeySymbols = ["MainViewModel"],
            KeyDependencies = ["AgentQ.Desktop -> AgentQ.Core"],
            KeyFiles = ["csharp/AgentQ.Desktop/MainWindow.xaml"]
        });

        Assert.Equal("Ready", viewModel.HealthText);
        Assert.Equal("#37D67A", viewModel.HealthAccentBrush);
        Assert.Equal("120 symbols", viewModel.SymbolCountText);
        Assert.Equal("18 dependencies", viewModel.DependencyCountText);
        Assert.Equal("1 key files", viewModel.KeyFileCountText);
        Assert.Equal("1 commands", viewModel.VerificationCommandCountText);
        Assert.Contains("C# workspace using WPF", viewModel.DashboardSummary);
    }

    [Fact]
    public void ProjectPanelViewModel_ApplyAnalysis_FlagsPartialMapWithoutVerification()
    {
        var viewModel = new ProjectPanelViewModel();

        viewModel.ApplyAnalysis(new WorkspaceAnalysis
        {
            ProjectType = "Unknown",
            Framework = "Unknown",
            FileCount = 5,
            DirectoryCount = 1
        });

        Assert.Equal("Needs verification command", viewModel.HealthText);
        Assert.Equal("#FBBF24", viewModel.HealthAccentBrush);
        Assert.Equal("0 commands", viewModel.VerificationCommandCountText);
    }

    [Fact]
    public void ProjectPanelViewModel_ApplyAnalysis_FlagsEnvironmentWarnings()
    {
        var viewModel = new ProjectPanelViewModel();

        viewModel.ApplyAnalysis(new WorkspaceAnalysis
        {
            ProjectType = "TypeScript",
            Framework = "React",
            VerificationCommands = ["npm test"],
            ProjectMap = ["UI Layer - src"],
            KeyFiles = ["src/App.tsx"],
            Hints = ["Diagnostic Warning: 'node' is not in PATH."]
        });

        Assert.Equal("Needs environment attention", viewModel.HealthText);
        Assert.Equal("#FBBF24", viewModel.HealthAccentBrush);
    }

    [Fact]
    public void MainViewModel_PendingReviewVerification_EnablesApproveAllAndVerifyForPendingChanges()
    {
        var viewModel = new MainViewModel();
        viewModel.FileChanges.Add(new FileChangeRecord
        {
            Path = "src/App.cs",
            RelativePath = "src/App.cs"
        });

        viewModel.SetPendingReviewVerification(
            new AgentVerificationPlan
            {
                Title = "Run tests",
                Command = "dotnet test",
                Reason = "Verify fix"
            },
            changedFileCount: 1,
            nextAttempt: 2,
            maxAttempts: 3);

        Assert.True(viewModel.CanApproveAllAndVerify);
        Assert.True(viewModel.HasPendingReviewVerification);
        Assert.Contains("dotnet test", viewModel.PendingReviewVerificationText);
        Assert.Contains("2/3", viewModel.ReviewWorkflowText);
    }

    [Theory]
    [InlineData(FileChangeReviewStatus.NeedsEdit)]
    [InlineData(FileChangeReviewStatus.Reverted)]
    public void MainViewModel_PendingReviewVerification_DisablesApproveAllAndVerifyForBlockedChanges(FileChangeReviewStatus status)
    {
        var viewModel = new MainViewModel();
        var change = new FileChangeRecord
        {
            Path = "src/App.cs",
            RelativePath = "src/App.cs"
        };
        viewModel.FileChanges.Add(change);
        viewModel.SetPendingReviewVerification(
            new AgentVerificationPlan
            {
                Title = "Run tests",
                Command = "dotnet test",
                Reason = "Verify fix"
            },
            changedFileCount: 1,
            nextAttempt: 2,
            maxAttempts: 3);

        change.ReviewStatus = status;

        Assert.False(viewModel.CanApproveAllAndVerify);
    }

    [Fact]
    public void MainViewModel_ClearPendingReviewVerification_ResetsReviewWorkflow()
    {
        var viewModel = new MainViewModel();
        viewModel.FileChanges.Add(new FileChangeRecord
        {
            Path = "src/App.cs",
            RelativePath = "src/App.cs"
        });
        viewModel.SetPendingReviewVerification(
            new AgentVerificationPlan
            {
                Title = "Run tests",
                Command = "dotnet test",
                Reason = "Verify fix"
            },
            changedFileCount: 1,
            nextAttempt: 2,
            maxAttempts: 3);

        viewModel.ClearPendingReviewVerification();

        Assert.False(viewModel.HasPendingReviewVerification);
        Assert.False(viewModel.CanApproveAllAndVerify);
        Assert.Equal("No verification queued.", viewModel.PendingReviewVerificationText);
    }

    [Fact]
    public void MainViewModel_RefreshPlanEvidenceSummary_ConnectsPlanEvidenceVerificationAndEval()
    {
        var viewModel = new MainViewModel();
        var item = new AgentPlanItem
        {
            Order = 1,
            Title = "Fix parser",
            Detail = "Patch parser bug"
        };
        viewModel.PlanItems.Add(item);
        viewModel.SelectedPlanItem = item;
        viewModel.AddRunStep(AgentRunState.RunningTool, "Evidence: read_file", "Read parser.cs because it owns Parse().");
        viewModel.AddVerificationResult(new VerificationResultCard
        {
            Status = "PASSED",
            Title = "Unit tests",
            Summary = "Parser tests passed"
        });
        viewModel.ApplyEvalDashboard(new EvalReplayDashboardReport
        {
            Findings = { "No failed tools detected." }
        });

        Assert.Contains("Pending: 1. Fix parser", viewModel.PlanEvidenceStatusText);
        Assert.Contains("Evidence: read_file", viewModel.PlanEvidenceSummary);
        Assert.Contains("PASSED Unit tests", viewModel.PlanEvidenceSummary);
        Assert.Contains("No failed tools detected", viewModel.PlanEvidenceSummary);
    }

    [Fact]
    public void MainViewModel_RefreshPlanEvidenceSummary_KeepsVisualEvidenceWithLatestFileEvidence()
    {
        var viewModel = new MainViewModel();
        var item = new AgentPlanItem
        {
            Order = 1,
            Title = "Analyze Unity damage flash",
            Detail = "Use screenshot and inspect scripts."
        };
        viewModel.PlanItems.Add(item);
        viewModel.SelectedPlanItem = item;
        viewModel.AddRunStep(
            AgentRunState.GatheringContext,
            "Evidence: visual attachment",
            "image: damage-flash.png, image/png, 4 KB, dimensions 640x360.");
        viewModel.AddRunStep(
            AgentRunState.RunningTool,
            "Evidence: read_file",
            "Read DamageFlashController.cs because it controls hit feedback.");

        Assert.Contains("visual attachment", viewModel.PlanEvidenceSummary);
        Assert.Contains("damage-flash.png", viewModel.PlanEvidenceSummary);
        Assert.Contains("read_file", viewModel.PlanEvidenceSummary);
        Assert.Contains("DamageFlashController.cs", viewModel.PlanEvidenceSummary);
    }

    [Fact]
    public void MainViewModel_RefreshPlanEvidenceSummary_UsesPlanStatusAccent()
    {
        var viewModel = new MainViewModel();
        var item = new AgentPlanItem
        {
            Order = 1,
            Title = "Verify change",
            Detail = "Run focused verification",
            Status = AgentPlanItemStatus.Done
        };

        viewModel.PlanItems.Add(item);
        viewModel.SelectedPlanItem = item;

        Assert.Equal("#37D67A", viewModel.PlanEvidenceAccentBrush);
        Assert.Contains("Done: 1. Verify change", viewModel.PlanEvidenceStatusText);
    }

    [Fact]
    public void DesktopPanelViewModels_DefaultEmptyStates_GiveNextActions()
    {
        var git = new GitPanelViewModel();
        var project = new ProjectPanelViewModel();
        var eval = new EvalDashboardViewModel();
        var run = new RunSummaryViewModel();

        Assert.Contains("Click Status", git.StatusText);
        Assert.Contains("Click Diff", git.DiffText);
        Assert.Contains("Analyze", project.ProjectType);
        Assert.Contains("Analyze", project.Stats);
        Assert.Contains("Click Refresh", eval.Summary);
        Assert.Contains("Evidence will appear", run.LastEvidence);
        Assert.Contains("No timing", run.TimingText);
    }

    [Fact]
    public void DesktopPanelViewModels_LocalizeDefaultEmptyStatesForKoreanUi()
    {
        var git = new GitPanelViewModel { UseKoreanUi = true };
        var project = new ProjectPanelViewModel { UseKoreanUi = true };
        var eval = new EvalDashboardViewModel { UseKoreanUi = true };

        Assert.Contains("\uC0C1\uD0DC", git.StatusText);
        Assert.Contains("diff", git.DiffText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\uBD84\uC11D", project.ProjectType);
        Assert.Contains("\uD504\uB85C\uC81D\uD2B8", project.DashboardSummary);
        Assert.Contains("\uC0C8\uB85C\uACE0\uCE68", eval.Summary);
        Assert.Contains("\uCCAB", eval.UpdatedText);
    }

    [Fact]
    public void MainViewModel_UiLanguage_PropagatesToDesktopPanels()
    {
        var viewModel = new MainViewModel
        {
            UiLanguage = "\uD55C\uAD6D\uC5B4"
        };

        Assert.True(viewModel.Git.UseKoreanUi);
        Assert.True(viewModel.Project.UseKoreanUi);
        Assert.True(viewModel.EvalDashboard.UseKoreanUi);
        Assert.Contains("\uC0C1\uD0DC", viewModel.Git.StatusText);
        Assert.Contains("\uBD84\uC11D", viewModel.Project.ProjectType);
        Assert.Contains("\uC0C8\uB85C\uACE0\uCE68", viewModel.EvalDashboard.Summary);
    }

    [Fact]
    public void MainViewModel_UiLanguageChange_LocalizesEmptyPanelsWithoutOverwritingLoadedPanelData()
    {
        var viewModel = new MainViewModel();
        viewModel.Git.StatusText = "## main...origin/main";
        viewModel.Project.ProjectType = "Unity";
        viewModel.EvalDashboard.Summary = "Replay: 3 tools";

        viewModel.UiLanguage = "\uD55C\uAD6D\uC5B4";

        Assert.Equal("## main...origin/main", viewModel.Git.StatusText);
        Assert.Equal("Unity", viewModel.Project.ProjectType);
        Assert.Equal("Replay: 3 tools", viewModel.EvalDashboard.Summary);
        Assert.Contains("\uD604\uC7AC", viewModel.Git.DiffText);
        Assert.Contains("\uBD84\uC11D", viewModel.Project.Stats);
        Assert.Contains("\uCCAB", viewModel.EvalDashboard.UpdatedText);
    }

    [Fact]
    public void DesktopLocalizer_FormatsGitWorkflowMessages()
    {
        Assert.Equal("Pull blocked: local changes", DesktopLocalizer.FormatUiText(DesktopText.GitPullBlocked, useKoreanUi: false, "local changes"));
        Assert.Equal("Pull \uCC28\uB2E8\uB428: \uB85C\uCEEC \uBCC0\uACBD", DesktopLocalizer.FormatUiText(DesktopText.GitPullBlocked, useKoreanUi: true, "\uB85C\uCEEC \uBCC0\uACBD"));
        Assert.Equal("\uBC31\uC5C5 \uBE0C\uB79C\uCE58 \uC0DD\uC131\uB428: backup/main", DesktopLocalizer.FormatUiText(DesktopText.GitBackupBranchCreated, useKoreanUi: true, "backup/main"));
    }

    [Fact]
    public void ProjectPanel_ExposesVSCodeOpenAction()
    {
        var xaml = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Views", "ProjectPanel.xaml"));
        var codeBehind = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Views", "ProjectPanel.xaml.cs"));
        var callbacks = System.IO.File.ReadAllText(FindRepoFile("csharp", "AgentQ.Desktop", "Services", "DesktopPanelEventBinder.cs"));

        Assert.Contains("OpenVSCodeText", xaml, StringComparison.Ordinal);
        Assert.Contains("OpenWorkspaceInVSCode_OnClick", xaml, StringComparison.Ordinal);
        Assert.Contains("OpenWorkspaceInVSCodeRequested", codeBehind, StringComparison.Ordinal);
        Assert.Contains("OpenWorkspaceInVSCode", callbacks, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopWorkspaceCommandService_CreatesVSCodeStartInfoForWorkspace()
    {
        var startInfo = DesktopWorkspaceCommandService.CreateVSCodeStartInfo(@"C:\Users\admin\Gun Clicker");

        Assert.Equal("code.cmd", startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
        Assert.Equal(@"C:\Users\admin\Gun Clicker", Assert.Single(startInfo.ArgumentList));
    }

    [Fact]
    public void RunSummaryViewModel_ShowsElapsedTimingAndStepCount()
    {
        var run = new RunSummaryViewModel();
        var started = DateTime.Now.AddSeconds(-12);
        var steps = new List<AgentRunStep>
        {
            new()
            {
                State = AgentRunState.GatheringContext,
                Title = "Context",
                CreatedAt = started
            },
            new()
            {
                State = AgentRunState.RunningTool,
                Title = "Tool",
                CreatedAt = started.AddSeconds(7)
            }
        };

        run.Update(
            AgentRunState.RunningTool,
            "Running",
            steps,
            [],
            [],
            isBusy: false);

        Assert.Contains("7s elapsed", run.TimingText);
        Assert.Contains("2 step", run.TimingText);
    }

    [Fact]
    public void MainViewModel_TracksLocalServerStateForFooterActions()
    {
        var viewModel = new MainViewModel();

        viewModel.ApplyLocalServerState(new DesktopLocalServerState(
            IsRunning: true,
            Url: "http://127.0.0.1:5173/",
            Command: "npm run dev -- --host 127.0.0.1 --port 5173",
            ProcessId: 1234,
            ReusedExisting: false,
            Message: "Local server is running."));

        Assert.True(viewModel.HasRunningLocalServer);
        Assert.True(viewModel.CanOpenLocalServer);
        Assert.True(viewModel.CanStopLocalServer);
        Assert.Equal("http://127.0.0.1:5173/", viewModel.LocalServerUrl);
        Assert.Contains("http://127.0.0.1:5173/", viewModel.LocalServerStatusText);

        viewModel.ApplyLocalServerState(new DesktopLocalServerState(
            IsRunning: false,
            Url: "http://127.0.0.1:5173/",
            Command: string.Empty,
            ProcessId: 1234,
            ReusedExisting: false,
            Message: "Local server stopped."));

        Assert.False(viewModel.HasRunningLocalServer);
        Assert.False(viewModel.CanOpenLocalServer);
        Assert.False(viewModel.CanStopLocalServer);
        Assert.Equal(string.Empty, viewModel.LocalServerUrl);
        Assert.Contains("stopped", viewModel.LocalServerStatusText, StringComparison.OrdinalIgnoreCase);
    }
}
