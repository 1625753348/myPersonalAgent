using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorkList;

public enum ProjectStatus { Planned, Active, Paused, Done }
public enum TaskStatus { Todo, Doing, Done }
public enum Priority { Normal, High, Low }
public enum ProjectSource { Codex, Workbody, Other }
public enum AgentProvider { Codex, WorkBuddy }
public enum RunStatus { Running, Completed, Failed, Stopped }
public enum WorkListTheme { IceBlue, NeonTeal, NeonMagenta }

public static class Labels
{
    public static string Text(this ProjectStatus value) => value switch
    {
        ProjectStatus.Planned => "待开始",
        ProjectStatus.Active => "进行中",
        ProjectStatus.Paused => "已暂停",
        ProjectStatus.Done => "已完成",
        _ => value.ToString()
    };

    public static string Text(this TaskStatus value) => value switch
    {
        TaskStatus.Todo => "待办",
        TaskStatus.Doing => "进行中",
        TaskStatus.Done => "已办",
        _ => value.ToString()
    };

    public static string Text(this Priority value) => value switch
    {
        Priority.High => "高优先级",
        Priority.Low => "低优先级",
        _ => "普通优先级"
    };

    public static string Text(this ProjectSource value) => value switch
    {
        ProjectSource.Workbody => "WorkBuddy",
        ProjectSource.Other => "其他",
        _ => "Codex"
    };
}

public sealed class WorkspaceData
{
    public int Version { get; set; } = 1;
    public WorkListTheme Theme { get; set; } = WorkListTheme.NeonTeal;
    public List<ProjectItem> Projects { get; set; } = [];
}

public sealed class ProjectItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Link { get; set; } = "";
    public string Folder { get; set; } = "";
    public ProjectSource Source { get; set; }
    public ProjectStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public List<WorkTask> Tasks { get; set; } = [];
    public List<ActivityEntry> Activities { get; set; } = [];
    public List<AgentMember> Agents { get; set; } = [];
    public List<AgentRun> Runs { get; set; } = [];
    public List<ChatEntry> ImportedHistory { get; set; } = [];
    public string ExternalId { get; set; } = "";
    public List<string> RelatedExternalIds { get; set; } = [];
}

public sealed class AgentMember
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public AgentProvider Provider { get; set; }
    public string SessionId { get; set; } = "";
    public string SessionFolder { get; set; } = "";
    public bool NativeCodexSession { get; set; }
}

public sealed class AgentRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public string AgentName { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Result { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? FinishedAt { get; set; }
    public RunStatus Status { get; set; }
    public string? CodexThreadId { get; set; }
    public bool ContinuedInFork { get; set; }
}

public sealed record ChatEntry(string Author, string Body, DateTimeOffset Time, bool IsUser);

public sealed class WorkTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Link { get; set; } = "";
    public TaskStatus Status { get; set; }
    public Priority Priority { get; set; }
    public DateOnly? DueDate { get; set; }
}

public sealed class ActivityEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTimeOffset HappenedAt { get; set; } = DateTimeOffset.Now;
    public bool Automatic { get; set; }
}

public sealed class WorkspaceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string path;
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkList", "workspace.json");

    public WorkspaceData Data { get; private set; }

    public WorkspaceStore(string path)
    {
        this.path = Path.GetFullPath(path);
        try
        {
            Data = ReadBackup(this.path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            Data = CreateExamples();
            Write(this.path, Data);
        }
    }

    public void Change(Action<WorkspaceData> edit)
    {
        var copy = JsonSerializer.Deserialize<WorkspaceData>(JsonSerializer.SerializeToUtf8Bytes(Data, JsonOptions), JsonOptions)!;
        edit(copy);
        Replace(copy);
    }

    public void Replace(WorkspaceData data)
    {
        Validate(data);
        Write(path, data);
        Data = data;
    }

    public void Export(string destination) => Write(destination, Data);

    public static WorkspaceData ReadBackup(string source)
    {
        using var stream = File.OpenRead(source);
        // Require explicit root fields so an unrelated JSON file cannot replace the workspace.
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Version", out _) ||
            !root.TryGetProperty("Projects", out _))
            throw new InvalidDataException("此文件不是工作清单备份。");

        var data = root.Deserialize<WorkspaceData>(JsonOptions) ?? throw new InvalidDataException("备份内容为空。");
        Validate(data);
        return data;
    }

    public static bool IsDataError(Exception error) => error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    public static bool IsSupportedLink(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme is "https" or "http" or "codex") && !string.IsNullOrWhiteSpace(uri.Host);

    public static bool IsAgentName(string name) => name.Length is > 0 and <= 24 &&
        name.All(character => char.IsLetterOrDigit(character) || character is '_' or '-');

    public static void StopInterruptedRuns(WorkspaceData data)
    {
        foreach (var run in data.Projects.SelectMany(project => project.Runs).Where(run => run.Status == RunStatus.Running))
        {
            run.Status = RunStatus.Stopped;
            run.Result = "应用关闭前未收到最终结果。";
            run.FinishedAt = DateTimeOffset.Now;
        }
    }

    private static void Write(string destination, WorkspaceData data)
    {
        destination = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, data, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void Validate(WorkspaceData data)
    {
        if (data.Version != 1 || data.Projects is null)
            throw new InvalidDataException("此备份的数据版本不受支持。");

        var projectIds = new HashSet<Guid>();
        foreach (var project in data.Projects)
        {
            if (project is null || project.Id == Guid.Empty || !projectIds.Add(project.Id) ||
                string.IsNullOrWhiteSpace(project.Name) || project.Description is null || project.Folder is null ||
                !ValidOptionalLink(project.Link) || !Enum.IsDefined(project.Status) || !Enum.IsDefined(project.Source) ||
                project.Tasks is null || project.Activities is null || project.Agents is null || project.Runs is null ||
                project.ImportedHistory is null || project.ExternalId is null || project.RelatedExternalIds is null ||
                project.RelatedExternalIds.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("备份中存在无效或重复的项目。");

            var taskIds = new HashSet<Guid>();
            foreach (var task in project.Tasks)
            {
                if (task is null || task.Id == Guid.Empty || !taskIds.Add(task.Id) || string.IsNullOrWhiteSpace(task.Name) ||
                    task.Notes is null || !ValidOptionalLink(task.Link) || !Enum.IsDefined(task.Status) || !Enum.IsDefined(task.Priority))
                    throw new InvalidDataException($"项目「{project.Name}」包含无效或重复的任务。");
            }

            var activityIds = new HashSet<Guid>();
            foreach (var activity in project.Activities)
            {
                if (activity is null || activity.Id == Guid.Empty || !activityIds.Add(activity.Id) ||
                    string.IsNullOrWhiteSpace(activity.Title) || activity.Notes is null)
                    throw new InvalidDataException($"项目「{project.Name}」包含无效或重复的过程记录。");
            }

            var agentIds = new HashSet<Guid>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var agent in project.Agents)
            {
                if (agent is null || agent.Id == Guid.Empty || !agentIds.Add(agent.Id) || agent.Name is null ||
                    !IsAgentName(agent.Name) || !names.Add(agent.Name) || !Enum.IsDefined(agent.Provider) ||
                    agent.SessionId is null || agent.SessionFolder is null ||
                    (agent.SessionId.Length > 0 && !Guid.TryParse(agent.SessionId, out _)))
                    throw new InvalidDataException($"项目「{project.Name}」包含无效或重名的 Agent。");
            }

            var runIds = new HashSet<Guid>();
            if (project.Runs.Any(run => run is null || run.Id == Guid.Empty || !runIds.Add(run.Id) ||
                    string.IsNullOrWhiteSpace(run.AgentName) || string.IsNullOrWhiteSpace(run.Prompt) ||
                    run.Result is null || !Enum.IsDefined(run.Status)) ||
                project.ImportedHistory.Any(entry => entry is null || entry.Author is null || entry.Body is null))
                throw new InvalidDataException($"项目「{project.Name}」包含无效的群消息。");
        }
    }

    private static bool ValidOptionalLink(string? link) => link is not null && (link.Length == 0 || IsSupportedLink(link));

    private static WorkspaceData CreateExamples() => new()
    {
        Projects =
        [
            new ProjectItem
            {
                Name = "文章多平台发布 · 示例",
                Source = ProjectSource.Codex,
                Agents = [new AgentMember { Name = "Codex" }, new AgentMember { Name = "WorkBuddy", Provider = AgentProvider.WorkBuddy }],
                Description = "把同一篇文章的撰写、分平台改稿和发布分开跟踪。发布后把各平台的文章链接填到对应任务里。",
                Tasks =
                [
                    new WorkTask { Name = "整理文章主题和提纲", Priority = Priority.High },
                    new WorkTask { Name = "准备微信公众号版本" },
                    new WorkTask { Name = "准备知乎版本" }
                ]
            },
            new ProjectItem
            {
                Name = "Intent Engine 学习 · 示例",
                Source = ProjectSource.Codex,
                Agents = [new AgentMember { Name = "Codex" }],
                Description = "按 L0–L4 梳理意图引擎的流程，用输入样例记录实际命中的步骤、跳过的步骤和待验证的问题。",
                Tasks =
                [
                    new WorkTask { Name = "梳理 L0–L4 的输入和输出" },
                    new WorkTask { Name = "用一条样例追踪实际执行路径" }
                ]
            },
            new ProjectItem
            {
                Name = "WorkBuddy 项目 · 示例",
                Source = ProjectSource.Workbody,
                Agents = [new AgentMember { Name = "WorkBuddy", Provider = AgentProvider.WorkBuddy }],
                Description = "为 WorkBuddy 中的工作建一个对应项目，在这里记项目入口、每次处理的事项和交付结果。",
                Tasks = [new WorkTask { Name = "填写项目简介和入口链接" }]
            }
        ]
    };
}
