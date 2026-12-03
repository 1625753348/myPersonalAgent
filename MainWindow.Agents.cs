using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WorkList;

public partial class MainWindow
{
    private readonly Dictionary<Guid, CancellationTokenSource> activeRuns = [];
    private readonly Dictionary<Guid, string> drafts = [];
    private readonly ObservableCollection<ChatRow> visibleMessages = [];
    private Guid? visibleMessagesProject;
    private Guid? flashingRun;
    private bool closeAfterRuns;

    private void RefreshGroup(ProjectItem project)
    {
        var running = activeRuns.ContainsKey(project.Id);
        AgentChips.Children.Clear();
        foreach (var agent in project.Agents)
        {
            var chip = new Button { Content = "@" + agent.Name + (agent.Provider == AgentProvider.WorkBuddy ? " · CLI" : ""),
                ToolTip = agent.Provider == AgentProvider.Codex ? "Codex 原生会话" : "WorkBuddy Code CLI 会话", MinHeight = 28,
                Padding = new Thickness(7, 2, 7, 2), FontSize = 12, Margin = new Thickness(0, 0, 5, 4) };
            chip.Click += (_, _) => InsertMention(agent.Name);
            AgentChips.Children.Add(chip);
        }
        if (project.Agents.Count == 0)
            AgentChips.Children.Add(new TextBlock { Text = "在「群成员」里添加 Codex 或 WorkBuddy", Style = (Style)FindResource("SecondaryText") });

        var rows = project.ImportedHistory.Select(message => new ChatRow(message.Author,
            $"{message.Time.ToLocalTime():MM-dd HH:mm} · 已导入", message.Body, message.IsUser)).ToList();
        foreach (var run in project.Runs.OrderBy(run => run.StartedAt))
        {
            rows.Add(new("你", run.StartedAt.ToLocalTime().ToString("MM-dd HH:mm"), $"@{run.AgentName} {run.Prompt}", IsUser: true));
            var stamp = run.Status switch
            {
                RunStatus.Running => "执行中…",
                RunStatus.Completed => "已完成",
                RunStatus.Stopped => "已停止",
                _ => "执行失败"
            };
            var details = run.FinishedAt is { } end ? $"{end.ToLocalTime():MM-dd HH:mm} · {stamp}" : stamp;
            if (run.ContinuedInFork)
                details += " · 已续接到新对话";
            var recoverable = run.Status == RunStatus.Failed && run.Result.Contains("already has an active writer", StringComparison.OrdinalIgnoreCase);
            rows.Add(new(run.AgentName, details, run.Result, IsUser: false, RunId: run.Id,
                IsRunning: run.Status == RunStatus.Running, FlashCompletion: flashingRun == run.Id,
                CodexThreadId: run.CodexThreadId, RetryPrompt: recoverable ? $"@{run.AgentName} {run.Prompt}" : null));
        }

        UpdateVisibleMessages(project.Id, rows);
        EmptyChat.Text = "这个项目还没有群消息。\n点击成员名，把第一项任务发给 Agent。";
        EmptyChat.Visibility = Visible(rows.Count == 0);
        SendButton.IsEnabled = project.Agents.Count > 0 && !running && !closeAfterRuns;
        ComposerMention.IsEnabled = project.Agents.Count > 0;
        StopButton.Visibility = Visible(running);
        StopButton.IsEnabled = running && !activeRuns[project.Id].IsCancellationRequested;
        DispatchHint.Text = running ? (StopButton.IsEnabled ? "Agent 正在执行" : "正在停止执行") : "Ctrl + Enter 发送";
    }

    private void UpdateVisibleMessages(Guid project, List<ChatRow> rows)
    {
        if (visibleMessagesProject != project)
        {
            visibleMessagesProject = project;
            visibleMessages.Clear();
        }
        var previousCount = visibleMessages.Count;
        for (var index = 0; index < Math.Min(previousCount, rows.Count); index++)
            if (visibleMessages[index] != rows[index])
                visibleMessages[index] = rows[index];

        while (visibleMessages.Count > rows.Count)
            visibleMessages.RemoveAt(visibleMessages.Count - 1);
        for (var index = previousCount; index < rows.Count; index++)
            visibleMessages.Add(rows[index]);

        if (rows.Count > previousCount)
            ChatItems.ScrollIntoView(rows[^1]);
    }

    private void ComposerMention_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentProject is not { } project || project.Agents.Count == 0)
            return;

        var menu = new ContextMenu { PlacementTarget = ComposerMention, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var agent in project.Agents)
        {
            var option = new MenuItem { Header = $"@{agent.Name}" };
            option.Click += (_, _) => InsertMention(agent.Name);
            menu.Items.Add(option);
        }
        ComposerMention.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void OpenNativeCodex_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentProject is not { } project)
            return;
        var agent = project.Runs.OrderByDescending(run => run.StartedAt)
            .Select(run => project.Agents.FirstOrDefault(agent => agent.Id == run.AgentId && agent.NativeCodexSession))
            .FirstOrDefault(agent => agent is not null && Guid.TryParse(agent.SessionId, out _));
        if (agent is not null)
            OpenLink($"codex://threads/{agent.SessionId}");
    }

    private void InsertMention(string name)
    {
        var previous = PromptInput.Text.TrimStart();
        var prefix = previous.Length > 0 && previous[0] is '@' or '＠' ? MentionEnd(previous) : 0;
        var mention = $"@{name} ";
        PromptInput.Text = mention + previous[prefix..].TrimStart(' ', '\r', '\n', '\t', '：', ':', '，', ',');
        PromptInput.Focus();
        PromptInput.CaretIndex = PromptInput.Text.Length;
    }

    private static int MentionEnd(string input)
    {
        var end = 1;
        while (end < input.Length && (char.IsLetterOrDigit(input[end]) || input[end] is '-' or '_'))
            end++;
        return end;
    }

    private void ManageAgents_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentProject is not { } project)
            return;
        var manager = new EditorDialog(this, "管理群成员", saveAction: "继续");
        var options = project.Agents.Select(agent => new Choice<Guid?>("@" + agent.Name + "  ·  " + agent.Provider, agent.Id))
            .Prepend(new Choice<Guid?>("＋ 添加群成员", null));
        var selection = manager.Options<Guid?>("选择成员", options, null);
        if (manager.ShowDialog() != true)
            return;

        EditProjectAgent(project, EditorDialog.Value<Guid?>(selection));
    }

    private void AddOfficeMember()
    {
        if (CurrentProject is { } project)
            EditProjectAgent(project, null);
    }

    private void OpenOfficeMember(Guid agentId)
    {
        if (CurrentProject?.Agents.FirstOrDefault(agent => agent.Id == agentId) is not { } agent)
            return;

        readingMode = false;
        ShowComposer.IsChecked = true;
        detailTab = DetailTab.Group;
        RefreshDetail();
        InsertMention(agent.Name);
    }

    private void EditProjectAgent(ProjectItem project, Guid? id)
    {
        var existing = project.Agents.SingleOrDefault(agent => agent.Id == id);
        var dialog = new EditorDialog(this, existing is null ? "添加群成员" : "编辑群成员", existing is null ? "" : "移出群");
        var provider = dialog.Options("执行平台", Enum.GetValues<AgentProvider>().Select(value => new Choice<AgentProvider>(value.ToString(), value)),
            existing?.Provider ?? AgentProvider.Codex);
        var name = dialog.TextField("@ 名称", existing?.Name ?? "", 24);
        if (existing is not null)
            provider.IsEnabled = false;
        dialog.ValidateInput = () =>
        {
            var alias = name.Text.Trim();
            if (alias.Length == 0)
                alias = EditorDialog.Value<AgentProvider>(provider).ToString();
            if (!WorkspaceStore.IsAgentName(alias))
                return "名称可使用中文、字母、数字、短横线和下划线。";
            if (project.Agents.Any(agent => agent.Id != id && agent.Name.Equals(alias, StringComparison.OrdinalIgnoreCase)))
                return "群中已有同名成员，请换一个名称。";
            return null;
        };
        if (dialog.ShowDialog() != true)
            return;

        if (dialog.DeleteRequested)
        {
            if (store.Data.Projects.Single(item => item.Id == project.Id).Runs.Any(run => run.AgentId == id && run.Status == RunStatus.Running) &&
                activeRuns.ContainsKey(project.Id))
            {
                Alert("Agent 正在执行", "请先停止该成员的任务。");
                return;
            }
            if (Confirm("移出成员", $"确认移出 @{existing!.Name}？历史消息仍可查看。"))
                Save(data => Project(data, project.Id).Agents.RemoveAll(agent => agent.Id == id));
            return;
        }

        var kind = EditorDialog.Value<AgentProvider>(provider);
        var alias = name.Text.Trim().Length == 0 ? kind.ToString() : name.Text.Trim();
        Save(data =>
        {
            var item = Project(data, project.Id);
            if (existing is null)
                item.Agents.Add(new AgentMember { Name = alias, Provider = kind });
            else
                item.Agents.Single(agent => agent.Id == id).Name = alias;
        });
    }

    private async void PromptInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;
        e.Handled = true;
        await DispatchTask();
    }

    private async void SendTask_Click(object sender, RoutedEventArgs e) => await DispatchTask();

    private async Task DispatchTask()
    {
        if (CurrentProject is not { } project || activeRuns.ContainsKey(project.Id) || closeAfterRuns)
            return;
        var input = PromptInput.Text.Trim();
        if (input.Length < 2 || input[0] is not ('@' or '＠'))
        {
            DispatchHint.Text = "请先用 @成员名 指定执行者。";
            return;
        }
        var end = MentionEnd(input);
        var name = input[1..end];
        var agent = project.Agents.FirstOrDefault(member => member.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var prompt = input[end..].TrimStart(' ', '\t', '\r', '\n', ':', '：', ',', '，');
        if (agent is null || prompt.Length == 0)
        {
            DispatchHint.Text = agent is null ? "找不到此成员，可以点击上方的成员名。" : "请在成员名后填写任务内容。";
            return;
        }

        var folder = "";
        try { folder = AgentRunner.WorkingFolder(project); }
        catch (Exception error) when (WorkspaceStore.IsDataError(error) || error is ArgumentException)
        {
            DispatchHint.Text = error.Message;
            return;
        }

        var run = new AgentRun { AgentId = agent.Id, AgentName = agent.Name, Prompt = prompt };
        using var cancellation = new CancellationTokenSource();
        activeRuns.Add(project.Id, cancellation);
        if (!Save(data =>
        {
            var item = Project(data, project.Id);
            item.Runs.Add(run);
            item.UpdatedAt = DateTimeOffset.Now;
        }, PromptInput.Clear))
        {
            activeRuns.Remove(project.Id);
            RefreshDetail();
            return;
        }

        AgentOutcome outcome;
        try
        {
            outcome = await Task.Run(() => AgentRunner.ExecuteAsync(project, agent, prompt, cancellation.Token));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            outcome = new(RunStatus.Stopped, "已停止执行。", "");
        }
        catch (Exception error) when (WorkspaceStore.IsDataError(error) || error is Win32Exception or InvalidOperationException)
        {
            outcome = new(RunStatus.Failed, error.Message, "");
        }
        finally
        {
            activeRuns.Remove(project.Id);
        }

        var saved = Save(data =>
        {
            var item = Project(data, project.Id);
            var active = item.Runs.Single(previous => previous.Id == run.Id);
            active.Status = outcome.Status;
            active.Result = outcome.Result;
            active.FinishedAt = DateTimeOffset.Now;
            active.CodexThreadId = agent.Provider == AgentProvider.Codex && Guid.TryParse(outcome.SessionId, out _) ? outcome.SessionId : null;
            active.ContinuedInFork = outcome.ContinuedInFork;
            if (outcome.SessionId.Length > 0 && item.Agents.FirstOrDefault(member => member.Id == agent.Id) is { } member)
            {
                member.SessionId = outcome.SessionId;
                member.SessionFolder = folder;
                member.NativeCodexSession = member.Provider == AgentProvider.Codex;
            }
            var summary = outcome.Status switch { RunStatus.Completed => "执行完成", RunStatus.Stopped => "执行已停止", _ => "执行失败" };
            var title = prompt.Length > 110 ? prompt[..110] + "…" : prompt;
            Record(item, $"@{agent.Name} {summary}", title);
        }, () =>
        {
            if (outcome.Status == RunStatus.Completed && screen == Screen.Projects && projectId == project.Id &&
                detailTab == DetailTab.Group && ChatHistoryPanel.IsVisible)
                flashingRun = run.Id;
        });

        if (saved && flashingRun == run.Id)
            _ = ClearCompletionFlashAsync(run.Id);

        if (closeAfterRuns && activeRuns.Count == 0)
            Close();
    }

    private async Task ClearCompletionFlashAsync(Guid runId)
    {
        await Task.Delay(900);
        if (flashingRun == runId)
            flashingRun = null;

        var row = visibleMessages.FirstOrDefault(message => message.RunId == runId && message.FlashCompletion);
        if (row is not null)
            visibleMessages[visibleMessages.IndexOf(row)] = row with { FlashCompletion = false };
    }

    private void StopAgent_Click(object sender, RoutedEventArgs e)
    {
        if (projectId is { } id && activeRuns.TryGetValue(id, out var run))
        {
            run.Cancel();
            RefreshDetail();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (activeRuns.Count == 0)
            return;
        e.Cancel = true;
        if (closeAfterRuns || !Confirm("有任务正在执行", "关闭前停止当前 Agent 任务并保留执行记录？"))
            return;
        closeAfterRuns = true;
        foreach (var run in activeRuns.Values)
            run.Cancel();
        RefreshDetail();
    }

    private void CopyChat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatRow row } || row.Body.Length == 0)
            return;
        try { Clipboard.SetText(row.Body); }
        catch (ExternalException) { Alert("复制失败", "剪贴板暂时不可用，请稍后重试。"); }
    }

    private void OpenChatInCodex_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChatRow row } && Guid.TryParse(row.CodexThreadId, out _))
            OpenLink($"codex://threads/{row.CodexThreadId}");
    }

    private void RestoreChatPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatRow { RetryPrompt: { } prompt } })
            return;
        if (!string.IsNullOrWhiteSpace(PromptInput.Text) && PromptInput.Text != prompt &&
            !Confirm("替换当前草稿", "将失败的消息放回输入框会替换当前草稿，是否继续？"))
            return;
        ShowComposer.IsChecked = true;
        readingMode = false;
        ApplyViewLayout();
        PromptInput.Text = prompt;
        PromptInput.Focus();
        PromptInput.CaretIndex = prompt.Length;
    }

    private sealed record ChatRow(string Author, string Metadata, string Body, bool IsUser, Guid? RunId = null,
        bool IsRunning = false, bool FlashCompletion = false, string? CodexThreadId = null, string? RetryPrompt = null)
    {
        public Visibility BodyVisibility => Visible(Body.Length > 0);
        public Visibility CodexLinkVisibility => Visible(Guid.TryParse(CodexThreadId, out _));
        public Visibility RetryVisibility => Visible(RetryPrompt is not null);
    }
}
