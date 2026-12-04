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
    public void DesktopModelRoutingAdvisor_RecommendsSmallFastForReadonlyAnalysis()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("README check and analyze");
        var recommendation = DesktopModelRoutingAdvisor.Recommend(
            "README check and analyze",
            profile,
            new ProviderConfiguration
            {
                Provider = "openai",
                Model = "gpt-5.4-mini"
            },
            AgentWorkMode.Readonly);

        Assert.Equal(DesktopModelRoutingTier.SmallFast, recommendation.Tier);
        Assert.Contains("mini", recommendation.SuggestedModel, StringComparison.OrdinalIgnoreCase);
        Assert.True(recommendation.CurrentModelMatches);
    }

    [Fact]
    public void DesktopModelRoutingAdvisor_RecommendsLargeFrontierForComplexRefactor()
    {
        var profile = DesktopPromptAssemblyService.BuildTaskProfile("architecture refactor for the whole project");
        var recommendation = DesktopModelRoutingAdvisor.Recommend(
            "architecture refactor for the whole project",
            profile,
            new ProviderConfiguration
            {
                Provider = "anthropic",
                Model = "claude-haiku-4-5"
            },
            AgentWorkMode.Coding);

        Assert.Equal(DesktopModelRoutingTier.LargeFrontier, recommendation.Tier);
        Assert.Contains("opus", recommendation.SuggestedModel, StringComparison.OrdinalIgnoreCase);
        Assert.False(recommendation.CurrentModelMatches);
    }

    [Theory]
    [InlineData("\uCEF4\uD30C\uC77C \uC624\uB958 \uACE0\uCCD0\uC918", DesktopTaskKind.VerificationFailure)]
    [InlineData("\uC0C8 \uAE30\uB2A5 \uCD94\uAC00\uD574\uC918", DesktopTaskKind.Feature)]
    [InlineData("\uC774 \uBCC0\uACBD\uC0AC\uD56D \uCF54\uB4DC \uB9AC\uBDF0\uD574\uC918", DesktopTaskKind.CodeReview)]
    [InlineData("README \uBB38\uC11C \uACE0\uCCD0\uC918", DesktopTaskKind.Documentation)]
    [InlineData("\uAD6C\uC870\uB97C \uBD84\uC11D\uD574\uC918", DesktopTaskKind.Analysis)]
    [InlineData("\uC6F9\uC5D0\uC11C \uAC80\uC0C9\uD574\uC918", DesktopTaskKind.Analysis)]
    [InlineData("\uD504\uB85C\uC81D\uD2B8 \uAD6C\uC870 \uB9AC\uD329\uD130\uB9C1\uD574\uC918", DesktopTaskKind.Refactor)]
    [InlineData("Build a portfolio website", DesktopTaskKind.Feature)]
    [InlineData("Create a landing page", DesktopTaskKind.Feature)]
    [InlineData("\uD30C\uC774\uC36C\uC73C\uB85C \uAC04\uB2E8\uD55C \uB370\uC774\uD130 \uBD84\uC11D \uB3C4\uAD6C\uB97C \uB9CC\uB4E4\uC5B4 \uBCF4\uC790", DesktopTaskKind.Feature)]
    [InlineData("\uAC1C\uBC1C\uC790 \uAE30\uBCF8 \uB2E8\uC5B4\uC7A5 \uC6F9", DesktopTaskKind.Feature)]
    [InlineData("\uC5B8\uB9AC\uC5BC\uC5D4\uC9C4 PlayerController \uB85C\uC9C1\uC744 \uC791\uC131\uD574\uC918", DesktopTaskKind.Feature)]
    [InlineData("Unreal Engine\uC5D0\uC11C \uC0AC\uC6A9\uD560 PlayerController \uB85C\uC9C1\uC744 \uC791\uC131\uD574\uC918", DesktopTaskKind.Feature)]
    public void DesktopTaskClassifier_ClassifiesCommonTaskTypes(string text, DesktopTaskKind expected)
    {
        Assert.Equal(expected, DesktopTaskClassifier.Classify(text));
    }

    [Theory]
    [InlineData("LOD\uAC00 \uBB50\uC57C?", TurnIntentType.Conversation)]
    [InlineData("\uC0C8 \uD504\uB85C\uC81D\uD2B8 \uB9CC\uB4E4\uC5B4 \uBCF4\uACE0 \uC2F6\uC740\uB370 \uC5B4\uB5BB\uAC8C \uC88B\uC744\uAE4C?", TurnIntentType.Conversation)]
    [InlineData("\uC0C8 \uD504\uB85C\uC81D\uD2B8 \uB9CC\uB4E4\uC5B4\uC918", TurnIntentType.Ambiguous)]
    [InlineData("React \uC8FC\uC2DD \uBD84\uC11D \uC0AC\uC774\uD2B8 \uB9CC\uB4E4\uC5B4\uC918", TurnIntentType.Action)]
    [InlineData("\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918", TurnIntentType.Hybrid)]
    [InlineData("\uD14C\uC2A4\uD2B8 \uB3CC\uB9AC\uB294 \uBC29\uBC95 \uC54C\uB824\uC918", TurnIntentType.Conversation)]
    [InlineData("\uD14C\uC2A4\uD2B8 \uB3CC\uB824\uC918", TurnIntentType.Action)]
    [InlineData("그럼 웹사이트는 어떤걸 만들어 볼까", TurnIntentType.Conversation)]
    [InlineData("포트폴리오 사이트 만들까 하는데 괜찮을까?", TurnIntentType.Conversation)]
    [InlineData("주식 분석 사이트를 만들어보면 어떨까?", TurnIntentType.Conversation)]
    [InlineData("개발자 용어집 웹사이트를 만들고 싶은데 어떤 방향이 좋을까?", TurnIntentType.Conversation)]
    [InlineData("쇼핑몰 만들어볼까 하는데 기능은 뭐가 좋을까?", TurnIntentType.Conversation)]
    [InlineData("이런 앱을 만들 수 있을까?", TurnIntentType.Conversation)]
    [InlineData("개발자 용어집 웹사이트 생성해줘", TurnIntentType.Action)]
    [InlineData("이 폴더에 test2 라는 폴더를 만들어줘 ?", TurnIntentType.Action)]
    [InlineData("이 폴더에 있는 것들을 전부 삭제해줘", TurnIntentType.Action)]
    [InlineData("불필요한 파일들은 모두 삭제해줘", TurnIntentType.Ambiguous)]
    public void TurnIntentClassifier_ClassifiesConversationActionHybridAndAmbiguous(
        string userText,
        TurnIntentType expected)
    {
        var result = TurnIntentClassifier.Classify(userText);

        Assert.Equal(expected, result.Type);
    }

    [Fact]
    public void TurnIntentClassifier_DoesNotPromoteConversationToLowConfidenceAction()
    {
        var rule = TurnIntentClassifier.Classify("\uC0C8 \uD504\uB85C\uC81D\uD2B8 \uB9CC\uB4E4\uC5B4 \uBCF4\uACE0 \uC2F6\uC740\uB370 \uC5B4\uB5BB\uAC8C \uC88B\uC744\uAE4C?");
        Assert.True(TurnIntentClassifier.TryParseModelResponse(
            """
            {"type":"Action","confidence":0.81,"rationale":"contains make","actionKind":"create","requiresWrite":true,"requiresShell":false,"requiresNetwork":false,"isConcreteEnough":true}
            """,
            rule,
            out var model));

        var merged = TurnIntentClassifier.ApplySafetyRules(rule, model);

        Assert.Equal(TurnIntentType.Conversation, merged.Type);
    }

    [Theory]
    [InlineData("그럼 웹사이트는 어떤걸 만들어 볼까")]
    [InlineData("포트폴리오 사이트 만들까 하는데 괜찮을까?")]
    [InlineData("주식 분석 사이트를 만들어보면 어떨까?")]
    [InlineData("개발자 용어집 웹사이트를 만들고 싶은데 어떤 방향이 좋을까?")]
    [InlineData("쇼핑몰 만들어볼까 하는데 기능은 뭐가 좋을까?")]
    [InlineData("이런 앱을 만들 수 있을까?")]
    public void TurnIntentClassifier_DoesNotPromoteConversationToHighConfidenceWriteAction(string userText)
    {
        var rule = TurnIntentClassifier.Classify(userText);
        Assert.True(TurnIntentClassifier.TryParseModelResponse(
            """
            {"type":"Action","confidence":0.96,"rationale":"The user mentions making a website.","actionKind":"create","requiresWrite":true,"requiresShell":false,"requiresNetwork":false,"isConcreteEnough":true}
            """,
            rule,
            out var model));

        var merged = TurnIntentClassifier.ApplySafetyRules(rule, model);

        Assert.Equal(TurnIntentType.Conversation, rule.Type);
        Assert.Equal(TurnIntentType.Conversation, merged.Type);
    }

    [Fact]
    public void TurnIntentClassifier_KeepsConcreteFolderCreationWhenModelAsksForShellClarification()
    {
        var rule = TurnIntentClassifier.Classify("이 폴더에 test2 라는 폴더를 만들어줘 ?");
        Assert.True(TurnIntentClassifier.TryParseModelResponse(
            """
            {"type":"Action","confidence":0.95,"rationale":"The user might need a shell command.","actionKind":"shell","requiresWrite":false,"requiresShell":true,"requiresNetwork":false,"isConcreteEnough":false}
            """,
            rule,
            out var model));

        var merged = TurnIntentClassifier.ApplySafetyRules(rule, model);

        Assert.Equal(TurnIntentType.Action, rule.Type);
        Assert.True(rule.IsConcreteEnough);
        Assert.Equal(TurnIntentType.Action, merged.Type);
        Assert.True(merged.IsConcreteEnough);
        Assert.NotEqual("shell", merged.ActionKind);
    }

    [Theory]
    [InlineData("Ambiguous")]
    [InlineData("Conversation")]
    public void TurnIntentClassifier_KeepsConcreteFolderCreationWhenModelDowngradesIntent(string modelType)
    {
        var rule = TurnIntentClassifier.Classify("이 폴더에 test2 라는 폴더를 만들어줘 ?");
        Assert.True(TurnIntentClassifier.TryParseModelResponse(
            $$"""
            {"type":"{{modelType}}","confidence":0.96,"rationale":"The user may be asking a question.","actionKind":"create","requiresWrite":false,"requiresShell":false,"requiresNetwork":false,"isConcreteEnough":false,"clarifyingQuestion":"Which command or task should AgentQ run?"}
            """,
            rule,
            out var model));

        var merged = TurnIntentClassifier.ApplySafetyRules(rule, model);

        Assert.Equal(TurnIntentType.Action, rule.Type);
        Assert.True(rule.IsConcreteEnough);
        Assert.Equal(TurnIntentType.Action, merged.Type);
        Assert.Equal("create", merged.ActionKind);
        Assert.True(merged.RequiresWrite);
        Assert.True(merged.IsConcreteEnough);
    }

    [Fact]
    public void TurnIntentClassifier_KeepsConcreteDeleteWhenModelDowngradesButRequiresPermissionLater()
    {
        var rule = TurnIntentClassifier.Classify("이 폴더에 있는 것들을 전부 삭제해줘");
        Assert.True(TurnIntentClassifier.TryParseModelResponse(
            """
            {"type":"Ambiguous","confidence":0.96,"rationale":"Deletion needs a clearer target.","actionKind":"delete","requiresWrite":false,"requiresShell":false,"requiresNetwork":false,"isConcreteEnough":false,"clarifyingQuestion":"What exactly should AgentQ delete?"}
            """,
            rule,
            out var model));

        var merged = TurnIntentClassifier.ApplySafetyRules(rule, model);

        Assert.Equal(TurnIntentType.Action, rule.Type);
        Assert.Equal(TurnIntentType.Action, merged.Type);
        Assert.Equal("delete", merged.ActionKind);
        Assert.True(merged.RequiresWrite);
        Assert.True(merged.IsConcreteEnough);
    }

    [Fact]
    public void UserIntentTranslator_RecognizesRunLocalServerRequest()
    {
        var contract = UserIntentTranslator.Translate("\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC904\uC218 \uC788\uB098");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.RunLocalServer, contract.Intent);
        Assert.True(contract.Confidence >= 0.9);
        Assert.Contains("Start the local development server", contract.Goal, StringComparison.Ordinal);
        Assert.Contains(contract.InvalidCompletions, item => item.Contains("project structure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UserIntentTranslator_RecognizesStopLocalServerRequest()
    {
        var contract = UserIntentTranslator.Translate("\uB85C\uCEEC\uC11C\uBC84 \uAEBC\uC918");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.StopLocalServer, contract.Intent);
        Assert.Contains("Stop the local development server", contract.Goal, StringComparison.Ordinal);
    }

    [Fact]
    public void UserIntentTranslator_RecognizesDeletePathRequest()
    {
        var contract = UserIntentTranslator.Translate("test\uD30C\uC77C\uC744 \uC0AD\uC81C\uD574\uC918");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.DeletePath, contract.Intent);
        Assert.Contains("delete_path", string.Join(" ", contract.RequiredActions), StringComparison.Ordinal);
        Assert.Contains(contract.InvalidCompletions, item => item.Contains("AgentQ", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UserIntentTranslator_RecognizesCreateDirectoryRequest()
    {
        var contract = UserIntentTranslator.Translate("logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.CreateDirectory, contract.Intent);
        Assert.Contains("create_directory", string.Join(" ", contract.RequiredActions), StringComparison.Ordinal);
    }

    [Fact]
    public void UserIntentTranslator_RecognizesCreateFileRequest()
    {
        var contract = UserIntentTranslator.Translate("notes.md \uD30C\uC77C \uD558\uB098 \uC0DD\uC131\uD574\uC918");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.CreateFile, contract.Intent);
        Assert.Contains("write_file", string.Join(" ", contract.RequiredActions), StringComparison.Ordinal);
    }

    [Fact]
    public void UserIntentTranslator_RecognizesModifyCodeRequest()
    {
        var contract = UserIntentTranslator.Translate("App.jsx \uCF54\uB4DC \uC218\uC815\uD574\uC918");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.ModifyCode, contract.Intent);
        Assert.Contains("edit", string.Join(" ", contract.RequiredActions), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UserIntentTranslator_RecognizesRunVerificationRequest()
    {
        var contract = UserIntentTranslator.Translate("\uD14C\uC2A4\uD2B8 \uB3CC\uB824\uC918");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.RunVerification, contract.Intent);
        Assert.Contains("verification command", contract.Goal, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UserIntentTranslator_RecognizesSearchAndSummarizeRequest()
    {
        var contract = UserIntentTranslator.Translate("\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918");

        Assert.True(contract.IsActionable);
        Assert.Equal(TaskContractIntent.SearchAndSummarize, contract.Intent);
        Assert.Contains("evidence", string.Join(" ", contract.RequiredActions), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UserIntentTranslator_DoesNotCreateContractForConsultativeProjectQuestion()
    {
        var contract = UserIntentTranslator.Translate("\uD3EC\uD2B8\uD3F4\uB9AC\uC624 \uC0AC\uC774\uD2B8 \uB9CC\uB4E4\uAE4C \uD558\uB294\uB370 \uAD1C\uCC2E\uC744\uAE4C?");

        Assert.False(contract.IsActionable);
        Assert.Equal(TaskContractIntent.None, contract.Intent);
    }

    [Fact]
    public void TaskContractPromptBuilder_RequiresToolEvidenceForCreateDirectory()
    {
        var contract = UserIntentTranslator.Translate("logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918");

        var context = TaskContractPromptBuilder.BuildContext(contract);

        Assert.Contains("Required completion evidence", context, StringComparison.Ordinal);
        Assert.Contains("create_directory tool result", context, StringComparison.Ordinal);
        Assert.Contains("Do not produce a final success answer", context, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskContractCompletionChecker_RetriesStructureSummaryForRunLocalServer()
    {
        var contract = UserIntentTranslator.Translate("\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918");
        var assistantText = "프로젝트 구조를 확인했습니다. src/App.jsx는 메인 컴포넌트이고 vite.config.js를 사용합니다. 어떤 작업을 도와드릴까요?";

        Assert.True(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding));
        Assert.True(TaskContractCompletionChecker.ShouldReject(contract, assistantText, [], AgentWorkMode.Coding));
    }

    [Fact]
    public void TaskContractCompletionChecker_AllowsUrlForRunLocalServer()
    {
        var contract = UserIntentTranslator.Translate("please start the local dev server");
        var assistantText = "Local server is running: http://127.0.0.1:5173";

        Assert.False(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, ["npm run dev"], AgentWorkMode.Coding));
        Assert.False(TaskContractCompletionChecker.ShouldReject(contract, assistantText, ["npm run dev"], AgentWorkMode.Coding));
    }

    [Fact]
    public void TaskContractCompletionChecker_RejectsAgentDescriptionForDeletePath()
    {
        var contract = UserIntentTranslator.Translate("test\uD30C\uC77C\uC744 \uC0AD\uC81C\uD574\uC918");
        var assistantText = "## AgentQ Desktop\uC774 \uBB34\uC5C7\uC778\uAC00\uC694? AgentQ Desktop\uC740 Windows \uB370\uC2A4\uD06C\uD1B1\uC5D0\uC11C \uB3D9\uC791\uD558\uB294 \uCF54\uB529 AI \uC2DC\uC2A4\uD15C\uC785\uB2C8\uB2E4.";

        Assert.True(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding));
        Assert.True(TaskContractCompletionChecker.ShouldReject(contract, assistantText, [], AgentWorkMode.Coding));
    }

    [Fact]
    public void TaskContractCompletionChecker_RetriesProseForCreateDirectory()
    {
        var contract = UserIntentTranslator.Translate("logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918");
        var assistantText = "\uD3F4\uB354\uB97C \uB9CC\uB4E4 \uC218 \uC788\uC2B5\uB2C8\uB2E4.";

        Assert.True(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding));
        Assert.Contains("create_directory", TaskContractCompletionChecker.BuildRetryInstruction(contract), StringComparison.Ordinal);
    }

    [Fact]
    public void TaskContractCompletionChecker_RetriesFalseCreateDirectorySuccessWithoutToolEvidence()
    {
        var contract = UserIntentTranslator.Translate("logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918");
        var assistantText = "logs \uD3F4\uB354\uB97C \uC0DD\uC131\uD588\uC2B5\uB2C8\uB2E4.";

        Assert.True(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding, []));
        Assert.True(TaskContractCompletionChecker.ShouldReject(contract, assistantText, [], AgentWorkMode.Coding, []));
    }

    [Fact]
    public void TaskContractCompletionChecker_AllowsCreateDirectoryReportWithToolEvidence()
    {
        var contract = UserIntentTranslator.Translate("logs \uD3F4\uB354 \uB9CC\uB4E4\uC5B4\uC918");
        var assistantText = "logs \uD3F4\uB354\uB97C \uC0DD\uC131\uD588\uC2B5\uB2C8\uB2E4.";
        var replayEntries = new[]
        {
            new ToolReplayEntry
            {
                ToolName = "create_directory",
                ToolUseId = "tool-create-dir",
                ResultPreview = "{\"status\":\"success\",\"directoryPath\":\"logs\"}"
            }
        };

        Assert.False(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding, replayEntries));
        Assert.False(TaskContractCompletionChecker.ShouldReject(contract, assistantText, [], AgentWorkMode.Coding, replayEntries));
    }

    [Fact]
    public void TaskContractCompletionChecker_RetriesProseForRunVerification()
    {
        var contract = UserIntentTranslator.Translate("\uD14C\uC2A4\uD2B8 \uB3CC\uB824\uC918");
        var assistantText = "\uD14C\uC2A4\uD2B8\uB294 dotnet test\uB97C \uC2E4\uD589\uD558\uBA74 \uB429\uB2C8\uB2E4.";

        Assert.True(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding));
        Assert.Contains("run_verification", TaskContractCompletionChecker.BuildRetryInstruction(contract), StringComparison.Ordinal);
    }

    [Fact]
    public void TaskContractCompletionChecker_RetriesGuessForSearchAndSummarize()
    {
        var contract = UserIntentTranslator.Translate("\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918");
        var assistantText = "\uC77C\uBC18\uC801\uC73C\uB85C \uD6C4\uAE30\uB294 \uC88B\uC744 \uAC83\uC785\uB2C8\uB2E4.";

        Assert.True(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding));
        Assert.Contains("search_and_summarize", TaskContractCompletionChecker.BuildRetryInstruction(contract), StringComparison.Ordinal);
    }

    [Fact]
    public void TaskContractCompletionChecker_RetriesSearchSummaryWithoutSearchEvidence()
    {
        var contract = UserIntentTranslator.Translate("\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918");
        var assistantText = "\uCD9C\uCC98\uB97C \uC885\uD569\uD558\uBA74 \uD6C4\uAE30\uB294 \uB300\uCCB4\uB85C \uAE0D\uC815\uC801\uC785\uB2C8\uB2E4.";

        Assert.True(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding, []));
        Assert.True(TaskContractCompletionChecker.ShouldReject(contract, assistantText, [], AgentWorkMode.Coding, []));
    }

    [Fact]
    public void TaskContractCompletionChecker_AllowsSearchSummaryWithWebSearchEvidence()
    {
        var contract = UserIntentTranslator.Translate("\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918");
        var assistantText = "web_search \uACB0\uACFC\uB97C \uBCF4\uBA74 \uD6C4\uAE30\uB294 \uC5C7\uAC08\uB9BD\uB2C8\uB2E4. \uCD9C\uCC98: https://example.com/review";
        var replayEntries = new[]
        {
            new ToolReplayEntry
            {
                ToolName = "web_search",
                ToolUseId = "tool-web-search",
                ResultPreview = "{\"resultCount\":1}"
            }
        };

        Assert.False(TaskContractCompletionChecker.ShouldRetry(contract, assistantText, [], AgentWorkMode.Coding, replayEntries));
        Assert.False(TaskContractCompletionChecker.ShouldReject(contract, assistantText, [], AgentWorkMode.Coding, replayEntries));
    }

    [Fact]
    public void TaskContractPromptBuilder_IncludesWebSearchEvidenceForSearchAndSummarize()
    {
        var contract = UserIntentTranslator.Translate("\uD2B8\uB9AC\uB178\uB4DC \uD6C4\uAE30 \uCC3E\uC544\uC11C \uC815\uB9AC\uD574\uC918");

        var context = TaskContractPromptBuilder.BuildContext(contract);

        Assert.Contains("web_search/search/read/fetch evidence", context, StringComparison.Ordinal);
        Assert.Contains("clear limitation report", context, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecutionLessonMemoryService_StoresOnlyBehaviorRuleForContractFailure()
    {
        var root = CreateTempDirectory();
        var service = new ExecutionLessonMemoryService();
        var contract = UserIntentTranslator.Translate("\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918");

        await service.RecordContractFailureAsync(
            root,
            contract,
            "\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918",
            "프로젝트 구조를 확인했습니다. src/App.jsx는 메인 컴포넌트입니다.",
            CancellationToken.None);

        var lessonPath = Path.Combine(root, ".agentq", "lessons", "execution-lessons.json");
        var eventsPath = Path.Combine(root, ".agentq", "lessons", "execution-lesson-events.jsonl");
        Assert.True(File.Exists(lessonPath));
        Assert.True(File.Exists(eventsPath));

        var document = await service.LoadAsync(root, CancellationToken.None);
        var lesson = Assert.Single(document.Lessons);
        Assert.Equal("run-local-server-no-structure-summary", lesson.Id);
        Assert.Equal("run_local_server", lesson.Intent);
        Assert.Contains("Do not stop after describing project structure", lesson.Rule, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, lesson.FailureCount);
        Assert.DoesNotContain("\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918", File.ReadAllText(lessonPath), StringComparison.Ordinal);
        Assert.DoesNotContain("src/App.jsx는 메인", File.ReadAllText(lessonPath), StringComparison.Ordinal);
        Assert.Single(File.ReadAllLines(eventsPath));
    }

    [Fact]
    public async Task ExecutionLessonMemoryService_SelectsRelevantLessonsAndBuildsContext()
    {
        var root = CreateTempDirectory();
        var service = new ExecutionLessonMemoryService();
        var contract = UserIntentTranslator.Translate("\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918");
        await service.RecordContractFailureAsync(
            root,
            contract,
            "\uB85C\uCEEC\uC11C\uBC84 \uB744\uC6CC\uC918",
            "프로젝트 구조를 확인했습니다.",
            CancellationToken.None);

        var relevant = await service.TouchRelevantAsync(root, "npm run dev 해줘", UserIntentTranslator.Translate("npm run dev 해줘"), CancellationToken.None);
        var context = service.BuildContext(relevant);

        Assert.Single(relevant);
        Assert.Contains("Relevant execution lessons", context, StringComparison.Ordinal);
        Assert.Contains("run_local_server", context, StringComparison.Ordinal);
        Assert.Contains("verify a localhost URL", context, StringComparison.OrdinalIgnoreCase);
        var document = await service.LoadAsync(root, CancellationToken.None);
        Assert.Equal(1, Assert.Single(document.Lessons).AppliedCount);
    }
}
