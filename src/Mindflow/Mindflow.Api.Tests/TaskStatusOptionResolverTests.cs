using Mindflow.Api.Models;
using Mindflow.Api.Services;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests;

public class TaskStatusOptionResolverTests
{
    private static TaskStatusOption Option(string name, TaskStatus category, int order) =>
        new() { Id = Guid.NewGuid(), Name = name, Color = "#000000", Category = category, SortOrder = order };

    [Fact]
    public void ForCategory_ReturnsFirstBySortOrder()
    {
        var later = Option("B", TaskStatus.InProgress, 3);
        var first = Option("A", TaskStatus.InProgress, 1);

        var result = TaskStatusOptionResolver.ForCategory([later, Option("C", TaskStatus.Completed, 0), first], TaskStatus.InProgress);

        Assert.Same(first, result);
    }

    [Fact]
    public void ForCategory_NoOptions_ReturnsNull()
    {
        Assert.Null(TaskStatusOptionResolver.ForCategory([Option("A", TaskStatus.NotStarted, 0)], TaskStatus.Completed));
    }

    [Fact]
    public void Remap_SameNameSameCategory_Wins()
    {
        var current = Option("Review", TaskStatus.InProgress, 0);
        var first = Option("Szkic", TaskStatus.InProgress, 0);
        var same = Option("review", TaskStatus.InProgress, 1);

        Assert.Same(same, TaskStatusOptionResolver.Remap(current, TaskStatus.InProgress, [first, same]));
    }

    [Fact]
    public void Remap_SameNameOtherCategory_FallsBackToFirstOfCategory()
    {
        var current = Option("Review", TaskStatus.InProgress, 0);
        var sameNameOtherCategory = Option("Review", TaskStatus.Completed, 0);
        var first = Option("Szkic", TaskStatus.InProgress, 1);

        Assert.Same(first, TaskStatusOptionResolver.Remap(current, TaskStatus.InProgress, [sameNameOtherCategory, first]));
    }

    [Fact]
    public void Remap_NullCurrent_UsesFirstOfCategory()
    {
        var first = Option("Szkic", TaskStatus.NotStarted, 0);

        Assert.Same(first, TaskStatusOptionResolver.Remap(null, TaskStatus.NotStarted, [Option("X", TaskStatus.Completed, 0), first]));
    }
}
