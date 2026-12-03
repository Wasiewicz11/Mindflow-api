using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Dictation;
using Mindflow.Api.Services.Reminders;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Ai.Agent;

/// <summary>Treats the model's JSON as untrusted: maps refs back to ids, validates every field and explains each rejection.</summary>
public sealed partial class AgentPlanParser
{
    public const int MaxNote = 2000;
    private const int MaxTitle = 1000;
    private const int MaxSubtasks = 20;
    private const int MaxSummary = 1000;
    private const int MaxTranscript = 5000;
    private const int MaxHeadline = 600;
    private const int MaxReportNote = 300;

    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");
    private static readonly string[] Weekdays = ["nd", "pn", "wt", "śr", "cz", "pt", "sb"];

    private readonly AgentContext context;
    private readonly AgentMode mode;
    private readonly List<AgentAction> actions = [];
    private readonly List<string> warnings = [];
    private readonly Dictionary<string, int> newTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, int> taskUpdates = [];
    private readonly Dictionary<Guid, int> projectStatuses = [];

    private AgentPlanParser(AgentContext context, AgentMode mode)
    {
        this.context = context;
        this.mode = mode;
    }

    public static AgentDraft Parse(string? raw, AgentContext context, int maxActions, AgentMode mode = AgentMode.Plan) =>
        new AgentPlanParser(context, mode).Run(raw, maxActions);

    private AgentDraft Run(string? raw, int maxActions)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(DictationResultParser.StripFences(raw ?? ""));
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return new AgentDraft("", "Nie udało się odczytać odpowiedzi AI. Spróbuj jeszcze raz.", [], []);
        }

        if (root.ValueKind != JsonValueKind.Object)
            return new AgentDraft("", "Nie udało się odczytać odpowiedzi AI. Spróbuj jeszcze raz.", [], []);

        if (root.TryGetProperty("actions", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (actions.Count >= maxActions)
                {
                    warnings.Add($"Pokazuję tylko pierwsze {maxActions} zmian.");
                    break;
                }
                if (item.ValueKind == JsonValueKind.Object && Add(item) is { } warning) warnings.Add(warning);
            }
        }

        var report = mode == AgentMode.Analysis ? Report(root) : null;
        var summary = Text(root, "summary")?.Trim();
        summary = Clip(mode == AgentMode.Analysis ? Humanize(summary) : summary, MaxSummary);
        return new AgentDraft(
            Clip(Text(root, "transcript")?.Trim(), MaxTranscript) ?? "",
            string.IsNullOrEmpty(summary) ? DefaultSummary() : summary,
            actions,
            warnings,
            report);
    }

    private AgentReport? Report(JsonElement root)
    {
        if (!root.TryGetProperty("report", out var report) || report.ValueKind != JsonValueKind.Object) return null;

        var items = new List<AgentReportItem>();
        if (report.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (items.Count >= AgentPrompts.MaxReportItems)
                {
                    warnings.Add($"Pokazuję tylko pierwsze {AgentPrompts.MaxReportItems} pozycji analizy.");
                    break;
                }
                if (item.ValueKind != JsonValueKind.Object) continue;
                var entry = ReportItem(item, out var warning);
                if (entry is not null) items.Add(entry);
                if (warning is not null) warnings.Add(warning);
            }
        }

        var headline = Clip(Humanize(Collapse(Text(report, "headline"))), MaxHeadline) ?? "";
        return headline.Length == 0 && items.Count == 0 ? null : new AgentReport(headline, items);
    }

    private AgentReportItem? ReportItem(JsonElement item, out string? warning)
    {
        warning = null;
        if (!TryEnum<AgentReportKind>(item, "kind", out var kind) || kind is null)
        {
            warning = "Pominąłem pozycję analizy o nieznanym rodzaju.";
            return null;
        }

        var reference = Text(item, "ref")?.Trim();
        var note = Clip(Humanize(Collapse(Text(item, "note"))), MaxReportNote) ?? "";
        if (context.Task(reference) is { } task)
        {
            var project = context.ProjectById(task.ProjectId);
            return new AgentReportItem(kind.Value, task.Title, task.Id, project?.Id, project?.Name, note);
        }
        if (context.Project(reference) is { } found)
            return new AgentReportItem(kind.Value, found.Name, null, found.Id, null, note);

        warning = $"Pominąłem pozycję analizy: nie znam {Short(string.IsNullOrEmpty(reference) ? "brak" : reference)}.";
        return null;
    }

    private string? Humanize(string? text) => text is null ? null : TaskRefPattern().Replace(text, match =>
        context.Task(match.Value) is { } task ? $"„{task.Title}”" : match.Value);

    private string? Add(JsonElement item)
    {
        var kind = Text(item, "kind")?.Trim();
        if (kind is null || !Enum.GetNames<AgentActionKind>().Contains(kind))
        {
            return kind?.StartsWith("Delete", StringComparison.OrdinalIgnoreCase) == true
                ? "Agent niczego nie usuwa, pominąłem usuwanie."
                : $"Pominąłem nieznany rodzaj zmiany „{Short(kind ?? "brak")}”.";
        }

        var parsed = Enum.Parse<AgentActionKind>(kind);
        if (mode == AgentMode.Analysis && parsed is not (AgentActionKind.UpdateTask or AgentActionKind.ScheduleTask))
        {
            return parsed switch
            {
                AgentActionKind.CreateTask => "W analizie nie proponuję nowych zadań, pominąłem jedno.",
                AgentActionKind.AddProjectNote => "W analizie nie proponuję wpisów w dzienniku, pominąłem jeden.",
                _ => "W analizie nie zmieniam statusów projektów, pominąłem jeden."
            };
        }

        return parsed switch
        {
            AgentActionKind.CreateTask => CreateTask(item),
            AgentActionKind.UpdateTask => UpdateTask(item),
            AgentActionKind.ScheduleTask => ScheduleTask(item),
            AgentActionKind.AddProjectNote => AddProjectNote(item),
            _ => SetProjectStatus(item)
        };
    }

    private string? CreateTask(JsonElement item)
    {
        var title = Clip(Capitalize(Collapse(Text(item, "content"))), MaxTitle);
        if (title is null) return "Pominąłem nowe zadanie bez tytułu.";

        var label = $"Pominąłem nowe zadanie „{Short(title)}”";
        var projectRef = Text(item, "projectRef");
        var project = context.Project(projectRef);
        if (!string.IsNullOrWhiteSpace(projectRef) && project is null) return $"{label}: nie znam projektu {Short(projectRef)}.";
        if (!TryDate(item, "dueDate", out var dueDate)) return $"{label}: nieprawidłowy termin.";
        if (!TryTime(item, "dueTime", out var dueTime)) return $"{label}: nieprawidłowa godzina.";
        if (dueTime is not null && dueDate is null) return $"{label}: godzina wymaga terminu.";
        if (!TryEnum<TaskPriority>(item, "priority", out var priority)) return $"{label}: nieprawidłowy priorytet.";
        if (!TryHours(item, out var hours)) return $"{label}: nieprawidłowa estymata.";
        var subtasks = Subtasks(item);

        var changes = new List<AgentChange>();
        if (project is not null) changes.Add(new AgentChange("project", "Projekt", null, project.Name));
        if (dueDate is not null) changes.Add(new AgentChange("dueDate", "Termin", null, Date(dueDate)));
        if (dueTime is not null) changes.Add(new AgentChange("dueTime", "Godzina", null, Time(dueTime)));
        if (priority is not null) changes.Add(new AgentChange("priority", "Priorytet", null, priority.ToString()));
        if (hours is not null) changes.Add(new AgentChange("estimatedHours", "Estymata", null, Hours(hours.Value)));
        if (subtasks.Count > 0) changes.Add(new AgentChange("subtasks", "Podzadania", null, string.Join(", ", subtasks)));

        newTasks[NewRef(Text(item, "ref"))] = actions.Count;
        Push(new AgentAction
        {
            Kind = AgentActionKind.CreateTask,
            Title = title,
            ProjectId = project?.Id,
            Changes = changes,
            Content = title,
            DueDate = dueDate,
            DueTime = dueTime,
            Priority = priority,
            EstimatedHours = hours,
            Subtasks = subtasks
        });
        return null;
    }

    private string? UpdateTask(JsonElement item)
    {
        var reference = Text(item, "taskRef");
        var task = context.Task(reference);
        if (task is null) return $"Pominąłem zmianę: nie znam zadania {Short(reference ?? "brak")}.";

        var label = $"Pominąłem zmianę „{Short(task.Title)}”";
        var clearDueDate = Bool(item, "clearDueDate");
        var clearDueTime = Bool(item, "clearDueTime");
        if (!TryDate(item, "dueDate", out var dueDate)) return $"{label}: nieprawidłowy termin.";
        if (!TryTime(item, "dueTime", out var dueTime)) return $"{label}: nieprawidłowa godzina.";
        if ((clearDueDate && dueDate is not null) || (clearDueTime && dueTime is not null)) return $"{label}: sprzeczne zmiany terminu.";
        if (!TryEnum<TaskPriority>(item, "priority", out var priority)) return $"{label}: nieprawidłowy priorytet.";
        if (!TryEnum<TaskStatus>(item, "status", out var status)) return $"{label}: nieprawidłowy status.";
        var projectRef = Text(item, "projectRef");
        if (mode == AgentMode.Analysis && !string.IsNullOrWhiteSpace(projectRef))
        {
            warnings.Add($"W analizie nie przenoszę zadań między projektami, pominąłem przeniesienie „{Short(task.Title)}”.");
            projectRef = null;
        }
        var project = context.Project(projectRef);
        if (!string.IsNullOrWhiteSpace(projectRef) && project is null) return $"{label}: nie znam projektu {Short(projectRef)}.";

        var before = new AgentTaskState(task.DueDate, task.DueTime, task.Priority, task.ProjectId, task.Status);
        var merged = taskUpdates.TryGetValue(task.Id, out var index);
        var start = merged ? actions[index].After! : before;
        var after = start;
        if (clearDueDate) after = after with { DueDate = null, DueTime = null };
        else if (dueDate is not null) after = after with { DueDate = dueDate };
        if (clearDueTime) after = after with { DueTime = null };
        else if (dueTime is not null) after = after with { DueTime = dueTime };
        if (priority is not null) after = after with { Priority = priority.Value };
        if (project is not null) after = after with { ProjectId = project.Id };
        if (status is not null) after = after with { Status = status.Value };
        if (after.DueTime is not null && after.DueDate is null) return $"{label}: godzina wymaga terminu.";

        var fields = before.ChangedFields(after);
        if (after == start || fields.Count == 0) return $"„{Short(task.Title)}” już ma te ustawienia, pominąłem.";

        var action = new AgentAction
        {
            Id = merged ? index : actions.Count,
            Kind = AgentActionKind.UpdateTask,
            Title = task.Title,
            TaskId = task.Id,
            ProjectId = after.ProjectId,
            Changes = fields.Select(field => TaskChange(field, before, after)).ToList(),
            Fields = fields,
            Before = before,
            After = after
        };
        if (merged)
        {
            actions[index] = action;
        }
        else
        {
            taskUpdates[task.Id] = actions.Count;
            actions.Add(action);
        }
        return null;
    }

    private string? ScheduleTask(JsonElement item)
    {
        var reference = Text(item, "taskRef")?.Trim() ?? "";
        Guid? taskId = null;
        int? dependsOn = null;
        string title;
        Guid? projectId;
        if (newTasks.TryGetValue(reference, out var parent))
        {
            dependsOn = parent;
            title = actions[parent].Title;
            projectId = actions[parent].ProjectId;
        }
        else if (context.Task(reference) is { } task)
        {
            taskId = task.Id;
            title = task.Title;
            projectId = task.ProjectId;
        }
        else
        {
            return $"Pominąłem blok w kalendarzu: nie znam zadania {Short(reference.Length == 0 ? "brak" : reference)}.";
        }

        var label = $"Pominąłem blok „{Short(title)}”";
        if (!TryDate(item, "date", out var date) || date is null || date < context.Today.AddDays(-7) || date > context.Today.AddDays(365))
            return $"{label}: nieprawidłowy dzień.";
        if (!TryTime(item, "start", out var start) || !TryTime(item, "end", out var end) || start is null || end is null)
            return $"{label}: nieprawidłowe godziny.";
        var minutes = (int)(end.Value.ToTimeSpan() - start.Value.ToTimeSpan()).TotalMinutes;
        if (minutes < 5) return $"{label}: koniec musi być po początku.";
        if (LocalTime.ToUtc(date.Value, start.Value, context.Zone) is not { } startAt) return $"{label}: ta godzina nie istnieje w strefie czasowej.";

        if (context.Busy.Any(slot => slot.Date == date && slot.Start < end && slot.End > start))
            warnings.Add($"Blok „{Short(title)}” nakłada się na zajęty termin.");
        Push(new AgentAction
        {
            Kind = AgentActionKind.ScheduleTask,
            Title = title,
            TaskId = taskId,
            ProjectId = projectId,
            DependsOn = dependsOn,
            Changes = [new AgentChange("block", "Kalendarz", null, $"{Date(date)}, {Time(start)}–{Time(end)}")],
            StartAt = startAt,
            DurationMinutes = minutes
        });
        return null;
    }

    private string? AddProjectNote(JsonElement item)
    {
        var reference = Text(item, "projectRef");
        var project = context.Project(reference);
        if (project is null) return $"Pominąłem wpis w dzienniku: nie znam projektu {Short(reference ?? "brak")}.";

        var content = Text(item, "content")?.Trim();
        if (string.IsNullOrEmpty(content)) return $"Pominąłem pusty wpis w dzienniku „{project.Name}”.";
        if (content.Length > MaxNote) return $"Pominąłem wpis w dzienniku „{project.Name}”: może mieć najwyżej {MaxNote} znaków.";

        Push(new AgentAction
        {
            Kind = AgentActionKind.AddProjectNote,
            Title = project.Name,
            ProjectId = project.Id,
            Changes = [new AgentChange("note", "Wpis w dzienniku", null, content)],
            Content = content
        });
        return null;
    }

    private string? SetProjectStatus(JsonElement item)
    {
        var reference = Text(item, "projectRef");
        var project = context.Project(reference);
        if (project is null) return $"Pominąłem zmianę statusu: nie znam projektu {Short(reference ?? "brak")}.";

        var label = $"Pominąłem status projektu „{project.Name}”";
        if (project.SpaceId is null) return $"{label}: projekt nie należy do przestrzeni.";
        var name = Text(item, "status")?.Trim();
        AgentStatusOption? target = null;
        if (!string.IsNullOrEmpty(name))
        {
            target = project.Statuses.FirstOrDefault(s => string.Equals(s.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (target is null) return $"{label}: nie ma statusu „{Short(name)}”.";
        }
        if (target?.Id == project.StatusId) return $"Projekt „{project.Name}” już ma ten status, pominąłem.";

        var merged = projectStatuses.TryGetValue(project.Id, out var index);
        var action = new AgentAction
        {
            Id = merged ? index : actions.Count,
            Kind = AgentActionKind.SetProjectStatus,
            Title = project.Name,
            ProjectId = project.Id,
            Changes = [new AgentChange("status", "Status", project.StatusName ?? "brak", target?.Name ?? "brak")],
            StatusTemplateId = project.StatusTemplateId,
            StatusBefore = project.StatusId,
            StatusAfter = target?.Id
        };
        if (merged)
        {
            actions[index] = action;
        }
        else
        {
            projectStatuses[project.Id] = actions.Count;
            actions.Add(action);
        }
        return null;
    }

    private void Push(AgentAction action) => actions.Add(action with { Id = actions.Count });

    private AgentChange TaskChange(string field, AgentTaskState before, AgentTaskState after) => field switch
    {
        "dueDate" => new AgentChange(field, "Termin", Date(before.DueDate), Date(after.DueDate)),
        "dueTime" => new AgentChange(field, "Godzina", Time(before.DueTime), Time(after.DueTime)),
        "priority" => new AgentChange(field, "Priorytet", before.Priority.ToString(), after.Priority.ToString()),
        "projectId" => new AgentChange("project", "Projekt", ProjectName(before.ProjectId), ProjectName(after.ProjectId)),
        _ => new AgentChange(field, "Status", StatusLabel(before.Status), StatusLabel(after.Status))
    };

    private string NewRef(string? requested)
    {
        var reference = requested?.Trim().ToUpperInvariant();
        if (reference is not null && NewRefPattern().IsMatch(reference) && !newTasks.ContainsKey(reference)) return reference;

        var next = newTasks.Count + 1;
        while (newTasks.ContainsKey($"N{next}")) next++;
        return $"N{next}";
    }

    private string DefaultSummary()
    {
        if (actions.Count == 0) return "Nie mam zmian do zaproponowania.";
        var noun = actions.Count == 1 ? "zmianę"
            : actions.Count % 10 is >= 2 and <= 4 && actions.Count % 100 is < 12 or > 14 ? "zmiany"
            : "zmian";
        return $"Proponuję {actions.Count} {noun}.";
    }

    private string ProjectName(Guid? projectId) =>
        projectId is null ? "brak" : context.ProjectById(projectId)?.Name ?? "inny projekt";

    private static string StatusLabel(TaskStatus status) => status switch
    {
        TaskStatus.InProgress => "W trakcie",
        TaskStatus.Completed => "Zrobione",
        _ => "Do zrobienia"
    };

    private string Date(DateOnly? date)
    {
        if (date is not { } value) return "brak";
        var day = $"{Weekdays[(int)value.DayOfWeek]} {value.ToString(value.Year == context.Today.Year ? "d.MM" : "d.MM.yyyy", CultureInfo.InvariantCulture)}";
        return (value.DayNumber - context.Today.DayNumber) switch
        {
            0 => "dziś",
            1 => $"jutro ({day})",
            -1 => $"wczoraj ({day})",
            _ => day
        };
    }

    private static string Time(TimeOnly? time) => time?.ToString("H:mm", CultureInfo.InvariantCulture) ?? "brak";

    private static string Hours(decimal hours) => $"{hours.ToString("0.##", Polish)} h";

    private bool TryDate(JsonElement item, string name, out DateOnly? value)
    {
        value = null;
        var text = Text(item, name)?.Trim();
        if (string.IsNullOrEmpty(text)) return true;
        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || date < context.Today.AddYears(-1) || date > context.Today.AddYears(5))
            return false;
        value = date;
        return true;
    }

    private static bool TryTime(JsonElement item, string name, out TimeOnly? value)
    {
        value = null;
        var text = Text(item, name)?.Trim();
        if (string.IsNullOrEmpty(text)) return true;
        if (!TimeOnly.TryParseExact(text, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return false;
        value = time;
        return true;
    }

    private static bool TryEnum<T>(JsonElement item, string name, out T? value) where T : struct, Enum
    {
        value = null;
        var text = Text(item, name)?.Trim();
        if (string.IsNullOrEmpty(text)) return true;
        var match = Enum.GetNames<T>().FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
        if (match is null) return false;
        value = Enum.Parse<T>(match);
        return true;
    }

    private static bool TryHours(JsonElement item, out decimal? value)
    {
        value = null;
        if (!item.TryGetProperty("estimatedHours", out var element) || element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDecimal(out var hours)) return false;
        hours = Math.Round(hours, 2);
        if (hours is < 0.01m or > 1000m) return false;
        value = hours;
        return true;
    }

    private static List<string> Subtasks(JsonElement item)
    {
        var result = new List<string>();
        if (!item.TryGetProperty("subtasks", out var subtasks) || subtasks.ValueKind != JsonValueKind.Array) return result;
        foreach (var subtask in subtasks.EnumerateArray())
        {
            var text = subtask.ValueKind == JsonValueKind.String ? Clip(Capitalize(Collapse(subtask.GetString()?.Replace("\0", ""))), MaxTitle) : null;
            if (text is not null && result.Count < MaxSubtasks && !result.Contains(text, StringComparer.OrdinalIgnoreCase)) result.Add(text);
        }
        return result;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Replace("\0", "") : null;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Collapse(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '-', '•', '*');

    private static string? Capitalize(string? value) =>
        string.IsNullOrEmpty(value) ? null : char.ToUpperInvariant(value[0]) + value[1..];

    private static string? Clip(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];

    private static string Short(string value) => value.Length <= 60 ? value : value[..59] + "…";

    [GeneratedRegex("^N[0-9]{1,3}$")]
    private static partial Regex NewRefPattern();

    [GeneratedRegex(@"\bT[0-9]{1,4}\b")]
    private static partial Regex TaskRefPattern();
}
