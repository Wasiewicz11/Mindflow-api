namespace Mindflow.Api.Services.Reminders;

public interface IReminderDispatcher
{
    Task<IReadOnlyList<string>> DispatchAsync(ReminderMessage message, CancellationToken ct);

    /// <summary>Sends only through the named channels; null means all of them.</summary>
    Task<IReadOnlyList<string>> DispatchAsync(ReminderMessage message, IReadOnlyCollection<string>? channelNames, CancellationToken ct);
}

public class ReminderDispatcher(IEnumerable<IReminderChannel> channels, ILogger<ReminderDispatcher> logger) : IReminderDispatcher
{
    public Task<IReadOnlyList<string>> DispatchAsync(ReminderMessage message, CancellationToken ct) =>
        DispatchAsync(message, null, ct);

    public async Task<IReadOnlyList<string>> DispatchAsync(ReminderMessage message, IReadOnlyCollection<string>? channelNames, CancellationToken ct)
    {
        var delivered = new List<string>();
        foreach (var channel in channels.Where(channel => channelNames is null || channelNames.Contains(channel.Name)))
        {
            try
            {
                if (await channel.SendAsync(message, ct)) delivered.Add(channel.Name);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Reminder channel {Channel} failed for task {TaskId}.", channel.Name, message.TaskId);
            }
        }

        return delivered;
    }
}
