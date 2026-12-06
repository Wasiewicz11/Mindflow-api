using System.Globalization;

namespace Mindflow.Api.Services.Reminders;

public static class ReminderText
{
    public static (string Title, string Body, string LocalDue) Build(
        string taskTitle, DueReminder due, TimeZoneInfo timeZone, DateTimeOffset now)
    {
        var localDue = FormatLocalDue(due.DueAt, now, timeZone);
        var lead = due.IsSnoozed
            ? "Odłożone przypomnienie"
            : due.MinutesBefore == 0 ? "Teraz" : $"Za {FormatLead(due.MinutesBefore)}";
        return ($"⏰ {Truncate(taskTitle, 80)}", due.HasDueTime ? $"{lead} · termin {localDue}" : lead, localDue);
    }

    /// <summary>Text of a custom reminder: the reminder's local time and, when the task has one, its due date.</summary>
    public static (string Title, string Body, string LocalDue) BuildCustom(
        string taskTitle, DateTimeOffset remindAt, DateOnly? dueDate, DateTimeOffset? dueAt, TimeZoneInfo timeZone, DateTimeOffset now)
    {
        var localRemind = TimeZoneInfo.ConvertTime(remindAt, timeZone).ToString("HH:mm", CultureInfo.InvariantCulture);
        var body = $"Przypomnienie · {localRemind}";
        if (dueAt is DateTimeOffset due)
        {
            var localDue = FormatLocalDue(due, now, timeZone);
            return ($"⏰ {Truncate(taskTitle, 80)}", $"{body} · termin {localDue}", localDue);
        }

        if (dueDate is DateOnly date)
            body = $"{body} · termin {FormatDay(date, now, timeZone)}";
        return ($"⏰ {Truncate(taskTitle, 80)}", body, FormatLocalDue(remindAt, now, timeZone));
    }

    private static string FormatLocalDue(DateTimeOffset dueAt, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var localDue = TimeZoneInfo.ConvertTime(dueAt, timeZone);
        var time = localDue.ToString("HH:mm", CultureInfo.InvariantCulture);
        return $"{FormatDay(DateOnly.FromDateTime(localDue.DateTime), now, timeZone)} {time}";
    }

    private static string FormatDay(DateOnly day, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, timeZone).DateTime);
        if (day == today) return "dziś";
        if (day == today.AddDays(1)) return "jutro";
        return day.ToString("dd.MM", CultureInfo.InvariantCulture);
    }

    private static string FormatLead(int minutes)
    {
        if (minutes < 60) return $"{minutes} min";
        if (minutes % 1440 == 0) return minutes == 1440 ? "1 dzień" : $"{minutes / 1440} dni";
        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest == 0 ? $"{hours} h" : $"{hours} h {rest} min";
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength) return value;
        var cut = maxLength - 1;
        if (char.IsHighSurrogate(value[cut - 1])) cut--;
        return $"{value[..cut]}…";
    }
}
