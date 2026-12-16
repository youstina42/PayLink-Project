using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PayLink.Api.Data;
using PayLink.Api.Modules.AccountsAndWallet.Application.Interfaces;
using PayLink.Api.Modules.AccountsAndWallet.Application.Services;
using PayLink.Api.Modules.AccountsAndWallet.Infrastructure.Persistence;
using PayLink.Api.Modules.BillerCatalog.Application.Interfaces;
using PayLink.Api.Modules.BillerCatalog.Application.Validators;
using PayLink.Api.Modules.FeesAndCommissions.Application.Configuration;
using PayLink.Api.Modules.FeesAndCommissions.Application.Interfaces;
using PayLink.Api.Modules.FeesAndCommissions.Application.Services;
using PayLink.Api.Modules.FeesAndCommissions.Domain;
using PayLink.Api.Modules.FeesAndCommissions.Infrastructure.Persistence;
using PayLink.Api.Modules.Notifications.Application.Configuration;
using PayLink.Api.Modules.Notifications.Application.DTOs;
using PayLink.Api.Modules.Notifications.Application.Interfaces;
using PayLink.Api.Modules.Notifications.Application.Services;
using PayLink.Api.Modules.Notifications.Domain;
using PayLink.Api.Modules.Notifications.Infrastructure.Messaging;
using PayLink.Api.Modules.Payments.Application.Configuration;
using PayLink.Api.Modules.Payments.Application.DTOs;
using PayLink.Api.Modules.Payments.Application.Interfaces;
using PayLink.Api.Modules.Payments.Application.Services;
using PayLink.Api.Modules.Payments.Application.Services.FraudChecks;
using PayLink.Api.Modules.Payments.Domain;
using PayLink.Api.Modules.Payments.Infrastructure.Security;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PayLink.Tests;

public sealed class Batch3NotificationsAndRabbitMqTests
{
    [Fact]
    public async Task HardCase2_and_HardCase3_observer_notifies_unknown_timeout_then_final_outcome_and_aquaco_refusal_reason()
    {
        await using var env = await NotificationPipelineEnv.CreateAsync();

        // Hard Case 2: ElectroCo timeout -> Unknown, funds stay held, customer informed PaymentUnknown!
        var timeoutAdapter = new StubAdapter(
            "electroco",
            sendResult: BillerDispatchResult.Unknown("TIMEOUT", "Biller timed out after 10s"),
            queryResult: BillerDispatchResult.Succeeded("PROV-RETRY-OK", "Confirmed"));
        var hc2 = await env.CreatePaymentAsync(
            timeoutAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ElectroServiceId, 100m, "hc2-notif-1"));
        Assert.Equal(PaymentStates.Unknown, hc2.Payment.State);

        var queue = new RecordingQueue();
        await env.RunObserverAsync(queue);
        // Replaying observer must NOT create duplicate notifications!
        await env.RunObserverAsync(queue);

        await using (var check1 = env.NewContext())
        {
            var unknownNotifs = await check1.Notifications.AsNoTracking()
                .Where(n => n.PaymentId == hc2.Payment.PaymentId)
                .ToListAsync();
            Assert.Equal(2, unknownNotifs.Count); // SMS + PUSH
            Assert.Contains(unknownNotifs, n => n.Channel == "SMS" && n.TemplateKey == "PaymentUnknown" && n.Message.Contains("safely held"));
            Assert.Contains(unknownNotifs, n => n.Channel == "PUSH" && n.TemplateKey == "PaymentUnknown");
            Assert.Equal("ACTIVE", (await check1.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == hc2.Payment.PaymentId)).Status);
        }

        // Now retry resolves HC2 payment -> Completed -> distinct PaymentCompleted notifications are created!
        env.Clock.Advance(TimeSpan.FromMinutes(2));
        Guid retryId;
        await using (var db = env.NewContext())
        {
            retryId = (await db.RetryAttempts.SingleAsync(r => r.PaymentId == hc2.Payment.PaymentId)).Id;
        }

        await env.RunRetryAsync(timeoutAdapter, retryId);
        await env.RunObserverAsync(queue);

        await using (var check2 = env.NewContext())
        {
            var allHc2Notifs = await check2.Notifications.AsNoTracking()
                .Where(n => n.PaymentId == hc2.Payment.PaymentId)
                .ToListAsync();
            Assert.Equal(4, allHc2Notifs.Count);
            Assert.Equal(2, allHc2Notifs.Count(n => n.TemplateKey == "PaymentUnknown"));
            Assert.Equal(2, allHc2Notifs.Count(n => n.TemplateKey == "PaymentCompleted"));
        }

        // Hard Case 3: AquaCo refusal -> hold released, PaymentFailedWithReason SMS + Push include clear failure reason!
        var refusalAdapter = new StubAdapter(
            "aquaco",
            sendResult: BillerDispatchResult.Failed("AMT_EXCEEDS_BILL", "Amount exceeds AquaCo bill due"));
        var hc3 = await env.CreatePaymentAsync(
            refusalAdapter,
            new CreatePaymentRequest(env.CustomerId, env.AquaServiceId, 50m, "hc3-notif-1"));
        Assert.Equal(PaymentStates.Refunded, hc3.Payment.State);

        await env.RunObserverAsync(queue);

        await using var check3 = env.NewContext();
        Assert.Equal("RELEASED", (await check3.FundsHolds.AsNoTracking().SingleAsync(h => h.PaymentId == hc3.Payment.PaymentId)).Status);
        var refusalNotifs = await check3.Notifications.AsNoTracking()
            .Where(n => n.PaymentId == hc3.Payment.PaymentId)
            .ToListAsync();
        Assert.Equal(2, refusalNotifs.Count);
        Assert.All(refusalNotifs, n =>
        {
            Assert.Equal("PaymentFailedWithReason", n.TemplateKey);
            Assert.Contains("Amount exceeds AquaCo bill due", n.Message);
            Assert.Contains(hc3.Payment.Reference, n.Message);
        });
    }

    [Fact]
    public async Task HardCase5_sms_outage_does_not_block_payment_completion_or_push_and_retries_three_times_using_time_provider()
    {
        await using var env = await NotificationPipelineEnv.CreateAsync();
        var successAdapter = new StubAdapter("electroco");

        // Payment 1: SMS permanently fails -> completes, Push delivers immediately, SMS retries 3x then UNDELIVERED!
        var p1 = await env.CreatePaymentAsync(
            successAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ElectroServiceId, 100m, "hc5-perm-1"));
        Assert.Equal(PaymentStates.Completed, p1.Payment.State);

        var throwingQueue = new ThrowingQueue(); // Broker outage must NOT lose durable notifications!
        await env.RunObserverAsync(throwingQueue);

        var failingSms = new FlakySender(NotificationChannel.SMS, failAttempts: 10);
        var pushSender = new RecordingIdempotentSender(NotificationChannel.PUSH);
        var options = Options.Create(new NotificationsOptions
        {
            MaxRetries = 3,
            RetryDelayMinutes = [1, 2, 4]
        });

        // Attempt 1 (initial): Push succeeds immediately; SMS fails -> RetryCount=1, NextAttemptAt = +1m.
        await env.ProcessNotificationsAsync([failingSms, pushSender], options);

        await using (var check = env.NewContext())
        {
            Assert.Equal(PaymentStates.Completed, (await check.Payments.SingleAsync(p => p.Id == p1.Payment.PaymentId)).State);
            var push = await check.Notifications.SingleAsync(n => n.PaymentId == p1.Payment.PaymentId && n.Channel == "PUSH");
            Assert.Equal(NotificationStatus.DELIVERED.ToString(), push.Status);
            Assert.Equal(1, push.AttemptCount);
            Assert.Single(pushSender.IdempotencyKeys, key => key == push.Id.ToString("D"));

            var sms = await check.Notifications.SingleAsync(n => n.PaymentId == p1.Payment.PaymentId && n.Channel == "SMS");
            Assert.Equal(NotificationStatus.PENDING.ToString(), sms.Status);
            Assert.Equal(1, sms.RetryCount);
            Assert.Equal(1, sms.AttemptCount);
            Assert.Equal(env.Clock.GetUtcNow().UtcDateTime.AddMinutes(1), sms.NextAttemptAt);
        }

        // Before 1 minute passes -> SMS is NOT retried prematurely!
        env.Clock.Advance(TimeSpan.FromSeconds(30));
        await env.ProcessNotificationsAsync([failingSms, pushSender], options);
        Assert.Equal(1, failingSms.Attempts);

        // Retry 1 (+1m), Retry 2 (+2m), Retry 3 (+4m) -> total 4 attempts (1 initial + 3 retries) -> UNDELIVERED!
        env.Clock.Advance(TimeSpan.FromSeconds(31));
        await env.ProcessNotificationsAsync([failingSms, pushSender], options); // retry 1 -> schedules +2m
        env.Clock.Advance(TimeSpan.FromMinutes(2));
        await env.ProcessNotificationsAsync([failingSms, pushSender], options); // retry 2 -> schedules +4m
        env.Clock.Advance(TimeSpan.FromMinutes(4));
        await env.ProcessNotificationsAsync([failingSms, pushSender], options); // retry 3 -> UNDELIVERED

        // Extra sweep after exhaustion -> NEVER retries infinitely!
        env.Clock.Advance(TimeSpan.FromHours(1));
        await env.ProcessNotificationsAsync([failingSms, pushSender], options);

        Assert.Equal(4, failingSms.Attempts);
        await using (var finalCheck = env.NewContext())
        {
            var sms = await finalCheck.Notifications.SingleAsync(n => n.PaymentId == p1.Payment.PaymentId && n.Channel == "SMS");
            Assert.Equal(NotificationStatus.UNDELIVERED.ToString(), sms.Status);
            Assert.Equal(3, sms.RetryCount);
            Assert.Equal(4, sms.AttemptCount);
            Assert.Null(sms.NextAttemptAt);
            Assert.NotNull(sms.LastError);
            // Payment remains Completed and captured!
            Assert.Equal(PaymentStates.Completed, (await finalCheck.Payments.SingleAsync(p => p.Id == p1.Payment.PaymentId)).State);
        }

        // Payment 2: SMS recovers on retry #2 -> DELIVERED!
        var p2 = await env.CreatePaymentAsync(
            successAdapter,
            new CreatePaymentRequest(env.CustomerId, env.ElectroServiceId, 50m, "hc5-recover-2"));
        await env.RunObserverAsync(new RecordingQueue());

        var recoveringSms = new FlakySender(NotificationChannel.SMS, failAttempts: 2);
        await env.ProcessNotificationsAsync([recoveringSms, pushSender], options); // fail 1
        env.Clock.Advance(TimeSpan.FromMinutes(1));
        await env.ProcessNotificationsAsync([recoveringSms, pushSender], options); // fail 2
        env.Clock.Advance(TimeSpan.FromMinutes(2));
        await env.ProcessNotificationsAsync([recoveringSms, pushSender], options); // succeed on retry 2!

        await using var verify2 = env.NewContext();
        var recoveredSms = await verify2.Notifications.SingleAsync(n => n.PaymentId == p2.Payment.PaymentId && n.Channel == "SMS");
        Assert.Equal(NotificationStatus.DELIVERED.ToString(), recoveredSms.Status);
        Assert.Equal(2, recoveredSms.RetryCount);
        Assert.Equal(3, recoveredSms.AttemptCount);
        Assert.NotNull(recoveredSms.DeliveredAt);
    }

    [Fact]
    public async Task Expired_processing_lease_is_recovered_after_worker_crash()
    {
        await using var env = await NotificationPipelineEnv.CreateAsync();
        var p = await env.CreatePaymentAsync(
            new StubAdapter("electroco"),
            new CreatePaymentRequest(env.CustomerId, env.ElectroServiceId, 25m, "lease-recover-1"));
        await env.RunObserverAsync(new RecordingQueue());

        Guid smsId;
        await using (var crashDb = env.NewContext())
        {
            var sms = await crashDb.Notifications.SingleAsync(n => n.PaymentId == p.Payment.PaymentId && n.Channel == "SMS");
            smsId = sms.Id;
            sms.Status = NotificationStatus.PROCESSING.ToString();
            sms.ClaimOwner = "crashed-worker-1";
            sms.ClaimedUntil = env.Clock.GetUtcNow().UtcDateTime.AddMinutes(2);
            await crashDb.SaveChangesAsync();
        }

        var smsSender = new RecordingIdempotentSender(NotificationChannel.SMS);
        var pushSender = new RecordingIdempotentSender(NotificationChannel.PUSH);

        // Before lease expires: SMS is NOT double-sent by another worker.
        await env.ProcessNotificationsAsync([smsSender, pushSender]);
        Assert.Empty(smsSender.IdempotencyKeys);

        // After lease expires: SMS is reclaimed and delivered with its idempotency key!
        env.Clock.Advance(TimeSpan.FromMinutes(3));
        await env.ProcessNotificationsAsync([smsSender, pushSender]);
        Assert.Single(smsSender.IdempotencyKeys, k => k == smsId.ToString("D"));

        await using var verify = env.NewContext();
        var delivered = await verify.Notifications.SingleAsync(n => n.Id == smsId);
        Assert.Equal(NotificationStatus.DELIVERED.ToString(), delivered.Status);
        Assert.Null(delivered.ClaimOwner);
        Assert.Null(delivered.ClaimedUntil);
    }

    [Fact]
    public async Task RabbitMq_queue_reuses_single_connection_and_confirmed_channel_and_recovers_after_broker_disconnect()
    {
        var broker = new FakeRabbitBroker();
        await using var queue = new RabbitMqNotificationQueue(
            broker.CreateConnectionAsync,
            queueName: "paylink.test.reuse");

        // Publish 10 notifications concurrently -> must reuse 1 TCP connection and 1 publisher-confirmed channel!
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => queue.PublishAsync(Guid.NewGuid())));

        Assert.Equal(1, broker.ConnectionsCreated);
        Assert.Equal(1, broker.ChannelsCreated);
        Assert.True(broker.LastChannelOptions?.PublisherConfirmationsEnabled);
        Assert.Equal(10, broker.PublishedMessages.Count(m => m.RoutingKey == "paylink.test.reuse"));

        // Simulate broker disconnect (IsOpen -> false): next publish cleanly opens a fresh connection & channel!
        broker.SimulateDisconnect();
        await queue.PublishAsync(Guid.NewGuid());

        Assert.Equal(2, broker.ConnectionsCreated);
        Assert.Equal(2, broker.ChannelsCreated);
        Assert.Equal(11, broker.PublishedMessages.Count(m => m.RoutingKey == "paylink.test.reuse"));
    }

    [Fact]
    public async Task RabbitMq_consumer_dead_letters_malformed_poison_messages_and_bounds_transient_retries()
    {
        var broker = new FakeRabbitBroker();
        var options = Options.Create(new NotificationsOptions
        {
            RabbitMqConsumerMaxTransientRetries = 2
        });
        await using var queue = new RabbitMqNotificationQueue(
            broker.CreateConnectionAsync,
            queueName: "paylink.test.dlq",
            options: options);

        var connection = await broker.CreateConnectionAsync(CancellationToken.None);
        var channel = await connection.CreateChannelAsync();

        // 1. Malformed poison payload -> routed immediately to DLQ and ACKed (never requeued!).
        var poisonArgs = CreateDeliverArgs(101, "not-a-valid-guid", headers: null);
        var handlerInvoked = false;
        await queue.HandleDeliveryAsync(channel, poisonArgs, _ => { handlerInvoked = true; return Task.CompletedTask; }, CancellationToken.None);

        Assert.False(handlerInvoked);
        Assert.Contains(101UL, broker.AckedDeliveryTags);
        Assert.Empty(broker.NackedDeliveryTags);
        var dlqMsg = Assert.Single(broker.PublishedMessages, m => m.Exchange == "paylink.test.dlq.dlx" && m.RoutingKey == "paylink.test.dlq.dlq");
        Assert.Equal("MALFORMED_PAYLOAD", dlqMsg.Headers?[RabbitMqNotificationQueue.FailureReasonHeader]?.ToString());

        // 2. Transient handler error at retry 0 -> republished to main queue with x-retry-count=1 and ACKed!
        var validId = Guid.NewGuid();
        var retry0Args = CreateDeliverArgs(102, validId.ToString("D"), headers: null);
        await queue.HandleDeliveryAsync(channel, retry0Args, _ => throw new IOException("Transient SQL timeout"), CancellationToken.None);

        Assert.Contains(102UL, broker.AckedDeliveryTags);
        var retriedMsg = Assert.Single(broker.PublishedMessages, m => m.Exchange == string.Empty && m.RoutingKey == "paylink.test.dlq");
        Assert.Equal(1, Convert.ToInt32(retriedMsg.Headers?[RabbitMqNotificationQueue.RetryCountHeader]));

        // 3. Transient handler error at retry 2 (max=2) -> routed to DLQ with MAX_CONSUMER_RETRIES_EXCEEDED and ACKed!
        var retry2Args = CreateDeliverArgs(103, validId.ToString("D"), headers: new Dictionary<string, object?>
        {
            [RabbitMqNotificationQueue.RetryCountHeader] = 2
        });
        await queue.HandleDeliveryAsync(channel, retry2Args, _ => throw new IOException("Still failing"), CancellationToken.None);

        Assert.Contains(103UL, broker.AckedDeliveryTags);
        var exhaustedDlq = Assert.Single(broker.PublishedMessages, m =>
            m.Exchange == "paylink.test.dlq.dlx" &&
            m.Headers?[RabbitMqNotificationQueue.FailureReasonHeader]?.ToString() == "MAX_CONSUMER_RETRIES_EXCEEDED");
        Assert.Equal(validId.ToString("D"), Encoding.UTF8.GetString(exhaustedDlq.Body));

        // 4. Successful delivery -> ACK occurs ONLY after handler completes!
        var order = new List<string>();
        var okArgs = CreateDeliverArgs(104, validId.ToString("D"), headers: null);
        broker.OnAck = tag => order.Add($"ACK:{tag}");
        await queue.HandleDeliveryAsync(channel, okArgs, _ => { order.Add("HANDLED"); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Equal(["HANDLED", "ACK:104"], order);
    }

    [RabbitMqIntegrationFact]
    public async Task RabbitMq_live_broker_publishes_consumes_and_dead_letters_poison_message()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RabbitMQ:HostName"] = Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "localhost",
                ["RabbitMQ:Port"] = Environment.GetEnvironmentVariable("RABBITMQ_PORT") ?? "5672",
                ["RabbitMQ:UserName"] = Environment.GetEnvironmentVariable("RABBITMQ_USER") ?? "paylink",
                ["RabbitMQ:Password"] = Environment.GetEnvironmentVariable("RABBITMQ_PASSWORD") ?? "guest",
                ["RabbitMQ:QueueName"] = $"paylink.test.live.{Guid.NewGuid():N}"
            })
            .Build();

        await using var queue = new RabbitMqNotificationQueue(config);
        var notificationId = Guid.NewGuid();
        await queue.PublishAsync(notificationId);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var received = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);

        var consumeTask = queue.ConsumeAsync(id =>
        {
            received.TrySetResult(id);
            cts.Cancel();
            return Task.CompletedTask;
        }, cts.Token);

        var deliveredId = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(notificationId, deliveredId);

        try
        {
            await consumeTask;
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation once message received.
        }

        // Clean up the uniquely named test queues and exchange.
        var cleanupFactory = new ConnectionFactory
        {
            HostName = config["RabbitMQ:HostName"]!,
            Port = int.Parse(config["RabbitMQ:Port"]!),
            UserName = config["RabbitMQ:UserName"]!,
            Password = config["RabbitMQ:Password"]!
        };
        await using var conn = await cleanupFactory.CreateConnectionAsync();
        await using var ch = await conn.CreateChannelAsync();
        await ch.QueueDeleteAsync(queue.QueueName);
        await ch.QueueDeleteAsync(queue.DeadLetterQueue);
        await ch.ExchangeDeleteAsync(queue.DeadLetterExchange);
    }

    private static BasicDeliverEventArgs CreateDeliverArgs(
        ulong deliveryTag,
        string payload,
        IDictionary<string, object?>? headers) =>
        new(
            consumerTag: "ctag-1",
            deliveryTag: deliveryTag,
            redelivered: false,
            exchange: string.Empty,
            routingKey: "paylink.test.dlq",
            properties: new BasicProperties { Headers = headers },
            body: Encoding.UTF8.GetBytes(payload));

    private sealed class RabbitMqIntegrationFactAttribute : FactAttribute
    {
        public RabbitMqIntegrationFactAttribute()
        {
            if (!string.Equals(
                    Environment.GetEnvironmentVariable("PAYLINK_RABBITMQ_INTEGRATION_TESTS"),
                    "true",
                    StringComparison.OrdinalIgnoreCase))
            {
                Skip = "Set PAYLINK_RABBITMQ_INTEGRATION_TESTS=true with a running RabbitMQ broker to run live broker tests.";
            }
        }
    }

    private sealed class FakeRabbitBroker
    {
        private int _connectionsCreated;
        private int _channelsCreated;
        private volatile bool _isOpen = true;

        public int ConnectionsCreated => _connectionsCreated;
        public int ChannelsCreated => _channelsCreated;
        public CreateChannelOptions? LastChannelOptions { get; private set; }
        public ConcurrentQueue<PublishedRecord> PublishedMessages { get; } = new();
        public ConcurrentQueue<ulong> AckedDeliveryTags { get; } = new();
        public ConcurrentQueue<ulong> NackedDeliveryTags { get; } = new();
        public Action<ulong>? OnAck { get; set; }

        public void SimulateDisconnect() => _isOpen = false;

        public Task<IConnection> CreateConnectionAsync(CancellationToken _)
        {
            _isOpen = true;
            Interlocked.Increment(ref _connectionsCreated);
            var proxy = DispatchProxy.Create<IConnection, FakeConnectionProxy>();
            ((FakeConnectionProxy)(object)proxy).Broker = this;
            return Task.FromResult(proxy);
        }

        internal IChannel CreateChannel(CreateChannelOptions? options)
        {
            LastChannelOptions = options;
            Interlocked.Increment(ref _channelsCreated);
            var proxy = DispatchProxy.Create<IChannel, FakeChannelProxy>();
            ((FakeChannelProxy)(object)proxy).Broker = this;
            return proxy;
        }

        internal bool IsOpen => _isOpen;

        public sealed record PublishedRecord(
            string Exchange,
            string RoutingKey,
            byte[] Body,
            IDictionary<string, object?>? Headers);

        public class FakeConnectionProxy : DispatchProxy
        {
            public FakeRabbitBroker Broker { get; set; } = null!;

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                return targetMethod?.Name switch
                {
                    "get_IsOpen" => Broker.IsOpen,
                    "CreateChannelAsync" => Task.FromResult(Broker.CreateChannel(args?.OfType<CreateChannelOptions>().FirstOrDefault())),
                    "DisposeAsync" => ValueTask.CompletedTask,
                    "Dispose" => null,
                    _ => targetMethod?.ReturnType == typeof(Task) ? Task.CompletedTask :
                         targetMethod?.ReturnType == typeof(ValueTask) ? ValueTask.CompletedTask : null
                };
            }
        }

        public class FakeChannelProxy : DispatchProxy
        {
            public FakeRabbitBroker Broker { get; set; } = null!;

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                switch (targetMethod?.Name)
                {
                    case "get_IsOpen":
                        return Broker.IsOpen;
                    case "BasicPublishAsync":
                        {
                            var exchange = args?[0] as string ?? string.Empty;
                            var routingKey = args?[1] as string ?? string.Empty;
                            var props = args?.OfType<IReadOnlyBasicProperties>().FirstOrDefault();
                            var bodyObj = args?.FirstOrDefault(a => a is ReadOnlyMemory<byte>);
                            var body = bodyObj is ReadOnlyMemory<byte> mem ? mem.ToArray() : [];
                            Broker.PublishedMessages.Enqueue(new PublishedRecord(exchange, routingKey, body, props?.Headers));
                            return ValueTask.CompletedTask;
                        }
                    case "BasicAckAsync":
                        {
                            var tag = (ulong)args![0]!;
                            Broker.AckedDeliveryTags.Enqueue(tag);
                            Broker.OnAck?.Invoke(tag);
                            return ValueTask.CompletedTask;
                        }
                    case "BasicNackAsync":
                        {
                            var tag = (ulong)args![0]!;
                            Broker.NackedDeliveryTags.Enqueue(tag);
                            return ValueTask.CompletedTask;
                        }
                    case "QueueDeclareAsync":
                        return Task.FromResult(new QueueDeclareOk(args?[0] as string ?? string.Empty, 0, 0));
                    case "DisposeAsync":
                        return ValueTask.CompletedTask;
                    case "Dispose":
                        return null;
                    default:
                        if (targetMethod?.ReturnType == typeof(Task))
                        {
                            return Task.CompletedTask;
                        }

                        if (targetMethod?.ReturnType == typeof(ValueTask))
                        {
                            return ValueTask.CompletedTask;
                        }

                        return null;
                }
            }
        }
    }

    private sealed class NotificationPipelineEnv : IAsyncDisposable
    {
        private readonly DbContextOptions<PayLinkDbContext> _dbOptions;

        private NotificationPipelineEnv(
            DbContextOptions<PayLinkDbContext> dbOptions,
            Guid customerId,
            Guid electroServiceId,
            Guid aquaServiceId,
            MutableClock clock)
        {
            _dbOptions = dbOptions;
            CustomerId = customerId;
            ElectroServiceId = electroServiceId;
            AquaServiceId = aquaServiceId;
            Clock = clock;
        }

        public Guid CustomerId { get; }
        public Guid ElectroServiceId { get; }
        public Guid AquaServiceId { get; }
        public MutableClock Clock { get; }

        public PayLinkDbContext NewContext() => new(_dbOptions);

        public static async Task<NotificationPipelineEnv> CreateAsync()
        {
            var clock = new MutableClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
            var dbOptions = new DbContextOptionsBuilder<PayLinkDbContext>()
                .UseInMemoryDatabase($"Batch3Notif-{Guid.NewGuid():N}")
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;

            var customerId = Guid.NewGuid();
            var walletId = Guid.NewGuid();
            var electroBillerId = Guid.NewGuid();
            var electroServiceId = Guid.NewGuid();
            var aquaBillerId = Guid.NewGuid();
            var aquaServiceId = Guid.NewGuid();
            var now = clock.GetUtcNow().UtcDateTime;

            await using var db = new PayLinkDbContext(dbOptions);
            db.Users.Add(new User { Id = customerId, Name = "Mona", Role = "Customer", PasswordHash = "h", CreatedAt = now });
            db.Customers.Add(new Customer
            {
                UserId = customerId,
                VerificationLevel = "Basic",
                MobileNumber = "+201012345678",
                RegisteredAt = now
            });
            db.Accounts.Add(new Account { Id = Guid.NewGuid(), CustomerId = customerId, Status = "ACTIVE" });
            db.Wallets.Add(new Wallet { Id = walletId, OwnerUserId = customerId, OwnerType = "CUSTOMER", Currency = "EGP" });
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                WalletId = walletId,
                Type = "CREDIT",
                Amount = 1_000m,
                Currency = "EGP",
                Reason = "Initial funding",
                CreatedAt = now
            });
            db.LimitRules.Add(new LimitRule { Id = Guid.NewGuid(), VerificationLevel = "Basic", MinPayment = 5m, MaxPayment = 10_000m, DailyLimit = 5_000m });
            db.Billers.AddRange(
                new Biller { Id = electroBillerId, Code = "ELEC-N", Name = "ElectroCo N", ServiceType = "Electricity", Protocol = "REST", Status = "Active", AdapterKey = "electroco" },
                new Biller { Id = aquaBillerId, Code = "AQUA-N", Name = "AquaCo N", ServiceType = "Water", Protocol = "SOAP", Status = "Active", AdapterKey = "aquaco" });
            db.BillerServices.AddRange(
                new BillerService { Id = electroServiceId, BillerId = electroBillerId, Name = "Electricity", MinAmount = 5m, MaxAmount = 10_000m, Status = "Active" },
                new BillerService { Id = aquaServiceId, BillerId = aquaBillerId, Name = "Water", MinAmount = 5m, MaxAmount = 10_000m, Status = "Active" });
            db.FeeRules.AddRange(
                new FeeRule { Id = Guid.NewGuid(), ServiceId = electroServiceId, Type = "Fixed", Value = 2.50m, MinFee = 0m, Tiers = "[]" },
                new FeeRule { Id = Guid.NewGuid(), ServiceId = aquaServiceId, Type = "Fixed", Value = 2.50m, MinFee = 0m, Tiers = "[]" });
            await db.SaveChangesAsync();

            return new NotificationPipelineEnv(dbOptions, customerId, electroServiceId, aquaServiceId, clock);
        }

        public async Task<CreatePaymentOutcome> CreatePaymentAsync(IPaymentBillerAdapter adapter, CreatePaymentRequest request)
        {
            await using var sp = BuildProvider(adapter);
            await using var scope = sp.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IPaymentProcessingService>().CreatePaymentAsync(request);
        }

        public async Task RunRetryAsync(IPaymentBillerAdapter adapter, Guid retryId)
        {
            await using var sp = BuildProvider(adapter);
            await using var scope = sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IPaymentRetryExecutor>().RetryAsync(retryId);
        }

        public async Task RunObserverAsync(INotificationQueue queue)
        {
            await using var db = NewContext();
            var observer = new PaymentNotificationObserver(db, queue, NullLogger<PaymentNotificationObserver>.Instance, Clock);
            await observer.ProcessPendingEventsAsync();
        }

        public async Task ProcessNotificationsAsync(
            IEnumerable<INotificationSender> senders,
            IOptions<NotificationsOptions>? options = null)
        {
            await using var db = NewContext();
            var svc = new NotificationService(db, senders, timeProvider: Clock, options: options);
            await svc.ProcessPendingAsync();
        }

        private ServiceProvider BuildProvider(IPaymentBillerAdapter adapter)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => NewContext());
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton(Options.Create(new PaymentsOptions()));
            services.AddSingleton(Options.Create(new FeesAndCommissionsOptions()));
            services.AddScoped<IAccountsAndWalletRepository, EfAccountsAndWalletRepository>();
            services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
            var inner = new TestAccountsAndWalletActorContext();
            inner.Authenticate(CustomerId, "Customer");
            services.AddScoped(_ => new PaymentActorContext(inner));
            services.AddScoped<IAccountsAndWalletActorContext>(sp => sp.GetRequiredService<PaymentActorContext>());
            services.AddScoped<IPaymentActorScopeFactory>(sp => sp.GetRequiredService<PaymentActorContext>());
            services.AddScoped<IFeesAndCommissionsRepository, EfFeesAndCommissionsRepository>();
            services.AddScoped<IFeesAndCommissionsService, FeesAndCommissionsService>();
            services.AddScoped<IFeeCalculationStrategy, FixedFeeStrategy>();
            services.AddScoped<IFeeCalculationStrategy, PercentageFeeStrategy>();
            services.AddScoped<IFeeCalculationStrategy, TieredFeeStrategy>();
            services.AddScoped<IFeeCalculationStrategy, PromotionalFeeStrategy>();
            services.AddScoped<IPaymentSystemActorProvider, PaymentSystemActorProvider>();
            services.AddScoped<IFraudCheck, BlockedAccountFraudCheck>();
            services.AddScoped<IFraudCheck, VelocityFraudCheck>();
            services.AddScoped<IFraudCheck, DailyLimitFraudCheck>();
            services.AddScoped<IFraudCheckChain, FraudCheckChain>();
            services.AddSingleton(adapter);
            services.AddScoped<IBillerAdapterRegistry, BillerAdapterRegistry>();
            services.AddLogging();
            services.AddScoped<ICustomerInputValidator, CustomerInputValidator>();
            services.AddScoped<PaymentExecutionPipeline>();
            services.AddScoped<IPaymentExecutionPipeline>(sp => sp.GetRequiredService<PaymentExecutionPipeline>());
            services.AddScoped<IPaymentRetryExecutor>(sp => sp.GetRequiredService<PaymentExecutionPipeline>());
            services.AddScoped<IPaymentProcessingService, PaymentProcessingService>();
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = NewContext();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class StubAdapter(
        string adapterKey,
        BillerDispatchResult? sendResult = null,
        BillerDispatchResult? queryResult = null) : IPaymentBillerAdapter
    {
        public bool CanHandle(string candidate) => string.Equals(candidate, adapterKey, StringComparison.OrdinalIgnoreCase);
        public Task<BillerDispatchResult> SendAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(sendResult ?? BillerDispatchResult.Succeeded($"PROV-{request.Reference}", "OK"));
        public Task<BillerDispatchResult> QueryStatusAsync(BillerDispatchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(queryResult ?? BillerDispatchResult.Succeeded($"PROV-{request.Reference}", "OK"));
    }

    private sealed class RecordingQueue : INotificationQueue
    {
        public List<Guid> PublishedIds { get; } = [];
        public Task PublishAsync(Guid notificationId, CancellationToken cancellationToken = default)
        {
            PublishedIds.Add(notificationId);
            return Task.CompletedTask;
        }
        public Task ConsumeAsync(Func<Guid, Task> handler, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ThrowingQueue : INotificationQueue
    {
        public Task PublishAsync(Guid notificationId, CancellationToken cancellationToken = default) =>
            throw new IOException("RabbitMQ broker unreachable.");
        public Task ConsumeAsync(Func<Guid, Task> handler, CancellationToken cancellationToken = default) =>
            throw new IOException("RabbitMQ broker unreachable.");
    }

    private sealed class FlakySender(NotificationChannel channel, int failAttempts) : INotificationSender
    {
        public NotificationChannel Channel { get; } = channel;
        public int Attempts { get; private set; }

        public Task SendAsync(string recipient, string message, CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Attempts <= failAttempts)
            {
                throw new InvalidOperationException("Simulated provider outage.");
            }

            return Task.CompletedTask;
        }
    }

    private sealed class RecordingIdempotentSender(NotificationChannel channel) : INotificationSender
    {
        public NotificationChannel Channel { get; } = channel;
        public List<string> IdempotencyKeys { get; } = [];

        public Task SendAsync(string recipient, string message, CancellationToken cancellationToken = default) =>
            SendAsync(recipient, message, string.Empty, cancellationToken);

        public Task SendAsync(string recipient, string message, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            IdempotencyKeys.Add(idempotencyKey);
            return Task.CompletedTask;
        }
    }

    private sealed class MutableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
