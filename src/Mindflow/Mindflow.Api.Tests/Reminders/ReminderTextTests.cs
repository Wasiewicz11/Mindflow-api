using Mindflow.Api.Services.Reminders;

namespace Mindflow.Api.Tests.Reminders;

public class ReminderTextTests
{
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    private static DateTimeOffset At(string value) =>
        new(DateTime.Parse(value), Warsaw.GetUtcOffset(DateTime.Parse(value)));

    [Theory]
    [InlineData(0, "Teraz", "dziś 14:00")]
    [InlineData(10, "Za 10 min", "dziś 14:00")]
    [InlineData(90, "Za 1 h 30 min", "dziś 14:00")]
    [InlineData(120, "Za 2 h", "dziś 14:00")]
    [InlineData(1440, "Za 1 dzień", "jutro 14:00")]
    public void Body_says_how_long_until_due(int minutes, string lead, string localDue)
    {
        var due = new DueReminder(At("2030-01-10 14:00"), At("2030-01-10 14:00").AddMinutes(-minutes), minutes, false, "k");
        var text = ReminderText.Build("Telefon", due, Warsaw, At("2030-01-10 14:00").AddMinutes(-minutes));

        Assert.Equal("⏰ Telefon", text.Title);
        Assert.StartsWith(lead, text.Body);
        Assert.Contains(localDue, text.Body);
        Assert.Equal(localDue, text.LocalDue);
    }

    [Fact]
    public void Tomorrow_and_other_days_are_named()
    {
        var due = new DueReminder(At("2030-01-11 09:00"), At("2030-01-10 09:00"), 1440, false, "k");
        Assert.Equal("jutro 09:00", ReminderText.Build("X", due, Warsaw, At("2030-01-10 09:00")).LocalDue);
        var later = new DueReminder(At("2030-01-14 09:00"), At("2030-01-10 09:00"), 5760, false, "k");
        Assert.Equal("14.01 09:00", ReminderText.Build("X", later, Warsaw, At("2030-01-10 09:00")).LocalDue);
    }

    [Fact]
    public void Truncation_never_leaves_a_lone_surrogate()
    {
        var due = new DueReminder(At("2030-01-10 14:00"), At("2030-01-10 14:00"), 0, false, "k");
        var text = ReminderText.Build(new string('a', 78) + "😀😀", due, Warsaw, At("2030-01-10 14:00"));

        Assert.DoesNotContain(text.Title.Where(char.IsSurrogate), _ => true);
        Assert.EndsWith("…", text.Title);
    }

    [Fact]
    public void Snoozed_reminder_says_so_and_long_titles_are_cut()
    {
        var due = new DueReminder(At("2030-01-10 14:00"), At("2030-01-10 14:10"), 10, true, "k");
        var text = ReminderText.Build(new string('a', 200), due, Warsaw, At("2030-01-10 14:10"));
        Assert.StartsWith("Odłożone przypomnienie", text.Body);
        Assert.True(text.Title.Length <= 82);
    }

    [Fact]
    public void Custom_reminder_names_its_time_and_the_due_moment()
    {
        var text = ReminderText.BuildCustom("Telefon", At("2030-01-10 09:00"), new DateOnly(2030, 1, 11), At("2030-01-11 17:00"), Warsaw, At("2030-01-10 09:00"));

        Assert.Equal("⏰ Telefon", text.Title);
        Assert.Equal("Przypomnienie · 09:00 · termin jutro 17:00", text.Body);
        Assert.Equal("jutro 17:00", text.LocalDue);
    }

    [Fact]
    public void Custom_reminder_without_due_time_shows_the_day_or_nothing()
    {
        var dated = ReminderText.BuildCustom("Telefon", At("2030-01-10 09:00"), new DateOnly(2030, 1, 14), null, Warsaw, At("2030-01-10 09:00"));
        var undated = ReminderText.BuildCustom("Telefon", At("2030-01-10 09:00"), null, null, Warsaw, At("2030-01-10 09:02"));

        Assert.Equal("Przypomnienie · 09:00 · termin 14.01", dated.Body);
        Assert.Equal("dziś 09:00", dated.LocalDue);
        Assert.Equal("Przypomnienie · 09:00", undated.Body);
        Assert.Equal("dziś 09:00", undated.LocalDue);
    }

    [Fact]
    public void Snoozed_reminder_without_due_time_has_no_due_part()
    {
        var due = new DueReminder(At("2030-01-10 09:10"), At("2030-01-10 09:10"), 0, true, "k", HasDueTime: false);
        var text = ReminderText.Build("Telefon", due, Warsaw, At("2030-01-10 09:10"));

        Assert.Equal("Odłożone przypomnienie", text.Body);
        Assert.Equal("dziś 09:10", text.LocalDue);
    }
}
