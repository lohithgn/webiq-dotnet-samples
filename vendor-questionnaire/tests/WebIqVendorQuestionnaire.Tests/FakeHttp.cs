// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace WebIqVendorQuestionnaire.Tests;

internal sealed class FakeHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);

    internal static HttpResponseMessage Reply(int status, object? body = null) =>
        new((HttpStatusCode)status) { Content = body is null ? new StringContent("") : JsonContent.Create(body) };

    internal static HttpResponseMessage Page(string content = "Synthetic passage.", string title = "Trust") =>
        Reply(200, new { title, content });

    internal static async Task<BrowseRequest> ReadPayloadAsync(HttpRequestMessage request, CancellationToken token)
    {
        Assert.NotNull(request.Content);
        var json = await request.Content.ReadAsStringAsync(token);
        return Assert.IsType<BrowseRequest>(JsonSerializer.Deserialize<BrowseRequest>(json));
    }

    internal sealed record Request(HttpMethod Method, string Url, string Key, string Accept, string ContentType, string Body);

    internal sealed class Script : IDisposable
    {
        internal static readonly DateTimeOffset Now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
        private readonly HttpClient http;

        internal Script(Func<HttpResponseMessage>[] replies, TimeSpan? minInterval = null, string key = "test-key")
        {
            Queue<Func<HttpResponseMessage>> pending = new(replies);
            http = new HttpClient(new FakeHttp(async (request, token) =>
            {
                Assert.NotNull(request.Content);
                Requests.Add(new Request(request.Method, request.RequestUri?.AbsoluteUri ?? "",
                    Assert.Single(request.Headers.GetValues("x-apikey")), request.Headers.Accept.ToString(),
                    request.Content.Headers.ContentType?.ToString() ?? "", await request.Content.ReadAsStringAsync(token)));
                Assert.NotEmpty(pending);
                return pending.Dequeue()();
            }));
            Client = new BrowseClient(key, http, minInterval ?? TimeSpan.Zero, new FixedTimeProvider(),
                (delay, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    Delays.Add(delay);
                    return Task.CompletedTask;
                });
        }

        internal BrowseClient Client { get; }
        internal List<Request> Requests { get; } = [];
        internal List<TimeSpan> Delays { get; } = [];

        public void Dispose() => http.Dispose();

        private sealed class FixedTimeProvider : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => Now;
        }
    }

    internal static HttpResponseMessage Raw(int status, string body) =>
        new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
