using Mindflow.Api.Models;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services;

public static class TaskStatusOptionResolver
{
    public static TaskStatusOption? ForCategory(IEnumerable<TaskStatusOption> options, TaskStatus category) =>
        options.Where(option => option.Category == category).OrderBy(option => option.SortOrder).FirstOrDefault();

    public static TaskStatusOption? Remap(TaskStatusOption? current, TaskStatus category, IEnumerable<TaskStatusOption> target)
    {
        var options = target.ToList();
        var sameName = current is null
            ? null
            : options.FirstOrDefault(option => option.Category == category
                && string.Equals(option.Name, current.Name, StringComparison.OrdinalIgnoreCase));
        return sameName ?? ForCategory(options, category);
    }
}
