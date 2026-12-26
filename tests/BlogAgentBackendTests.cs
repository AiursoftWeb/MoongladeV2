using System.Net;
using System.Text;
using Aiursoft.AgentKit;
using Aiursoft.AgentKit.AgentRunner;
using Aiursoft.AgentKit.Messages;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.InMemory;
using Aiursoft.MoongladeV2.Services;
using Aiursoft.MoongladeV2.Services.Agents;
using Aiursoft.MoongladeV2.Services.FileStorage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.MoongladeV2.Tests;

[TestClass]
public sealed class BlogAgentBackendTests
{
    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CaptureHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            return respond(request, body);
        }
    }

    private sealed class ScriptedModelClient(params Func<AgentModelRequest, AgentModelResponse>[] steps) : IAgentModelClient
    {
        private int index;
        public List<AgentModelRequest> Requests { get; } = [];

        public ValueTask<AgentModelResponse> CompleteAsync(AgentModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (index >= steps.Length)
                throw new InvalidOperationException("Unexpected extra model call.");
            return ValueTask.FromResult(steps[index++](request));
        }
    }

    private static (TemplateDbContext Db, GlobalSettingsService Settings, DocumentVectorSearchService VectorSearch) CreateContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<InMemoryContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        var db = new InMemoryContext(options);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"GlobalSettings:{SettingsMap.OpenAiAgentInstance}"] = "https://agent.example/v1/chat/completions",
                [$"GlobalSettings:{SettingsMap.OpenAiAgentModel}"] = "test-model",
                [$"GlobalSettings:{SettingsMap.EnableEmbeddingBasedSearch}"] = "False",
                ["Storage:Path"] = Path.Combine(Path.GetTempPath(), "MoongladeV2-AgentUnit-" + Guid.NewGuid())
            })
            .Build();

        var cache = new MemoryCache(new MemoryCacheOptions());
        var dataProtection = DataProtectionProvider.Create("MoongladeV2Tests");
        var rootProvider = new StorageRootPathProvider(config);
        var foldersProvider = new FeatureFoldersProvider(rootProvider);
        var storage = new StorageService(foldersProvider, new FileLockProvider(cache), dataProtection, config);
        var settings = new GlobalSettingsService(
            db,
            config,
            storage,
            cache,
            dataProtection,
            NullLogger<GlobalSettingsService>.Instance);

        var embeddingCache = new DocumentEmbeddingCache(NullLogger<DocumentEmbeddingCache>.Instance);
        var vectorSearch = new DocumentVectorSearchService(
            db,
            embeddingCache,
            settings,
            new StubHttpClientFactory(new CaptureHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK))),
            NullLogger<DocumentVectorSearchService>.Instance);

        return (db, settings, vectorSearch);
    }

    private static async Task<(MarkdownDocument Published, MarkdownDocument Draft)> SeedPostsAsync(TemplateDbContext db)
    {
        var author = new User
        {
            Id = "author-1",
            UserName = "anduin",
            DisplayName = "Anduin"
        };
        db.Users.Add(author);

        var published = new MarkdownDocument
        {
            Id = Guid.NewGuid(),
            UserId = author.Id,
            Title = "Building Reliable Linux Desktops",
            Slug = "building-reliable-linux-desktops",
            CreationTime = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc),
            SlugDate = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            Tags = "linux,desktop,anduinos",
            Content = "## Architecture\nWe use immutable snapshots and clean apt defaults.\n### Updates\nAutomatic security updates keep users safe.",
            IsPublic = true
        };

        var draft = new MarkdownDocument
        {
            Id = Guid.NewGuid(),
            UserId = author.Id,
            Title = "Secret Unpublished Draft on Linux Desktops",
            Slug = "secret-unpublished-draft",
            CreationTime = new DateTime(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc),
            Tags = "linux,secret",
            Content = "TOP_SECRET_DRAFT_TOKEN_99999 should never be exposed to visitors.",
            IsPublic = false
        };

        db.MarkdownDocuments.AddRange(published, draft);
        await db.SaveChangesAsync();
        return (published, draft);
    }

    [TestMethod]
    public async Task SearchTool_OnlyReturnsPublishedPostsAndNeverLeaksDrafts()
    {
        var (db, _, vectorSearch) = CreateContext(nameof(SearchTool_OnlyReturnsPublishedPostsAndNeverLeaksDrafts));
        await using var _ = db;
        var (published, draft) = await SeedPostsAsync(db);

        var tool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        tool.ConfigureExecution(0, "en-US", string.Empty);

        var result = await tool.ExecuteAsync(new JObject { ["query"] = "Linux Desktops" }, CancellationToken.None);
        var items = (JArray)result["results"]!;
        Assert.AreEqual(1, items.Count);
        Assert.AreEqual("[D1]", items[0]["label"]!.Value<string>());
        Assert.AreEqual(published.Id.ToString("D"), items[0]["postId"]!.Value<string>());
        Assert.AreEqual(published.Title, items[0]["title"]!.Value<string>());
        Assert.AreEqual("/post/2026/12/10/building-reliable-linux-desktops", items[0]["url"]!.Value<string>());

        var secretSearch = await tool.ExecuteAsync(new JObject { ["query"] = "TOP_SECRET_DRAFT_TOKEN_99999" }, CancellationToken.None);
        Assert.AreEqual(0, ((JArray)secretSearch["results"]!).Count);
        Assert.IsFalse(tool.Citations.Any(c => c.Path == draft.Id.ToString("D")));
    }

    [TestMethod]
    public async Task CurrentDocumentContextProvider_ResolvesPublishedPostAndRejectsDraft()
    {
        var (db, _, _) = CreateContext(nameof(CurrentDocumentContextProvider_ResolvesPublishedPostAndRejectsDraft));
        await using var _ = db;
        var (published, draft) = await SeedPostsAsync(db);

        var provider = new CurrentDocumentContextProvider(db);

        var resolved = await provider.ResolveAsync(published.Id.ToString("D"), "en-US");
        Assert.IsNotNull(resolved);
        Assert.AreEqual(published.Title, resolved.Title);
        Assert.AreEqual("/post/2026/12/10/building-reliable-linux-desktops", resolved.Url);
        Assert.AreEqual("2026-12-10", resolved.PublishedDate);
        Assert.IsTrue(resolved.OutlineHeadings.Contains("## Architecture"));
        Assert.IsTrue(resolved.OutlineHeadings.Contains("### Updates"));

        var draftResolved = await provider.ResolveAsync(draft.Id.ToString("D"), "en-US");
        Assert.IsNull(draftResolved);

        var invalidResolved = await provider.ResolveAsync("not-a-guid", "en-US");
        Assert.IsNull(invalidResolved);
    }

    [TestMethod]
    public async Task GroundedBlogAnswerService_MaxIterationsSynthesizesAnswerWithoutTools()
    {
        var (db, settings, vectorSearch) = CreateContext(nameof(GroundedBlogAnswerService_MaxIterationsSynthesizesAnswerWithoutTools));
        await using var _ = db;
        await SeedPostsAsync(db);

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        var readPostTool = new ReadPostAgentTool(db, searchTool);
        var listRecentTool = new ListRecentPostsAgentTool(db, searchTool);
        var catalog = new DocumentAgentToolCatalog(searchTool, readPostTool, listRecentTool);
        var limiter = new AgentRequestLimiter();

        var client = new ScriptedModelClient(
            _ => new AgentModelResponse([new ToolCallBlock(new ToolCall("c1", DocumentSearchAgentTool.Name, new JObject { ["query"] = "Linux Desktops" }))], AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse([new ToolCallBlock(new ToolCall("c2", DocumentSearchAgentTool.Name, new JObject { ["query"] = "immutable snapshots" }))], AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse([new ToolCallBlock(new ToolCall("c3", DocumentSearchAgentTool.Name, new JObject { ["query"] = "security updates" }))], AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse([new ToolCallBlock(new ToolCall("c4", DocumentSearchAgentTool.Name, new JObject { ["query"] = "architecture" }))], AgentFinishReason.ToolCalls),
            req =>
            {
                Assert.AreEqual(0, req.Tools.Count, "Final synthesis pass must omit tools.");
                return new AgentModelResponse([new TextBlock("The author uses immutable snapshots and automatic security updates [D1].")]);
            });

        var runner = AgentRunnerFactory.CreateBounded(client);
        var service = new GroundedDocumentAnswerService(runner, catalog, searchTool, limiter, settings);

        var turn = await service.ExecuteTurnAsync(
            "How does the author build reliable Linux desktops?",
            [],
            0,
            "en-US",
            string.Empty,
            null,
            null,
            CancellationToken.None);

        Assert.AreEqual(DocumentAnswerStatus.Completed, turn.Answer.Status);
        Assert.IsTrue(turn.Answer.SufficientEvidence);
        Assert.AreEqual(1, turn.Answer.Citations.Count);
        Assert.AreEqual("/post/2026/12/10/building-reliable-linux-desktops", turn.Answer.Citations[0].Url);
        Assert.AreEqual(5, client.Requests.Count);
        Assert.IsFalse(turn.Transcript.Any(m => m.IsMeta && m.Content.OfType<TextBlock>().Any(t => t.Text.Contains("Do NOT call any tools", StringComparison.Ordinal))));
    }

    [TestMethod]
    public async Task ReadPostTool_ReadsPublishedPostInChunks_ReusesCitationLabel_AndRejectsDrafts()
    {
        var (db, _, vectorSearch) = CreateContext(nameof(ReadPostTool_ReadsPublishedPostInChunks_ReusesCitationLabel_AndRejectsDrafts));
        await using var _ = db;
        var (published, draft) = await SeedPostsAsync(db);

        published.Content = new string('A', ReadPostAgentTool.MaxChunkLength) + "SECOND_CHUNK_MARKER_XYZ";
        await db.SaveChangesAsync();

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        searchTool.ConfigureExecution(0, "en-US", string.Empty);
        var readTool = new ReadPostAgentTool(db, searchTool);

        var firstChunk = await readTool.ExecuteAsync(new JObject { ["postId"] = published.Id.ToString("D") }, CancellationToken.None);
        Assert.IsTrue(firstChunk["found"]!.Value<bool>());
        Assert.AreEqual("[D1]", firstChunk["label"]!.Value<string>());
        Assert.AreEqual(ReadPostAgentTool.MaxChunkLength, firstChunk["returnedLength"]!.Value<int>());
        Assert.IsTrue(firstChunk["hasMore"]!.Value<bool>());
        Assert.AreEqual(ReadPostAgentTool.MaxChunkLength, firstChunk["nextOffset"]!.Value<int>());

        var secondChunk = await readTool.ExecuteAsync(
            new JObject { ["postId"] = published.Id.ToString("D"), ["offset"] = ReadPostAgentTool.MaxChunkLength },
            CancellationToken.None);
        Assert.IsTrue(secondChunk["found"]!.Value<bool>());
        Assert.AreEqual("[D1]", secondChunk["label"]!.Value<string>());
        Assert.IsFalse(secondChunk["hasMore"]!.Value<bool>());
        Assert.Contains("SECOND_CHUNK_MARKER_XYZ", secondChunk["content"]!.Value<string>()!);
        Assert.AreEqual(1, searchTool.Citations.Count);

        var draftResult = await readTool.ExecuteAsync(new JObject { ["postId"] = draft.Id.ToString("D") }, CancellationToken.None);
        Assert.IsFalse(draftResult["found"]!.Value<bool>());
        Assert.AreEqual(1, searchTool.Citations.Count);
    }

    [TestMethod]
    public async Task GroundedBlogAnswerService_CanAnswerDirectlyUsingReadPostOnCurrentPost()
    {
        var (db, settings, vectorSearch) = CreateContext(nameof(GroundedBlogAnswerService_CanAnswerDirectlyUsingReadPostOnCurrentPost));
        await using var _ = db;
        var (published, _) = await SeedPostsAsync(db);

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        var readPostTool = new ReadPostAgentTool(db, searchTool);
        var listRecentTool = new ListRecentPostsAgentTool(db, searchTool);
        var catalog = new DocumentAgentToolCatalog(searchTool, readPostTool, listRecentTool);
        var limiter = new AgentRequestLimiter();

        var client = new ScriptedModelClient(
            _ => new AgentModelResponse(
                [new ToolCallBlock(new ToolCall("r1", ReadPostAgentTool.Name, new JObject { ["postId"] = published.Id.ToString("D") }))],
                AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse([new TextBlock("The post explains immutable snapshots and automatic security updates [D1].")]));

        var runner = AgentRunnerFactory.CreateBounded(client);
        var service = new GroundedDocumentAnswerService(runner, catalog, searchTool, limiter, settings);

        var turn = await service.ExecuteTurnAsync(
            "Summarize this post.",
            [],
            0,
            "en-US",
            string.Empty,
            null,
            null,
            CancellationToken.None);

        Assert.AreEqual(DocumentAnswerStatus.Completed, turn.Answer.Status);
        Assert.IsTrue(turn.Answer.SufficientEvidence);
        Assert.AreEqual(1, turn.Answer.Citations.Count);
        Assert.AreEqual("[D1]", turn.Answer.Citations[0].Label);
        Assert.AreEqual("/post/2026/12/10/building-reliable-linux-desktops", turn.Answer.Citations[0].Url);
    }

    [TestMethod]
    public async Task ListRecentPostsTool_ReturnsPublishedPostsNewestFirst_FiltersByTag_AndExcludesDrafts()
    {
        var (db, _, vectorSearch) = CreateContext(nameof(ListRecentPostsTool_ReturnsPublishedPostsNewestFirst_FiltersByTag_AndExcludesDrafts));
        await using var _ = db;
        var (published, draft) = await SeedPostsAsync(db);

        var newer = new MarkdownDocument
        {
            Id = Guid.NewGuid(),
            UserId = published.UserId,
            Title = "Newer AI Engineering Notes",
            Slug = "newer-ai-engineering-notes",
            CreationTime = new DateTime(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc),
            SlugDate = new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc),
            Tags = "ai,engineering",
            Content = "Practical notes on AI engineering.",
            IsPublic = true
        };
        db.MarkdownDocuments.Add(newer);
        await db.SaveChangesAsync();

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        searchTool.ConfigureExecution(0, "en-US", string.Empty);
        var listTool = new ListRecentPostsAgentTool(db, searchTool);

        var allResult = await listTool.ExecuteAsync(new JObject { ["limit"] = 5 }, CancellationToken.None);
        Assert.AreEqual(2, allResult["totalPublishedPosts"]!.Value<int>());
        var posts = (JArray)allResult["posts"]!;
        Assert.AreEqual(2, posts.Count);
        Assert.AreEqual(newer.Title, posts[0]["title"]!.Value<string>());
        Assert.AreEqual("2026-12-13", posts[0]["publishedDate"]!.Value<string>());
        Assert.AreEqual(published.Title, posts[1]["title"]!.Value<string>());
        Assert.IsFalse(searchTool.Citations.Any(c => c.Path == draft.Id.ToString("D")));

        var taggedResult = await listTool.ExecuteAsync(new JObject { ["tag"] = "anduinos" }, CancellationToken.None);
        var taggedPosts = (JArray)taggedResult["posts"]!;
        Assert.AreEqual(1, taggedPosts.Count);
        Assert.AreEqual(published.Title, taggedPosts[0]["title"]!.Value<string>());
    }

    [TestMethod]
    public async Task GroundedBlogAnswerService_PreservesConciseHonestNotFoundReplyAfterRetrieval()
    {
        var (db, settings, vectorSearch) = CreateContext(nameof(GroundedBlogAnswerService_PreservesConciseHonestNotFoundReplyAfterRetrieval));
        await using var _ = db;
        await SeedPostsAsync(db);

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        var readPostTool = new ReadPostAgentTool(db, searchTool);
        var listRecentTool = new ListRecentPostsAgentTool(db, searchTool);
        var catalog = new DocumentAgentToolCatalog(searchTool, readPostTool, listRecentTool);
        var limiter = new AgentRequestLimiter();

        const string honestReply = "已发布的博客文章中并没有提及更新频率变低的原因，因此无法从现有博客内容中回答这个问题。";
        var client = new ScriptedModelClient(
            _ => new AgentModelResponse(
                [new ToolCallBlock(new ToolCall("l1", ListRecentPostsAgentTool.Name, new JObject { ["limit"] = 5 }))],
                AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse([new TextBlock(honestReply)]));

        var runner = AgentRunnerFactory.CreateBounded(client);
        var service = new GroundedDocumentAnswerService(runner, catalog, searchTool, limiter, settings);

        var turn = await service.ExecuteTurnAsync(
            "吉姆怎么这么大半年就写了两篇博客",
            [],
            0,
            "zh-CN",
            string.Empty,
            null,
            null,
            CancellationToken.None);

        Assert.AreEqual(DocumentAnswerStatus.InsufficientEvidence, turn.Answer.Status);
        Assert.IsFalse(turn.Answer.SufficientEvidence);
        Assert.AreEqual(honestReply, turn.Answer.Answer);
    }

    [TestMethod]
    public async Task GroundedBlogAnswerService_IncludesBlogIdentityInSystemPrompt()
    {
        var (db, settings, vectorSearch) = CreateContext(nameof(GroundedBlogAnswerService_IncludesBlogIdentityInSystemPrompt));
        await using var _ = db;
        await SeedPostsAsync(db);
        await settings.UpdateSettingAsync(SettingsMap.ProjectName, "Anduin Xue");
        await settings.UpdateSettingAsync(SettingsMap.BrandName, "Aiursoft");

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        var readPostTool = new ReadPostAgentTool(db, searchTool);
        var listRecentTool = new ListRecentPostsAgentTool(db, searchTool);
        var catalog = new DocumentAgentToolCatalog(searchTool, readPostTool, listRecentTool);
        var limiter = new AgentRequestLimiter();

        var client = new ScriptedModelClient(
            _ => new AgentModelResponse(
                [new ToolCallBlock(new ToolCall("l1", ListRecentPostsAgentTool.Name, new JObject { ["limit"] = 5 }))],
                AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse([new TextBlock("This is Anduin Xue's blog [D1].")]));

        var runner = AgentRunnerFactory.CreateBounded(client);
        var service = new GroundedDocumentAnswerService(runner, catalog, searchTool, limiter, settings);

        var turn = await service.ExecuteTurnAsync(
            "Who writes this blog?",
            [],
            0,
            "en-US",
            string.Empty,
            null,
            null,
            CancellationToken.None);

        Assert.AreEqual(DocumentAnswerStatus.Completed, turn.Answer.Status);
        Assert.IsTrue(client.Requests.Count >= 1);
        var systemText = client.Requests[0].Transcript
            .First(m => m.Role == TranscriptRole.System)
            .Content.OfType<TextBlock>()
            .First().Text;
        Assert.Contains("Blog / Site Name: Anduin Xue", systemText);
        Assert.Contains("Brand: Aiursoft", systemText);
        Assert.Contains("Do NOT assume a different person's name", systemText);
    }

    [TestMethod]
    public async Task OpenAiCompatibleAgentModelClient_OmitsToolsPropertyWhenToolsEmpty()
    {
        var (db, settings, _) = CreateContext(nameof(OpenAiCompatibleAgentModelClient_OmitsToolsPropertyWhenToolsEmpty));
        await using var _ = db;

        var handler = new CaptureHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"choices":[{"message":{"content":"Done"},"finish_reason":"stop"}]}""",
                Encoding.UTF8,
                "application/json")
        });

        var modelClient = new OpenAiCompatibleAgentModelClient(
            new StubHttpClientFactory(handler),
            settings,
            NullLogger<OpenAiCompatibleAgentModelClient>.Instance);

        var response = await modelClient.CompleteAsync(
            new AgentModelRequest([new TranscriptMessage(TranscriptRole.User, [new TextBlock("Hi")])], []),
            CancellationToken.None);

        Assert.AreEqual(AgentFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(1, handler.Bodies.Count);
        var wireJson = JObject.Parse(handler.Bodies[0]);
        Assert.IsNull(wireJson["tools"], "Empty tools list must be omitted from OpenAI-compatible wire JSON.");
    }

    [TestMethod]
    public async Task GroundedBlogAnswerService_ModelExceptionCallbackLogsStructuredFailure()
    {
        var (db, settings, vectorSearch) = CreateContext(nameof(GroundedBlogAnswerService_ModelExceptionCallbackLogsStructuredFailure));
        await using var _ = db;

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        var readPostTool = new ReadPostAgentTool(db, searchTool);
        var listRecentTool = new ListRecentPostsAgentTool(db, searchTool);
        var catalog = new DocumentAgentToolCatalog(searchTool, readPostTool, listRecentTool);
        var limiter = new AgentRequestLimiter();
        var logger = new CapturingLogger<GroundedDocumentAnswerService>();
        var service = new GroundedDocumentAnswerService(
            AgentRunnerFactory.CreateBounded(new ThrowingModelClient(new InvalidOperationException("internal-provider-detail"))),
            catalog,
            searchTool,
            limiter,
            settings,
            null,
            logger);

        var turn = await service.ExecuteTurnAsync(
            "Summarize this post.",
            [],
            0,
            "en-US",
            string.Empty,
            null,
            null,
            CancellationToken.None);

        Assert.AreEqual(DocumentAnswerStatus.ModelFailure, turn.Answer.Status);
        Assert.AreEqual(ModelFailureKind.ClientException, turn.Run?.Failure?.ModelFailureKind);
        Assert.AreEqual(nameof(InvalidOperationException), turn.Run?.Failure?.ExceptionType);
        Assert.IsTrue(logger.Messages.Any(message =>
            message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal) &&
            message.Contains("iteration 1", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task DocumentConversationService_StructuredFailureMetadataPreservesSafeBoundaryAndLogsDetailedFailure()
    {
        var modelException = new HttpRequestException("sensitive-provider-secret");
        var toolException = new InvalidOperationException("sensitive-tool-secret");
        var executor = new StructuredFailureTurnExecutor(
            [
                new(1, 1, AgentRunEventKind.ToolExecutionCompleted,
                    ToolCallId: "call-1",
                    ToolName: DocumentSearchAgentTool.Name,
                    ToolOutcome: ToolOutcome.Failed,
                    Error: "sensitive-tool-secret",
                    FailureExceptionType: nameof(InvalidOperationException)),
                new(2, 1, AgentRunEventKind.RunCompleted,
                    RunOutcome: AgentRunOutcome.ModelFailure,
                    Error: "sensitive-provider-secret",
                    FailureKind: ModelFailureKind.ClientException,
                    FailureExceptionType: nameof(HttpRequestException))
            ],
            new DocumentTurnResult(
                new GroundedDocumentAnswer(string.Empty, [], false, DocumentAnswerStatus.ModelFailure),
                [TranscriptMessage.System("rules"), TranscriptMessage.User("question")],
                0,
                Run: new AgentRunResult(
                    AgentRunOutcome.ModelFailure,
                    string.Empty,
                    [],
                    [new ToolResult("call-1", DocumentSearchAgentTool.Name, ToolOutcome.Failed, Error: "sensitive-tool-secret")],
                    [new ToolTrace("call-1", DocumentSearchAgentTool.Name, ToolOutcome.Failed, TimeSpan.FromMilliseconds(12), "sensitive-tool-secret", toolException)],
                    [TranscriptMessage.System("rules"), TranscriptMessage.User("question")],
                    1,
                    Failure: new AgentRunFailure("sensitive-provider-secret", nameof(HttpRequestException), modelException, ModelFailureKind.ClientException))));

        var services = new ServiceCollection();
        services.AddScoped<IDocumentTurnExecutor>(_ => executor);
        await using var provider = services.BuildServiceProvider();

        var queue = new ImmediateQueue();
        var limiter = new AgentRequestLimiter();
        var logger = new CapturingLogger<DocumentConversationService>();
        using var conversationService = new DocumentConversationService(
            queue,
            provider.GetRequiredService<IServiceScopeFactory>(),
            limiter,
            new FakeHostApplicationLifetime(),
            TimeProvider.System,
            logger);

        var admission = await conversationService.SendAsync("user-a", "Summarize this post.", null, "en-US", string.Empty, CancellationToken.None);
        Assert.IsNull(admission.Error);
        await Task.WhenAll(queue.Pending);

        var snapshot = conversationService.Status("user-a", admission.ConversationId!.Value)!;
        Assert.AreEqual("Error", snapshot.State);
        Assert.AreEqual("ModelFailure", snapshot.ErrorMessage);
        var serializedMeta = Newtonsoft.Json.JsonConvert.SerializeObject(snapshot.MetaEvents);
        Assert.IsFalse(serializedMeta.Contains("sensitive-provider-secret", StringComparison.Ordinal));
        Assert.IsFalse(serializedMeta.Contains("sensitive-tool-secret", StringComparison.Ordinal));

        var runCompleted = snapshot.MetaEvents!.Single(item => item.Kind == AgentRunEventKind.RunCompleted.ToString());
        Assert.AreEqual("ModelFailure", runCompleted.FailureCategory);
        Assert.AreEqual(ModelFailureKind.ClientException, runCompleted.FailureKind);
        Assert.AreEqual(nameof(HttpRequestException), runCompleted.FailureExceptionType);

        var runResult = snapshot.MetaEvents!.Single(item => item.Kind == "RunResult");
        Assert.AreEqual("ModelFailure", runResult.FailureCategory);
        Assert.AreEqual(ModelFailureKind.ClientException, runResult.FailureKind);
        Assert.AreEqual(nameof(HttpRequestException), runResult.FailureExceptionType);

        var toolCompleted = snapshot.MetaEvents!.Single(item => item.Kind == AgentRunEventKind.ToolExecutionCompleted.ToString());
        Assert.AreEqual(nameof(InvalidOperationException), toolCompleted.FailureExceptionType);

        var logs = string.Join("\n", logger.Messages);
        Assert.IsTrue(logs.Contains("sensitive-provider-secret", StringComparison.Ordinal));
        Assert.IsTrue(logs.Contains(nameof(HttpRequestException), StringComparison.Ordinal));
        Assert.IsTrue(logs.Contains("ClientException", StringComparison.Ordinal));
        Assert.IsTrue(logs.Contains("sensitive-tool-secret", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task DocumentConversationService_EmitsSucceededToolExecutionEventsForAllThreeBlogTools()
    {
        var (db, settings, vectorSearch) = CreateContext(nameof(DocumentConversationService_EmitsSucceededToolExecutionEventsForAllThreeBlogTools));
        await using var _ = db;
        var (published, _) = await SeedPostsAsync(db);

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        var readPostTool = new ReadPostAgentTool(db, searchTool);
        var listRecentTool = new ListRecentPostsAgentTool(db, searchTool);
        var catalog = new DocumentAgentToolCatalog(searchTool, readPostTool, listRecentTool);
        var limiter = new AgentRequestLimiter();

        var client = new ScriptedModelClient(
            _ => new AgentModelResponse(
                [new ToolCallBlock(new ToolCall("c-search", DocumentSearchAgentTool.Name, new JObject { ["query"] = "Linux Desktops" }))],
                AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse(
                [new ToolCallBlock(new ToolCall("c-read", ReadPostAgentTool.Name, new JObject { ["postId"] = published.Id.ToString("D") }))],
                AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse(
                [new ToolCallBlock(new ToolCall("c-list", ListRecentPostsAgentTool.Name, new JObject { ["limit"] = 5 }))],
                AgentFinishReason.ToolCalls),
            _ => new AgentModelResponse(
                [new TextBlock("Immutable snapshots and automatic updates keep the desktop reliable [D1].")]));

        var runner = AgentRunnerFactory.CreateBounded(client);
        var answerService = new GroundedDocumentAnswerService(runner, catalog, searchTool, limiter, settings);

        var services = new ServiceCollection();
        services.AddScoped<IDocumentTurnExecutor>(_ => answerService);
        await using var provider = services.BuildServiceProvider();

        var queue = new ImmediateQueue();
        using var conversationService = new DocumentConversationService(
            queue,
            provider.GetRequiredService<IServiceScopeFactory>(),
            limiter,
            new FakeHostApplicationLifetime(),
            TimeProvider.System,
            NullLogger<DocumentConversationService>.Instance);

        var admission = await conversationService.SendAsync("user-timeline", "Tell me about Linux desktops and recent posts.", null, "en-US", string.Empty, CancellationToken.None);
        Assert.IsNull(admission.Error);
        await Task.WhenAll(queue.Pending);

        var snapshot = conversationService.Status("user-timeline", admission.ConversationId!.Value)!;
        Assert.AreEqual("Completed", snapshot.State);
        var assistant = snapshot.Messages.Single(m => m.Role == "assistant");
        Assert.IsNotNull(assistant.ProcessEvents);

        foreach (var expectedTool in new[] { DocumentSearchAgentTool.Name, ReadPostAgentTool.Name, ListRecentPostsAgentTool.Name })
        {
            var proposed = assistant.ProcessEvents!.FirstOrDefault(e =>
                e.Kind == DocumentProcessEvent.ToolCall &&
                e.Status == DocumentProcessEvent.Proposed &&
                e.ToolName == expectedTool);
            Assert.IsNotNull(proposed, $"Expected ToolCall Proposed event for '{expectedTool}'.");

            var succeeded = assistant.ProcessEvents!.FirstOrDefault(e =>
                e.Kind == DocumentProcessEvent.ToolExecution &&
                e.Status == DocumentProcessEvent.Succeeded &&
                e.ToolName == expectedTool);
            Assert.IsNotNull(succeeded, $"Expected ToolExecution Succeeded event for '{expectedTool}'.");
            Assert.IsNotNull(succeeded.ResultCount, $"Expected ResultCount on '{expectedTool}' summary event.");
            Assert.IsNotNull(succeeded.Citations, $"Expected Citations on '{expectedTool}' summary event.");
            Assert.IsTrue(succeeded.Citations!.Count >= 1, $"Expected at least 1 citation on '{expectedTool}' summary event.");
        }
    }

    [TestMethod]
    public async Task SearchPostsTool_FindsTailRareTerm_IgnoresStopWords_AndHandlesMixedScript()
    {
        var (db, _, vectorSearch) = CreateContext(nameof(SearchPostsTool_FindsTailRareTerm_IgnoresStopWords_AndHandlesMixedScript));
        await using var _ = db;
        var (published, _) = await SeedPostsAsync(db);

        var repeatedIntro = new StringBuilder();
        repeatedIntro.AppendLine("## Overview");
        for (var i = 0; i < 18; i++)
        {
            repeatedIntro.AppendLine($"The kernel tuning guide explains what we can configure for desktop performance paragraph {i}.");
        }
        repeatedIntro.AppendLine(new string('x', 2200));
        repeatedIntro.AppendLine("## Memory Tuning");
        repeatedIntro.AppendLine("We intentionally keep MGLRU disabled because of latency spike 11111-11111-11111-11111 on older GPUs.");
        published.Content = repeatedIntro.ToString();
        await db.SaveChangesAsync();

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        searchTool.ConfigureExecution(0, "en-US", string.Empty);

        var rareResult = await searchTool.ExecuteAsync(
            new JObject { ["query"] = "what can we do about the 11111-11111-11111-11111 kernel" },
            CancellationToken.None);
        var rareExcerpt = ((JArray)rareResult["results"]!)[0]["excerpt"]!.Value<string>()!;
        Assert.Contains("11111-11111-11111-11111", rareExcerpt);

        var mixedResult = await searchTool.ExecuteAsync(
            new JObject { ["query"] = "为什么不开MGLRU" },
            CancellationToken.None);
        var mixedExcerpt = ((JArray)mixedResult["results"]!)[0]["excerpt"]!.Value<string>()!;
        Assert.Contains("MGLRU", mixedExcerpt);
    }

    [TestMethod]
    public async Task CurrentDocumentContextProvider_PrioritizesTopLevelH2AndRetainsTailSection()
    {
        var (db, _, _) = CreateContext(nameof(CurrentDocumentContextProvider_PrioritizesTopLevelH2AndRetainsTailSection));
        await using var _ = db;
        var (published, _) = await SeedPostsAsync(db);

        var sb = new StringBuilder();
        sb.AppendLine("## Early Section");
        for (var i = 1; i <= 22; i++)
        {
            sb.AppendLine($"### Early Subheading {i}");
            sb.AppendLine("Details.");
        }
        sb.AppendLine("## Final Conclusion");
        sb.AppendLine("Summary notes.");
        published.Content = sb.ToString();
        await db.SaveChangesAsync();

        var provider = new CurrentDocumentContextProvider(db);
        var resolved = await provider.ResolveAsync(published.Id.ToString("D"), "en-US");
        Assert.IsNotNull(resolved);
        Assert.AreEqual(CurrentDocumentContextProvider.MaxHeadingCount, resolved.OutlineHeadings.Count);
        Assert.AreEqual("## Early Section", resolved.OutlineHeadings[0]);
        Assert.AreEqual("## Final Conclusion", resolved.OutlineHeadings[^1]);
    }

    [TestMethod]
    public async Task SearchPostsTool_ReturnsTotalLengthTruncatedAndHeadingsForLongPost()
    {
        var (db, _, vectorSearch) = CreateContext(nameof(SearchPostsTool_ReturnsTotalLengthTruncatedAndHeadingsForLongPost));
        await using var _ = db;
        var (published, _) = await SeedPostsAsync(db);

        published.Content = "## Intro\n" + new string('A', DocumentSearchAgentTool.ExcerptLength + 600) +
                            "\n\n## Tail Benchmark\nMeasured ZRAM_TAIL_RESULT_7788.";
        await db.SaveChangesAsync();

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        searchTool.ConfigureExecution(0, "en-US", string.Empty);

        var result = await searchTool.ExecuteAsync(new JObject { ["query"] = "ZRAM_TAIL_RESULT_7788" }, CancellationToken.None);
        var item = ((JArray)result["results"]!)[0];
        Assert.IsTrue(item["truncated"]!.Value<bool>());
        Assert.AreEqual(published.Content.Length, item["totalLength"]!.Value<int>());
        var headings = item["headings"]!.Values<string>().ToArray();
        CollectionAssert.Contains(headings, "## Intro");
        CollectionAssert.Contains(headings, "## Tail Benchmark");
        Assert.Contains("ZRAM_TAIL_RESULT_7788", item["excerpt"]!.Value<string>()!);
    }

    [TestMethod]
    public async Task ReadPostTool_JumpsToSectionByExactSubstringAndOverlap_FallsBackGracefully_AndValidatesArgs()
    {
        var (db, _, vectorSearch) = CreateContext(nameof(ReadPostTool_JumpsToSectionByExactSubstringAndOverlap_FallsBackGracefully_AndValidatesArgs));
        await using var _ = db;
        var (published, _) = await SeedPostsAsync(db);

        published.Content = "## Overview\n" + new string('P', 7000) +
                            "\n\n## Production Kernel Tuning Guide\nTAIL_EXACT_SECTION_MARKER\n\n### Hardware Notes\nNotes.";
        await db.SaveChangesAsync();

        var searchTool = new DocumentSearchAgentTool(db, vectorSearch, new HttpContextAccessor());
        searchTool.ConfigureExecution(0, "en-US", string.Empty);
        var readTool = new ReadPostAgentTool(db, searchTool);

        var exact = await readTool.ExecuteAsync(
            new JObject { ["postId"] = published.Id.ToString("D"), ["section"] = "Production Kernel Tuning Guide" },
            CancellationToken.None);
        Assert.IsTrue(exact["matchedSection"]!.Value<bool>());
        Assert.Contains("TAIL_EXACT_SECTION_MARKER", exact["content"]!.Value<string>()!);
        CollectionAssert.Contains(exact["headings"]!.Values<string>().ToArray(), "## Production Kernel Tuning Guide");

        var substring = await readTool.ExecuteAsync(
            new JObject { ["postId"] = published.Id.ToString("D"), ["section"] = "Kernel Tuning" },
            CancellationToken.None);
        Assert.IsTrue(substring["matchedSection"]!.Value<bool>());
        Assert.Contains("TAIL_EXACT_SECTION_MARKER", substring["content"]!.Value<string>()!);

        var overlap = await readTool.ExecuteAsync(
            new JObject { ["postId"] = published.Id.ToString("D"), ["section"] = "Guide about Kernel Production" },
            CancellationToken.None);
        Assert.IsTrue(overlap["matchedSection"]!.Value<bool>());
        Assert.Contains("TAIL_EXACT_SECTION_MARKER", overlap["content"]!.Value<string>()!);

        var missing = await readTool.ExecuteAsync(
            new JObject { ["postId"] = published.Id.ToString("D"), ["section"] = "Nonexistent Banana Chapter" },
            CancellationToken.None);
        Assert.IsFalse(missing["matchedSection"]!.Value<bool>());
        Assert.AreEqual(0, missing["offset"]!.Value<int>());

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await readTool.ExecuteAsync(
                new JObject { ["postId"] = published.Id.ToString("D"), ["section"] = "   " },
                CancellationToken.None));

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await readTool.ExecuteAsync(
                new JObject { ["postId"] = published.Id.ToString("D"), ["section"] = new string('s', 201) },
                CancellationToken.None));

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await readTool.ExecuteAsync(
                new JObject { ["postId"] = published.Id.ToString("D"), ["unexpected"] = true },
                CancellationToken.None));
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add($"{logLevel}: {formatter(state, exception)}");
    }

    private sealed class ThrowingModelClient(Exception exception) : IAgentModelClient
    {
        public ValueTask<AgentModelResponse> CompleteAsync(AgentModelRequest request, CancellationToken cancellationToken) =>
            throw exception;
    }

    private sealed class ImmediateQueue : IDocumentConversationQueue
    {
        public List<Task> Pending { get; } = [];
        public void Enqueue(int lane, string name, Func<Task> work) => Pending.Add(Task.Run(work));
    }

    private sealed class FakeHostApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private sealed class StructuredFailureTurnExecutor(
        IReadOnlyList<AgentRunEvent> agentEvents,
        DocumentTurnResult result) : IDocumentTurnExecutor
    {
        public async Task<DocumentTurnResult> ExecuteTurnAsync(
            string question,
            IReadOnlyList<TranscriptMessage> history,
            int nextLabel,
            string culture,
            string? pathBase,
            Func<AgentRunEvent, CancellationToken, ValueTask>? onProgress,
            Func<DocumentProcessEvent, CancellationToken, ValueTask>? onProcess,
            CancellationToken cancellationToken,
            DocumentTurnContext? turnContext = null)
        {
            if (onProgress is not null)
            {
                foreach (var agentEvent in agentEvents)
                {
                    await onProgress(agentEvent, cancellationToken);
                }
            }
            return result;
        }
    }
}
