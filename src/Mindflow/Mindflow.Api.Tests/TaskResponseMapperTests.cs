using Mindflow.Api.Models;
using Mindflow.Api.Services;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests;

public class TaskResponseMapperTests
{
    [Fact]
    public void External_reference_is_exposed_in_list_and_detail_responses()
    {
        var task = BuildTask();
        task.ExternalSource = "rendmark";
        task.ExternalId = "task-42";
        task.ExternalUrl = "https://app.rendmark.pl/tasks/42";

        var list = TaskResponseMapper.ToListResponse(task);
        var detail = TaskResponseMapper.ToDetailResponse(task);

        Assert.Equal(("rendmark", "task-42", "https://app.rendmark.pl/tasks/42"), (list.ExternalSource, list.ExternalId, list.ExternalUrl));
        Assert.Equal(("rendmark", "task-42", "https://app.rendmark.pl/tasks/42"), (detail.ExternalSource, detail.ExternalId, detail.ExternalUrl));
    }

    [Fact]
    public void Task_without_external_reference_returns_nulls()
    {
        var detail = TaskResponseMapper.ToDetailResponse(BuildTask());

        Assert.Null(detail.ExternalSource);
        Assert.Null(detail.ExternalId);
        Assert.Null(detail.ExternalUrl);
    }

    [Fact]
    public void Status_option_is_exposed_in_list_and_detail_responses()
    {
        var task = BuildTask();
        var option = new TaskStatusOption
        {
            Id = Guid.NewGuid(),
            TemplateId = Guid.NewGuid(),
            Name = "Czeka na review",
            Color = "#f59e0b",
            Category = TaskStatus.InProgress
        };
        task.Status = TaskStatus.InProgress;
        task.StatusOptionId = option.Id;
        task.StatusOption = option;

        var list = TaskResponseMapper.ToListResponse(task);
        var detail = TaskResponseMapper.ToDetailResponse(task);

        Assert.Equal((option.Id, "Czeka na review", "#f59e0b"), (list.StatusOptionId!.Value, list.StatusName, list.StatusColor));
        Assert.Equal((option.Id, "Czeka na review", "#f59e0b"), (detail.StatusOptionId!.Value, detail.StatusName, detail.StatusColor));
    }

    [Fact]
    public void Task_without_status_option_returns_nulls()
    {
        var list = TaskResponseMapper.ToListResponse(BuildTask());
        var detail = TaskResponseMapper.ToDetailResponse(BuildTask());

        Assert.Null(list.StatusOptionId);
        Assert.Null(list.StatusName);
        Assert.Null(list.StatusColor);
        Assert.Null(detail.StatusOptionId);
        Assert.Null(detail.StatusName);
        Assert.Null(detail.StatusColor);
    }

    private static TaskItem BuildTask() => new()
    {
        Id = Guid.NewGuid(),
        UserId = Guid.NewGuid(),
        Content = "Montaż",
        CreatedAt = DateTimeOffset.UtcNow
    };
}
