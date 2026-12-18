using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using FoundryVoiceAgent;

public sealed class VoiceBridgeTests
{
    [Theory]
    [InlineData("s1", "completed")]
    [InlineData("forged", "unavailable")]
    public async Task Search_cites_only_current_evidence_after_matching_playback(string selectedId, string expected)
    {
        await using var scenario = new Scenario();
        await scenario.ReadyAsync();
        await scenario.QuestionAsync();
        scenario.Service.Push("""{"type":"response.created","response":{"id":"choose"}}""");
        scenario.Service.Push("""{"type":"response.done","response":{"id":"choose","status":"completed","output":[{"type":"function_call","name":"search_web","call_id":"c1","arguments":"{\"query\":\"current news\"}"}]}}""");
        Assert.Equal("none", (await scenario.CommandAsync("response.create")).Get("response").Text("tool_choice"));
        var tool = await scenario.UiAsync("tool_activity", item => item.Text("state") == "completed");
        Assert.Equal(12.5, tool.Get("duration_ms").GetDouble());

        scenario.Service.Push("""{"type":"response.created","response":{"id":"answer"}}""");
        scenario.Service.Push("""{"type":"response.output_audio.delta","response_id":"answer","item_id":"a1","content_index":0,"delta":"AAA="}""");
        scenario.Service.Push("""{"type":"response.done","response":{"id":"answer","status":"completed","output":[]}}""");
        await scenario.UiAsync("playback_end");
        Assert.False(scenario.Service.Commands.Reader.TryRead(out _));

        scenario.Browser.Push("""{"type":"playback_complete","turn":1,"response_id":"stale","outcome":"played"}""");
        scenario.Browser.Push("""{"type":"mute","muted":true}""");
        await scenario.UiAsync("muted");
        Assert.Equal("input_audio_buffer.clear", (await scenario.CommandAsync()).Text("type"));

        scenario.Browser.Push("""{"type":"playback_complete","turn":1,"response_id":"answer","outcome":"played"}""");
        var request = (await scenario.CommandAsync("response.create")).Get("response");
        Assert.Equal("required", request.Text("tool_choice"));
        Assert.Equal("cite_sources", request.Get("tools")[0].Text("name"));
        Assert.Equal("text", request.Get("output_modalities")[0].GetString());
        scenario.Service.Push("""{"type":"response.created","response":{"id":"cite"}}""");
        scenario.Service.Push(JsonSerializer.Serialize(new
        {
            type = "response.done",
            response = new
            {
                id = "cite", status = "completed",
                output = new[] { new { type = "function_call", name = "cite_sources", call_id = "c2",
                    arguments = JsonSerializer.Serialize(new { source_ids = new[] { selectedId } }) } }
            }
        }));
        var citations = await scenario.UiAsync("citations", item => item.Text("state") == expected);
        Assert.Equal(expected == "completed" ? 1 : 0, citations.Get("sources").GetArrayLength());
        Assert.DoesNotContain("private excerpt", citations.GetRawText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Overlapping_barge_in_truncates_after_both_first_receipt_and_response_done(bool receiptFirst)
    {
        await using var scenario = new Scenario();
        await scenario.ReadyAsync();
        await scenario.QuestionAsync();
        scenario.Service.Push("""{"type":"response.created","response":{"id":"direct"}}""");
        scenario.Service.Push(Audio("tail", 100));
        await scenario.UiAsync("audio");
        scenario.Service.Push(Audio("partial", 100));
        await scenario.UiAsync("audio");
        scenario.Service.Push(Audio("fully_heard", 100));
        await scenario.UiAsync("audio");
        scenario.Service.Push("""{"type":"input_audio_buffer.speech_started","item_id":"speech"}""");
        Assert.Equal("direct", (await scenario.CommandAsync("response.cancel")).Text("response_id"));
        await scenario.UiAsync("interrupt");
        scenario.Browser.Push("""{"type":"text","text":"Newest question"}""");
        await scenario.UiAsync("interrupt", item => item.Number("turn") == 3);
        Assert.Equal("conversation.item.create", (await scenario.CommandAsync()).Text("type"));

        if (receiptFirst)
        {
            Receipt();
            scenario.Browser.Push("""{"type":"mute","muted":false}""");
            Assert.Equal("input_audio_buffer.clear", (await scenario.CommandAsync()).Text("type"));
            EndResponse();
        }
        else
        {
            EndResponse();
            scenario.Service.Push("""{"type":"conversation.item.input_audio_transcription.completed","item_id":"speech","transcript":"Earlier question"}""");
            var delayed = await scenario.UiAsync("transcript", item => item.Text("id") == "speech");
            Assert.Equal(2, delayed.Number("turn"));
            Assert.True(delayed.Get("final").GetBoolean());
            Assert.False(scenario.Service.Commands.Reader.TryRead(out _));
            Receipt();
        }

        var actual = new Dictionary<string, int>();
        for (int i = 0; i < 3; i++)
        {
            var truncated = await scenario.CommandAsync();
            Assert.Equal("conversation.item.truncate", truncated.Text("type"));
            actual.Add(Assert.IsType<string>(truncated.Text("item_id")), truncated.Number("audio_end_ms"));
        }
        Assert.Equal(100, actual["tail"]);
        Assert.Equal(27, actual["partial"]);
        Assert.Equal(0, actual["late_item"]);
        var nextResponse = await scenario.CommandAsync();
        Assert.Equal("response.create", nextResponse.Text("type"));
        Assert.Equal("request_t3_Choose", nextResponse.Text("event_id"));
        while (scenario.Ui.Reader.TryRead(out var next))
            Assert.NotEqual("audio", next.Text("type"));

        void Receipt()
        {
            scenario.Browser.Push("""
                {"type":"playback","turn":2,"items":[
                    {"item_id":"tail","content_index":0,"audio_end_ms":100},
                    {"item_id":"partial","content_index":0,"audio_end_ms":27},
                    {"item_id":"fully_heard","content_index":0,"audio_end_ms":100},
                    {"item_id":"forged","content_index":0,"audio_end_ms":100}]}
                """);
            scenario.Browser.Push("""{"type":"playback","turn":3,"items":[]}""");
        }

        void EndResponse()
        {
            scenario.Service.Push(Audio("tail", 50));
            scenario.Service.Push(Audio("late_item", 20));
            scenario.Service.Push("""{"type":"response.done","response":{"id":"direct","status":"cancelled","output":[]}}""");
        }

        static string Audio(string item, int durationMs) => JsonSerializer.Serialize(new
        {
            type = "response.output_audio.delta", response_id = "direct", item_id = item, content_index = 0,
            delta = Convert.ToBase64String(new byte[48 * durationMs])
        });
    }

    [Fact]
    public async Task Direct_answer_does_not_dispatch_tools_or_cite()
    {
        await using var scenario = new Scenario();
        await scenario.ReadyAsync();
        await scenario.QuestionAsync();
        scenario.Service.Push("""{"type":"response.created","response":{"id":"direct"}}""");
        scenario.Service.Push("""{"type":"response.output_audio.delta","response_id":"direct","item_id":"a1","content_index":0,"delta":"AAA="}""");
        scenario.Service.Push("""{"type":"response.done","response":{"id":"direct","status":"completed","output":[]}}""");
        Assert.Equal("not_searched", (await scenario.UiAsync("answer")).Text("citation_state"));
        await scenario.UiAsync("playback_end");
        scenario.Browser.Push("""{"type":"playback_complete","turn":1,"response_id":"direct","outcome":"played"}""");
        scenario.Browser.Push("""{"type":"mute","muted":true}""");
        await scenario.UiAsync("muted");
        Assert.Equal("input_audio_buffer.clear", (await scenario.CommandAsync()).Text("type"));
        Assert.Equal(0, scenario.Search.Count);
    }

    private sealed class Scenario : IAsyncDisposable
    {
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        private readonly Task run;
        public BrowserSocket Browser { get; } = new();
        public FakeVoice Service { get; } = new();
        public FakeSearch Search { get; } = new();
        public Channel<JsonElement> Ui { get; } = Channel.CreateUnbounded<JsonElement>();

        public Scenario()
        {
            var bridge = new VoiceBridge(Service, Search,
                (message, ct) => Ui.Writer.WriteAsync(JsonSerializer.SerializeToElement(message, Wire.Json), ct).AsTask());
            run = bridge.RunAsync(Browser, timeout.Token);
        }

        public async Task ReadyAsync()
        {
            Service.Push("""
                {"type":"session.updated","session":{"model":"gpt-realtime-1.5","audio":{
                "input":{"format":{"type":"audio/pcm","rate":24000},"turn_detection":{"create_response":false,"interrupt_response":false}},
                "output":{"format":{"type":"audio/pcm","rate":24000}}},"tools":[{"name":"search_web"},{"name":"cite_sources"}]}}
                """);
            await UiAsync("ready");
        }

        public async Task QuestionAsync()
        {
            Browser.Push("""{"type":"text","text":"What is new?"}""");
            await UiAsync("interrupt");
            Browser.Push("""{"type":"playback","turn":1,"items":[]}""");
            Assert.Equal("auto", (await CommandAsync("response.create")).Get("response").Text("tool_choice"));
        }

        public async Task<JsonElement> CommandAsync(string? type = null) =>
            await FindAsync(Service.Commands.Reader, item => type is null || item.Text("type") == type);
        public async Task<JsonElement> UiAsync(string type, Func<JsonElement, bool>? extra = null) =>
            await FindAsync(Ui.Reader, item => item.Text("type") == type && (extra is null || extra(item)));
        private async Task<JsonElement> FindAsync(ChannelReader<JsonElement> reader, Func<JsonElement, bool> predicate)
        {
            while (true)
            {
                var item = await reader.ReadAsync(timeout.Token);
                if (predicate(item))
                    return item;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Browser.Push("""{"type":"end"}""");
            try { await run; }
            finally { timeout.Dispose(); Browser.Dispose(); Service.Dispose(); }
        }
    }

    private sealed class FakeSearch : IWebIqClient
    {
        public int Count { get; private set; }
        public Task<WebIqResult> SearchAsync(string query, CancellationToken ct)
        {
            Count++;
            return Task.FromResult(new WebIqResult([new Source("s1", "Story", "https://example.com/news", "private excerpt")], 12.5));
        }
    }

    private sealed class FakeVoice : IVoiceSession
    {
        private readonly Channel<JsonElement> events = Channel.CreateUnbounded<JsonElement>();
        public Channel<JsonElement> Commands { get; } = Channel.CreateUnbounded<JsonElement>();
        public void Push(string json) => events.Writer.TryWrite(JsonSerializer.Deserialize<JsonElement>(json));
        public IAsyncEnumerable<JsonElement> ReadAsync(CancellationToken ct) => events.Reader.ReadAllAsync(ct);
        public Task SendAsync(object command, CancellationToken ct) =>
            Commands.Writer.WriteAsync(JsonSerializer.SerializeToElement(command, Wire.Json), ct).AsTask();
        public void Dispose() => events.Writer.TryComplete();
    }

    private sealed class BrowserSocket : WebSocket
    {
        private readonly Channel<string> frames = Channel.CreateUnbounded<string>();
        public void Push(string message) => frames.Writer.TryWrite(message);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(await frames.Reader.ReadAsync(ct));
            bytes.CopyTo(buffer.AsSpan());
            return new(bytes.Length, WebSocketMessageType.Text, true);
        }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken ct) => throw new NotSupportedException();
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken ct) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken ct) => Task.CompletedTask;
        public override void Abort() => frames.Writer.TryComplete();
        public override void Dispose() => Abort();
    }
}
