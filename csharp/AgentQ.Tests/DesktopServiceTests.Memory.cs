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
    public void DesktopLearningSuggestionService_SuggestsWorkspaceMemoryCandidates()
    {
        var service = new DesktopLearningSuggestionService();
        var analysis = new WorkspaceAnalysis
        {
            ProjectType = ".NET",
            Framework = "net10.0-windows",
            ProjectMap = ["UI layer: csharp/AgentQ.Desktop", "Tests: csharp/AgentQ.Tests"],
            VerificationCommands = ["dotnet build", "dotnet test"],
            KeyFiles = ["README.md", "AgentQ.sln"]
        };

        var lessons = service.SuggestWorkspaceLessons(analysis);

        Assert.Contains(lessons, lesson => lesson.Tags.Contains("project-map"));
        Assert.Contains(lessons, lesson => lesson.Tags.Contains("verification"));
        Assert.Contains(lessons, lesson => lesson.Content.Contains("README.md", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ProjectMemoryService_LoadsWorkspaceLocalAndSharedMemory()
    {
        var root = CreateTempDirectory();
        var agentQDirectory = Path.Combine(root, ".agentq");
        Directory.CreateDirectory(agentQDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(agentQDirectory, "memory.shared.json"),
            """
            {
              "version": 1,
              "workspaceRules": [ "Run dotnet test before commits." ],
              "lessons": [
                {
                  "id": "desktop-exe-lock",
                  "title": "Close desktop before tests",
                  "content": "AgentQ.Desktop.exe can lock the build output during dotnet test.",
                  "tags": [ "desktop", "test" ],
                  "confidence": 0.95,
                  "source": "test failure"
                }
              ],
              "preferences": [
                { "key": "shell", "value": "cmd" }
              ],
              "checks": [
                { "name": "secret scan", "command": "rg sk-", "when": "before_push" }
              ]
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(agentQDirectory, "memory.local.json"),
            """
            {
              "version": 1,
              "projectHints": [ "User prefers a single main branch." ],
              "lessons": [
                {
                  "id": "local-language",
                  "title": "Answer language",
                  "content": "Answer in Korean unless the user asks otherwise.",
                  "confidence": 0.9
                }
              ]
            }
            """);

        var service = new ProjectMemoryService();
        var memory = await service.LoadOrDiscoverAsync(root, CancellationToken.None);
        var context = service.BuildContext(memory);

        Assert.Contains("Run dotnet test before commits.", memory.WorkspaceRules);
        Assert.Contains(memory.ProjectHints, hint => hint.Contains("memory.shared.json", StringComparison.Ordinal));
        Assert.Contains(memory.ProjectHints, hint => hint.Contains("memory.local.json", StringComparison.Ordinal));
        Assert.Contains(memory.Lessons, lesson => lesson.Id == "desktop-exe-lock");
        Assert.Contains(memory.Lessons, lesson => lesson.Id == "local-language");
        Assert.Contains(memory.Preferences, preference => preference.Key == "shell" && preference.Value == "cmd");
        Assert.Contains(memory.Checks, check => check.Name == "secret scan");
        Assert.Contains("Learned lessons:", context);
        Assert.Contains("AgentQ.Desktop.exe can lock", context);
        Assert.Contains("User/project preferences:", context);
        Assert.Contains("Remembered checks:", context);
    }

    [Fact]
    public async Task ProjectMemoryService_LoadsAndQueriesContextBank()
    {
        var root = CreateTempDirectory();
        var agentQDirectory = Path.Combine(root, ".agentq");
        Directory.CreateDirectory(agentQDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(agentQDirectory, "memory.local.json"),
            """
            {
              "version": 1,
              "contextBank": {
                "stack": [
                  { "key": "frontend", "value": "React + Vite", "tags": [ "frontend" ] }
                ],
                "preferences": [
                  { "key": "language", "value": "Korean" }
                ],
                "forbiddenPatterns": [
                  { "key": "state", "value": "Do not add Redux to this project." }
                ],
                "keyCommands": [
                  { "key": "frontend-build", "value": "cmd /c cd frontend && npm run build" }
                ],
                "keyFiles": [
                  { "key": "frontend-package", "value": "frontend/package.json" }
                ],
                "keySymbols": [
                  { "key": "DashboardView", "value": "class DashboardView (frontend/src/App.tsx:1)" }
                ],
                "recurringErrors": [
                  { "key": "vite-build", "value": "Vite build can fail when generated files are stale.", "tags": [ "error-history", "vite" ] }
                ]
              }
            }
            """);

        var service = new ProjectMemoryService();
        var memory = await service.LoadOrDiscoverAsync(root, CancellationToken.None);
        var context = service.BuildContext(memory, "vite frontend build error");

        Assert.Contains(memory.ContextBank.Stack, fact => fact.Value == "React + Vite");
        Assert.Contains(memory.ContextBank.KeySymbols, fact => fact.Key == "DashboardView");
        Assert.Contains("Context bank:", context);
        Assert.Contains("frontend-build", context);
        Assert.Contains("vite-build", context);
        Assert.DoesNotContain("Do not add Redux", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProjectMemoryService_EnrichesContextBankFromWorkspaceAnalysis()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"dependencies":{"react":"latest"},"devDependencies":{"vite":"latest"},"scripts":{"build":"vite build"}}""");

        var service = new ProjectMemoryService();
        var memory = await service.LoadOrDiscoverAsync(root, CancellationToken.None);
        var context = service.BuildContext(memory, "react vite build");

        Assert.Contains(memory.ContextBank.Stack, fact => fact.Key == "project-type" && fact.Value.Contains("Node", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(memory.ContextBank.Stack, fact => fact.Key == "framework" && fact.Value.Contains("Vite", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(memory.ContextBank.KeyCommands, fact => fact.Value.Contains("npm run build", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Context bank:", context);
    }

    [Fact]
    public async Task ProjectMemoryService_SkipsSensitiveMemoryEntries()
    {
        var root = CreateTempDirectory();
        var agentQDirectory = Path.Combine(root, ".agentq");
        Directory.CreateDirectory(agentQDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(agentQDirectory, "memory.local.json"),
            """
            {
              "version": 1,
              "projectHints": [ "api_key=sk-test-secret" ],
              "lessons": [
                {
                  "id": "unsafe",
                  "title": "Leaked token",
                  "content": "Use bearer token abc.",
                  "confidence": 1
                }
              ],
              "preferences": [
                { "key": "api", "value": "secret value" }
              ],
              "checks": [
                { "name": "unsafe", "command": "echo sk-test-secret", "when": "never" }
              ]
            }
            """);

        var service = new ProjectMemoryService();
        var memory = await service.LoadOrDiscoverAsync(root, CancellationToken.None);
        var context = service.BuildContext(memory);

        Assert.DoesNotContain(memory.ProjectHints, hint => hint.Contains("sk-test-secret", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(memory.Lessons, lesson => lesson.Id == "unsafe");
        Assert.DoesNotContain(memory.Preferences, preference => preference.Key == "api");
        Assert.DoesNotContain(memory.Checks, check => check.Name == "unsafe");
        Assert.DoesNotContain("sk-test-secret", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bearer token", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProjectMemoryService_SkipsDisabledExpiredAndDangerousMemoryEntries()
    {
        var root = CreateTempDirectory();
        var agentQDirectory = Path.Combine(root, ".agentq");
        Directory.CreateDirectory(agentQDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(agentQDirectory, "memory.local.json"),
            $$"""
            {
              "version": 1,
              "lessons": [
                {
                  "id": "disabled",
                  "title": "Disabled lesson",
                  "content": "This disabled memory should not be used.",
                  "enabled": false,
                  "confidence": 0.9
                },
                {
                  "id": "expired",
                  "title": "Expired lesson",
                  "content": "This expired memory should not be used.",
                  "expiresAt": "{{DateTime.Now.AddDays(-1):O}}",
                  "confidence": 0.9
                },
                {
                  "id": "active",
                  "title": "Active lesson",
                  "content": "This active memory should be used.",
                  "source": "test",
                  "confidence": 0.8
                }
              ],
              "preferences": [
                { "key": "disabled", "value": "skip me", "enabled": false },
                { "key": "language", "value": "Korean" }
              ],
              "checks": [
                { "name": "danger", "command": "git reset --hard", "when": "never" },
                { "name": "tests", "command": "dotnet test .\\csharp\\AgentQ.sln", "when": "before_push" }
              ]
            }
            """);

        var service = new ProjectMemoryService();
        var memory = await service.LoadOrDiscoverAsync(root, CancellationToken.None);
        var context = service.BuildContext(memory);

        Assert.DoesNotContain("disabled memory", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expired memory", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("skip me", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("git reset --hard", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("This active memory should be used.", context);
        Assert.Contains("language: Korean", context);
        Assert.Contains("dotnet test", context);
    }

    [Fact]
    public async Task ProjectMemoryService_AddLocalLessonAsync_SavesApprovedLesson()
    {
        var root = CreateTempDirectory();
        var service = new ProjectMemoryService();
        await service.AddLocalLessonAsync(
            root,
            new ProjectMemoryLesson
            {
                Title = "Close desktop before tests",
                Content = "AgentQ.Desktop.exe can lock the build output during dotnet test.",
                Tags = ["desktop", "test"],
                Confidence = 0.9,
                Source = "approved candidate"
            },
            CancellationToken.None);

        var memory = await service.LoadOrDiscoverAsync(root, CancellationToken.None);

        Assert.Contains(memory.Lessons, lesson =>
            lesson.Title == "Close desktop before tests" &&
            lesson.Content.Contains("lock the build output", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(root, ".agentq", "memory.local.json")));
    }

    [Fact]
    public async Task ProjectMemoryService_AddLocalLessonAsync_MergesDuplicateLessons()
    {
        var root = CreateTempDirectory();
        var service = new ProjectMemoryService();

        await service.AddLocalLessonAsync(
            root,
            new ProjectMemoryLesson
            {
                Id = "first",
                Title = "Close desktop before tests",
                Content = "Close AgentQ.Desktop.exe before running dotnet test.",
                Tags = ["desktop"],
                Confidence = 0.5,
                Source = "first"
            },
            CancellationToken.None);
        await service.AddLocalLessonAsync(
            root,
            new ProjectMemoryLesson
            {
                Id = "second",
                Title = "Close desktop before tests",
                Content = "Close AgentQ.Desktop.exe before running dotnet test.",
                Tags = ["test"],
                Confidence = 0.9,
                Source = "second"
            },
            CancellationToken.None);

        var lessons = await service.LoadLocalLessonsAsync(root, CancellationToken.None);

        var lesson = Assert.Single(lessons);
        Assert.Equal("first", lesson.Id);
        Assert.Equal(0.9, lesson.Confidence);
        Assert.Contains("desktop", lesson.Tags);
        Assert.Contains("test", lesson.Tags);
    }

    [Fact]
    public void ProjectMemoryService_BuildContext_SkipsLowConfidenceAndStaleLessons()
    {
        var service = new ProjectMemoryService();
        var memory = new ProjectMemory
        {
            WorkspaceRoot = "C:\\repo",
            Lessons =
            [
                new ProjectMemoryLesson
                {
                    Id = "low",
                    Title = "Low confidence",
                    Content = "This low confidence memory should not be used.",
                    Confidence = 0.1,
                    CreatedAt = DateTime.Now
                },
                new ProjectMemoryLesson
                {
                    Id = "stale",
                    Title = "Stale lesson",
                    Content = "This stale memory should not be used.",
                    Confidence = 0.9,
                    CreatedAt = DateTime.Now.AddDays(-200)
                },
                new ProjectMemoryLesson
                {
                    Id = "fresh",
                    Title = "Fresh lesson",
                    Content = "This fresh memory should be used.",
                    Confidence = 0.9,
                    CreatedAt = DateTime.Now
                }
            ]
        };

        var context = service.BuildContext(memory);

        Assert.DoesNotContain("low confidence memory", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stale memory", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fresh memory", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProjectMemoryService_BuildContext_PrioritizesRelevantLessons()
    {
        var service = new ProjectMemoryService();
        var memory = new ProjectMemory
        {
            WorkspaceRoot = "C:\\repo",
            Lessons =
            [
                new ProjectMemoryLesson
                {
                    Id = "docker",
                    Title = "Docker release build",
                    Content = "Use docker buildx when packaging Linux containers.",
                    Tags = ["docker", "release"],
                    Confidence = 0.7,
                    CreatedAt = DateTime.Now.AddDays(-1),
                    Source = "test"
                },
                new ProjectMemoryLesson
                {
                    Id = "desktop",
                    Title = "Desktop test lock",
                    Content = "Close AgentQ.Desktop.exe before running dotnet test because it can lock build outputs.",
                    Tags = ["desktop", "test"],
                    Confidence = 0.7,
                    CreatedAt = DateTime.Now,
                    Source = "test"
                }
            ]
        };

        var context = service.BuildContext(memory, "desktop test fails because build output is locked");

        Assert.True(
            context.IndexOf("Desktop test lock", StringComparison.Ordinal) <
            context.IndexOf("Docker release build", StringComparison.Ordinal));
    }

    [Fact]
    public void ProjectMemoryService_BuildContext_SurfacesRelevantErrorHistory()
    {
        var service = new ProjectMemoryService();
        var memory = new ProjectMemory
        {
            WorkspaceRoot = "C:\\repo",
            Lessons =
            [
                new ProjectMemoryLesson
                {
                    Id = "embedding-404",
                    Title = "Failure pattern: Embedding index failed",
                    Content = "A previous failure happened with openai/text-embedding-3-small. Detail: OpenAI embedding request failed with status 404.",
                    Tags = ["failure", "error-history", "embedding", "provider"],
                    Confidence = 0.8,
                    CreatedAt = DateTime.Now
                },
                new ProjectMemoryLesson
                {
                    Id = "style",
                    Title = "Use compact UI",
                    Content = "Use compact desktop UI spacing.",
                    Tags = ["ui"],
                    Confidence = 0.8,
                    CreatedAt = DateTime.Now
                }
            ]
        };

        var context = service.BuildContext(memory, "embedding index failed with 404");

        Assert.Contains("Previously seen failures:", context);
        Assert.Contains("Embedding index failed", context);
        Assert.True(
            context.IndexOf("Previously seen failures:", StringComparison.Ordinal) <
            context.IndexOf("Learned lessons:", StringComparison.Ordinal));
    }

    [Fact]
    public void ProjectMemoryService_SelectRelevantLessons_UsesRecencyAsTieBreaker()
    {
        var service = new ProjectMemoryService();
        var oldLesson = new ProjectMemoryLesson
        {
            Id = "old",
            Title = "Same topic",
            Content = "Use dotnet test for verification.",
            Confidence = 0.7,
            CreatedAt = DateTime.Now.AddDays(-10)
        };
        var recentLesson = new ProjectMemoryLesson
        {
            Id = "recent",
            Title = "Same topic",
            Content = "Use dotnet test for verification.",
            Confidence = 0.7,
            LastUsedAt = DateTime.Now
        };

        var selected = service.SelectRelevantLessons([oldLesson, recentLesson], "dotnet test", maxCount: 2);

        Assert.Equal("recent", selected[0].Id);
    }

    [Fact]
    public async Task ProjectMemoryService_TouchRelevantLocalLessons_UpdatesOnlyMatchingLocalLessons()
    {
        var root = CreateTempDirectory();
        var agentQDirectory = Path.Combine(root, ".agentq");
        Directory.CreateDirectory(agentQDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(agentQDirectory, "memory.local.json"),
            """
            {
              "version": 1,
              "lessons": [
                {
                  "id": "desktop",
                  "title": "Desktop test lock",
                  "content": "Close AgentQ.Desktop.exe before running dotnet test.",
                  "tags": [ "desktop", "test" ],
                  "confidence": 0.8
                },
                {
                  "id": "docker",
                  "title": "Docker release build",
                  "content": "Use docker buildx for container releases.",
                  "tags": [ "docker" ],
                  "confidence": 0.8
                }
              ]
            }
            """);

        var service = new ProjectMemoryService();
        var touched = await service.TouchRelevantLocalLessonsAsync(
            root,
            "desktop test output is locked",
            CancellationToken.None);
        var memory = await service.LoadOrDiscoverAsync(root, CancellationToken.None);

        Assert.Single(touched);
        Assert.Equal("desktop", touched[0].Id);
        Assert.NotNull(memory.Lessons.Single(lesson => lesson.Id == "desktop").LastUsedAt);
        Assert.Null(memory.Lessons.Single(lesson => lesson.Id == "docker").LastUsedAt);
    }

    [Fact]
    public async Task ProjectMemoryService_TouchRelevantLocalLessons_DoesNotModifySharedMemory()
    {
        var root = CreateTempDirectory();
        var agentQDirectory = Path.Combine(root, ".agentq");
        Directory.CreateDirectory(agentQDirectory);
        var sharedPath = Path.Combine(agentQDirectory, "memory.shared.json");
        await File.WriteAllTextAsync(
            sharedPath,
            """
            {
              "version": 1,
              "lessons": [
                {
                  "id": "shared-desktop",
                  "title": "Shared desktop test",
                  "content": "Shared desktop test lesson.",
                  "tags": [ "desktop" ],
                  "confidence": 0.8
                }
              ]
            }
            """);
        var before = await File.ReadAllTextAsync(sharedPath);

        var service = new ProjectMemoryService();
        var touched = await service.TouchRelevantLocalLessonsAsync(
            root,
            "desktop test",
            CancellationToken.None);
        var after = await File.ReadAllTextAsync(sharedPath);

        Assert.Empty(touched);
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task ProjectMemoryService_DisablesAndDeletesLocalLessons()
    {
        var root = CreateTempDirectory();
        var agentQDirectory = Path.Combine(root, ".agentq");
        Directory.CreateDirectory(agentQDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(agentQDirectory, "memory.local.json"),
            """
            {
              "version": 1,
              "lessons": [
                {
                  "id": "keep",
                  "title": "Keep lesson",
                  "content": "Keep this local lesson.",
                  "confidence": 0.8
                },
                {
                  "id": "remove",
                  "title": "Remove lesson",
                  "content": "Remove this local lesson.",
                  "confidence": 0.8
                }
              ]
            }
            """);

        var service = new ProjectMemoryService();

        Assert.True(await service.DisableLocalLessonAsync(root, "keep", CancellationToken.None));
        Assert.True(await service.DeleteLocalLessonAsync(root, "remove", CancellationToken.None));

        var lessons = await service.LoadLocalLessonsAsync(root, CancellationToken.None);

        var lesson = Assert.Single(lessons);
        Assert.Equal("keep", lesson.Id);
        Assert.False(lesson.Enabled);
    }

    [Fact]
    public void DesktopLearningSuggestionService_SuggestsStepLimitLesson()
    {
        var service = new DesktopLearningSuggestionService();
        var viewModel = new MainViewModel();

        var lessons = service.SuggestLessons(
            "continue the task",
            "Stopped after reaching the maximum tool steps (50).",
            viewModel);

        Assert.Contains(lessons, lesson => lesson.Title.Contains("Continue", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DesktopLearningSuggestionService_ClassifiesProviderFailureMemory()
    {
        var service = new DesktopLearningSuggestionService();
        var viewModel = new MainViewModel
        {
            Provider = "opencode-go",
            Model = "kimi-k2.6"
        };
        viewModel.AddRunStep(
            AgentRunState.Failed,
            "Run failed",
            "OpenAI-compatible request failed with status 400 (Bad Request).");

        var lessons = service.SuggestLessons("hello", "failed", viewModel);

        var lesson = Assert.Single(lessons, item => item.Tags.Contains("error-history"));
        Assert.Contains("opencode-go/kimi-k2.6", lesson.Content);
        Assert.Contains("provider", lesson.Tags);
    }

    [Fact]
    public void DesktopLearningSuggestionService_ClassifiesEmbeddingFailureMemory()
    {
        var service = new DesktopLearningSuggestionService();

        var lesson = service.CreateFailureLesson(
            "Embedding index failed",
            "OpenAI embedding request failed with status 404 (Not Found).",
            "openai",
            "text-embedding-3-small",
            "embedding failure");

        Assert.Contains("embedding", lesson.Tags);
        Assert.Contains("provider", lesson.Tags);
        Assert.Contains("openai/text-embedding-3-small", lesson.Content);
    }

    [Fact]
    public void FailureFingerprintService_NormalizesPathsAndLineNumbers()
    {
        var first = FailureFingerprintService.Create(
            "Compilation failed",
            "C:\\repo\\src\\Auth.cs(12,5): error CS1002: ; expected");
        var second = FailureFingerprintService.Create(
            "Compilation failed",
            "D:\\other\\src\\Auth.cs(44,7): error CS1002: ; expected");

        Assert.Equal(first, second);
        Assert.StartsWith("failure-", first);
    }

    [Fact]
    public void DesktopLearningSuggestionService_AddsFailureFingerprint()
    {
        var lesson = new DesktopLearningSuggestionService().CreateFailureLesson(
            "Tests failed",
            "Xunit.Sdk.EqualException: Assert.Equal() Failure",
            "openai",
            "gpt-5.4",
            "verification failure");

        Assert.StartsWith("failure-", lesson.FailureFingerprint);
        Assert.Contains("error-history", lesson.Tags);
    }

    [Fact]
    public async Task ProjectMemoryService_MergesRecurringFailureLessonsByFingerprint()
    {
        var root = CreateTempDirectory();
        var service = new ProjectMemoryService();
        var first = new ProjectMemoryLesson
        {
            Id = "first-failure",
            Title = "Failure pattern: Compilation failed",
            Content = "First failure in C:\\repo\\src\\Auth.cs(12,5): error CS1002: ; expected",
            Tags = ["failure", "error-history", "compile"],
            FailureFingerprint = FailureFingerprintService.Create(
                "Compilation failed",
                "C:\\repo\\src\\Auth.cs(12,5): error CS1002: ; expected"),
            Confidence = 0.6
        };
        var second = new ProjectMemoryLesson
        {
            Id = "second-failure",
            Title = "Failure pattern: Compilation failed again",
            Content = "Second failure in D:\\work\\src\\Auth.cs(44,7): error CS1002: ; expected",
            Tags = ["failure", "error-history", "verification"],
            FailureFingerprint = FailureFingerprintService.Create(
                "Compilation failed",
                "D:\\work\\src\\Auth.cs(44,7): error CS1002: ; expected"),
            Confidence = 0.9
        };

        await service.AddLocalLessonAsync(root, first, CancellationToken.None);
        await service.AddLocalLessonAsync(root, second, CancellationToken.None);

        var lessons = await service.LoadLocalLessonsAsync(root, CancellationToken.None);
        var lesson = Assert.Single(lessons);

        Assert.Equal("first-failure", lesson.Id);
        Assert.Equal(0.9, lesson.Confidence);
        Assert.Contains("compile", lesson.Tags);
        Assert.Contains("verification", lesson.Tags);
        Assert.Equal(first.FailureFingerprint, lesson.FailureFingerprint);
    }

    [Fact]
    public void ProjectMemoryGcService_RemovesExpiredLowConfidenceStaleAndDuplicates()
    {
        var now = DateTime.Now;
        var lessons = new List<ProjectMemoryLesson>
        {
            new() { Id = "keep", Title = "Keep", Content = "Useful current lesson", Confidence = 0.9, CreatedAt = now },
            new() { Id = "expired", Title = "Expired", Content = "Old lesson", Confidence = 0.9, ExpiresAt = now.AddDays(-1) },
            new() { Id = "low", Title = "Low", Content = "Weak lesson", Confidence = 0.1, CreatedAt = now },
            new() { Id = "stale", Title = "Stale", Content = "Unused lesson", Confidence = 0.9, CreatedAt = now.AddDays(-220) },
            new() { Id = "dup-a", Title = "Duplicate", Content = "Same content", Confidence = 0.9, CreatedAt = now },
            new() { Id = "dup-b", Title = "Duplicate", Content = "Same content", Confidence = 0.8, CreatedAt = now }
        };

        var report = new ProjectMemoryGcService().Apply(lessons);

        Assert.Equal(6, report.BeforeCount);
        Assert.Equal(2, report.AfterCount);
        Assert.Equal(4, report.RemovedCount);
        Assert.Contains(report.RemovedLessons, item => item.Id == "expired" && item.Reason == "expired");
        Assert.Contains(report.RemovedLessons, item => item.Id == "low" && item.Reason == "low confidence");
        Assert.Contains(report.RemovedLessons, item => item.Id == "stale" && item.Reason == "stale unused");
        Assert.Contains(report.RemovedLessons, item => item.Id == "dup-b" && item.Reason == "duplicate");
        Assert.Contains(lessons, lesson => lesson.Id == "keep");
        Assert.Contains(lessons, lesson => lesson.Id == "dup-a");
    }

    [Fact]
    public async Task ProjectMemoryService_CompactLocalLessonsAsync_RemovesGcCandidates()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, ".agentq"));
        await File.WriteAllTextAsync(
            Path.Combine(root, ".agentq", "memory.local.json"),
            $$"""
            {
              "lessons": [
                {
                  "id": "keep",
                  "title": "Keep",
                  "content": "Useful lesson",
                  "confidence": 0.9,
                  "createdAt": "{{DateTime.Now:o}}"
                },
                {
                  "id": "expired",
                  "title": "Expired",
                  "content": "Expired lesson",
                  "confidence": 0.9,
                  "expiresAt": "{{DateTime.Now.AddDays(-1):o}}"
                }
              ]
            }
            """);

        var service = new ProjectMemoryService();
        var report = await service.CompactLocalLessonsAsync(root, null, CancellationToken.None);
        var lessons = await service.LoadLocalLessonsAsync(root, CancellationToken.None);

        Assert.Equal(1, report.RemovedCount);
        Assert.Single(lessons);
        Assert.Equal("keep", lessons[0].Id);
    }
}
