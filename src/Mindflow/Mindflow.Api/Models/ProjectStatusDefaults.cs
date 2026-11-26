namespace Mindflow.Api.Models;

/// <summary>The status template every user starts with.</summary>
public static class ProjectStatusDefaults
{
    public const string TemplateName = "Domyślny";

    public static readonly (string Name, string Color)[] Statuses =
    [
        ("W toku", "#3b82f6"),
        ("Wstrzymany", "#f59e0b"),
        ("Zakończony", "#22c55e")
    ];

    public static ProjectStatusTemplate Create(Guid userId, DateTimeOffset now)
    {
        var id = Guid.NewGuid();
        return new ProjectStatusTemplate
        {
            Id = id,
            UserId = userId,
            Name = TemplateName,
            IsDefault = true,
            CreatedAt = now,
            Statuses = Statuses
                .Select((status, index) => new ProjectStatusOption
                {
                    Id = Guid.NewGuid(),
                    TemplateId = id,
                    Name = status.Name,
                    Color = status.Color,
                    SortOrder = index
                })
                .ToList()
        };
    }
}
