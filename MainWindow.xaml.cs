using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WorkList;

public partial class MainWindow : Window
{
    private enum Screen { Projects, Tasks, Activity }
    private enum DetailTab { Group, Tasks, Activity, Office }
    private enum TaskFilter { All, Todo, Doing, Done, Due }

    private readonly WorkspaceStore store;
    private Screen screen = Screen.Projects;
    private DetailTab detailTab = DetailTab.Group;
    private Guid? projectId;
    private bool refreshing = true;
    private ProjectItem? CurrentProject => store.Data.Projects.FirstOrDefault(project => project.Id == projectId);
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    public MainWindow(WorkspaceStore store)
    {
        this.store = store;
        if (store.Data.Projects.SelectMany(project => project.Runs).Any(run => run.Status == RunStatus.Running))
            store.Change(WorkspaceStore.StopInterruptedRuns);
        InitializeComponent();
        SetReadingZoom(100);
        PreviewKeyDown += ReadingShortcuts_PreviewKeyDown;
        StateChanged += (_, _) => UpdateReactorGlow();
        PopulateChoices(SourceFilter, new Choice<ProjectSource?>("所有来源", null),
            Enum.GetValues<ProjectSource>().Select(value => new Choice<ProjectSource?>(value.Text(), value)));
        PopulateChoices(ProjectStatusFilter, new Choice<ProjectStatus?>("所有状态", null),
            Enum.GetValues<ProjectStatus>().Select(value => new Choice<ProjectStatus?>(value.Text(), value)));
        var taskChoices = new Choice<TaskFilter>[]
        {
            new("全部任务", TaskFilter.All), new("待办", TaskFilter.Todo), new("进行中", TaskFilter.Doing),
            new("已办", TaskFilter.Done), new("今日及逾期", TaskFilter.Due)
        };
        DetailTaskFilter.ItemsSource = taskChoices.Take(4);
        DetailTaskFilter.SelectedIndex = 0;
        GlobalFilter.ItemsSource = taskChoices;
        GlobalFilter.SelectedIndex = 0;
        GlobalItems.ItemContainerStyle = DetailItems.ItemContainerStyle;
        ChatItems.ItemContainerStyle = DetailItems.ItemContainerStyle;
        ChatItems.ItemsSource = visibleMessages;
        OfficeView.MemberSelected += OpenOfficeMember;
        OfficeView.AddMemberRequested += AddOfficeMember;
        refreshing = false;
        Closing += Window_Closing;
        Activated += (_, _) => RefreshMetrics();
        Refresh();
    }

    private static void PopulateChoices<T>(ComboBox input, Choice<T> first, IEnumerable<Choice<T>> choices)
    {
        input.ItemsSource = choices.Prepend(first);
        input.SelectedIndex = 0;
    }

    private void Refresh()
    {
        ApplyColorTheme();
        RefreshMetrics();
        PageTitle.Text = screen switch { Screen.Tasks => "全部任务", Screen.Activity => "过程记录", _ => "项目总览" };
        ProjectsNavigation.Tag = screen == Screen.Projects ? "Selected" : null;
        TasksNavigation.Tag = screen == Screen.Tasks ? "Selected" : null;
        ActivityNavigation.Tag = screen == Screen.Activity ? "Selected" : null;
        ProjectView.Visibility = Visible(screen == Screen.Projects);
        GlobalView.Visibility = Visible(screen != Screen.Projects);
        if (screen == Screen.Projects)
            RefreshProjects();
        else
        {
            RefreshGlobal();
            ApplyViewLayout();
        }
    }

    private void RefreshMetrics()
    {
        var tasks = store.Data.Projects.SelectMany(project => project.Tasks).ToList();
        var today = Today;
        TodayLabel.Text = DateTime.Today.ToString("yyyy年M月d日 · dddd", CultureInfo.GetCultureInfo("zh-CN"));
        ActiveMetric.Text = store.Data.Projects.Count(project => project.Status == ProjectStatus.Active).ToString();
        OpenMetric.Text = tasks.Count(task => task.Status != TaskStatus.Done).ToString();
        DoneMetric.Text = tasks.Count(task => task.Status == TaskStatus.Done).ToString();
        DueMetric.Text = tasks.Count(task => task.Status != TaskStatus.Done && task.DueDate <= today).ToString();
        DueMetric.Foreground = ThemeBrush(tasks.Any(task => task.Status != TaskStatus.Done && task.DueDate < today) ? "Warning" : "Ink");
    }

    private void RefreshProjects()
    {
        var query = ProjectSearch.Text.Trim();
        var source = (SourceFilter.SelectedItem as Choice<ProjectSource?>)?.Value;
        var status = (ProjectStatusFilter.SelectedItem as Choice<ProjectStatus?>)?.Value;
        var filtered = store.Data.Projects.Where(project => (source is null || project.Source == source) &&
                (status is null || project.Status == status) &&
                (query.Length == 0 || new[] { project.Name, project.Description, project.Link, project.Folder,
                    project.Source.Text() }.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(project => project.UpdatedAt).Select(project => new ProjectRow(project)).ToList();

        refreshing = true;
        ProjectList.ItemsSource = filtered;
        var current = filtered.FirstOrDefault(row => row.Project.Id == projectId) ?? filtered.FirstOrDefault();
        ProjectList.SelectedItem = current;
        SelectProject(current?.Project.Id);
        refreshing = false;
        ProjectCount.Text = filtered.Count == store.Data.Projects.Count ? $"{filtered.Count} 个项目" : $"显示 {filtered.Count} / {store.Data.Projects.Count}";
        EmptyProjects.Text = store.Data.Projects.Count == 0 ? "还没有项目，可以新建或导入现有对话。" : "没有匹配的项目。";
        EmptyProjects.Visibility = Visible(filtered.Count == 0);
        RefreshDetail();
    }

    private void RefreshDetail()
    {
        var project = CurrentProject;
        ApplyViewLayout();
        ProjectDetail.Visibility = Visible(project is not null);
        EmptyDetail.Visibility = Visible(project is null);
        if (project is null)
            return;

        DetailName.Text = project.Name;
        DetailName.ToolTip = project.Name;
        DetailStatus.Text = project.Status.Text();
        DetailSource.Text = project.Source.Text();
        DetailProgress.Text = new ProjectRow(project).Progress;
        DetailDescription.Text = project.Description;
        DetailDescriptionScroll.Visibility = Visible(project.Description.Length > 0);
        DetailLink.Visibility = Visible(project.Link.Length > 0);
        DetailFolder.Visibility = Visible(project.Folder.Length > 0);
        var nativeCodex = project.Agents.Any(agent => agent.NativeCodexSession && Guid.TryParse(agent.SessionId, out _));
        NativeCodexLink.Visibility = Visible(nativeCodex);
        DetailLinks.Visibility = Visible(project.Link.Length > 0 || project.Folder.Length > 0 || nativeCodex);

        SetTabAppearance(DetailGroupTab, detailTab == DetailTab.Group);
        SetTabAppearance(DetailTasksTab, detailTab == DetailTab.Tasks);
        SetTabAppearance(DetailActivityTab, detailTab == DetailTab.Activity);
        SetTabAppearance(DetailOfficeTab, detailTab == DetailTab.Office);
        DetailTaskFilter.Visibility = AddTaskButton.Visibility = Visible(detailTab == DetailTab.Tasks);
        AddActivityButton.Visibility = Visible(detailTab == DetailTab.Activity);
        ManageAgentsButton.Visibility = Visible(detailTab is DetailTab.Group or DetailTab.Office);
        AgentPanel.Visibility = Visible(detailTab == DetailTab.Group);
        DetailWorkPanel.Visibility = Visible(detailTab is DetailTab.Tasks or DetailTab.Activity);
        OfficeView.Visibility = Visible(detailTab == DetailTab.Office);

        if (detailTab == DetailTab.Office)
        {
            OfficeView.ShowProject(project);
            return;
        }

        if (detailTab == DetailTab.Group)
        {
            RefreshGroup(project);
            return;
        }

        if (detailTab == DetailTab.Tasks)
        {
            var rows = TaskRows([project], FilterValue(DetailTaskFilter), showProject: false);
            DetailItems.ItemTemplate = (DataTemplate)FindResource("TaskRow");
            DetailItems.ItemsSource = rows;
            EmptyDetailItems.Text = project.Tasks.Count == 0 ? "添加一条任务，开始跟踪这个项目。" : "没有符合筛选的任务。";
            EmptyDetailItems.Visibility = Visible(rows.Count == 0);
        }
        else
        {
            var rows = ActivityRows([project], showProject: false);
            DetailItems.ItemTemplate = (DataTemplate)FindResource("ActivityRow");
            DetailItems.ItemsSource = rows;
            EmptyDetailItems.Text = "暂无过程记录。可以补记项目中途做过的事。";
            EmptyDetailItems.Visibility = Visible(rows.Count == 0);
        }
    }

    private void RefreshGlobal()
    {
        GlobalFilter.Visibility = Visible(screen == Screen.Tasks);
        if (screen == Screen.Tasks)
        {
            var rows = TaskRows(store.Data.Projects, FilterValue(GlobalFilter), showProject: true);
            GlobalItems.ItemTemplate = (DataTemplate)FindResource("TaskRow");
            GlobalItems.ItemsSource = rows;
            GlobalCount.Text = $"{rows.Count} 条任务";
            EmptyGlobalItems.Text = "没有符合筛选的任务。";
            EmptyGlobalItems.Visibility = Visible(rows.Count == 0);
        }
        else
        {
            var rows = ActivityRows(store.Data.Projects, showProject: true);
            GlobalItems.ItemTemplate = (DataTemplate)FindResource("ActivityRow");
            GlobalItems.ItemsSource = rows;
            GlobalCount.Text = $"{rows.Count} 条过程记录";
            EmptyGlobalItems.Text = "暂无过程记录。";
            EmptyGlobalItems.Visibility = Visible(rows.Count == 0);
        }
    }

    private static TaskFilter FilterValue(ComboBox filter) => (filter.SelectedItem as Choice<TaskFilter>)?.Value ?? TaskFilter.All;

    private static List<TaskRow> TaskRows(IEnumerable<ProjectItem> projects, TaskFilter filter, bool showProject)
    {
        var today = Today;
        return projects.SelectMany(project => project.Tasks.Where(task => filter switch
            {
                TaskFilter.Todo => task.Status == TaskStatus.Todo,
                TaskFilter.Doing => task.Status == TaskStatus.Doing,
                TaskFilter.Done => task.Status == TaskStatus.Done,
                TaskFilter.Due => task.Status != TaskStatus.Done && task.DueDate <= today,
                _ => true
            }).Select(task => new TaskRow(project, task, showProject, today)))
            .OrderBy(row => row.Task.Status == TaskStatus.Done)
            .ThenBy(row => row.Task.DueDate ?? DateOnly.MaxValue)
            .ThenBy(row => row.Task.Priority switch { Priority.High => 0, Priority.Normal => 1, _ => 2 })
            .ToList();
    }

    private static List<ActivityRow> ActivityRows(IEnumerable<ProjectItem> projects, bool showProject) => projects
        .SelectMany(project => project.Activities.Select(activity => new ActivityRow(project, activity, showProject)))
        .OrderByDescending(row => row.Activity.HappenedAt).ToList();

    private void SelectProject(Guid? id)
    {
        if (projectId == id)
            return;
        if (projectId.HasValue)
            drafts[projectId.Value] = PromptInput.Text;
        projectId = id;
        detailTab = DetailTab.Group;
        PromptInput.Text = id.HasValue ? drafts.GetValueOrDefault(id.Value, "") : "";
    }

    private bool Save(Action<WorkspaceData> edit, Action? afterSave = null)
    {
        try
        {
            store.Change(edit);
        }
        catch (Exception error) when (WorkspaceStore.IsDataError(error))
        {
            Alert("保存失败", error.Message, MessageBoxImage.Error);
            return false;
        }
        afterSave?.Invoke();
        Refresh();
        return true;
    }

    private static ProjectItem Project(WorkspaceData data, Guid id) => data.Projects.Single(project => project.Id == id);

    private static void Record(ProjectItem project, string title, string notes = "")
    {
        project.UpdatedAt = DateTimeOffset.Now;
        project.Activities.Add(new ActivityEntry { Title = title, Notes = notes, Automatic = true });
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void SetTabAppearance(Button tab, bool selected)
    {
        if (selected)
            tab.SetResourceReference(Control.BackgroundProperty, "Selection");
        else
            tab.Background = Brushes.Transparent;
        tab.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private bool Confirm(string title, string body) => MessageBox.Show(this, body, title, MessageBoxButton.YesNo,
        MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void Alert(string title, string body, MessageBoxImage image = MessageBoxImage.Information) =>
        MessageBox.Show(this, body, title, MessageBoxButton.OK, image);

    private void NavigateProjects_Click(object sender, RoutedEventArgs e) { screen = Screen.Projects; Refresh(); }
    private void NavigateTasks_Click(object sender, RoutedEventArgs e) { screen = Screen.Tasks; Refresh(); }
    private void NavigateActivity_Click(object sender, RoutedEventArgs e) { screen = Screen.Activity; Refresh(); }
    private void DetailGroup_Click(object sender, RoutedEventArgs e) { detailTab = DetailTab.Group; RefreshDetail(); }
    private void DetailTasks_Click(object sender, RoutedEventArgs e) { detailTab = DetailTab.Tasks; RefreshDetail(); }
    private void DetailActivity_Click(object sender, RoutedEventArgs e) { detailTab = DetailTab.Activity; RefreshDetail(); }
    private void DetailOffice_Click(object sender, RoutedEventArgs e) { detailTab = DetailTab.Office; RefreshDetail(); }
    private void ProjectFilters_Changed(object sender, RoutedEventArgs e) { if (!refreshing) RefreshProjects(); }
    private void DetailTaskFilter_Changed(object sender, SelectionChangedEventArgs e) { if (!refreshing) RefreshDetail(); }
    private void GlobalFilter_Changed(object sender, SelectionChangedEventArgs e) { if (!refreshing) RefreshGlobal(); }

    private void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing)
            return;
        SelectProject((ProjectList.SelectedItem as ProjectRow)?.Project.Id);
        RefreshDetail();
    }

    private void OpenProjectLink_Click(object sender, RoutedEventArgs e) { if (CurrentProject is { } project) OpenLink(project.Link); }
    private void OpenTaskLink_Click(object sender, RoutedEventArgs e) { if (sender is Button { DataContext: TaskRow row }) OpenLink(row.Task.Link); }

    private void OpenProjectFolder_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentProject is not { } project)
            return;
        try { OpenShell(AgentRunner.WorkingFolder(project)); }
        catch (IOException error) { Alert("无法打开目录", error.Message, MessageBoxImage.Warning); }
    }

    private void OpenLink(string address)
    {
        if (WorkspaceStore.IsSupportedLink(address))
            OpenShell(address);
    }

    private void OpenShell(string address)
    {
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception error) { Alert("无法打开", error.Message, MessageBoxImage.Warning); }
    }

    private sealed class ProjectRow(ProjectItem project)
    {
        private int Done => Project.Tasks.Count(task => task.Status == TaskStatus.Done);
        public ProjectItem Project { get; } = project;
        public string Name => Project.Name;
        public string Description => Project.Description;
        public string Status => Project.Status.Text();
        public string Source => Project.Source.Text();
        public double Percent => Project.Tasks.Count == 0 ? 0 : Done * 100d / Project.Tasks.Count;
        public string Progress => $"任务 {Done}/{Project.Tasks.Count}";
    }

    private sealed class TaskRow(ProjectItem project, WorkTask task, bool showProject, DateOnly today)
    {
        public ProjectItem Project { get; } = project;
        public WorkTask Task { get; } = task;
        public string Name => Task.Name;
        public string Notes => Task.Notes;
        public string Status => Task.Status.Text();
        public string Priority => Task.Priority.Text();
        public string ProjectName => Project.Name;
        public Visibility NotesVisibility => Visible(Task.Notes.Length > 0);
        public Visibility LinkVisibility => Visible(Task.Link.Length > 0);
        public Visibility ProjectVisibility => Visible(showProject);
        public string ActionLabel => Task.Status switch { TaskStatus.Todo => "开始", TaskStatus.Doing => "完成", _ => "重开" };
        public Brush PriorityBrush => ThemeBrush(Task.Priority == WorkList.Priority.High ? "Warning" : "Muted");
        public Brush DueBrush => ThemeBrush(Task.Status != TaskStatus.Done && Task.DueDate < today ? "Danger" : "Muted");
        public string Due => Task.DueDate is { } date ? $"{DuePrefix(date)} {date:yyyy-MM-dd}" : "";
        private string DuePrefix(DateOnly date) => Task.Status == TaskStatus.Done ? "截止" : date < today ? "逾期" : date == today ? "今日到期" : "截止";
    }

    private sealed class ActivityRow(ProjectItem project, ActivityEntry activity, bool showProject)
    {
        public ProjectItem Project { get; } = project;
        public ActivityEntry Activity { get; } = activity;
        public string Title => Activity.Title;
        public string Notes => Activity.Notes;
        public string Details => $"{Activity.HappenedAt.ToLocalTime():yyyy-MM-dd HH:mm}  ·  {(Activity.Automatic ? "自动记录" : "手动记录")}" +
            (showProject ? $"  ·  {Project.Name}" : "");
        public Brush Dot => ThemeBrush(Activity.Automatic ? "Muted" : "Accent");
        public Visibility NotesVisibility => Visible(Activity.Notes.Length > 0);
        public Visibility EditVisibility => Visible(!Activity.Automatic);
    }

    private static Brush ThemeBrush(string key) => (Brush)Application.Current.FindResource(key);
}
