using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Modules.Notifications.Application.Configuration;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PayLink.Api.Modules.Notifications.Infrastructure.Messaging;

public sealed class RabbitMqNotificationQueue : INotificationQueue, IAsyncDisposable
{
    public const string DefaultQueueName = "paylink.notifications";
    public const string RetryCountHeader = "x-retry-count";
    public const string FailureReasonHeader = "x-failure-reason";
    public const string OriginalQueueHeader = "x-original-queue";
    public const string FailedAtUtcHeader = "x-failed-at-utc";

    private readonly Func<CancellationToken, Task<IConnection>> _connectionFactory;
    private readonly ILogger<RabbitMqNotificationQueue> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationsOptions _options;
    private readonly string _queueName;
    private readonly string _deadLetterExchange;
    private readonly string _deadLetterQueue;

    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly SemaphoreSlim _publishLock = new(1, 1);

    private IConnection? _connection;
    private IChannel? _publishChannel;
    private bool _disposed;

    public RabbitMqNotificationQueue(
        IConfiguration configuration,
        ILogger<RabbitMqNotificationQueue>? logger = null,
        TimeProvider? timeProvider = null,
        IOptions<NotificationsOptions>? options = null)
        : this(
            BuildConnectionFactory(configuration),
            configuration["RabbitMQ:QueueName"],
            logger,
            timeProvider,
            options)
    {
    }

    internal RabbitMqNotificationQueue(
        Func<CancellationToken, Task<IConnection>> connectionFactory,
        string? queueName = null,
        ILogger<RabbitMqNotificationQueue>? logger = null,
        TimeProvider? timeProvider = null,
        IOptions<NotificationsOptions>? options = null)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _logger = logger ?? NullLogger<RabbitMqNotificationQueue>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options?.Value ?? new NotificationsOptions();
        _queueName = string.IsNullOrWhiteSpace(queueName) ? DefaultQueueName : queueName.Trim();
        _deadLetterExchange = $"{_queueName}.dlx";
        _deadLetterQueue = $"{_queueName}.dlq";
    }

    public string QueueName => _queueName;
    public string DeadLetterExchange => _deadLetterExchange;
    public string DeadLetterQueue => _deadLetterQueue;

    public async Task PublishAsync(
        Guid notificationId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _publishLock.WaitAsync(cancellationToken);
        try
        {
            var channel = await EnsurePublishChannelAsync(cancellationToken);
            var properties = new BasicProperties
            {
                Persistent = true,
                ContentType = "text/plain",
                MessageId = notificationId.ToString("D")
            };
            var body = Encoding.UTF8.GetBytes(notificationId.ToString("D"));

            try
            {
                await channel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: _queueName,
                    mandatory: true,
                    basicProperties: properties,
                    body: body,
                    cancellationToken: cancellationToken);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "RabbitMQ publish failed for notification {NotificationId}; resetting publisher channel.",
                    notificationId);
                await ResetPublishChannelAsync();
                throw;
            }
        }
        finally
        {
            _publishLock.Release();
        }
    }

    public async Task ConsumeAsync(
        Func<Guid, Task> handler,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(handler);

        var connection = await GetOrCreateConnectionAsync(cancellationToken);
        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);

        await using var channel = await connection.CreateChannelAsync(channelOptions, cancellationToken);
        await DeclareTopologyAsync(channel, cancellationToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: cancellationToken);

        var shutdownSignal = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task OnChannelShutdown(object? _, ShutdownEventArgs args)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                shutdownSignal.TrySetResult(new IOException(
                    $"RabbitMQ consumer channel shut down ({args.ReplyCode}: {args.ReplyText})."));
            }
            else
            {
                shutdownSignal.TrySetResult(null);
            }

            return Task.CompletedTask;
        }

        channel.ChannelShutdownAsync += OnChannelShutdown;

        try
        {
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, eventArgs) =>
            {
                await HandleDeliveryAsync(channel, eventArgs, handler, cancellationToken);
            };

            await channel.BasicConsumeAsync(
                queue: _queueName,
                autoAck: false,
                consumer: consumer,
                cancellationToken: cancellationToken);

            using var registration = cancellationToken.Register(() => shutdownSignal.TrySetCanceled(cancellationToken));
            var shutdownException = await shutdownSignal.Task;
            if (shutdownException is not null)
            {
                throw shutdownException;
            }
        }
        finally
        {
            channel.ChannelShutdownAsync -= OnChannelShutdown;
        }
    }

    internal async Task HandleDeliveryAsync(
        IChannel channel,
        BasicDeliverEventArgs eventArgs,
        Func<Guid, Task> handler,
        CancellationToken cancellationToken)
    {
        var rawText = Encoding.UTF8.GetString(eventArgs.Body.ToArray()).Trim();
        if (!Guid.TryParse(rawText, out var notificationId) || notificationId == Guid.Empty)
        {
            _logger.LogWarning(
                "RabbitMQ received malformed poison message on {QueueName} (deliveryTag={DeliveryTag}, byteLength={Length}); routing to DLQ {DlqName}.",
                _queueName,
                eventArgs.DeliveryTag,
                eventArgs.Body.Length,
                _deadLetterQueue);

            await RouteToDeadLetterAsync(
                channel,
                eventArgs.Body,
                "MALFORMED_PAYLOAD",
                retryCount: 0,
                cancellationToken);

            await channel.BasicAckAsync(
                eventArgs.DeliveryTag,
                multiple: false,
                cancellationToken: cancellationToken);
            return;
        }

        try
        {
            await handler(notificationId);

            // Acknowledge only after the notification processing outcome is durably persisted.
            await channel.BasicAckAsync(
                eventArgs.DeliveryTag,
                multiple: false,
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Graceful shutdown: leave unacked so broker redelivers to another instance.
        }
        catch (Exception exception)
        {
            var currentRetryCount = ReadRetryCount(eventArgs.BasicProperties);
            var maxRetries = Math.Max(0, _options.RabbitMqConsumerMaxTransientRetries);

            if (currentRetryCount < maxRetries)
            {
                var nextRetry = currentRetryCount + 1;
                _logger.LogWarning(
                    exception,
                    "Transient consumer error processing notification {NotificationId}; republishing bounded retry {Retry}/{MaxRetries}.",
                    notificationId,
                    nextRetry,
                    maxRetries);

                var retryProps = new BasicProperties
                {
                    Persistent = true,
                    ContentType = "text/plain",
                    MessageId = notificationId.ToString("D"),
                    Headers = new Dictionary<string, object?>
                    {
                        [RetryCountHeader] = nextRetry
                    }
                };

                await channel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: _queueName,
                    mandatory: true,
                    basicProperties: retryProps,
                    body: eventArgs.Body,
                    cancellationToken: cancellationToken);

                await channel.BasicAckAsync(
                    eventArgs.DeliveryTag,
                    multiple: false,
                    cancellationToken: cancellationToken);
            }
            else
            {
                _logger.LogError(
                    exception,
                    "Notification {NotificationId} exceeded {MaxRetries} consumer retries; routing delivery to DLQ {DlqName}.",
                    notificationId,
                    maxRetries,
                    _deadLetterQueue);

                await RouteToDeadLetterAsync(
                    channel,
                    eventArgs.Body,
                    "MAX_CONSUMER_RETRIES_EXCEEDED",
                    currentRetryCount,
                    cancellationToken);

                await channel.BasicAckAsync(
                    eventArgs.DeliveryTag,
                    multiple: false,
                    cancellationToken: cancellationToken);
            }
        }
    }

    private async Task RouteToDeadLetterAsync(
        IChannel channel,
        ReadOnlyMemory<byte> body,
        string reason,
        int retryCount,
        CancellationToken cancellationToken)
    {
        var dlqProps = new BasicProperties
        {
            Persistent = true,
            ContentType = "text/plain",
            Headers = new Dictionary<string, object?>
            {
                [FailureReasonHeader] = reason,
                [OriginalQueueHeader] = _queueName,
                [RetryCountHeader] = retryCount,
                [FailedAtUtcHeader] = _timeProvider.GetUtcNow().UtcDateTime.ToString("O")
            }
        };

        await channel.BasicPublishAsync(
            exchange: _deadLetterExchange,
            routingKey: _deadLetterQueue,
            mandatory: false,
            basicProperties: dlqProps,
            body: body,
            cancellationToken: cancellationToken);
    }

    private async Task<IConnection> GetOrCreateConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                try
                {
                    await _connection.DisposeAsync();
                }
                catch
                {
                    // Ignore dispose errors on broken connections.
                }

                _connection = null;
            }

            _connection = await _connectionFactory(cancellationToken);
            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    private async Task<IChannel> EnsurePublishChannelAsync(CancellationToken cancellationToken)
    {
        if (_publishChannel is { IsOpen: true } && _connection is { IsOpen: true })
        {
            return _publishChannel;
        }

        await ResetPublishChannelAsync();
        var connection = await GetOrCreateConnectionAsync(cancellationToken);
        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);

        _publishChannel = await connection.CreateChannelAsync(channelOptions, cancellationToken);
        await DeclareTopologyAsync(_publishChannel, cancellationToken);
        return _publishChannel;
    }

    private async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            exchange: _deadLetterExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: _deadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: _deadLetterQueue,
            exchange: _deadLetterExchange,
            routingKey: _deadLetterQueue,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: _queueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);
    }

    private async Task ResetPublishChannelAsync()
    {
        if (_publishChannel is not null)
        {
            try
            {
                await _publishChannel.DisposeAsync();
            }
            catch
            {
                // Ignore dispose errors on closed channels.
            }

            _publishChannel = null;
        }
    }

    private static int ReadRetryCount(IReadOnlyBasicProperties? properties)
    {
        if (properties?.Headers is null || !properties.Headers.TryGetValue(RetryCountHeader, out var raw) || raw is null)
        {
            return 0;
        }

        return raw switch
        {
            int i => i,
            long l => (int)l,
            byte b => b,
            short s => s,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var parsed) => parsed,
            string str when int.TryParse(str, out var parsed) => parsed,
            _ => 0
        };
    }

    private static Func<CancellationToken, Task<IConnection>> BuildConnectionFactory(IConfiguration configuration)
    {
        var factory = new ConnectionFactory
        {
            HostName = configuration["RabbitMQ:HostName"] ?? "localhost",
            Port = int.TryParse(configuration["RabbitMQ:Port"], out var port) ? port : 5672,
            UserName = configuration["RabbitMQ:UserName"] ?? "guest",
            Password = configuration["RabbitMQ:Password"] ?? "guest",
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            RequestedConnectionTimeout = TimeSpan.FromSeconds(2)
        };

        return ct => factory.CreateConnectionAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await ResetPublishChannelAsync();

        if (_connection is not null)
        {
            try
            {
                await _connection.DisposeAsync();
            }
            catch
            {
                // Ignore dispose errors during shutdown.
            }

            _connection = null;
        }

        _publishLock.Dispose();
        _connectionLock.Dispose();
    }
}
