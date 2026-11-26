using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models;

namespace Mindflow.Api.Data;

public static class CalendarBlockQueries
{
    /// <summary>Leaves out blocks whose task is in the trash.</summary>
    public static IQueryable<CalendarBlock> WithoutTrashedTasks(this IQueryable<CalendarBlock> blocks, MindflowDbContext db) =>
        blocks.Where(block => block.TaskId == null
                              || !db.Tasks.IgnoreQueryFilters().Any(task => task.Id == block.TaskId && task.DeletedAt != null));
}
