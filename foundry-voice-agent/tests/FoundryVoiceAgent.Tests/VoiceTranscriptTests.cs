using System.Text.Json;
using FoundryVoiceAgent.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

public sealed class VoiceTranscriptTests
{
    [Fact]
    public async Task Delayed_final_user_speech_renders_in_its_turn_without_restoring_stale_assistant_text()
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new StaticHtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());

        string html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = new Voice();
            var render = renderer.BeginRenderingComponent(component, ParameterView.Empty);
            await render.QuiescenceTask;
            await component.ReceiveVoiceEvents(1, JsonSerializer.Deserialize<JsonElement[]>("""
                [
                    {"type":"interrupt","turn":1},
                    {"type":"transcript","turn":1,"id":"a1","role":"assistant","text":"Earlier answer","final":true},
                    {"type":"interrupt","turn":2},
                    {"type":"transcript","turn":2,"id":"q2","role":"user","text":"Current question","final":true},
                    {"type":"transcript","turn":1,"id":"q1","role":"user","text":"Earlier question","final":true},
                    {"type":"transcript","turn":1,"id":"a1","role":"assistant","text":"Stale assistant text","final":true},
                    {"type":"transcript","turn":1,"id":"q1","role":"user","text":"Stale partial text","final":false}
                ]
                """) ?? throw new InvalidOperationException("Expected transcript test events."));
            return render.ToHtmlString();
        });

        Assert.DoesNotContain("Stale assistant text", html);
        Assert.DoesNotContain("Stale partial text", html);
        Assert.Contains("Earlier question", html);
        Assert.Contains("Earlier answer", html);
        Assert.Contains("Current question", html);
        Assert.True(html.IndexOf("Earlier question", StringComparison.Ordinal) < html.IndexOf("Earlier answer", StringComparison.Ordinal));
        Assert.True(html.IndexOf("Earlier answer", StringComparison.Ordinal) < html.IndexOf("Current question", StringComparison.Ordinal));
    }
}
