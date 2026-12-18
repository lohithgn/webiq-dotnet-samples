using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace FoundryVoiceAgent.Components;

public partial class Voice
{
    private static readonly (string Label, string Question)[] Suggestions =
    [
        ("AI headlines", "What are the most significant AI announcements from the last two days?"),
        ("Space today", "Can you summarize the top space news today?"),
        ("Clean energy this week", "What clean energy developments should I know about this week?")
    ];

    private const string DefaultSourceStatus = "The agent decides whether to look up live sources.";
    private ElementReference _root;
    private ElementReference _transcript;
    private IJSObjectReference? _module;
    private IJSObjectReference? _client;
    private DotNetObjectReference<Voice>? _self;
    private readonly List<Message> _messages = [];
    private readonly List<ToolCall> _activity = [];
    private IReadOnlyList<Source> _sources = [];
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private string _sourceStatus = DefaultSourceStatus;
    private string _question = "";
    private string _state = "idle";
    private string? _setup;
    private string? _error;
    private string? _model;
    private int _seconds;
    private int _generation;
    private int _turn;
    private bool _configured;
    private bool _speech;
    private bool _muted;
    private bool _diagnostics;
    private bool _scroll;
    private bool _disposed;

    private bool Connected => _state is "listening" or "thinking" or "searching" or "speaking";
    private bool CanAsk => _configured && _client is not null && _state != "connecting";
    private string Clock => Connected ? $"{_seconds / 60}:{_seconds % 60:00} / 10:00 · Not recording" : "Not recording";
    private string StateLabel => _state switch
    {
        "connecting" => "Connecting…",
        "listening" => !_speech ? "Text mode ready" : _muted ? "Microphone muted" : "Listening",
        "thinking" => "Preparing a response",
        "searching" => "Searching Web IQ",
        "speaking" => "Speaking",
        "error" => "Disconnected",
        _ => "Session offline"
    };
    private string Caption => _state switch
    {
        "connecting" => _speech ? "Preparing audio and connecting to Foundry." : "Opening a text session with voice playback.",
        "idle" or "error" => "Start a voice session or ask a question below.",
        _ when !string.IsNullOrWhiteSpace(_model) => $"Connected to {_model}",
        _ => "Connected to the voice agent."
    };

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            try
            {
                var module = await JS.InvokeAsync<IJSObjectReference>("import", "./voice-session.js");
                if (_disposed)
                {
                    await module.DisposeAsync();
                    return;
                }
                _module = module;
                _self = DotNetObjectReference.Create(this);
                var client = await module.InvokeAsync<IJSObjectReference>("createClient", _root, _transcript, _self);
                if (_disposed)
                {
                    await client.InvokeVoidAsync("dispose");
                    await client.DisposeAsync();
                    return;
                }
                _client = client;
                var health = await client.InvokeAsync<JsonElement>("health");
                if (_disposed)
                    return;
                _configured = Flag(health, "configured");
                _setup = _configured ? null : Field(health, "error", 500) ?? "Configure the sample server before starting a session.";
                StateHasChanged();
            }
            catch (JSDisconnectedException) { }
            catch (JSException)
            {
                if (!_disposed)
                {
                    _setup = "The voice client could not load. Refresh the page to try again.";
                    StateHasChanged();
                }
            }
        }
        else if (_scroll && !_disposed && _client is not null)
        {
            _scroll = false;
            try { await _client.InvokeVoidAsync("scroll"); }
            catch (JSDisconnectedException) { }
        }
    }

    private Task StartSpeechAsync() => StartAsync(true, null);

    private async Task SubmitAsync()
    {
        var question = _question.Trim();
        if (!CanAsk || question.Length == 0)
            return;
        _question = "";
        await AskAsync(question);
    }

    private Task AskAsync(string question) => !CanAsk ? Task.CompletedTask
        : Connected ? CommandAsync("ask", question)
        : StartAsync(false, question);

    private async Task StartAsync(bool speech, string? question)
    {
        if (!CanAsk)
            return;
        _speech = speech;
        _muted = false;
        _seconds = 0;
        _turn = 0;
        _model = null;
        _error = null;
        _sources = [];
        _selected.Clear();
        _sourceStatus = DefaultSourceStatus;
        _state = "connecting";
        await CommandAsync("start", speech, question);
    }

    private Task MuteAsync() => CommandAsync("mute");
    private Task InterruptAsync() => CommandAsync("interrupt");
    private Task EndAsync() => CommandAsync("end");

    private async Task CommandAsync(string method, params object?[] args)
    {
        if (_client is null || _disposed)
            return;
        try { await _client.InvokeVoidAsync(method, args); }
        catch (JSDisconnectedException) { }
        catch (JSException)
        {
            if (!_disposed)
            {
                _error = "The browser could not perform that voice action.";
                _state = "error";
            }
        }
    }

    [JSInvokable]
    public Task ReceiveVoiceEvents(int generation, JsonElement[] events) => InvokeAsync(() =>
    {
        if (_disposed || generation < _generation)
            return;
        _generation = generation;
        foreach (var item in events)
            HandleEvent(item);
        StateHasChanged();
    });

    private void HandleEvent(JsonElement item)
    {
        var turn = Number(item, "turn", _turn);
        var id = Field(item, "id", 200);
        switch (Field(item, "type"))
        {
            case "ready":
                _diagnostics = Flag(item, "performance_logging");
                _state = "listening";
                _model = Field(item, "model", 100);
                break;
            case "state":
                var next = Field(item, "state");
                if (next is "listening" or "thinking" or "searching" or "speaking")
                    _state = next;
                if (_state == "searching")
                    _sourceStatus = "Looking up live evidence…";
                break;
            case "clock":
                _seconds = Number(item, "seconds", _seconds);
                break;
            case "error":
                _error = Field(item, "message", 500) ?? "The voice session encountered an error.";
                break;
            case "closed":
                _state = Flag(item, "failed") ? "error" : "idle";
                _muted = false;
                ClosePending("disconnected", int.MaxValue);
                break;
            case "muted":
                _muted = Flag(item, "muted");
                break;
            case "interrupt":
                _turn = turn;
                _sources = [];
                _selected.Clear();
                _sourceStatus = DefaultSourceStatus;
                ClosePending("cancelled", turn);
                if (Flag(item, "had_audio") && _messages.LastOrDefault(m => m.Generation == _generation && m.Role == "assistant" && m.Turn < turn) is { } interrupted)
                    interrupted.Interrupted = true;
                break;
            case "transcript" when id is not null:
                var role = Field(item, "role");
                bool final = Flag(item, "final");
                if (role is not ("user" or "assistant") || turn < _turn && (role != "user" || !final))
                    break;
                var message = GetMessage(id, role, turn);
                var text = Field(item, "text", 16000) ?? "";
                if (final)
                    message.Text = text;
                else if (message.Text.Length < 16000)
                    message.Text += text[..Math.Min(text.Length, 16000 - message.Text.Length)];
                break;
            case "answer" when id is not null && turn >= _turn:
                var answer = GetMessage(id, "assistant", turn);
                UpdateReferences(answer, Field(item, "citation_state") ?? "unavailable", ReadSources(item));
                break;
            case "citations" when id is not null && turn >= _turn:
                if (_messages.FindLast(m => m.Generation == _generation && m.Turn == turn && m.Id == id && m.Role == "assistant") is { } cited &&
                    cited.CitationState is "pending" or "selecting")
                    UpdateReferences(cited, Field(item, "state") ?? "unavailable", ReadSources(item));
                break;
            case "evidence" when turn >= _turn:
                _sources = ReadSources(item);
                _sourceStatus = _sources.Count > 0 ? "Evidence retrieved. Selected references follow playback." : "The search did not return usable evidence.";
                break;
            case "search" when turn >= _turn:
                _sourceStatus = "Looking up live evidence…";
                break;
            case "tool_activity":
                UpdateActivity(item, turn);
                break;
        }
    }

    private Message GetMessage(string id, string role, int turn)
    {
        _scroll = true;
        var message = _messages.FindLast(m => m.Generation == _generation && m.Id == id && m.Role == role && m.Turn == turn);
        if (message is not null)
            return message;
        message = new(_generation, id, role, turn);
        var next = _messages.FindIndex(m => m.Generation == _generation &&
            (m.Turn > turn || m.Turn == turn && role == "user" && m.Role == "assistant"));
        if (next < 0)
            _messages.Add(message);
        else
            _messages.Insert(next, message);
        if (_messages.Count > 80)
            _messages.RemoveAt(0);
        return message;
    }

    private void UpdateReferences(Message message, string state, IReadOnlyList<Source> sources)
    {
        message.CitationState = state;
        if (state == "completed" && sources.Count > 0)
        {
            message.Sources = sources;
            if (_sources.Count == 0)
                _sources = sources;
            _selected.Clear();
            _selected.UnionWith(sources.Select(source => source.Id));
            _sourceStatus = "Showing references selected by the agent for this answer.";
        }
        else
        {
            if (state == "pending" && sources.Count > 0)
                _sources = sources;
            _sourceStatus = CitationLabel(state) ?? DefaultSourceStatus;
        }
        _scroll = true;
    }

    private void UpdateActivity(JsonElement item, int turn)
    {
        var state = Field(item, "state");
        var id = Field(item, "call_id", 200);
        var tool = Field(item, "tool", 80);
        if (turn < _turn || id is null || tool is null || state is null)
            return;
        var call = _activity.Find(entry => entry.Generation == _generation && entry.Id == id);
        if (call is not null && (call.Turn != turn || !IsRunning(call.State)))
            return;
        if (call is null)
        {
            call = new(_generation, id, turn, tool);
            _activity.Insert(0, call);
            if (_activity.Count > 8)
                _activity.RemoveAt(_activity.Count - 1);
        }
        call.State = state;
        call.Query = Field(item, "query", 350) ?? call.Query;
        call.TimingKind = Field(item, "timing_kind", 80) ?? call.TimingKind;
        var duration = Property(item, "duration_ms");
        call.DurationMs = duration.ValueKind == JsonValueKind.Number && duration.TryGetDouble(out var ms) && double.IsFinite(ms) && ms >= 0 ? ms : null;
        call.SourceCount = Number(item, "source_count", -1);
    }

    private void ClosePending(string state, int beforeTurn)
    {
        foreach (var call in _activity.Where(call => call.Generation == _generation && call.Turn < beforeTurn && IsRunning(call.State)))
        {
            call.State = state;
            call.DurationMs = null;
            call.SourceCount = -1;
        }
        foreach (var message in _messages.Where(m => m.Generation == _generation && m.Turn < beforeTurn && m.CitationState is "pending" or "selecting"))
            message.CitationState = "cancelled";
        if (beforeTurn == int.MaxValue)
            _sourceStatus = _sources.Count > 0 ? "Sources from the previous session." : DefaultSourceStatus;
    }

    private static IReadOnlyList<Source> ReadSources(JsonElement item)
    {
        var value = Property(item, "sources");
        if (value.ValueKind != JsonValueKind.Array)
            return [];
        var sources = new List<Source>();
        foreach (var entry in value.EnumerateArray().Take(5))
        {
            var raw = Field(entry, "url", 2048);
            var title = Field(entry, "title", 400);
            if (title is null || !Uri.TryCreate(raw, UriKind.Absolute, out var url) ||
                url.Scheme is not ("http" or "https") || url.Host.Length == 0 || url.UserInfo.Length != 0)
                continue;
            sources.Add(new(Field(entry, "id", 100) ?? url.AbsoluteUri, title, url.AbsoluteUri, url.IdnHost,
                Field(entry, "publisher", 160), Field(entry, "published_at"), Field(entry, "updated_at"), Field(entry, "crawled_at")));
        }
        return sources;
    }

    private static string? CitationLabel(string? state) => state switch
    {
        "pending" => "References will follow audio playback.",
        "selecting" => "The agent is selecting references.",
        "not_searched" => "No live search was used for this answer.",
        "failed" => "Reference selection failed.",
        "unavailable" => "No references available for this answer.",
        "cancelled" => "Reference selection cancelled.",
        _ => null
    };

    private static string? DateLabel(Source source)
    {
        foreach (var (label, value) in new[] { ("Published", source.Published), ("Updated", source.Updated), ("Crawled", source.Crawled) })
            if (value is { Length: >= 10 } && DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return $"{label} {date:MMM d, yyyy}";
        return null;
    }

    private static bool IsRunning(string state) => state is "running" or "started" or "dispatched";
    private static string ActivityLabel(string state) => state switch
    {
        "running" or "started" or "dispatched" => "Running",
        "completed" or "succeeded" => "Completed",
        "cancelled" => "Cancelled",
        "disconnected" => "Disconnected; final timing unavailable",
        "failed" => "Failed",
        _ => state
    };
    private static string ToolName(string tool) => tool switch { "webiq.auto" or "webiq_auto" => "Web IQ Auto", "cite_sources" => "Select citations", _ => tool };
    private static string Duration(double? duration) => duration is null ? "—" : duration < 0.1 ? "<0.1 ms" : $"{duration:0.0} ms";
    private static string TimingSuffix(ToolCall call) =>
        (call.TimingKind switch
        {
            "auto_round_trip" or "webiq_round_trip" => " · Search round trip",
            "local_citation_validation" or "citation_validation" or "local_validation" => " · Citation validation",
            _ => ""
        }) + (call.SourceCount >= 0 ? $" · {call.SourceCount} source(s)" : "");

    private static JsonElement Property(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value : default;
    private static bool Flag(JsonElement item, string key) => Property(item, key).ValueKind == JsonValueKind.True;
    private static int Number(JsonElement item, string key, int fallback) =>
        Property(item, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : fallback;
    private static string? Field(JsonElement item, string key, int maxLength = 100) =>
        Property(item, key) is { ValueKind: JsonValueKind.String } value && value.GetString() is { } text
            ? text[..Math.Min(maxLength, text.Length)] : null;

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        try
        {
            if (_client is not null)
            {
                await _client.InvokeVoidAsync("dispose");
                await _client.DisposeAsync();
            }
            if (_module is not null)
                await _module.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        finally { _self?.Dispose(); }
    }

    private sealed record Source(string Id, string Title, string Url, string Domain, string? Publisher,
        string? Published, string? Updated, string? Crawled);

    private sealed class Message(int generation, string id, string role, int turn)
    {
        public int Generation { get; } = generation;
        public string Id { get; } = id;
        public string Role { get; } = role;
        public int Turn { get; } = turn;
        public string Text { get; set; } = "";
        public string? CitationState { get; set; }
        public bool Interrupted { get; set; }
        public IReadOnlyList<Source> Sources { get; set; } = [];
    }

    private sealed class ToolCall(int generation, string id, int turn, string tool)
    {
        public int Generation { get; } = generation;
        public string Id { get; } = id;
        public int Turn { get; } = turn;
        public string Tool { get; } = tool;
        public string State { get; set; } = "";
        public string? Query { get; set; }
        public string? TimingKind { get; set; }
        public double? DurationMs { get; set; }
        public int SourceCount { get; set; }
    }
}
