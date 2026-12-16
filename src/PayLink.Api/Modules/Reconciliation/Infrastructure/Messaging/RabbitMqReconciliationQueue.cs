
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using PayLink.Api.Modules.Reconciliation.Application.Interfaces;

namespace PayLink.Api.Modules.Reconciliation.Infrastructure.Messaging;

public sealed class RabbitMqReconciliationQueue : IReconciliationQueue
{
    public const string QueueName = "paylink.reconciliation";

    private readonly ConnectionFactory _factory;

    public RabbitMqReconciliationQueue(IConfiguration configuration)
    {
        _factory = new ConnectionFactory
        {
            HostName = configuration["RabbitMQ:HostName"] ?? "localhost",
            Port = int.TryParse(configuration["RabbitMQ:Port"], out var port)
                ? port : 5672,
            UserName = configuration["RabbitMQ:UserName"] ?? "guest",
            Password = configuration["RabbitMQ:Password"] ?? "guest",
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
        };
    }

    public async Task PublishAsync(
        DateOnly reportDate,
        CancellationToken cancellationToken = default)
    {
        await using var connection =
            await _factory.CreateConnectionAsync(cancellationToken);

        await using var channel =
            await connection.CreateChannelAsync(
                null, cancellationToken);

        await DeclareQueueAsync(channel, cancellationToken);

        var message = JsonSerializer.Serialize(
            new ReconciliationRequested(reportDate));

        var body = Encoding.UTF8.GetBytes(message);

        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = $"reconciliation-{reportDate:yyyy-MM-dd}"
        };

        await channel.BasicPublishAsync(
            exchange: "",
            routingKey: QueueName,
            mandatory: true,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);
    }

    public async Task ConsumeAsync(
        Func<DateOnly, Task> handler,
        CancellationToken cancellationToken = default)
    {
        await using var connection =
            await _factory.CreateConnectionAsync(cancellationToken);

        await using var channel =
            await connection.CreateChannelAsync(
                null, cancellationToken);

        await DeclareQueueAsync(channel, cancellationToken);

        await channel.BasicQosAsync(
            prefetchSize: 0,
            prefetchCount: 1,
            global: false,
            cancellationToken: cancellationToken);

        var consumer = new AsyncEventingBasicConsumer(channel);

        consumer.ReceivedAsync += async (_, args) =>
        {
            try
            {
                var json = Encoding.UTF8.GetString(
                    args.Body.ToArray());

                var message =
                    JsonSerializer.Deserialize<ReconciliationRequested>(json);

                if (message is null || message.ReportDate == default)
                {
                    // Invalid messages must not be requeued forever.
                    await channel.BasicAckAsync(
                        args.DeliveryTag,
                        false,
                        cancellationToken);

                    return;
                }

                await handler(message.ReportDate);

                // Acknowledge only after processing finishes.
                await channel.BasicAckAsync(
                    args.DeliveryTag,
                    false,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                // Leave the message unacknowledged.
                // RabbitMQ can redeliver it.
            }
            catch
            {
                // Processing failed. Allow RabbitMQ to redeliver.
                await channel.BasicNackAsync(
                    args.DeliveryTag,
                    false,
                    true,
                    cancellationToken);
            }
        };

        await channel.BasicConsumeAsync(
            queue: QueueName,
            autoAck: false,
            consumer: consumer,
            cancellationToken: cancellationToken);

        await Task.Delay(
            Timeout.InfiniteTimeSpan,
            cancellationToken);
    }

    private static async Task DeclareQueueAsync(
        IChannel channel,
        CancellationToken cancellationToken)
    {
        await channel.QueueDeclareAsync(
            queue: QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);
    }

    private sealed record ReconciliationRequested(
        DateOnly ReportDate);
}
