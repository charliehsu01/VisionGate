using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;
using VisionGate.Domain.Connections;
using VisionGate.Domain.Models;

namespace VisionGate.Infrastructure.Providers;

/// <summary>依連線的協定建立 client。新增協定：實作 IVisionModelClient 並在這裡加一個分支。</summary>
public sealed class VisionClientFactory(
    IHttpClientFactory httpFactory,
    ISecretProtector secrets,
    AzureTokenProvider tokens,
    ILoggerFactory loggers) : IVisionClientFactory
{
    public const string HttpClientName = "vision";

    public IVisionModelClient Create(ModelConnection connection, AiModel model)
    {
        var http = httpFactory.CreateClient(HttpClientName);
        var apiKey = connection.AuthMode == ConnectionAuthMode.ApiKey ? secrets.TryUnprotect(connection.ApiKeyProtected) : null;
        return connection.Protocol switch
        {
            WireProtocol.AnthropicMessages => new AnthropicMessagesClient(http, connection, model, apiKey, tokens, loggers.CreateLogger<AnthropicMessagesClient>()),
            _ => new OpenAiChatClient(http, connection, model, apiKey, tokens, loggers.CreateLogger<OpenAiChatClient>()),
        };
    }
}
