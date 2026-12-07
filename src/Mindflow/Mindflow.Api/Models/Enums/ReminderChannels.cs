namespace Mindflow.Api.Models.Enums;

[Flags]
public enum ReminderChannels
{
    None = 0,
    App = 1,
    Push = 2,
    Email = 4,
    Telegram = 8,
    All = App | Push | Email | Telegram
}
