using System.Text.Json;
using CustomCodeFramework.Messaging.Outbox;
using CustomCodeFramework.Messaging.Outbox.Processing;
using CustomCodeFramework.Redis.Streams.Abstractions;
using CustomCodeFramework.Redis.Streams.Messages;
using Dhole.Storage.Persistence.DbContexts;
using Dhole.Storage.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Storage.Worker.Outbox;

internal sealed class OutboxProcessor(
    ServiceDbContext dbContext,
    IRedisStreamPublisher redisStreamPublisher,
    IConfiguration configuration,
    ILogger<OutboxProcessor> logger
) : IOutboxProcessor
{
    public async Task<OutboxProcessingResult> ProcessAsync(
        int batchSize,
        CancellationToken cancellationToken = default
    )
    {
        var messages = await dbContext
            .OutboxMessages.Where(x =>
                x.Status == OutboxMessageStatus.Pending
                || (x.Status == OutboxMessageStatus.Failed && x.RetryCount < 5)
            )
            .OrderBy(x => x.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (messages.Count == 0)
        {
            return OutboxProcessingResult.Empty;
        }

        var processedCount = 0;
        var failedCount = 0;

        foreach (var message in messages)
        {
            try
            {
                var payload = JsonSerializer.Deserialize<object>(message.PayloadJson);
                var streamName = ResolveStreamName(message.EventName);

                await redisStreamPublisher.PublishAsync(
                    new RedisStreamMessage
                    {
                        StreamName = streamName,
                        MessageType = message.EventName,
                        Payload = payload ?? message.PayloadJson,
                        Headers = CreateHeaders(message),
                    },
                    cancellationToken
                );

                message.Status = OutboxMessageStatus.Processed;
                message.ProcessedAtUtc = DateTime.UtcNow;
                message.ErrorMessage = null;

                processedCount++;
            }
            catch (Exception exception)
            {
                message.RetryCount++;
                message.Status = message.RetryCount >= 5
                    ? OutboxMessageStatus.Failed
                    : OutboxMessageStatus.Pending;
                message.ErrorMessage = exception.Message;

                failedCount++;

                logger.LogError(
                    exception,
                    "Failed to publish storage outbox message {EventId}.",
                    message.EventId
                );
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var hasMoreMessages = await dbContext.OutboxMessages.AnyAsync(
            x => x.Status == OutboxMessageStatus.Pending
                || (x.Status == OutboxMessageStatus.Failed && x.RetryCount < 5),
            cancellationToken
        );

        return new OutboxProcessingResult(processedCount, failedCount, hasMoreMessages);
    }

    private string ResolveStreamName(string eventName)
    {
        if (eventName == AnalyticsChange.EventName)
            return AnalyticsChange.ResolveStream(configuration);
        if (eventName == "storage.file.changed.v1")
            return "dhole.storage.realtime.v1";
        return configuration[$"Redis:Streams:Destinations:{eventName}"]
            ?? configuration["Redis:Streams:DefaultStreamName"]
            ?? "dhole.storage.events";
    }

    private static Dictionary<string, string> CreateHeaders(OutboxMessage message)
    {
        var headers = new Dictionary<string, string>
        {
            ["event_id"] = message.EventId.ToString(),
            ["event_type"] = message.EventType,
            ["event_name"] = message.EventName,
            ["source_service"] = message.SourceService,
            ["created_at_utc"] = message.CreatedAtUtc.ToString("O"),
        };

        if (!string.IsNullOrWhiteSpace(message.CorrelationId))
        {
            headers["correlation_id"] = message.CorrelationId;
        }

        return headers;
    }
}
