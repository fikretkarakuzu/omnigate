using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Testcontainers.RabbitMq;

namespace OmniGate.Tests;

/// <summary>A real RabbitMQ 3 container.</summary>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    private readonly RabbitMqContainer _container = new RabbitMqBuilder("rabbitmq:3-management-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    /// <summary>Creates a virtual host, so a test sees no queues or messages of others.</summary>
    /// <returns>Its connection string.</returns>
    public async Task<string> CreateVirtualHostAsync()
    {
        var name = $"test-{Guid.NewGuid():N}";
        var user = new Uri(ConnectionString).UserInfo.Split(':')[0];
        await ControlAsync("add_vhost", name);
        await ControlAsync("set_permissions", "-p", name, user, ".*", ".*", ".*");
        return new UriBuilder(ConnectionString) { Path = name }.Uri.AbsoluteUri;
    }

    /// <summary>Closes every connection and refuses new ones. Durable queues keep their messages.</summary>
    public Task StopBrokerAsync() => ControlAsync("stop_app");

    public Task StartBrokerAsync() => ControlAsync("start_app");

    /// <summary>Messages waiting in a queue; zero if it does not exist.</summary>
    public static Task<uint> CountMessagesAsync(string connectionString, string queue) =>
        WithChannelAsync(connectionString, async channel =>
        {
            try
            {
                return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
            }
            catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == 404)
            {
                return 0u;
            }
        });

    /// <summary>Takes the next message out of one queue and puts it into another, as an operator would.</summary>
    /// <returns>The message and its headers.</returns>
    public static Task<(string Body, IDictionary<string, object?> Headers)> MoveMessageAsync(
        string connectionString, string from, string to) =>
        WithChannelAsync(connectionString, async channel =>
        {
            var message = await channel.BasicGetAsync(from, autoAck: true);
            Assert.NotNull(message);
            await channel.BasicPublishAsync(
                exchange: "", routingKey: to, mandatory: true, new BasicProperties(message.BasicProperties), message.Body);
            return (System.Text.Encoding.UTF8.GetString(message.Body.Span), message.BasicProperties.Headers!);
        });

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    private static async Task<T> WithChannelAsync<T>(string connectionString, Func<IChannel, Task<T>> action)
    {
        await using var connection = await new ConnectionFactory { Uri = new Uri(connectionString) }.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        return await action(channel);
    }

    private async Task ControlAsync(params string[] command)
    {
        var result = await _container.ExecAsync(["rabbitmqctl", .. command]);
        Assert.True(result.ExitCode == 0, $"rabbitmqctl {command[0]} failed: {result.Stderr}");
    }
}
