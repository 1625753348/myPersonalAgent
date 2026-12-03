using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace WorkList;

public partial class MainWindow
{
    private void NewProject_Click(object sender, RoutedEventArgs e) => EditProject(null);
    private void EditProject_Click(object sender, RoutedEventArgs e) { if (CurrentProject is { } project) EditProject(project); }

    private void EditProject(ProjectItem? existing)
    {
        var dialog = new EditorDialog(this, existing is null ? "新建项目" : "编辑项目", existing is null ? "" : "删除项目");
        var name = dialog.TextField("项目名称", existing?.Name ?? "", 120);
        var description = dialog.TextField("项目简介", existing?.Description ?? "", 2400, 3);
        var source = dialog.Options("项目归属", Enum.GetValues<ProjectSource>().Select(value => new Choice<ProjectSource>(value.Text(), value)),
            existing?.Source ?? ProjectSource.Codex);
        var status = dialog.Options("完成状态", Enum.GetValues<ProjectStatus>().Select(value => new Choice<ProjectStatus>(value.Text(), value)),
            existing?.Status ?? ProjectStatus.Planned);
        var link = dialog.TextField("项目链接（可选）", existing?.Link ?? "", 1800);
        var folder = dialog.FolderField(existing?.Folder ?? "");
        dialog.ValidateInput = () => RequiredName(name, "请输入项目名称。") ?? LinkError(link) ??
            (folder.Text.Trim().Length > 0 && !Path.IsPathFullyQualified(folder.Text.Trim()) ? "请输入完整的工作目录路径。" : null);
        if (dialog.ShowDialog() != true)
            return;

        if (dialog.DeleteRequested && existing is not null)
        {
            if (activeRuns.ContainsKey(existing.Id))
            {
                Alert("项目正在执行任务", "请先停止 Agent，再删除此项目。");
                return;
            }
            if (Confirm("删除项目", $"确认删除「{existing.Name}」以及其中的任务、过程记录和群消息？"))
                Save(data => data.Projects.RemoveAll(project => project.Id == existing.Id), () => drafts.Remove(existing.Id));
            return;
        }

        var id = existing?.Id ?? Guid.NewGuid();
        var selectedSource = EditorDialog.Value<ProjectSource>(source);
        var selectedStatus = EditorDialog.Value<ProjectStatus>(status);
        Save(data =>
        {
            var project = existing is null ? new ProjectItem { Id = id } : Project(data, id);
            var oldStatus = project.Status;
            project.Name = name.Text.Trim();
            project.Description = description.Text.Trim();
            project.Source = selectedSource;
            project.Status = selectedStatus;
            project.Link = link.Text.Trim();
            project.Folder = folder.Text.Trim();
            if (existing is null)
            {
                var provider = selectedSource == ProjectSource.Workbody ? AgentProvider.WorkBuddy : AgentProvider.Codex;
                project.Agents.Add(new AgentMember { Name = provider.ToString(), Provider = provider });
                Record(project, "新建项目");
                data.Projects.Add(project);
            }
            else if (oldStatus != selectedStatus)
            {
                Record(project, $"项目状态更新为{selectedStatus.Text()}", $"此前状态为{oldStatus.Text()}。");
            }
            else
            {
                Record(project, "编辑了项目信息");
            }
        }, () =>
        {
            if (existing is null)
                ShowProject(id);
        });
    }

    private void ShowProject(Guid id)
    {
        screen = Screen.Projects;
        refreshing = true;
        ProjectSearch.Clear();
        SourceFilter.SelectedIndex = 0;
        ProjectStatusFilter.SelectedIndex = 0;
        SelectProject(id);
        refreshing = false;
    }

    private void NewTask_Click(object sender, RoutedEventArgs e) { if (CurrentProject is { } project) EditTask(project, null); }
    private void EditTask_Click(object sender, RoutedEventArgs e) { if (sender is Button { DataContext: TaskRow row }) EditTask(row.Project, row.Task); }

    private void EditTask(ProjectItem original, WorkTask? existing)
    {
        var dialog = new EditorDialog(this, existing is null ? "新建任务" : "编辑任务", existing is null ? "" : "删除任务");
        var name = dialog.TextField("任务名称", existing?.Name ?? "", 150);
        var notes = dialog.TextField("说明", existing?.Notes ?? "", 4000, 3);
        var status = dialog.Options("状态", Enum.GetValues<TaskStatus>().Select(value => new Choice<TaskStatus>(value.Text(), value)),
            existing?.Status ?? TaskStatus.Todo);
        var priority = dialog.Options("优先级", Enum.GetValues<Priority>().Select(value => new Choice<Priority>(value.Text(), value)),
            existing?.Priority ?? Priority.Normal);
        var date = dialog.DateField("截止日期（可选）", existing?.DueDate?.ToDateTime(TimeOnly.MinValue));
        var link = dialog.TextField("参考或交付链接（可选）", existing?.Link ?? "", 1800);
        dialog.ValidateInput = () => RequiredName(name, "请输入任务名称。") ?? LinkError(link) ??
            (date.Text.Length > 0 && date.SelectedDate is null ? "请选择有效的截止日期。" : null);
        if (dialog.ShowDialog() != true)
            return;

        if (dialog.DeleteRequested && existing is not null)
        {
            if (Confirm("删除任务", $"确认删除「{existing.Name}」？"))
                Save(data =>
                {
                    var project = Project(data, original.Id);
                    project.Tasks.RemoveAll(task => task.Id == existing.Id);
                    Record(project, $"删除任务「{existing.Name}」");
                });
            return;
        }

        Save(data =>
        {
            var project = Project(data, original.Id);
            var task = existing is null ? new WorkTask() : project.Tasks.Single(task => task.Id == existing.Id);
            var oldStatus = task.Status;
            task.Name = name.Text.Trim();
            task.Notes = notes.Text.Trim();
            task.Link = link.Text.Trim();
            task.Status = EditorDialog.Value<TaskStatus>(status);
            task.Priority = EditorDialog.Value<Priority>(priority);
            task.DueDate = date.SelectedDate is { } selected ? DateOnly.FromDateTime(selected) : null;
            if (existing is null)
            {
                project.Tasks.Add(task);
                Record(project, $"新建任务「{task.Name}」", $"状态为{task.Status.Text()}。");
            }
            else if (oldStatus != task.Status)
            {
                Record(project, $"「{task.Name}」更新为{task.Status.Text()}");
            }
            else
            {
                Record(project, $"编辑任务「{task.Name}」");
            }
        });
    }

    private void AdvanceTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TaskRow row })
            return;
        Save(data =>
        {
            var project = Project(data, row.Project.Id);
            var task = project.Tasks.Single(task => task.Id == row.Task.Id);
            task.Status = task.Status switch { TaskStatus.Todo => TaskStatus.Doing, TaskStatus.Doing => TaskStatus.Done, _ => TaskStatus.Todo };
            Record(project, $"「{task.Name}」更新为{task.Status.Text()}");
        });
    }

    private void NewActivity_Click(object sender, RoutedEventArgs e) { if (CurrentProject is { } project) EditActivity(project, null); }
    private void EditActivity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ActivityRow row } && !row.Activity.Automatic)
            EditActivity(row.Project, row.Activity);
    }

    private void EditActivity(ProjectItem original, ActivityEntry? existing)
    {
        var dialog = new EditorDialog(this, existing is null ? "补记过程" : "编辑过程记录", existing is null ? "" : "删除记录");
        var title = dialog.TextField("做了什么", existing?.Title ?? "", 150);
        var notes = dialog.TextField("经过、发现或留下的问题", existing?.Notes ?? "", 6000, 5);
        var date = dialog.DateField("发生日期", existing?.HappenedAt.LocalDateTime.Date ?? DateTime.Today);
        dialog.ValidateInput = () => RequiredName(title, "请写下做了什么。") ?? (date.SelectedDate is null ? "请选择发生日期。" : null);
        if (dialog.ShowDialog() != true)
            return;

        if (dialog.DeleteRequested && existing is not null)
        {
            if (Confirm("删除过程记录", $"确认删除「{existing.Title}」？"))
                Save(data => Project(data, original.Id).Activities.RemoveAll(activity => activity.Id == existing.Id));
            return;
        }

        Save(data =>
        {
            var project = Project(data, original.Id);
            var activity = existing is null ? new ActivityEntry() : project.Activities.Single(activity => activity.Id == existing.Id);
            activity.Title = title.Text.Trim();
            activity.Notes = notes.Text.Trim();
            var day = date.SelectedDate!.Value;
            var localTime = existing?.HappenedAt.LocalDateTime.TimeOfDay ?? DateTime.Now.TimeOfDay;
            activity.HappenedAt = new DateTimeOffset(day.Date.Add(localTime));
            project.UpdatedAt = DateTimeOffset.Now;
            if (existing is null)
                project.Activities.Add(activity);
        });
    }

    private static string? RequiredName(TextBox input, string error) => string.IsNullOrWhiteSpace(input.Text) ? error : null;
    private static string? LinkError(TextBox input) => input.Text.Trim().Length > 0 && !WorkspaceStore.IsSupportedLink(input.Text.Trim())
        ? "请输入以 https://、http:// 或 codex:// 开头的有效链接。" : null;

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = $"工作清单-{DateTime.Today:yyyy-MM-dd}.json", Filter = "工作清单备份 (*.json)|*.json", DefaultExt = ".json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try { store.Export(dialog.FileName); Alert("备份已导出", dialog.FileName); }
        catch (Exception error) when (WorkspaceStore.IsDataError(error)) { Alert("导出失败", error.Message, MessageBoxImage.Error); }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        if (activeRuns.Count > 0)
        {
            Alert("Agent 正在执行", "请等待或停止当前任务，再恢复备份。");
            return;
        }
        var dialog = new OpenFileDialog { Filter = "工作清单备份 (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var backup = WorkspaceStore.ReadBackup(dialog.FileName);
            if (!Confirm("恢复备份", $"备份包含 {backup.Projects.Count} 个项目。恢复会替换目前的工作清单，确认继续？"))
                return;
            WorkspaceStore.StopInterruptedRuns(backup);
            store.Replace(backup);
            drafts.Clear();
            projectId = null;
            PromptInput.Clear();
            Refresh();
        }
        catch (Exception error) when (WorkspaceStore.IsDataError(error))
        {
            Alert("恢复失败", error.Message, MessageBoxImage.Error);
        }
    }
}
