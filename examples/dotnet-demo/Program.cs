// The official OpenAI SDK talking to OmniGate. Only the endpoint and the key differ from using OpenAI directly.
using System.ClientModel;
using OpenAI;
using OpenAI.Chat;

var apiKey = Environment.GetEnvironmentVariable("OMNIGATE_API_KEY");
if (string.IsNullOrEmpty(apiKey))
{
    Console.Error.WriteLine("Set OMNIGATE_API_KEY to a client key. See README.md for how to get one.");
    return 1;
}

var baseUrl = Environment.GetEnvironmentVariable("OMNIGATE_BASE_URL") ?? "http://127.0.0.1:5080/v1";
var chat = new ChatClient(
    "mock-gpt", new ApiKeyCredential(apiKey), new OpenAIClientOptions { Endpoint = new Uri(baseUrl) });

Console.WriteLine("1. Chat");
ChatCompletion completion = await chat.CompleteChatAsync("Hello from C#");
Console.WriteLine($"   {completion.Content[0].Text}");

Console.WriteLine("2. SSE streaming");
Console.Write("   ");
await foreach (var update in chat.CompleteChatStreamingAsync("Stream this word by word"))
{
    foreach (var part in update.ContentUpdate)
    {
        Console.Write(part.Text);
    }
}

Console.WriteLine();

Console.WriteLine("3. Prompt cache");
// Cached because the temperature is 0. The random part makes the first request of every run a MISS.
ChatMessage[] messages = [new UserChatMessage($"Cache me {Guid.NewGuid():N}")];
for (var i = 0; i < 2; i++)
{
    var result = await chat.CompleteChatAsync(messages, new ChatCompletionOptions { Temperature = 0 });
    result.GetRawResponse().Headers.TryGetValue("X-OmniGate-Cache", out var status);
    Console.WriteLine($"   {status}");
}

return 0;
