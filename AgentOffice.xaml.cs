using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WorkList;

public partial class AgentOffice : UserControl
{
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.Register(nameof(Columns), typeof(int), typeof(AgentOffice), new PropertyMetadata(2));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public event Action<Guid>? MemberSelected;
    public event Action? AddMemberRequested;

    public AgentOffice() => InitializeComponent();

    public void ShowProject(ProjectItem project)
    {
        var latestRuns = project.Runs.OrderByDescending(run => run.StartedAt).ToLookup(run => run.AgentId);
        var seats = project.Agents.Select(agent =>
        {
            var state = latestRuns[agent.Id].FirstOrDefault()?.Status;
            var (status, color) = state switch
            {
                RunStatus.Running => ("执行中", "Accent"),
                RunStatus.Completed => ("已完成", "Signal"),
                RunStatus.Failed => ("执行失败", "Danger"),
                RunStatus.Stopped => ("已停止", "Warning"),
                _ => ("待命", "Muted")
            };
            return new Seat(agent, status, (Brush)FindResource(color), state == RunStatus.Running);
        }).ToList();

        var working = seats.Count(seat => seat.IsWorking);
        RoomCount.Text = $"{seats.Count} 名成员 · {working} 名执行中";
        seats.Add(new Seat(null));
        OfficeSeats.ItemsSource = seats;
    }

    private void Office_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Columns = e.NewSize.Width switch { < 330 => 1, < 580 => 2, < 830 => 3, _ => 4 };
    }

    private void MemberSeat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Seat { Member: { } member } })
            MemberSelected?.Invoke(member.Id);
    }

    private void AddMember_Click(object sender, RoutedEventArgs e) => AddMemberRequested?.Invoke();

    private sealed record Seat(AgentMember? Member, string StatusLabel = "", Brush? StatusBrush = null, bool IsWorking = false)
    {
        public bool IsVacant => Member is null;
        public bool IsWorkBuddy => Member?.Provider == AgentProvider.WorkBuddy;
        public string Name => Member?.Name ?? "";
        public string ProviderLabel => Member?.Provider.ToString() ?? "";
        public string ToolTip => $"在聊天中 @ {Name}";
    }
}
