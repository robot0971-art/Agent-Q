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
    public async Task WebSearchTool_ParsesHtmlResults()
    {
        var html =
            """
            <html>
              <a rel="nofollow" class="result__a" href="https://example.com/review">Example Review</a>
              <a class="result__snippet">A useful review snippet.</a>
            </html>
            """;
        using var httpClient = new HttpClient(new StaticHttpMessageHandler(html))
        {
            BaseAddress = new Uri("https://duckduckgo.com/")
        };
        var tool = new WebSearchTool(httpClient);

        var result = await tool.ExecuteAsync(new Dictionary<string, object?>
        {
            ["query"] = "example review",
            ["max_results"] = 3
        });

        Assert.False(result.IsError, result.Content);
        using var document = JsonDocument.Parse(result.Content);
        Assert.Equal("example review", document.RootElement.GetProperty("query").GetString());
        var first = document.RootElement.GetProperty("results")[0];
        Assert.Equal("Example Review", first.GetProperty("Title").GetString());
        Assert.Equal("https://example.com/review", first.GetProperty("Url").GetString());
        Assert.Equal("A useful review snippet.", first.GetProperty("Snippet").GetString());
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("Please read https://example.com/page.", true)]
    [InlineData("no link here", false)]
    public void LinkContentFetcher_DetectsHttpUrls(string text, bool expected)
    {
        Assert.Equal(expected, LinkContentFetcher.ContainsUrl(text));
    }

    [Fact]
    public void DesktopEvidenceFormatter_ExplainsReadFilePathRole()
    {
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "read_file",
            new Dictionary<string, object?> { ["path"] = "src/components/LoginView.xaml" },
            "C:\\repo");

        Assert.Contains("Read file: src/components/LoginView.xaml", evidence);
        Assert.Contains("UI layer", evidence);
    }

    [Fact]
    public void DesktopEvidenceFormatter_ExplainsKeyProjectFile()
    {
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "read_file",
            new Dictionary<string, object?> { ["path"] = "README.md" },
            "C:\\repo");

        Assert.Contains("key project file", evidence);
    }

    [Fact]
    public async Task DesktopEvidenceFormatter_ExplainsCSharpSymbolsInReadFile()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "Services"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "Services", "AuthService.cs"),
            """
            public sealed class AuthService
            {
                public bool Login(string email) => true;
            }
            """);

        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "read_file",
            new Dictionary<string, object?> { ["path"] = Path.Combine("Services", "AuthService.cs") },
            root);

        Assert.Contains("Contains symbols", evidence);
        Assert.Contains("class AuthService", evidence);
        Assert.Contains("method AuthService.Login", evidence);
    }

    [Fact]
    public async Task DesktopEvidenceFormatter_ExplainsPythonSymbolsInReadFile()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "worker.py"),
            """
            class JobRunner:
                def run(self):
                    return True
            """);

        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "read_file",
            new Dictionary<string, object?> { ["path"] = "worker.py" },
            root);

        Assert.Contains("Contains symbols", evidence);
        Assert.Contains("class JobRunner", evidence);
        Assert.Contains("function JobRunner.run", evidence);
    }

    [Fact]
    public async Task DesktopEvidenceFormatter_ExplainsDependencyGraphNeighbors()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "auth.ts"), "export const login = () => true;");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "LoginPage.tsx"), "import { login } from './auth';");

        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "read_file",
            new Dictionary<string, object?> { ["path"] = "src/auth.ts" },
            root);

        Assert.Contains("Graph:", evidence);
        Assert.Contains("imported by src/LoginPage.tsx", evidence);
    }

    [Fact]
    public async Task DesktopEvidenceFormatter_ExplainsLocalMemoryMentions()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, ".agentq"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "auth.ts"), "export const login = () => true;");
        await File.WriteAllTextAsync(
            Path.Combine(root, ".agentq", "memory.local.json"),
            """
            {
              "version": 1,
              "lessons": [
                {
                  "id": "auth-location",
                  "title": "Auth logic lives in auth.ts",
                  "content": "Use src/auth.ts for login behavior.",
                  "enabled": true
                }
              ]
            }
            """);

        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "read_file",
            new Dictionary<string, object?> { ["path"] = "src/auth.ts" },
            root);

        Assert.Contains("Memory:", evidence);
        Assert.Contains("Auth logic lives in auth.ts", evidence);
    }

    [Fact]
    public void DesktopEvidenceFormatter_ExplainsBroadSearch()
    {
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "grep_search",
            new Dictionary<string, object?> { ["pattern"] = "ProjectMap" },
            "C:\\repo");

        Assert.Contains("broad workspace search", evidence);
    }

    [Fact]
    public void DesktopEvidenceFormatter_ExplainsSemanticSearch()
    {
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "semantic_search",
            new Dictionary<string, object?> { ["query"] = "login flow" },
            "C:\\repo");

        Assert.Contains("Semantic search query: login flow", evidence);
        Assert.Contains("meaning-based lookup", evidence);
    }

    [Fact]
    public void DesktopEvidenceFormatter_ExplainsSymbolSearch()
    {
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "symbol_search",
            new Dictionary<string, object?> { ["query"] = "LoginAsync" },
            "C:\\repo");

        Assert.Contains("Symbol search query: LoginAsync", evidence);
        Assert.Contains("symbol index lookup", evidence);
    }

    [Fact]
    public void DesktopEvidenceFormatter_ExplainsHybridSearch()
    {
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "hybrid_search",
            new Dictionary<string, object?> { ["query"] = "login flow" },
            "C:\\repo");

        Assert.Contains("Hybrid search query: login flow", evidence);
        Assert.Contains("combined symbol", evidence);
        Assert.Contains("dependency graph", evidence);
        Assert.Contains("Git recency", evidence);
        Assert.Contains("project memory", evidence);
    }

    [Fact]
    public async Task LinkContentFetcher_ReportsAutoReadSuccessAsEvidence()
    {
        using var factory = new StubHttpClientFactory(
            "<html><body><h1>Hello link</h1><script>ignore()</script><p>Readable page text.</p></body></html>",
            contentType: "text/html");
        var context = await new LinkContentFetcher(factory).BuildContextAsync("please read https://example.test/page", CancellationToken.None);

        Assert.Contains("Link auto-read is enabled", context);
        Assert.Contains("URL: https://example.test/page", context);
        Assert.Contains("Fetch succeeded", context);
        Assert.Contains("Hello link", context);
        Assert.DoesNotContain("ignore()", context);
    }

    [Fact]
    public async Task LinkContentFetcher_ReturnsStructuredSuccessResult()
    {
        using var factory = new StubHttpClientFactory(
            "<html><body><h1>Hello link</h1><p>Readable page text.</p></body></html>",
            contentType: "text/html");
        var results = await new LinkContentFetcher(factory).FetchAsync("please read https://example.test/page", CancellationToken.None);

        var result = Assert.Single(results);
        Assert.True(result.Succeeded);
        Assert.Equal(LinkFetchStatus.Succeeded, result.Status);
        Assert.Equal("https://example.test/page", result.Url);
        Assert.Equal(200, result.HttpStatusCode);
        Assert.Equal("text/html", result.ContentType);
        Assert.Contains("Hello link", result.Excerpt);
    }

    [Fact]
    public async Task LinkContentFetcher_ReportsHttpFailureReason()
    {
        using var factory = new StubHttpClientFactory("forbidden", HttpStatusCode.Forbidden);
        var context = await new LinkContentFetcher(factory).BuildContextAsync("please read https://example.test/private", CancellationToken.None);

        Assert.Contains("Link auto-read is enabled", context);
        Assert.Contains("URL: https://example.test/private", context);
        Assert.Contains("Fetch failed: HTTP 403", context);
        Assert.Contains("failure reason", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LinkContentFetcher_ReturnsStructuredHttpFailureResult()
    {
        using var factory = new StubHttpClientFactory("forbidden", HttpStatusCode.Forbidden);
        var results = await new LinkContentFetcher(factory).FetchAsync("please read https://example.test/private", CancellationToken.None);

        var result = Assert.Single(results);
        Assert.False(result.Succeeded);
        Assert.Equal(LinkFetchStatus.HttpError, result.Status);
        Assert.Equal(403, result.HttpStatusCode);
        Assert.Contains("403", result.FailureReason);
    }

    [Fact]
    public async Task LinkContentFetcher_ReturnsUnsupportedContentTypeResult()
    {
        using var factory = new StubHttpClientFactory("binary", contentType: "application/octet-stream");
        var results = await new LinkContentFetcher(factory).FetchAsync("please read https://example.test/file", CancellationToken.None);

        var result = Assert.Single(results);
        Assert.Equal(LinkFetchStatus.UnsupportedContentType, result.Status);
        Assert.Equal("application/octet-stream", result.ContentType);
        Assert.Contains("unsupported content type", result.FailureReason);
    }

    [Fact]
    public void DesktopConfidenceAssessor_RatesVerifiedToolBackedRunHigh()
    {
        var assessment = DesktopConfidenceAssessor.Assess(
            "Done",
            toolCallCount: 3,
            fileChanges:
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\csharp\\AgentQ.Desktop\\Services\\Test.cs",
                    RelativePath = "csharp/AgentQ.Desktop/Services/Test.cs",
                    DiffLines = [new DiffLine { Kind = DiffLineKind.Added, Text = "changed" }]
                }
            ],
            executedCommands: ["dotnet test .\\csharp\\AgentQ.sln -c Release"],
            verificationPlans:
            [
                new AgentVerificationPlan
                {
                    Title = "Verification already ran",
                    AlreadySatisfied = true
                }
            ],
            touchedMemoryCount: 1);

        Assert.Equal("High", assessment.Level);
        Assert.Contains(assessment.Signals, signal => signal.Contains("verification", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(assessment.Warnings);
    }

    [Fact]
    public void DesktopConfidenceAssessor_WarnsWhenChangesAreUnverified()
    {
        var assessment = DesktopConfidenceAssessor.Assess(
            "Changed the file",
            toolCallCount: 1,
            fileChanges:
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\csharp\\AgentQ.Desktop\\Services\\Test.cs",
                    RelativePath = "csharp/AgentQ.Desktop/Services/Test.cs",
                    DiffLines = [new DiffLine { Kind = DiffLineKind.Added, Text = "changed" }]
                }
            ],
            executedCommands: [],
            verificationPlans:
            [
                new AgentVerificationPlan
                {
                    Title = "Suggested verification",
                    Command = "dotnet build csharp\\AgentQ.Desktop\\AgentQ.Desktop.csproj"
                }
            ],
            touchedMemoryCount: 0);

        Assert.Equal("Low", assessment.Level);
        Assert.Contains(assessment.Warnings, warning => warning.Contains("without a completed build/test", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DesktopConfidenceAssessor_RewardsGraphMemoryAndGitSearchEvidence()
    {
        var assessment = DesktopConfidenceAssessor.Assess(
            "Done",
            toolCallCount: 2,
            fileChanges: [],
            executedCommands: [],
            verificationPlans: [],
            touchedMemoryCount: 1,
            toolEvidence:
            [
                new ToolReplayEntry
                {
                    ToolName = "hybrid_search",
                    ResultPreview = """
                    {"results":[{"Sources":["symbol","graph","memory","git"],"Reasons":["graph: imports candidate src/auth.ts"]}]}
                    """
                },
                new ToolReplayEntry
                {
                    ToolName = "read_file",
                    ResultPreview = "src/auth.ts"
                }
            ]);

        Assert.Contains(assessment.Signals, signal => signal.Contains("search/navigation", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(assessment.Signals, signal => signal.Contains("file read", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(assessment.Signals, signal => signal.Contains("dependency graph", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(assessment.Signals, signal => signal.Contains("project memory evidence", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(assessment.Signals, signal => signal.Contains("Git recency", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DesktopConfidenceAssessor_WarnsWhenChangedFilesLackContextEvidence()
    {
        var assessment = DesktopConfidenceAssessor.Assess(
            "Changed the file",
            toolCallCount: 1,
            fileChanges:
            [
                new FileChangeRecord
                {
                    Path = "C:\\repo\\src\\auth.ts",
                    RelativePath = "src/auth.ts",
                    DiffLines = [new DiffLine { Kind = DiffLineKind.Added, Text = "changed" }]
                }
            ],
            executedCommands: [],
            verificationPlans: [],
            touchedMemoryCount: 0,
            toolEvidence:
            [
                new ToolReplayEntry
                {
                    ToolName = "edit_file",
                    ResultPreview = "changed src/auth.ts"
                }
            ]);

        Assert.Contains(assessment.Warnings, warning => warning.Contains("without reading file context", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(assessment.Warnings, warning => warning.Contains("without search or symbol navigation", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task VisualEvidenceService_DescribesImageAndVideoAttachments()
    {
        var root = CreateTempDirectory();
        var imagePath = Path.Combine(root, "screen.png");
        var videoPath = Path.Combine(root, "clip.mp4");
        await File.WriteAllBytesAsync(
            imagePath,
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAADZrBkAAAAAD0lEQVR4nGNgYGD4z8DAwAAJAgMAv7lG8QAAAABJRU5ErkJggg=="));
        await File.WriteAllBytesAsync(videoPath, [0, 0, 0, 24, 102, 116, 121, 112]);

        var entries = VisualEvidenceService.InspectAttachments(
            [
                new DesktopAttachment
                {
                    Path = imagePath,
                    FileName = "screen.png",
                    MediaType = "image/png"
                },
                new DesktopAttachment
                {
                    Path = videoPath,
                    FileName = "clip.mp4",
                    MediaType = "video/mp4"
                }
            ]);

        Assert.Contains(entries, entry => entry.FileName == "screen.png" &&
                                          entry.Kind == "image" &&
                                          entry.Width == 2 &&
                                          entry.Height == 3);
        Assert.Contains(entries, entry => entry.FileName == "clip.mp4" &&
                                          entry.Kind == "video" &&
                                          entry.Width == 0 &&
                                          entry.Height == 0);

        var notes = VisualEvidenceService.BuildPromptNotes(
            [
                new DesktopAttachment
                {
                    Path = imagePath,
                    FileName = "screen.png",
                    MediaType = "image/png"
                }
            ]);

        Assert.Contains(notes, note => note.Contains("Visual evidence attached", StringComparison.OrdinalIgnoreCase) &&
                                       note.Contains("2x3", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DesktopEvidenceFormatter_ExplainsMcpToolCalls()
    {
        var evidence = DesktopEvidenceFormatter.DescribeToolEvidence(
            "mcp_unity_scene_read_object",
            new Dictionary<string, object?> { ["path"] = "Assets/Scene.unity" },
            "C:\\repo");

        Assert.Contains("MCP tool called", evidence);
        Assert.Contains("permission", evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopSearchRetryService_BuildsCaseInsensitiveGrepRetryWhenEmpty()
    {
        var retries = DesktopSearchRetryService.BuildRetryInputs(
            "grep_search",
            new Dictionary<string, object?> { ["pattern"] = "ProjectMap" },
            """{"numMatches":0}""");

        Assert.Contains(retries, retry => retry.TryGetValue("pattern", out var pattern) &&
                                          string.Equals(pattern as string, "(?i)ProjectMap", StringComparison.Ordinal));
    }

    [Fact]
    public void DesktopSearchRetryService_BuildsRecursiveGlobRetryWhenEmpty()
    {
        var retries = DesktopSearchRetryService.BuildRetryInputs(
            "glob_search",
            new Dictionary<string, object?> { ["pattern"] = "*.cs" },
            """{"numFiles":0}""");

        Assert.Contains(retries, retry => retry.TryGetValue("pattern", out var pattern) &&
                                          string.Equals(pattern as string, "**/*.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmbeddingIndexStore_SavesManifestUnderAgentQEmbeddings()
    {
        var root = CreateTempDirectory();
        var store = new EmbeddingIndexStore();
        var manifest = new EmbeddingIndexManifest
        {
            Provider = "openai",
            Model = "text-embedding-3-small",
            ChunkCount = 7,
            FileCount = 3
        };

        await store.SaveManifestAsync(root, manifest, CancellationToken.None);

        var paths = store.GetPaths(root);
        Assert.EndsWith(Path.Combine(".agentq", "embeddings", "index.json"), paths.IndexPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(paths.IndexPath));

        var loaded = await store.LoadManifestAsync(root, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal("openai", loaded.Provider);
        Assert.Equal("text-embedding-3-small", loaded.Model);
        Assert.Equal(7, loaded.ChunkCount);
        Assert.Equal(3, loaded.FileCount);
    }

    [Fact]
    public async Task EmbeddingIndexBuilder_BuildsTextChunksAndSkipsIgnoredDirectories()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "src", "AuthService.cs"),
            string.Join(Environment.NewLine, Enumerable.Range(1, 80).Select(i => $"public void Login{i}() {{ }}")));
        await File.WriteAllTextAsync(Path.Combine(root, "bin", "Generated.cs"), "should be ignored");

        var store = new EmbeddingIndexStore();
        var builder = new EmbeddingIndexBuilder(store);
        var result = await builder.BuildTextChunkIndexAsync(root, ct: CancellationToken.None);
        var loadedChunks = await store.LoadChunksAsync(root, CancellationToken.None);

        Assert.True(File.Exists(result.Paths.ChunksPath));
        Assert.True(result.Manifest.ChunkCount > 0);
        Assert.Equal(result.Manifest.ChunkCount, loadedChunks.Count);
        Assert.Contains(loadedChunks, chunk => chunk.RelativePath == "src/AuthService.cs");
        Assert.DoesNotContain(loadedChunks, chunk => chunk.RelativePath.Contains("bin", StringComparison.OrdinalIgnoreCase));
        Assert.All(loadedChunks, chunk => Assert.NotEmpty(chunk.FileHash));
    }

    [Fact]
    public async Task OpenAiEmbeddingClient_SendsEmbeddingRequestAndReturnsVectors()
    {
        using var factory = new StubHttpClientFactory(
            """
            {
              "data": [
                { "index": 1, "embedding": [0.3, 0.4] },
                { "index": 0, "embedding": [0.1, 0.2] }
              ]
            }
            """);
        using var client = factory.CreateClient("openai");
        client.BaseAddress = new Uri("https://api.openai.test/v1/");
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "test-key");
        var embeddingClient = new OpenAiEmbeddingClient(client);

        var vectors = await embeddingClient.CreateEmbeddingsAsync(
            ["first chunk", "second chunk"],
            "text-embedding-3-small",
            CancellationToken.None);

        Assert.Equal("/v1/embeddings", factory.LastRequest?.RequestUri?.AbsolutePath);
        Assert.Equal("Bearer", factory.LastRequest?.Headers.Authorization?.Scheme);
        Assert.Equal("test-key", factory.LastRequest?.Headers.Authorization?.Parameter);
        Assert.Equal(2, vectors.Count);
        Assert.Equal([0.1f, 0.2f], vectors[0]);
        Assert.Equal([0.3f, 0.4f], vectors[1]);

        var body = factory.LastRequestBody;
        using var document = JsonDocument.Parse(body);
        Assert.Equal("text-embedding-3-small", document.RootElement.GetProperty("model").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("input").GetArrayLength());
    }

    [Fact]
    public void DesktopEmbeddingClientFactory_SupportsOpenAiAndCustomEmbeddings()
    {
        Assert.True(DesktopEmbeddingClientFactory.SupportsProvider("openai"));
        Assert.True(DesktopEmbeddingClientFactory.SupportsProvider("custom"));
        Assert.False(DesktopEmbeddingClientFactory.SupportsProvider("opencode-go"));
        Assert.Equal("text-embedding-3-small", DesktopEmbeddingClientFactory.ResolveEmbeddingModel("openai"));
        Assert.Equal(string.Empty, DesktopEmbeddingClientFactory.ResolveEmbeddingModel("opencode-go"));
    }

    [Fact]
    public void DesktopEmbeddingClientFactory_UsesEmbeddingConfiguration()
    {
        var factory = new DesktopEmbeddingClientFactory();
        var client = factory.Create(new ProviderConfiguration
        {
            Provider = "opencode-go",
            ApiKey = "chat-key",
            EmbeddingProvider = "openai",
            EmbeddingBaseUrl = "https://api.openai.test/v1",
            EmbeddingApiKey = "embedding-key"
        });

        Assert.IsType<OpenAiEmbeddingClient>(client);
    }

    [Fact]
    public async Task EmbeddingIndexBuilder_FillsVectorsWithEmbeddingClient()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "AuthService.cs"), "public void Login() { }");

        var store = new EmbeddingIndexStore();
        var builder = new EmbeddingIndexBuilder(store);
        var result = await builder.BuildVectorIndexAsync(
            root,
            new FakeEmbeddingClient(),
            provider: "opencode-go",
            model: "text-embedding-3-small",
            maximumEmbeddedChunks: 10,
            ct: CancellationToken.None);

        var loadedChunks = await store.LoadChunksAsync(root, CancellationToken.None);
        Assert.Equal("opencode-go", result.Manifest.Provider);
        Assert.Contains(loadedChunks, chunk => chunk.Vector.Length == 2);
    }

    [Fact]
    public async Task DesktopSemanticSearchTool_ReturnsHighestSimilarityChunk()
    {
        var root = CreateTempDirectory();
        var store = new EmbeddingIndexStore();
        await store.SaveChunksAsync(
            root,
            [
                new EmbeddingIndexChunk
                {
                    Id = "auth",
                    RelativePath = "src/AuthService.cs",
                    Content = "public void Login() { }",
                    StartLine = 1,
                    EndLine = 1,
                    Vector = [0, 1]
                },
                new EmbeddingIndexChunk
                {
                    Id = "billing",
                    RelativePath = "src/BillingService.cs",
                    Content = "public void Charge() { }",
                    StartLine = 1,
                    EndLine = 1,
                    Vector = [1, 0]
                }
            ],
            CancellationToken.None);
        var tool = new DesktopSemanticSearchTool(store, new FakeEmbeddingClient(), root, "text-embedding-3-small");

        var result = await tool.ExecuteAsync(
            new Dictionary<string, object?> { ["query"] = "login issue", ["limit"] = 1 },
            CancellationToken.None);

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.Content);
        Assert.Equal(1, document.RootElement.GetProperty("numResults").GetInt32());
        var first = document.RootElement.GetProperty("results")[0];
        Assert.Equal("src/AuthService.cs", first.GetProperty("RelativePath").GetString());
        Assert.True(first.GetProperty("Score").GetDouble() > 0.99);
    }

    [Fact]
    public async Task DesktopSymbolSearchTool_ReturnsMatchingSymbols()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "backend"));
        Directory.CreateDirectory(Path.Combine(root, "frontend"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "auth.py"),
            """
            class AuthService:
                def login_user(self):
                    return True
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "auth.ts"),
            """
            export function loginUser() {
                return true;
            }
            """);
        var tool = new DesktopSymbolSearchTool(root);

        var result = await tool.ExecuteAsync(
            new Dictionary<string, object?> { ["query"] = "login", ["limit"] = 5 },
            CancellationToken.None);

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.Content);
        Assert.True(document.RootElement.GetProperty("indexedSymbols").GetInt32() >= 3);
        Assert.True(document.RootElement.GetProperty("numResults").GetInt32() >= 2);
        var results = document.RootElement.GetProperty("results").EnumerateArray().ToList();
        Assert.Contains(results, item => item.GetProperty("Name").GetString() == "login_user");
        Assert.Contains(results, item => item.GetProperty("Name").GetString() == "loginUser");
    }

    [Fact]
    public async Task DesktopHybridSearchTool_RanksSymbolKeywordAndSemanticCandidates()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "src", "AuthService.cs"),
            """
            public sealed class AuthService
            {
                public bool LoginUser(string email) => true;
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "src", "BillingService.cs"),
            """
            public sealed class BillingService
            {
                public bool Charge() => true;
            }
            """);

        var store = new EmbeddingIndexStore();
        await store.SaveChunksAsync(
            root,
            [
                new EmbeddingIndexChunk
                {
                    Id = "auth",
                    RelativePath = "src/AuthService.cs",
                    Content = "login authentication flow",
                    StartLine = 1,
                    EndLine = 4,
                    Vector = [0, 1]
                },
                new EmbeddingIndexChunk
                {
                    Id = "billing",
                    RelativePath = "src/BillingService.cs",
                    Content = "billing charge payment",
                    StartLine = 1,
                    EndLine = 4,
                    Vector = [1, 0]
                }
            ],
            CancellationToken.None);
        var tool = new DesktopHybridSearchTool(root, store, new FakeEmbeddingClient(), "text-embedding-3-small");

        var result = await tool.ExecuteAsync(
            new Dictionary<string, object?> { ["query"] = "LoginUser", ["limit"] = 3 },
            CancellationToken.None);

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.Content);
        Assert.True(document.RootElement.GetProperty("numResults").GetInt32() >= 1);
        var first = document.RootElement.GetProperty("results")[0];
        Assert.Equal("src/AuthService.cs", first.GetProperty("RelativePath").GetString());
        var sources = first.GetProperty("Sources").EnumerateArray().Select(item => item.GetString()).ToList();
        Assert.Contains("symbol", sources);
        Assert.Contains("keyword", sources);
    }

    [Fact]
    public async Task DesktopHybridSearchTool_AddsGraphNeighborsToRankedCandidates()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "src", "LoginPage.tsx"),
            """
            import * as auth from "./auth";

            export function LoginPage() {
                return auth;
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "src", "auth.ts"),
            """
            export function loginUser(email: string) {
                return email.length > 0;
            }
            """);

        var tool = new DesktopHybridSearchTool(root, new EmbeddingIndexStore(), null, string.Empty);

        var result = await tool.ExecuteAsync(
            new Dictionary<string, object?> { ["query"] = "loginUser", ["limit"] = 5, ["includeSemantic"] = false },
            CancellationToken.None);

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.Content);
        var results = document.RootElement.GetProperty("results").EnumerateArray().ToList();
        var loginPage = Assert.Single(results, item => item.GetProperty("RelativePath").GetString() == "src/LoginPage.tsx");
        var sources = loginPage.GetProperty("Sources").EnumerateArray().Select(item => item.GetString()).ToList();
        var reasons = loginPage.GetProperty("Reasons").EnumerateArray().Select(item => item.GetString()).ToList();

        Assert.Contains("graph", sources);
        Assert.Contains(reasons, reason => reason?.Contains("imports candidate src/auth.ts", StringComparison.OrdinalIgnoreCase) == true);
    }

    [Fact]
    public async Task DesktopHybridSearchTool_AddsMemorySignalsToExistingCandidates()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, ".agentq"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "src", "auth.ts"),
            """
            export function loginUser(email: string) {
                return email.length > 0;
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, ".agentq", "memory.local.json"),
            """
            {
              "version": 1,
              "lessons": [
                {
                  "id": "auth-login",
                  "title": "loginUser auth location",
                  "content": "loginUser changes usually belong in src/auth.ts.",
                  "tags": ["auth", "loginUser"],
                  "enabled": true
                }
              ]
            }
            """);

        var tool = new DesktopHybridSearchTool(root, new EmbeddingIndexStore(), null, string.Empty);

        var result = await tool.ExecuteAsync(
            new Dictionary<string, object?> { ["query"] = "loginUser", ["limit"] = 3, ["includeSemantic"] = false },
            CancellationToken.None);

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.Content);
        var auth = Assert.Single(
            document.RootElement.GetProperty("results").EnumerateArray(),
            item => item.GetProperty("RelativePath").GetString() == "src/auth.ts");
        var sources = auth.GetProperty("Sources").EnumerateArray().Select(item => item.GetString()).ToList();

        Assert.Contains("memory", sources);
    }
}
