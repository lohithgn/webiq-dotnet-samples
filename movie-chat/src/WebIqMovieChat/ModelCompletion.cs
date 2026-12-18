using Azure.AI.OpenAI;
using OpenAI.Chat;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace WebIqMovieChat;

public interface IModelCompletion
{
    Task<string> CompleteAsync(IReadOnlyList<ConversationMessage> messages, int maxTokens, CancellationToken cancellationToken);
}

public sealed class ModelCompletion : IModelCompletion
{
    private readonly ChatClient client;

    public ModelCompletion(AppConfig config, string key)
    {
        var options = new AzureOpenAIClientOptions();
        options.AddPolicy(new ApiVersionPolicy(config.OpenAi.ApiVersion), PipelinePosition.PerCall);
        client = new AzureOpenAIClient(config.ValidateOpenAi(), new ApiKeyCredential(key), options)
            .GetChatClient(config.OpenAi.Deployment);
    }

    public async Task<string> CompleteAsync(IReadOnlyList<ConversationMessage> messages,
        int maxTokens, CancellationToken cancellationToken)
    {
        var completion = await client.CompleteChatAsync(messages.Select<ConversationMessage, ChatMessage>(message =>
            message.Role switch
            {
                "system" => new SystemChatMessage(message.Content),
                "assistant" => new AssistantChatMessage(message.Content),
                "user" => new UserChatMessage(message.Content),
                _ => throw new InvalidOperationException("Unsupported model message role.")
            }), new ChatCompletionOptions
            {
                ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat(),
                MaxOutputTokenCount = maxTokens
            }, cancellationToken);
        var text = string.Concat(completion.Value.Content.Select(part => part.Text));
        return string.IsNullOrWhiteSpace(text) ? throw new InvalidDataException("Azure OpenAI returned an empty response.") : text;
    }

    // The sample's config accepts API versions independently of the SDK's version enum.
    private sealed class ApiVersionPolicy(string apiVersion) : PipelinePolicy
    {
        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int index)
        {
            Apply(message);
            ProcessNext(message, pipeline, index);
        }

        public override ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int index)
        {
            Apply(message);
            return ProcessNextAsync(message, pipeline, index);
        }

        private void Apply(PipelineMessage message)
        {
            var uri = new UriBuilder(message.Request.Uri ?? throw new InvalidOperationException("The Azure OpenAI request has no URL."));
            var parameters = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(value => !value.StartsWith("api-version=", StringComparison.OrdinalIgnoreCase));
            uri.Query = string.Join("&", parameters.Append($"api-version={Uri.EscapeDataString(apiVersion)}"));
            message.Request.Uri = uri.Uri;
        }
    }
}
