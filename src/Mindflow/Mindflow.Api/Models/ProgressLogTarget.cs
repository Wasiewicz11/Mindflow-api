namespace Mindflow.Api.Models;

/// <summary>A project timeline (project entries plus entries of tasks currently in it) or a single task's log.</summary>
public readonly record struct ProgressLogTarget(Guid? ProjectId, Guid? TaskId)
{
    public static ProgressLogTarget ForProject(Guid projectId) => new(projectId, null);
    public static ProgressLogTarget ForTask(Guid taskId) => new(null, taskId);
}
