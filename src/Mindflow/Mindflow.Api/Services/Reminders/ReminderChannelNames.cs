using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Services.Reminders;

/// <summary>Maps reminder channel flags to the names used by <see cref="IReminderChannel"/> and the API.</summary>
public static class ReminderChannelNames
{
    public const string App = "app";
    public const string Push = "push";
    public const string Email = "email";
    public const string Telegram = "telegram";

    private static readonly (ReminderChannels Flag, string Name)[] All =
    [
        (ReminderChannels.App, App),
        (ReminderChannels.Push, Push),
        (ReminderChannels.Email, Email),
        (ReminderChannels.Telegram, Telegram)
    ];

    public static bool TryParse(IEnumerable<string?>? names, out ReminderChannels channels)
    {
        channels = ReminderChannels.None;
        if (names is null) return false;

        foreach (var name in names)
        {
            var normalized = name?.Trim();
            var match = All.FirstOrDefault(c => string.Equals(c.Name, normalized, StringComparison.OrdinalIgnoreCase));
            if (match.Name is null) return false;
            channels |= match.Flag;
        }

        return channels != ReminderChannels.None;
    }

    public static IReadOnlyList<string> ToNames(ReminderChannels channels) =>
        All.Where(c => channels.HasFlag(c.Flag)).Select(c => c.Name).ToList();
}
