using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Reminders;

namespace Mindflow.Api.Tests.Reminders;

public class ReminderChannelNamesTests
{
    [Fact]
    public void Parses_names_into_flags_ignoring_case_and_duplicates()
    {
        Assert.True(ReminderChannelNames.TryParse(["app", "Email", "email"], out var channels));
        Assert.Equal(ReminderChannels.App | ReminderChannels.Email, channels);
    }

    [Theory]
    [InlineData]
    [InlineData("sms")]
    [InlineData("app", "")]
    public void Rejects_empty_or_unknown_names(params string[] names)
    {
        Assert.False(ReminderChannelNames.TryParse(names, out _));
    }

    [Fact]
    public void Rejects_missing_list()
    {
        Assert.False(ReminderChannelNames.TryParse(null, out _));
    }

    [Fact]
    public void Lists_names_in_a_fixed_order()
    {
        Assert.Equal(["app", "push", "email", "telegram"], ReminderChannelNames.ToNames((ReminderChannels)15));
        Assert.Equal(["push", "telegram"], ReminderChannelNames.ToNames(ReminderChannels.Telegram | ReminderChannels.Push));
        Assert.Empty(ReminderChannelNames.ToNames(ReminderChannels.None));
    }
}
