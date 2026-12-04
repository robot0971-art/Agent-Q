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
    public void DesktopPlanParser_ParsesCheckboxNumberedAndBulletItems()
    {
        var items = DesktopPlanParser.Parse(
            """
            # Plan
            - [x] Fix config isolation.
            - [-] Restore Korean strings.
            3. Add desktop service tests.
            * Update docs.
            - [!] Resolve blocker.
            """);

        Assert.Equal(5, items.Count);
        Assert.Equal(AgentPlanItemStatus.Done, items[0].Status);
        Assert.Equal("Fix config isolation", items[0].Title);
        Assert.Equal(AgentPlanItemStatus.InProgress, items[1].Status);
        Assert.Equal(AgentPlanItemStatus.Pending, items[2].Status);
        Assert.Equal("Add desktop service tests", items[2].Title);
        Assert.Equal(AgentPlanItemStatus.Blocked, items[4].Status);
    }

    [Fact]
    public void DesktopPlanParser_ParsesNamedTodoStatuses()
    {
        var items = DesktopPlanParser.Parse(
            """
            - [completed] Inspect workspace.
            - [in_progress] Patch fallback flow.
            - [pending] Run tests.
            - [cancelled] Remove obsolete branch.
            """);

        Assert.Equal(4, items.Count);
        Assert.Equal(AgentPlanItemStatus.Done, items[0].Status);
        Assert.Equal(AgentPlanItemStatus.InProgress, items[1].Status);
        Assert.Equal(AgentPlanItemStatus.Pending, items[2].Status);
        Assert.Equal(AgentPlanItemStatus.Blocked, items[3].Status);
    }

    [Fact]
    public void WorkerPlanApprovalSummaryBuilder_SummarizesFilesRiskAndVerification()
    {
        var plan = new WorkerPlan
        {
            Goal = "Add account login",
            Language = "csharp",
            Framework = ".NET",
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.ModifyFile,
                    Path = "src/AuthService.cs",
                    Reason = "Update login/session behavior.",
                    ExpectedChange = "Validate credentials and issue sessions.",
                    RequiresApproval = true
                },
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.ModifyFile,
                    Path = "src/UserService.cs",
                    Reason = "Load users for auth."
                },
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = "src/LoginRequestDto.cs",
                    ExpectedChange = "Add request DTO."
                },
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = "tests/AuthServiceTests.cs",
                    ExpectedChange = "Cover login success and failure."
                },
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = "db/migrations/20260529_add_login_sessions.sql",
                    ExpectedChange = "Create login session table."
                }
            ],
            VerificationCommands = ["dotnet test", "npx playwright test"],
            Risks = ["Database migration changes persisted schema."]
        };

        var summary = new WorkerPlanApprovalSummaryBuilder().Build(plan);

        Assert.Equal(3, summary.CreateCount);
        Assert.Equal(2, summary.ModifyCount);
        Assert.Equal(0, summary.DeleteCount);
        Assert.Equal(WorkerPlanRiskLevel.High, summary.RiskLevel);
        Assert.True(summary.HasHighRiskChanges);
        Assert.True(summary.CanApproveLowRiskOnly);
        Assert.Contains(summary.ModifiedFiles, file => file == "src/AuthService.cs");
        Assert.Contains(summary.CreatedFiles, file => file.Contains("migrations", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(summary.ExpectedChanges, change => change.Contains("Validate credentials", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(summary.RiskReasons, reason => reason.Contains("high-risk", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(summary.RiskReasons, reason => reason.Contains("Database migration", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(summary.VerificationCommands, command => command == "dotnet test");
    }

    [Fact]
    public void WorkerPlanApprovalSummaryBuilder_KeepsSmallTestOnlyPlanLowRisk()
    {
        var plan = new WorkerPlan
        {
            Goal = "Add parser coverage",
            Language = "csharp",
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = "tests/ParserTests.cs",
                    ExpectedChange = "Add parser edge-case tests."
                }
            ],
            VerificationCommands = ["dotnet test --filter ParserTests"]
        };

        var summary = new WorkerPlanApprovalSummaryBuilder().Build(plan);

        Assert.Equal(WorkerPlanRiskLevel.Low, summary.RiskLevel);
        Assert.False(summary.HasHighRiskChanges);
        Assert.False(summary.CanApproveLowRiskOnly);
        Assert.Equal(["tests/ParserTests.cs"], summary.CreatedFiles);
        Assert.Equal(["dotnet test --filter ParserTests"], summary.VerificationCommands);
    }

    [Fact]
    public void WorkerPlanCandidateBuilder_ConvertsScaffoldRecommendationToWorkerPlan()
    {
        var recommendation = new WorkerScaffoldRecommendation
        {
            Name = "React application feature",
            Description = "Create component, hook, API module, route/view integration, and Vitest coverage.",
            Files =
            [
                "src/features/<feature>/<FeatureView>.tsx",
                "src/features/<feature>/use<Feature>.ts",
                "src/features/<feature>/api.ts",
                "src/features/<feature>/<feature>.test.tsx"
            ],
            VerificationCommands = ["npm test", "npm run build"]
        };

        var plan = new WorkerPlanCandidateBuilder().BuildCandidate(
            "Create a dashboard feature",
            "typescript",
            "React",
            recommendation);

        Assert.Equal("Create a dashboard feature", plan.Goal);
        Assert.Equal("typescript", plan.Language);
        Assert.Equal("React", plan.Framework);
        Assert.Equal(4, plan.Steps.Count(step => step.Kind == WorkerPlanStepKind.CreateFile));
        Assert.Equal(2, plan.Steps.Count(step => step.Kind == WorkerPlanStepKind.Verify));
        Assert.Contains(plan.Steps, step => step.Path == "src/features/<feature>/<FeatureView>.tsx" &&
                                           step.ExpectedChange.Contains("FeatureView", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.VerificationCommands, command => command == "npm run build");
        Assert.Empty(plan.Risks);
    }

    [Fact]
    public void WorkerPlanCandidateBuilder_MarksDatabaseScaffoldAsApprovalRequired()
    {
        var recommendation = new WorkerScaffoldRecommendation
        {
            Name = "SQL migration",
            Description = "Create migration and rollback-friendly schema changes.",
            Files = ["db/migrations/<timestamp>_<feature>.sql"],
            VerificationCommands = ["sqlfluff lint"]
        };

        var plan = new WorkerPlanCandidateBuilder().BuildCandidate(
            "Add billing table",
            "sql",
            "PostgreSQL",
            recommendation);
        var summary = new WorkerPlanApprovalSummaryBuilder().Build(plan);

        Assert.Single(plan.Steps, step => step.Kind == WorkerPlanStepKind.CreateFile);
        Assert.Contains(plan.Steps, step => step.RequiresApproval &&
                                           step.Path == "db/migrations/<timestamp>_<feature>.sql");
        Assert.Contains(plan.Risks, risk => risk.Contains("high-risk", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(WorkerPlanRiskLevel.High, summary.RiskLevel);
        Assert.Contains(summary.VerificationCommands, command => command == "sqlfluff lint");
    }

    [Fact]
    public void WorkerPlanValidator_BlocksPathsOutsideWorkspace()
    {
        var root = CreateTempDirectory();
        var outside = Path.Combine(Path.GetTempPath(), $"agentq-outside-{Guid.NewGuid():N}.txt");
        var plan = new WorkerPlan
        {
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = outside,
                    ExpectedChange = "Create outside file."
                }
            ]
        };

        var result = new WorkerPlanValidator().Validate(plan, root);

        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == "path_outside_workspace" &&
                                               issue.Severity == WorkerPlanValidationSeverity.Blocker);
    }

    [Fact]
    public void WorkerPlanValidator_RequiresApprovalForDeleteAndApprovalSteps()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlan
        {
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.DeleteFile,
                    Path = "src/OldService.cs"
                },
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.ModifyFile,
                    Path = "src/AuthService.cs",
                    RequiresApproval = true
                }
            ],
            VerificationCommands = ["cmd /c test.cmd"]
        };

        var result = new WorkerPlanValidator().Validate(plan, root);

        Assert.True(result.IsValid);
        Assert.True(result.RequiresApproval);
        Assert.Contains(result.Issues, issue => issue.Code == "delete_requires_approval");
        Assert.Contains(result.Issues, issue => issue.Code == "step_requires_approval");
    }

    [Fact]
    public void WorkerPlanValidator_BlocksUnsafeVerificationCommands()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlan
        {
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.Verify,
                    ExpectedChange = "Remove-Item -Recurse ."
                }
            ],
            VerificationCommands = ["Remove-Item -Recurse ."]
        };

        var result = new WorkerPlanValidator().Validate(plan, root);

        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == "verification_step_not_allowed");
        Assert.Contains(result.Issues, issue => issue.Code == "verification_command_not_allowed");
    }

    [Fact]
    public void WorkerPlanPreviewBuilder_MarksLowRiskValidPlanReady()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlan
        {
            Goal = "Add parser tests",
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = "tests/ParserTests.cs",
                    ExpectedChange = "Add parser coverage."
                }
            ],
            VerificationCommands = ["cmd /c test.cmd"]
        };

        var preview = new WorkerPlanPreviewBuilder().Build(plan, root);

        Assert.Equal(WorkerPlanApprovalState.Ready, preview.ApprovalState);
        Assert.True(preview.Validation.IsValid);
        Assert.Equal(WorkerPlanRiskLevel.Low, preview.ApprovalSummary.RiskLevel);
        Assert.Contains("1 create, 0 modify, 0 delete", preview.DecisionSummary);
        Assert.Contains("Ready", preview.DecisionSummary);
    }

    [Fact]
    public void WorkerPlanPreviewBuilder_MarksHighRiskValidPlanNeedsApproval()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlan
        {
            Summary = "Create auth migration",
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
        };

        var preview = new WorkerPlanPreviewBuilder().Build(plan, root);

        Assert.Equal(WorkerPlanApprovalState.NeedsApproval, preview.ApprovalState);
        Assert.True(preview.Validation.IsValid);
        Assert.True(preview.Validation.RequiresApproval);
        Assert.Equal(WorkerPlanRiskLevel.High, preview.ApprovalSummary.RiskLevel);
        Assert.Contains("Approval required", preview.DecisionSummary);
    }

    [Fact]
    public void WorkerPlanPreviewBuilder_MarksInvalidPlanBlocked()
    {
        var root = CreateTempDirectory();
        var outside = Path.Combine(Path.GetTempPath(), $"agentq-plan-{Guid.NewGuid():N}.cs");
        var plan = new WorkerPlan
        {
            Goal = "Write outside",
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = outside
                }
            ],
            VerificationCommands = ["Remove-Item -Recurse ."]
        };

        var preview = new WorkerPlanPreviewBuilder().Build(plan, root);

        Assert.Equal(WorkerPlanApprovalState.Blocked, preview.ApprovalState);
        Assert.False(preview.Validation.IsValid);
        Assert.Contains(preview.Validation.Issues, issue => issue.Severity == WorkerPlanValidationSeverity.Blocker);
        Assert.Contains("Blocked", preview.DecisionSummary);
    }

    [Fact]
    public void AgentPlanWorkerPlanAdapter_ExtractsFilesRiskAndVerification()
    {
        var plan = new AgentPlanWorkerPlanAdapter().Convert(
            [
                new AgentPlanItem
                {
                    Order = 1,
                    Title = "Modify AuthService.cs",
                    Detail = "Update login behavior."
                },
                new AgentPlanItem
                {
                    Order = 2,
                    Title = "Add db/migrations/001_login.sql",
                    Detail = "Create auth session table and verify with Playwright."
                }
            ],
            "Add login",
            ["npm run test:e2e", "dotnet test"]);

        Assert.Contains(plan.Steps, step => step.Path == "AuthService.cs" &&
                                           step.RequiresApproval);
        Assert.Contains(plan.Steps, step => step.Path == "db/migrations/001_login.sql" &&
                                           step.RequiresApproval);
        Assert.Contains(plan.VerificationCommands, command => command == "npm run test:e2e");
        Assert.Contains(plan.Risks, risk => risk.Contains("high-risk", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DesktopPlanApprovalPreviewService_AttachesWorkerExecutionContext()
    {
        var viewModel = new MainViewModel
        {
            WorkspaceRoot = CreateTempDirectory(),
            InputText = "Add login"
        };
        viewModel.PlanItems.Add(new AgentPlanItem
        {
            Order = 1,
            Title = "Add db/migrations/001_login.sql",
            Detail = "Create login table."
        });
        var service = new DesktopPlanApprovalPreviewService(
            new AgentPlanWorkerPlanAdapter(),
            new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard()));

        service.ApplyPreview(viewModel);

        Assert.NotNull(viewModel.CurrentWorkerExecutionContext);
        Assert.Equal(WorkerExecutionState.AwaitingApproval, viewModel.CurrentWorkerExecutionContext.State);
        Assert.True(viewModel.HasPendingPlanApproval);
        Assert.Contains("Plan approval required", viewModel.PlanApprovalStateText);
    }

    [Fact]
    public void DesktopPlanCheckpointWorkflowService_BlocksUntilWorkerPlanApproved()
    {
        var viewModel = new MainViewModel
        {
            WorkspaceRoot = CreateTempDirectory(),
            CurrentWorkerExecutionContext = new WorkerExecutionContext
            {
                Plan = new WorkerPlan(),
                Preview = new WorkerPlanPreview(),
                State = WorkerExecutionState.AwaitingApproval
            }
        };
        viewModel.PlanItems.Add(new AgentPlanItem
        {
            Order = 1,
            Title = "Fix UI"
        });
        viewModel.SelectedPlanItem = viewModel.PlanItems[0];
        var service = new DesktopPlanCheckpointWorkflowService(
            new DesktopPlanWorkflowService(),
            new DesktopCheckpointWorkflowService(new AgentCheckpointService(), new DesktopGitService()),
            new DesktopPlanApprovalPreviewService(
                new AgentPlanWorkerPlanAdapter(),
                new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard())));

        Assert.Null(service.PrepareNextPlanItem(viewModel));
        Assert.Equal("Plan approval required before execution", viewModel.StatusText);

        viewModel.CurrentWorkerExecutionContext.State = WorkerExecutionState.Ready;
        Assert.NotNull(service.PrepareNextPlanItem(viewModel));
        Assert.Equal(AgentPlanItemStatus.InProgress, viewModel.PlanItems[0].Status);
    }

    [Fact]
    public void WorkerExecutionPipeline_BeginsWithApprovalAndBuildsVerificationPlans()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlan
        {
            Goal = "Add auth migration",
            Language = "sql",
            Framework = "PostgreSQL",
            Steps =
            [
                new WorkerPlanStep
                {
                    Kind = WorkerPlanStepKind.CreateFile,
                    Path = "db/migrations/001_auth.sql",
                    ExpectedChange = "Add auth table.",
                    RequiresApproval = true
                }
            ],
            VerificationCommands = ["cmd /c test.cmd"]
        };

        var context = new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard())
            .Begin(plan, root);

        Assert.Equal(WorkerExecutionState.AwaitingApproval, context.State);
        Assert.Single(context.VerificationPlans);
        Assert.Equal("cmd /c test.cmd", context.VerificationPlans[0].Command);

        Assert.True(new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard()).Approve(context));
        Assert.Equal(WorkerExecutionState.Ready, context.State);
    }

    [Fact]
    public void WorkerExecutionPipeline_BlocksInvalidPlans()
    {
        var root = CreateTempDirectory();
        var outside = Path.Combine(Path.GetTempPath(), $"agentq-outside-{Guid.NewGuid():N}.cs");
        var context = new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard())
            .Begin(
                new WorkerPlan
                {
                    Steps =
                    [
                        new WorkerPlanStep
                        {
                            Kind = WorkerPlanStepKind.CreateFile,
                            Path = outside
                        }
                    ]
                },
                root);

        Assert.Equal(WorkerExecutionState.Blocked, context.State);
        Assert.Contains("Blocked", context.StatusMessage);
    }

    [Fact]
    public void WorkerExecutionPipeline_CreatesRepairPlanAfterFailedVerification()
    {
        var pipeline = new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard());
        var context = pipeline.Begin(
            new WorkerPlan
            {
                Goal = "Fix UI",
                Language = "typescript",
                VerificationCommands = ["npm run test:e2e"]
            },
            CreateTempDirectory());

        pipeline.ApplyVerificationResult(
            context,
            new DesktopVerificationWorkflowResult
            {
                Plan = new AgentVerificationPlan
                {
                    Title = "Worker verification",
                    Command = "npm run test:e2e"
                },
                RunResult = new VerificationRunResult
                {
                    ExitCode = 1,
                    StandardOutput = "1 failed"
                },
                FailureAnalysis = new VerificationFailureAnalysis
                {
                    Kind = VerificationFailureKind.TestFailure,
                    Title = "Tests failed",
                    Summary = "Playwright failed."
                },
                RunState = AgentRunState.Failed,
                RunStepTitle = "Verification failed",
                StatusText = "Verification failed",
                LogText = "Exit code: 1",
                FailureSummary = "Exit code: 1 - 1 failed"
            });

        Assert.Equal(WorkerExecutionState.RepairRequired, context.State);
        Assert.NotNull(context.RepairPlan);
        Assert.Equal("TestFailure", context.RepairPlan.FailureKind);
        Assert.Contains("npm run test:e2e", context.RepairPlan.VerificationCommands);
    }

    [Fact]
    public void WorkerExecutionPipeline_StopsAfterRepeatedFailures()
    {
        var pipeline = new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard());
        var context = pipeline.Begin(new WorkerPlan { Goal = "Fix tests" }, CreateTempDirectory());
        var result = new DesktopVerificationWorkflowResult
        {
            Plan = new AgentVerificationPlan
            {
                Title = "Worker verification",
                Command = "cmd /c test.cmd"
            },
            RunResult = new VerificationRunResult
            {
                ExitCode = 1,
                StandardOutput = "same failure"
            },
            FailureAnalysis = new VerificationFailureAnalysis
            {
                Kind = VerificationFailureKind.TestFailure,
                Title = "Tests failed",
                Summary = "Same assertion."
            },
            RunState = AgentRunState.Failed,
            RunStepTitle = "Verification failed",
            StatusText = "Verification failed",
            LogText = "Exit code: 1",
            FailureSummary = "Exit code: 1 - same failure"
        };

        pipeline.ApplyVerificationResult(context, result);
        pipeline.ApplyVerificationResult(context, result);
        pipeline.ApplyVerificationResult(context, result);

        Assert.Equal(WorkerExecutionState.StoppedRepeatedFailure, context.State);
        Assert.Contains("repeated 3", context.StatusMessage);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_CreatesReactFeatureFiles()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlanCandidateBuilder().BuildCandidate(
            "Create dashboard",
            "typescript",
            "React",
            new WorkerScaffoldRecommendation
            {
                Name = "React application feature",
                Description = "Create React feature.",
                Files =
                [
                    "src/features/<feature>/<Feature>View.tsx",
                    "src/features/<feature>/use<Feature>.ts",
                    "src/features/<feature>/<Feature>.test.ts"
                ],
                VerificationCommands = ["npm test"]
            });

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "User Dashboard"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("src/features/user-dashboard/UserDashboardView.tsx", result.CreatedFiles);
        Assert.Contains("npm test", result.VerificationCommands);
        var view = await File.ReadAllTextAsync(Path.Combine(root, "src", "features", "user-dashboard", "UserDashboardView.tsx"));
        var hook = await File.ReadAllTextAsync(Path.Combine(root, "src", "features", "user-dashboard", "useUserDashboard.ts"));
        Assert.Contains("export function UserDashboardView", view);
        Assert.Contains("export function useUserDashboard", hook);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_CreatesJavaScriptReactFeatureFiles()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlanCandidateBuilder().BuildCandidate(
            "Create portfolio homepage",
            "javascript",
            "React",
            new WorkerScaffoldRecommendation
            {
                Name = "React JavaScript feature",
                Description = "Create React feature in JavaScript.",
                Files =
                [
                    "src/features/<feature>/<Feature>View.jsx",
                    "src/features/<feature>/use<Feature>.js",
                    "src/features/<feature>/<Feature>.test.js"
                ],
                VerificationCommands = ["npm test"]
            });

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Portfolio Home"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("src/features/portfolio-home/PortfolioHomeView.jsx", result.CreatedFiles);
        Assert.Contains("src/features/portfolio-home/usePortfolioHome.js", result.CreatedFiles);
        Assert.DoesNotContain(result.CreatedFiles, file => file.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                                                           file.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase));
        var view = await File.ReadAllTextAsync(Path.Combine(root, "src", "features", "portfolio-home", "PortfolioHomeView.jsx"));
        var hook = await File.ReadAllTextAsync(Path.Combine(root, "src", "features", "portfolio-home", "usePortfolioHome.js"));
        Assert.Contains("export function PortfolioHomeView", view);
        Assert.Contains("export function usePortfolioHome", hook);
        Assert.DoesNotContain("interface", hook, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_CreatesViteReactProjectFiles()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlanCandidateBuilder().BuildCandidate(
            "Create client app",
            "typescript",
            "Vite React",
            new WorkerScaffoldRecommendation
            {
                Name = "Vite React TypeScript project",
                Description = "Create a runnable React/Vite starter project.",
                Files =
                [
                    "package.json",
                    "index.html",
                    "vite.config.ts",
                    "tsconfig.json",
                    "src/main.tsx",
                    "src/App.tsx",
                    "src/styles.css"
                ],
                VerificationCommands = ["npm install", "npm run build"]
            });

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Client App"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("package.json", result.CreatedFiles);
        Assert.Contains("src/main.tsx", result.CreatedFiles);
        Assert.Contains("src/App.tsx", result.CreatedFiles);
        Assert.Contains("npm run build", result.VerificationCommands);
        var packageJson = await File.ReadAllTextAsync(Path.Combine(root, "package.json"));
        var app = await File.ReadAllTextAsync(Path.Combine(root, "src", "App.tsx"));
        var main = await File.ReadAllTextAsync(Path.Combine(root, "src", "main.tsx"));
        Assert.Contains("\"dev\": \"vite --host 127.0.0.1\"", packageJson);
        Assert.Contains("export function App()", app);
        Assert.Contains("createRoot", main);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_CreatesPythonFastApiFeatureFiles()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlanCandidateBuilder().BuildCandidate(
            "Create billing API",
            "python",
            "FastAPI",
            new WorkerScaffoldRecommendation
            {
                Name = "FastAPI service feature",
                Description = "Create FastAPI route and tests.",
                Files =
                [
                    "app/<feature_snake>.py",
                    "tests/test_<feature_snake>.py"
                ],
                VerificationCommands = ["python -m pytest"]
            });

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Billing Portal"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("app/billing_portal.py", result.CreatedFiles);
        var module = await File.ReadAllTextAsync(Path.Combine(root, "app", "billing_portal.py"));
        Assert.Contains("APIRouter", module);
        Assert.Contains("get_billing_portal", module);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_BlocksWorkspaceEscapeAndSkipsExistingFiles()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "Existing.ts"), "keep");
        var plan = new WorkerPlan
        {
            Language = "typescript",
            Framework = "React",
            Steps =
            [
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "src/Existing.ts" },
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "../escape.ts" }
            ]
        };

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Unsafe"
            });

        Assert.False(result.Succeeded);
        Assert.Contains("src/Existing.ts", result.SkippedFiles);
        Assert.Contains(result.Issues, issue => issue.Contains("escapes workspace", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(root, "src", "Existing.ts")));
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_FailsWhenOnlySkippedFilesRemain()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "Existing.ts"), "keep");
        var plan = new WorkerPlan
        {
            Language = "typescript",
            Framework = "React",
            Steps =
            [
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "src/Existing.ts" }
            ]
        };

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Existing"
            });

        Assert.False(result.Succeeded);
        Assert.Contains("src/Existing.ts", result.SkippedFiles);
        Assert.Contains(result.Issues, issue => issue.Contains("No scaffold changes were applied", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(root, "src", "Existing.ts")));
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_UsesDetectedReactLayoutAndTestRunner()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src", "components"));
        await File.WriteAllTextAsync(Path.Combine(root, "package.json"), """{"devDependencies":{"jest":"latest"}}""");
        var plan = new WorkerPlan
        {
            Goal = "Reports",
            Language = "typescript",
            Framework = "React",
            Steps =
            [
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "<feature_dir>/<Feature>View.tsx" },
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "<feature_dir>/<Feature><ts_test_suffix>.tsx" }
            ]
        };

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Reports"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("src/components/reports/ReportsView.tsx", result.CreatedFiles);
        Assert.Contains("src/components/reports/Reports.spec.tsx", result.CreatedFiles);
        var test = await File.ReadAllTextAsync(Path.Combine(root, "src", "components", "reports", "Reports.spec.tsx"));
        Assert.Contains("@jest/globals", test);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_UsesDetectedPythonRouterAndTestRoots()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "service", "api"));
        Directory.CreateDirectory(Path.Combine(root, "test"));
        var context = new WorkerScaffoldContext
        {
            PythonAppRoot = "service",
            PythonRouterRoot = "service/api",
            TestRoot = "test"
        };
        var plan = new WorkerPlan
        {
            Goal = "Billing",
            Language = "python",
            Framework = "FastAPI",
            Steps =
            [
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "<python_router>/<feature_snake>.py" },
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "<test_root>/test_<feature_snake>.py" }
            ]
        };

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Billing",
                ScaffoldContext = context,
                EnableAutoWiring = false
            });

        Assert.True(result.Succeeded);
        Assert.Contains("service/api/billing.py", result.CreatedFiles);
        Assert.Contains("test/test_billing.py", result.CreatedFiles);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_WiresReactFeatureIndex()
    {
        var root = CreateTempDirectory();
        var plan = new WorkerPlan
        {
            Goal = "Reports",
            Language = "typescript",
            Framework = "React",
            Steps =
            [
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "<feature_dir>/<Feature>View.tsx" }
            ]
        };

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Reports"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("src/features/reports/index.ts", result.WiredFiles);
        var wiring = Assert.Single(result.WiringChanges);
        Assert.Equal("src/features/reports/index.ts", wiring.Path);
        Assert.Contains("Export ReportsView", wiring.Summary);
        Assert.Contains("export { ReportsView }", wiring.After);
        var index = await File.ReadAllTextAsync(Path.Combine(root, "src", "features", "reports", "index.ts"));
        Assert.Contains("export { ReportsView } from \"./ReportsView\";", index);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_WiresFastApiRouterIntoMain()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "app"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "app", "main.py"),
            "from fastapi import FastAPI\n\napp = FastAPI()\n");
        var plan = new WorkerPlan
        {
            Goal = "Billing",
            Language = "python",
            Framework = "FastAPI",
            Steps =
            [
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "<python_router>/<feature_snake>.py" }
            ]
        };

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Billing"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("app/main.py", result.WiredFiles);
        Assert.Contains(result.WiringChanges, change => change.Path == "app/main.py" &&
                                                        change.Before.Contains("app = FastAPI()", StringComparison.Ordinal) &&
                                                        change.After.Contains("app.include_router(billing_router)", StringComparison.Ordinal));
        var main = await File.ReadAllTextAsync(Path.Combine(root, "app", "main.py"));
        Assert.Contains("from app.routers.billing import router as billing_router", main);
        Assert.Contains("app.include_router(billing_router)", main);
    }

    [Fact]
    public async Task WorkerScaffoldExecutor_WiresRustModuleIntoLib()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "lib.rs"), "pub fn existing() {}\n");
        var plan = new WorkerPlan
        {
            Goal = "Billing",
            Language = "rust",
            Framework = "Cargo",
            Steps =
            [
                new WorkerPlanStep { Kind = WorkerPlanStepKind.CreateFile, Path = "src/<feature_snake>.rs" }
            ]
        };

        var result = await new WorkerScaffoldExecutor().ExecuteAsync(
            new WorkerScaffoldExecutionRequest
            {
                WorkspaceRoot = root,
                Plan = plan,
                FeatureName = "Billing"
            });

        Assert.True(result.Succeeded);
        Assert.Contains("src/lib.rs", result.WiredFiles);
        Assert.Contains(result.WiringChanges, change => change.Path == "src/lib.rs" &&
                                                        change.After.Contains("pub mod billing;", StringComparison.Ordinal));
        var lib = await File.ReadAllTextAsync(Path.Combine(root, "src", "lib.rs"));
        Assert.Contains("pub mod billing;", lib);
    }

    [Fact]
    public async Task WorkerExecutionPipeline_ExecutesScaffoldAndUpdatesContext()
    {
        var root = CreateTempDirectory();
        var pipeline = new WorkerExecutionPipeline(
            new WorkerPlanPreviewBuilder(),
            new AutoFixLoopGuard(),
            new WorkerScaffoldExecutor());
        var context = pipeline.Begin(
            new WorkerPlan
            {
                Goal = "Profile page",
                Language = "typescript",
                Framework = "React",
                Steps =
                [
                    new WorkerPlanStep
                    {
                        Kind = WorkerPlanStepKind.CreateFile,
                        Path = "src/features/<feature>/<Feature>View.tsx"
                    }
                ],
                VerificationCommands = ["npm test"]
            },
            root);

        var result = await pipeline.ExecuteScaffoldAsync(context, root, "Profile Page");

        Assert.True(result.Succeeded);
        Assert.Equal(WorkerExecutionState.ScaffoldExecuted, context.State);
        Assert.Contains("src/features/profile-page/ProfilePageView.tsx", result.CreatedFiles);
        Assert.True(File.Exists(Path.Combine(root, "src", "features", "profile-page", "ProfilePageView.tsx")));
    }

    [Fact]
    public async Task DesktopPlanCommandService_ExecutesWorkerScaffoldAndRegistersVerification()
    {
        var root = CreateTempDirectory();
        var viewModel = new MainViewModel
        {
            WorkspaceRoot = root,
            CurrentWorkerExecutionContext = new WorkerExecutionPipeline(
                    new WorkerPlanPreviewBuilder(),
                    new AutoFixLoopGuard(),
                    new WorkerScaffoldExecutor())
                .Begin(
                    new WorkerPlan
                    {
                        Goal = "Search page",
                        Language = "typescript",
                        Framework = "React",
                        Steps =
                        [
                            new WorkerPlanStep
                            {
                                Kind = WorkerPlanStepKind.CreateFile,
                                Path = "src/features/<feature>/<Feature>View.tsx"
                            }
                        ],
                        VerificationCommands = ["npm test"]
                    },
                    root)
        };
        viewModel.SetWorkerExecutionContext(viewModel.CurrentWorkerExecutionContext);
        var service = new DesktopPlanCommandService(
            new DesktopPlanCheckpointWorkflowService(
                new DesktopPlanWorkflowService(),
                new DesktopCheckpointWorkflowService(new AgentCheckpointService(), new DesktopGitService()),
                new DesktopPlanApprovalPreviewService(
                    new AgentPlanWorkerPlanAdapter(),
                    new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard(), new WorkerScaffoldExecutor()))),
            new DesktopWorkspaceContextWorkflowService(
                new WorkspaceAnalysisService(),
                new ProjectAgentConfigService(),
                new AgentSessionSummaryService(),
                new DesktopPlanCheckpointWorkflowService(
                    new DesktopPlanWorkflowService(),
                    new DesktopCheckpointWorkflowService(new AgentCheckpointService(), new DesktopGitService()),
                    new DesktopPlanApprovalPreviewService(
                        new AgentPlanWorkerPlanAdapter(),
                        new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard(), new WorkerScaffoldExecutor()))),
                new DesktopLearningSuggestionService(),
                new DesktopPlanApprovalPreviewService(
                    new AgentPlanWorkerPlanAdapter(),
                    new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard(), new WorkerScaffoldExecutor()))),
            new WorkerExecutionPipeline(new WorkerPlanPreviewBuilder(), new AutoFixLoopGuard(), new WorkerScaffoldExecutor()));

        await service.ExecuteWorkerScaffoldAsync(viewModel);

        Assert.Equal(WorkerExecutionState.ScaffoldExecuted, viewModel.CurrentWorkerExecutionContext!.State);
        Assert.Contains(viewModel.VerificationPlans, plan => plan.Command == "npm test");
        Assert.Contains(viewModel.FileChanges, change => change.RelativePath == "src/features/search-page/SearchPageView.tsx" &&
                                                        !change.ExistedBefore);
        Assert.Contains(viewModel.FileChanges, change => change.RelativePath == "src/features/search-page/index.ts" &&
                                                        change.After.Contains("export { SearchPageView }", StringComparison.Ordinal));
        Assert.Contains(viewModel.RunSteps, step => step.Title == "Worker scaffold executed");
    }

    [Fact]
    public async Task DesktopWorkspaceContextWorkflowService_PreparesScaffoldFromWorkerRecommendation()
    {
        var root = CreateTempDirectory();
        var viewModel = new MainViewModel { WorkspaceRoot = root };
        var approvalPipeline = new WorkerExecutionPipeline(
            new WorkerPlanPreviewBuilder(),
            new AutoFixLoopGuard(),
            new WorkerScaffoldExecutor());
        var approvalPreview = new DesktopPlanApprovalPreviewService(
            new AgentPlanWorkerPlanAdapter(),
            approvalPipeline);
        var checkpointWorkflow = new DesktopPlanCheckpointWorkflowService(
            new DesktopPlanWorkflowService(),
            new DesktopCheckpointWorkflowService(new AgentCheckpointService(), new DesktopGitService()),
            approvalPreview);
        var service = new DesktopWorkspaceContextWorkflowService(
            new WorkspaceAnalysisService(),
            new ProjectAgentConfigService(),
            new AgentSessionSummaryService(),
            checkpointWorkflow,
            new DesktopLearningSuggestionService(),
            approvalPreview);

        await service.RefreshWorkspaceAnalysisAsync(viewModel, value => value);

        Assert.NotNull(viewModel.CurrentWorkerExecutionContext);
        Assert.Equal(WorkerExecutionState.Ready, viewModel.CurrentWorkerExecutionContext!.State);
        Assert.Contains(viewModel.CurrentWorkerExecutionContext.Plan.Steps, step =>
            step.Kind == WorkerPlanStepKind.CreateFile &&
            step.Path == "package.json");
        Assert.True(viewModel.CanExecuteWorkerScaffold);
    }

    [Fact]
    public async Task DesktopPlanCommandService_ExecutesWorkerScaffoldAndAppliesVerificationResult()
    {
        var root = CreateTempDirectory();
        var pipeline = new WorkerExecutionPipeline(
            new WorkerPlanPreviewBuilder(),
            new AutoFixLoopGuard(),
            new WorkerScaffoldExecutor());
        var viewModel = new MainViewModel
        {
            WorkspaceRoot = root,
            CurrentWorkerExecutionContext = pipeline.Begin(
                new WorkerPlan
                {
                    Goal = "Search page",
                    Language = "typescript",
                    Framework = "React",
                    Steps =
                    [
                        new WorkerPlanStep
                        {
                            Kind = WorkerPlanStepKind.CreateFile,
                            Path = "src/features/<feature>/<Feature>View.tsx"
                        }
                    ],
                    VerificationCommands = ["npm test"]
                },
                root)
        };
        viewModel.SetWorkerExecutionContext(viewModel.CurrentWorkerExecutionContext);
        var service = CreateDesktopPlanCommandService(pipeline);
        var verificationRan = false;

        await service.ExecuteWorkerScaffoldAndVerifyAsync(
            viewModel,
            plan =>
            {
                verificationRan = true;
                Assert.Equal("npm test", plan.Command);
                return Task.FromResult<DesktopVerificationWorkflowResult?>(new DesktopVerificationWorkflowResult
                {
                    Plan = plan,
                    RunResult = new VerificationRunResult { ExitCode = 0, StandardOutput = "ok" },
                    Succeeded = true,
                    RunState = AgentRunState.Done,
                    RunStepTitle = "Verification passed",
                    RunStepDetail = "ok",
                    StatusText = "Verification passed",
                    LogText = "ok"
                });
            });

        Assert.True(verificationRan);
        Assert.Equal(WorkerExecutionState.Succeeded, viewModel.CurrentWorkerExecutionContext!.State);
        Assert.Contains(viewModel.RunSteps, step => step.Title == "Worker scaffold verification");
    }

    [Fact]
    public async Task DesktopPlanCommandService_PreparesWorkerRepairPromptAfterFailedVerification()
    {
        var root = CreateTempDirectory();
        var pipeline = new WorkerExecutionPipeline(
            new WorkerPlanPreviewBuilder(),
            new AutoFixLoopGuard(),
            new WorkerScaffoldExecutor());
        var viewModel = new MainViewModel
        {
            WorkspaceRoot = root,
            CurrentWorkerExecutionContext = pipeline.Begin(
                new WorkerPlan
                {
                    Goal = "Search page",
                    Language = "typescript",
                    Framework = "React",
                    Steps =
                    [
                        new WorkerPlanStep
                        {
                            Kind = WorkerPlanStepKind.CreateFile,
                            Path = "src/features/<feature>/<Feature>View.tsx"
                        }
                    ],
                    VerificationCommands = ["npm test"]
                },
                root)
        };
        viewModel.SetWorkerExecutionContext(viewModel.CurrentWorkerExecutionContext);
        var service = CreateDesktopPlanCommandService(pipeline);

        await service.ExecuteWorkerScaffoldAndVerifyAsync(
            viewModel,
            plan => Task.FromResult<DesktopVerificationWorkflowResult?>(new DesktopVerificationWorkflowResult
            {
                Plan = plan,
                RunResult = new VerificationRunResult { ExitCode = 1, StandardOutput = "button hidden" },
                FailureAnalysis = new VerificationFailureAnalysis
                {
                    Kind = VerificationFailureKind.TestFailure,
                    Title = "Tests failed",
                    Summary = "The scaffolded UI test failed.",
                    SuggestedNextStep = "Inspect the generated component.",
                    Evidence = ["SearchPageView did not render the expected button."]
                },
                FailureSummary = "button hidden",
                RunState = AgentRunState.Failed,
                RunStepTitle = "Verification failed",
                RunStepDetail = "button hidden",
                StatusText = "Verification failed",
                LogText = "button hidden"
            }));

        Assert.Equal(WorkerExecutionState.RepairRequired, viewModel.CurrentWorkerExecutionContext!.State);
        Assert.NotNull(viewModel.CurrentWorkerExecutionContext.RepairPlan);
        Assert.Contains(viewModel.CurrentWorkerExecutionContext.RepairPlan!.Evidence, item =>
            item.Contains("SearchPageView did not render", StringComparison.Ordinal));
        Assert.Contains("Repair the failed worker scaffold execution.", viewModel.InputText);
        Assert.Contains("Created:", viewModel.InputText);
        Assert.Contains("Rerun verification:", viewModel.InputText);
        Assert.Contains(viewModel.RunSteps, step => step.Title == "Worker repair prompt prepared");
    }

    [Fact]
    public async Task DesktopPlanCommandService_RunsWorkerRepairAndAppliesVerificationResult()
    {
        var root = CreateTempDirectory();
        var pipeline = new WorkerExecutionPipeline(
            new WorkerPlanPreviewBuilder(),
            new AutoFixLoopGuard(),
            new WorkerScaffoldExecutor());
        var context = pipeline.Begin(
            new WorkerPlan
            {
                Goal = "Search page",
                Language = "typescript",
                Framework = "React",
                Steps =
                [
                    new WorkerPlanStep
                    {
                        Kind = WorkerPlanStepKind.CreateFile,
                        Path = "src/features/<feature>/<Feature>View.tsx"
                    }
                ],
                VerificationCommands = ["npm test"]
            },
            root);
        context.State = WorkerExecutionState.RepairRequired;
        context.RepairPlan = new WorkerRepairPlan
        {
            Goal = "Repair Search page",
            Language = "typescript",
            Framework = "React",
            Summary = "The scaffolded UI test failed.",
            FailureKind = "TestFailure",
            SuggestedNextStep = "Inspect generated UI.",
            VerificationCommands = ["npm test"],
            Evidence = ["Button was hidden."]
        };
        var viewModel = new MainViewModel
        {
            WorkspaceRoot = root,
            CurrentWorkerExecutionContext = context
        };
        viewModel.SetWorkerExecutionContext(context);
        var service = CreateDesktopPlanCommandService(pipeline);
        var sent = false;
        var verified = false;

        await service.RunWorkerRepairAsync(
            viewModel,
            _ =>
            {
                sent = true;
                Assert.Contains("Repair the failed worker scaffold execution.", viewModel.InputText);
                return Task.CompletedTask;
            },
            plan =>
            {
                verified = true;
                Assert.Equal("npm test", plan.Command);
                return Task.FromResult<DesktopVerificationWorkflowResult?>(new DesktopVerificationWorkflowResult
                {
                    Plan = plan,
                    RunResult = new VerificationRunResult { ExitCode = 0, StandardOutput = "ok" },
                    Succeeded = true,
                    RunState = AgentRunState.Done,
                    RunStepTitle = "Verification passed",
                    RunStepDetail = "ok",
                    StatusText = "Verification passed",
                    LogText = "ok"
                });
            });

        Assert.True(sent);
        Assert.True(verified);
        Assert.Equal(WorkerExecutionState.Succeeded, viewModel.CurrentWorkerExecutionContext!.State);
        Assert.Contains(viewModel.RunSteps, step => step.Title == "Worker repair started");
        Assert.Contains(viewModel.RunSteps, step => step.Title == "Worker repair verification");
    }
}
