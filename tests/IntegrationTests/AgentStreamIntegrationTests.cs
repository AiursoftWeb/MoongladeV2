using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Tests.IntegrationTests;

[TestClass]
public sealed class AgentStreamIntegrationTests : TestBase
{
    private async Task ResetAgentSettingsAsync()
    {
        if (Server is null) return;
        using var scope = Server.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, string.Empty);
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, string.Empty);
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, string.Empty);
        await settings.UpdateSettingAsync(SettingsMap.AllowAnonymousAgent, "True");
    }

    private HttpClient CreateFreshAnonymousClient()
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = false
        };
        return new HttpClient(handler) { BaseAddress = Http.BaseAddress };
    }

    private static async Task<string> GetAntiCsrfTokenAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        var match = Regex.Match(html,
            @"<input name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)"" />");
        Assert.IsTrue(match.Success, $"Could not find anti-CSRF token on {url}");
        return match.Groups[1].Value;
    }

    [TestMethod]
    public async Task StreamEndpoint_PushesToolProgressAndTokenDeltas_ThenCompletesWithVerifiedCitations()
    {
        var postKey = $"BlogSse{Guid.NewGuid():N}";
        var seededPostId = Guid.NewGuid();
        var step = 0;
        var streamOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var providerBuilder = WebApplication.CreateSlimBuilder();
        providerBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var provider = providerBuilder.Build();
        provider.MapPost("/v1/chat/completions", async ctx =>
        {
            var currentStep = Interlocked.Increment(ref step);
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";

            if (currentStep == 1)
            {
                await streamOpened.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var argsJson = JsonSerializer.Serialize(new { query = postKey });
                var escapedArgs = JsonSerializer.Serialize(argsJson);
                await ctx.Response.WriteAsync(
                    $"data: {{\"choices\":[{{\"delta\":{{\"tool_calls\":[{{\"index\":0,\"id\":\"call_blog_1\",\"type\":\"function\",\"function\":{{\"name\":\"search_posts\",\"arguments\":{escapedArgs}}}}}]}},\"finish_reason\":null}}]}}\n\n");
                await ctx.Response.WriteAsync(
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"tool_calls\"}]}\n\n");
                await ctx.Response.WriteAsync("data: [DONE]\n\n");
                await ctx.Response.Body.FlushAsync();
                return;
            }

            await ctx.Response.WriteAsync(
                "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\",\"content\":\"This blog post covers **SSE\"},\"finish_reason\":null}]}\n\n");
            await ctx.Response.Body.FlushAsync();
            await Task.Delay(30);
            await ctx.Response.WriteAsync(
                "data: {\"choices\":[{\"delta\":{\"content\":\" streaming** [D1].\"},\"finish_reason\":null}]}\n\n");
            await ctx.Response.WriteAsync(
                "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n");
            await ctx.Response.WriteAsync("data: [DONE]\n\n");
            await ctx.Response.Body.FlushAsync();
        });
        await provider.StartAsync();

        try
        {
            using (var scope = Server!.Services.CreateScope())
            {
                var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, $"{provider.Urls.Single()}/v1/chat/completions");
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, "sse-blog-model");
                await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, string.Empty);
                await settings.UpdateSettingAsync(SettingsMap.AllowAnonymousAgent, "True");

                var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                var admin = await db.Users.FirstAsync();
                db.MarkdownDocuments.Add(new MarkdownDocument
                {
                    Id = seededPostId,
                    UserId = admin.Id,
                    Title = $"{postKey} Guide",
                    Slug = $"{postKey.ToLowerInvariant()}-guide",
                    CreationTime = DateTime.UtcNow,
                    SlugDate = DateTime.UtcNow,
                    Tags = "sse,blog",
                    Content = $"# {postKey}\n\nThis blog post covers SSE streaming.",
                    IsPublic = true
                });
                await db.SaveChangesAsync();
            }

            await LoginAsAdmin();
            using var visitorB = CreateFreshAnonymousClient();

            var csrf = await GetAntiCsrfTokenAsync(Http, "/Agent");
            using var sendReq = new HttpRequestMessage(HttpMethod.Post, "/Agent/SendMessage");
            sendReq.Content = JsonContent.Create(new { Message = $"What does {postKey} cover?", ConversationId = (Guid?)null });
            sendReq.Headers.Add("RequestVerificationToken", csrf);
            var sendResp = await Http.SendAsync(sendReq);
            Assert.AreEqual(HttpStatusCode.OK, sendResp.StatusCode);

            using var sendDoc = JsonDocument.Parse(await sendResp.Content.ReadAsStringAsync());
            var conversationId = sendDoc.RootElement.GetProperty("ConversationId").GetGuid();

            var idorResp = await visitorB.GetAsync($"/Agent/Stream?conversationId={conversationId}");
            Assert.AreEqual(HttpStatusCode.NotFound, idorResp.StatusCode);

            using var streamReq = new HttpRequestMessage(HttpMethod.Get, $"/Agent/Stream?conversationId={conversationId}");
            using var streamResp = await Http.SendAsync(streamReq, HttpCompletionOption.ResponseHeadersRead);
            Assert.AreEqual(HttpStatusCode.OK, streamResp.StatusCode);
            Assert.AreEqual("text/event-stream", streamResp.Content.Headers.ContentType?.MediaType);
            Assert.IsTrue(streamResp.Headers.TryGetValues("X-Accel-Buffering", out var buffering) && buffering.Contains("no"));

            streamOpened.TrySetResult();

            var events = new List<(string EventName, string Data)>();
            await using var bodyStream = await streamResp.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(bodyStream, Encoding.UTF8);
            string? currentEvent = null;
            using var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (await reader.ReadLineAsync(readTimeout.Token) is { } line)
            {
                if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    currentEvent = line[6..].Trim();
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal) && currentEvent is not null)
                {
                    events.Add((currentEvent, line[5..].Trim()));
                    currentEvent = null;
                }
            }

            var deltas = events.Where(e => e.EventName == "delta")
                .Select(e => JsonDocument.Parse(e.Data).RootElement)
                .ToList();
            var snapshots = events.Where(e => e.EventName == "snapshot")
                .Select(e => JsonDocument.Parse(e.Data).RootElement)
                .ToList();

            var streamedFinal = string.Concat(deltas
                .Where(d => d.TryGetProperty("Text", out var t) && t.ValueKind == JsonValueKind.String)
                .Select(d => d.GetProperty("Text").GetString()));
            Assert.Contains("This blog post covers **SSE", streamedFinal);
            Assert.Contains(" streaming** [D1].", streamedFinal);

            var finalSnapshot = snapshots.Last();
            Assert.AreEqual("Completed", finalSnapshot.GetProperty("State").GetString());
            var assistantMsg = finalSnapshot.GetProperty("Messages").EnumerateArray().Last();
            Assert.AreEqual("This blog post covers **SSE streaming** [D1].", assistantMsg.GetProperty("Content").GetString());
            Assert.AreEqual(1, assistantMsg.GetProperty("Citations").GetArrayLength());
            Assert.AreEqual("[D1]", assistantMsg.GetProperty("Citations")[0].GetProperty("Label").GetString());
        }
        finally
        {
            streamOpened.TrySetResult();
            if (Server is not null)
            {
                using var scope = Server.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
                var seeded = await db.MarkdownDocuments.FindAsync(seededPostId);
                if (seeded is not null)
                {
                    db.MarkdownDocuments.Remove(seeded);
                    await db.SaveChangesAsync();
                }
            }
            await ResetAgentSettingsAsync();
        }
    }

    [TestMethod]
    public async Task StreamEndpoint_Returns401WhenAnonymousAccessDisabled()
    {
        try
        {
            using (var scope = Server!.Services.CreateScope())
            {
                var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
                await settings.UpdateSettingAsync(SettingsMap.AllowAnonymousAgent, "False");
            }

            using var anon = CreateFreshAnonymousClient();
            var resp = await anon.GetAsync($"/Agent/Stream?conversationId={Guid.NewGuid()}");
            Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
        }
        finally
        {
            await ResetAgentSettingsAsync();
        }
    }
}
