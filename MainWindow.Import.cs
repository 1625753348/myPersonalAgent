using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace WorkList;

public partial class MainWindow
{
    private async void ImportProjects_Click(object sender, RoutedEventArgs e)
    {
        var target = CurrentProject;
        using var catalog = new ProjectCatalog();
        using var cancellation = new CancellationTokenSource();
        var dialog = new EditorDialog(this, "导入现有对话", saveAction: "导入所选") { Width = 650 };
        var imports = new List<CatalogProject>();
        var alreadyImported = store.Data.Projects.SelectMany(project => project.RelatedExternalIds.Prepend(project.ExternalId))
            .ToHashSet(StringComparer.Ordinal);
        var destinationChoices = new List<Choice<Guid?>> { new("每个对话新建一个项目", null) };
        if (target is not null)
            destinationChoices.Add(new($"合并到当前项目 · {target.Name}", target.Id));
        var destination = dialog.Options<Guid?>("导入位置", destinationChoices, null);
        var search = dialog.TextField("搜索对话", "", 160);
        var choices = new ListBox { Height = 230, SelectionMode = SelectionMode.Extended, BorderThickness = new Thickness(1) };
        ScrollViewer.SetHorizontalScrollBarVisibility(choices, ScrollBarVisibility.Disabled);
        var selectedIds = new HashSet<string>();
        var errors = new List<string>();
        var status = new TextBlock { Text = "正在查找本机的 Codex 和 WorkBuddy 对话…", TextWrapping = TextWrapping.Wrap };
        var all = new Button { Content = "全选当前列表", HorizontalAlignment = HorizontalAlignment.Left };
        var clear = new Button { Content = "清空选择", Margin = new Thickness(7, 0, 0, 0) };
        var actions = new WrapPanel();
        actions.Children.Add(all);
        actions.Children.Add(clear);
        var listPanel = new StackPanel();
        listPanel.Children.Add(choices);
        actions.Margin = new Thickness(0, 6, 0, 0);
        listPanel.Children.Add(actions);
        listPanel.Children.Add(status);
        status.Margin = new Thickness(0, 7, 0, 0);
        dialog.AddField("现有对话", listPanel, choices);
        var loaded = false;
        var filtering = false;

        void SetStatus()
        {
            status.Text = loaded ? $"共 {imports.Count} 个可导入对话，已选 {selectedIds.Count} 个。" +
                (errors.Count == 0 ? "" : "\n" + string.Join("\n", errors)) : "正在查找本机的 Codex 和 WorkBuddy 对话…";
        }

        void Filter()
        {
            filtering = true;
            choices.Items.Clear();
            var query = search.Text.Trim();
            foreach (var item in imports.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold });
                content.Children.Add(new TextBlock { Text = item.Detail, Style = (Style)FindResource("SecondaryText") });
                var row = new ListBoxItem { Content = content, Tag = item, Padding = new Thickness(6), IsSelected = selectedIds.Contains(item.ExternalId) };
                choices.Items.Add(row);
                row.IsSelected = selectedIds.Contains(item.ExternalId);
            }
            filtering = false;
            SetStatus();
        }

        choices.SelectionChanged += (_, args) =>
        {
            if (filtering)
                return;
            foreach (var row in args.AddedItems.OfType<ListBoxItem>())
                selectedIds.Add(((CatalogProject)row.Tag).ExternalId);
            foreach (var row in args.RemovedItems.OfType<ListBoxItem>())
                selectedIds.Remove(((CatalogProject)row.Tag).ExternalId);
            SetStatus();
        };
        search.TextChanged += (_, _) => Filter();
        all.Click += (_, _) => choices.SelectAll();
        clear.Click += (_, _) => { selectedIds.Clear(); Filter(); };
        dialog.ValidateInput = () => !loaded ? "请等待对话列表加载。" : selectedIds.Count == 0 ? "请选择至少一个对话。" : null;

        var load = Task.CompletedTask;
        dialog.Loaded += (_, _) => load = LoadCatalog();
        async Task LoadCatalog()
        {
            foreach (var provider in Enum.GetValues<AgentProvider>())
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                try
                {
                    var available = await catalog.ListAsync(provider, timeout.Token);
                    imports.AddRange(available.Where(project => !alreadyImported.Contains(project.ExternalId)));
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                catch (OperationCanceledException) { errors.Add($"{provider} 读取超时。"); }
                catch (Exception error) when (WorkspaceStore.IsDataError(error) || error is Win32Exception or InvalidOperationException)
                { errors.Add($"{provider}：{error.Message}"); }
            }
            imports.Sort((left, right) => right.UpdatedAt.CompareTo(left.UpdatedAt));
            loaded = true;
            Filter();
        }

        if (dialog.ShowDialog() != true)
        {
            cancellation.Cancel();
            await load;
            return;
        }

        var selected = imports.Where(project => selectedIds.Contains(project.ExternalId)).ToList();
        var targetId = EditorDialog.Value<Guid?>(destination);
        var added = new List<(CatalogProject Source, List<ChatEntry> History)>();
        var failed = new List<string>();
        var progress = new Window { Owner = this, Title = "正在导入对话", Width = 460, Height = 165, ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        progress.Style = (Style)FindResource("WorkbenchWindow");
        var body = new StackPanel { Margin = new Thickness(18) };
        var message = new TextBlock { Text = "正在读取本地历史消息…", Margin = new Thickness(0, 0, 0, 8) };
        var bar = new ProgressBar { Maximum = selected.Count };
        var cancel = new Button { Content = "停止导入", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        body.Children.Add(message);
        body.Children.Add(bar);
        body.Children.Add(cancel);
        progress.Content = body;
        var finished = false;
        progress.Closing += (_, args) =>
        {
            if (!finished)
            {
                args.Cancel = true;
                cancellation.Cancel();
            }
        };
        cancel.Click += (_, _) => { cancellation.Cancel(); cancel.IsEnabled = false; };
        progress.Loaded += async (_, _) =>
        {
            try
            {
                foreach (var source in selected)
                {
                    if (cancellation.IsCancellationRequested)
                        break;
                    message.Text = $"正在读取 {source.Name}";
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    try
                    {
                        added.Add((source, await catalog.HistoryAsync(source, timeout.Token)));
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
                    catch (OperationCanceledException) { failed.Add($"{source.Name}（读取超时）"); }
                    catch (Exception error) when (WorkspaceStore.IsDataError(error) || error is Win32Exception or InvalidOperationException)
                    { failed.Add($"{source.Name}（{error.Message}）"); }
                    bar.Value++;
                }
            }
            finally
            {
                finished = true;
                progress.Close();
            }
        };
        progress.ShowDialog();
        if (added.Count == 0)
        {
            if (failed.Count > 0)
                Alert("未能导入对话", string.Join("\n", failed.Take(10)), MessageBoxImage.Warning);
            return;
        }

        Guid? first = null;
        var saved = Save(data =>
        {
            foreach (var (source, history) in added)
            {
                var project = targetId.HasValue ? Project(data, targetId.Value) : new ProjectItem
                {
                    Name = source.Name,
                    Source = source.Provider == AgentProvider.Codex ? ProjectSource.Codex : ProjectSource.Workbody,
                    ExternalId = source.ExternalId,
                    Link = source.Provider == AgentProvider.Codex && Guid.TryParse(source.Id, out _) ? $"codex://threads/{source.Id}" : "",
                    Folder = System.IO.Path.IsPathFullyQualified(source.Folder) ? source.Folder : "",
                    CreatedAt = source.CreatedAt,
                    UpdatedAt = source.UpdatedAt
                };
                if (targetId.HasValue)
                    project.RelatedExternalIds.Add(source.ExternalId);
                else
                    data.Projects.Add(project);
                project.ImportedHistory.AddRange(history);
                if (targetId.HasValue)
                {
                    project.ImportedHistory = project.ImportedHistory.OrderBy(entry => entry.Time).ToList();
                    project.UpdatedAt = DateTimeOffset.Now;
                }
                if (project.Agents.All(agent => agent.Provider != source.Provider))
                {
                    var alias = source.Provider.ToString();
                    for (var i = 2; project.Agents.Any(agent => agent.Name.Equals(alias, StringComparison.OrdinalIgnoreCase)); i++)
                        alias = $"{source.Provider}-{i}";
                    project.Agents.Add(new AgentMember { Provider = source.Provider, Name = alias });
                }
                first ??= project.Id;
            }
        }, () => ShowProject(first!.Value));
        if (saved && (failed.Count > 0 || cancellation.IsCancellationRequested))
            Alert("导入部分完成", $"已导入 {added.Count} 个对话。" +
                (failed.Count > 0 ? "\n\n读取失败\n" + string.Join("\n", failed.Take(10)) : ""));
    }
}
