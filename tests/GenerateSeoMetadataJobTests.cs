using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
using Aiursoft.MoongladeV2.Services.BackgroundJobs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aiursoft.MoongladeV2.Tests;

[TestClass]
public class GenerateSeoMetadataJobTests
{
    private sealed class SqliteTestContext(DbContextOptions<SqliteTestContext> options)
        : TemplateDbContext(options)
    {
    }

    private sealed class TestableGenerateSeoMetadataJob(
        TemplateDbContext db,
        GlobalSettingsService settingsService,
        Func<string, string, string?, Task<string?>> generateHandler,
        Func<string, string, string?, string, string, Task<string?>>? retryHandler = null)
        : GenerateSeoMetadataJob(db, settingsService, null!, null!, NullLogger<GenerateSeoMetadataJob>.Instance)
    {
        public int GenerateCalls { get; private set; }
        public int RetryCalls { get; private set; }

        protected override Task<string?> GenerateDescriptionWithAiAsync(string title, string markdown, string? culture)
        {
            GenerateCalls++;
            return generateHandler(title, markdown, culture);
        }

        protected override Task<string?> RetryDescriptionWithAiAsync(
            string title, string markdown, string? culture, string previousDraft, string feedback)
        {
            RetryCalls++;
            return retryHandler != null
                ? retryHandler(title, markdown, culture, previousDraft, feedback)
                : Task.FromResult<string?>(null);
        }
    }

    private SqliteConnection _connection = null!;
    private DbContextOptions<SqliteTestContext> _dbOptions = null!;
    private IMemoryCache _cache = null!;

    [TestInitialize]
    public void Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        using var pragmaCmd = _connection.CreateCommand();
        pragmaCmd.CommandText = "PRAGMA foreign_keys = OFF;";
        pragmaCmd.ExecuteNonQuery();

        _dbOptions = new DbContextOptionsBuilder<SqliteTestContext>()
            .UseSqlite(_connection)
            .Options;

        _cache = new MemoryCache(new MemoryCacheOptions());

        using var db = new SqliteTestContext(_dbOptions);
        db.Database.EnsureCreated();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _connection.Close();
        _connection.Dispose();
    }

    private async Task<TestableGenerateSeoMetadataJob> CreateJobAsync(
        Func<string, string, string?, Task<string?>> generateHandler,
        Func<string, string, string?, string, string, Task<string?>>? retryHandler = null,
        string endpoint = "https://ollama.example.com/v1/chat/completions",
        string model = "qwen3")
    {
        await using (var seedDb = new SqliteTestContext(_dbOptions))
        {
            seedDb.GlobalSettings.Add(new GlobalSetting { Key = SettingsMap.OpenAiChatEndpoint, Value = endpoint });
            seedDb.GlobalSettings.Add(new GlobalSetting { Key = SettingsMap.OpenAiModel, Value = model });
            await seedDb.SaveChangesAsync();
        }

        var config = new ConfigurationBuilder().Build();
        var db = new SqliteTestContext(_dbOptions);
        var settings = new GlobalSettingsService(
            db, config, null!, _cache, new EphemeralDataProtectionProvider(), NullLogger<GlobalSettingsService>.Instance);

        return new TestableGenerateSeoMetadataJob(db, settings, generateHandler, retryHandler);
    }

    [TestMethod]
    public async Task ExecuteAsync_AiDisabled_ComputesDeterministicMetaDescription()
    {
        var job = await CreateJobAsync(
            (_, _, _) => Task.FromResult<string?>("Should not be called"),
            endpoint: "",
            model: "");

        var docId = Guid.NewGuid();
        await using (var db = new SqliteTestContext(_dbOptions))
        {
            db.MarkdownDocuments.Add(new MarkdownDocument
            {
                Id = docId,
                Title = "Deterministic Post",
                Content = "# Heading\n\nAnduinOS 2.1.0 brings GNOME 51 and improved installer reliability.",
                UserId = "u1",
                IsPublic = true,
                SourceCulture = "en-US",
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await job.ExecuteAsync();

        Assert.AreEqual(0, job.GenerateCalls);
        await using var verifyDb = new SqliteTestContext(_dbOptions);
        var saved = await verifyDb.MarkdownDocuments.FirstAsync(d => d.Id == docId);
        Assert.AreEqual("AnduinOS 2.1.0 brings GNOME 51 and improved installer reliability.", saved.MetaDescription);
        Assert.IsTrue(saved.LastSeoGeneratedAt > DateTime.MinValue);
    }

    [TestMethod]
    public async Task ExecuteAsync_AiEnabled_GeneratesForSourceAndLocalizedPosts()
    {
        var job = await CreateJobAsync((_, _, culture) => Task.FromResult<string?>(
            culture == "ja-JP"
                ? "AnduinOS 2.1.0はUbuntu 26.10とGNOME 51を搭載し、高速なデスクトップ体験を提供します。"
                : "AnduinOS 2.1.0 delivers Ubuntu 26.10, GNOME 51, and full Secure Boot support."));

        var docId = Guid.NewGuid();
        await using (var db = new SqliteTestContext(_dbOptions))
        {
            db.MarkdownDocuments.Add(new MarkdownDocument
            {
                Id = docId,
                Title = "AnduinOS 2.1.0",
                Content = "Release announcement.",
                UserId = "u1",
                IsPublic = true,
                SourceCulture = "en-US",
                UpdatedAt = DateTime.UtcNow
            });
            db.LocalizedDocuments.Add(new LocalizedDocument
            {
                DocumentId = docId,
                Culture = "ja-JP",
                LocalizedTitle = "AnduinOS 2.1.0 リリース",
                LocalizedContent = "リリースノート。",
                LastLocalizedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await job.ExecuteAsync();

        Assert.AreEqual(2, job.GenerateCalls);
        await using var verifyDb = new SqliteTestContext(_dbOptions);
        var doc = await verifyDb.MarkdownDocuments.FirstAsync(d => d.Id == docId);
        var loc = await verifyDb.LocalizedDocuments.FirstAsync(l => l.DocumentId == docId);
        Assert.Contains("Ubuntu 26.10", doc.MetaDescription!, StringComparison.Ordinal);
        Assert.Contains("GNOME 51", loc.MetaDescription!, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task ExecuteAsync_WrongScript_RetriesAndPersistsCorrectedCulture()
    {
        var job = await CreateJobAsync(
            generateHandler: (_, _, _) => Task.FromResult<string?>("English text mistakenly returned for Chinese post."),
            retryHandler: (_, _, _, _, _) => Task.FromResult<string?>("AnduinOS 2.1.0 正式发布，带来 GNOME 51 桌面与完整的安全启动支持。"));

        var docId = Guid.NewGuid();
        await using (var db = new SqliteTestContext(_dbOptions))
        {
            db.MarkdownDocuments.Add(new MarkdownDocument
            {
                Id = docId,
                Title = "AnduinOS 2.1.0",
                Content = "发布说明。",
                UserId = "u1",
                IsPublic = true,
                SourceCulture = "zh-CN",
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await job.ExecuteAsync();

        Assert.AreEqual(1, job.GenerateCalls);
        Assert.AreEqual(1, job.RetryCalls);
        await using var verifyDb = new SqliteTestContext(_dbOptions);
        var doc = await verifyDb.MarkdownDocuments.FirstAsync(d => d.Id == docId);
        Assert.AreEqual("AnduinOS 2.1.0 正式发布，带来 GNOME 51 桌面与完整的安全启动支持。", doc.MetaDescription);
    }

    [TestMethod]
    public async Task ExecuteAsync_TransientAiFailure_LeavesTimestampUntouchedForRetry()
    {
        var job = await CreateJobAsync((_, _, _) => Task.FromResult<string?>(null));

        var docId = Guid.NewGuid();
        await using (var db = new SqliteTestContext(_dbOptions))
        {
            db.MarkdownDocuments.Add(new MarkdownDocument
            {
                Id = docId,
                Title = "Flaky Run Post",
                Content = "Some markdown body.",
                UserId = "u1",
                IsPublic = true,
                SourceCulture = "en-US",
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await job.ExecuteAsync();

        await using var verifyDb = new SqliteTestContext(_dbOptions);
        var doc = await verifyDb.MarkdownDocuments.FirstAsync(d => d.Id == docId);
        Assert.IsNull(doc.MetaDescription);
        Assert.AreEqual(DateTime.MinValue, doc.LastSeoGeneratedAt);
    }

    [TestMethod]
    public async Task ExecuteAsync_OverLengthWithoutSentenceBreak_RetriesWithTighterConstraint()
    {
        var tooLong = new string('a', 190);
        var job = await CreateJobAsync(
            generateHandler: (_, _, _) => Task.FromResult<string?>(tooLong),
            retryHandler: (_, _, _, _, _) => Task.FromResult<string?>("Concise single-sentence meta description under the 150 character SEO limit."));

        var docId = Guid.NewGuid();
        await using (var db = new SqliteTestContext(_dbOptions))
        {
            db.MarkdownDocuments.Add(new MarkdownDocument
            {
                Id = docId,
                Title = "Long Draft Post",
                Content = "Body text.",
                UserId = "u1",
                IsPublic = true,
                SourceCulture = "en-US",
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await job.ExecuteAsync();

        Assert.AreEqual(1, job.RetryCalls);
        await using var verifyDb = new SqliteTestContext(_dbOptions);
        var doc = await verifyDb.MarkdownDocuments.FirstAsync(d => d.Id == docId);
        Assert.AreEqual("Concise single-sentence meta description under the 150 character SEO limit.", doc.MetaDescription);
    }
}
