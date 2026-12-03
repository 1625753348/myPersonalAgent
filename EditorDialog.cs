using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace WorkList;

internal sealed record Choice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

internal sealed class EditorDialog : Window
{
    private readonly StackPanel fields = new();
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 3, 0, 8), Visibility = Visibility.Collapsed };
    private Control? firstField;
    public Func<string?>? ValidateInput { get; set; }
    public bool DeleteRequested { get; private set; }

    public EditorDialog(Window owner, string title, string deleteAction = "", string saveAction = "保存")
    {
        Owner = owner;
        Style = (Style)FindResource("WorkbenchWindow");
        var danger = (Brush)FindResource("Danger");
        error.Foreground = danger;
        Title = title;
        Width = 510;
        MaxHeight = Math.Min(720, SystemParameters.WorkArea.Height - 40);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var layout = new DockPanel { Margin = new Thickness(20, 15, 20, 16) };
        Content = layout;
        var heading = new TextBlock { Text = title, Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);

        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        footer.Children.Add(error);
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(buttons);
        if (deleteAction.Length > 0)
        {
            var remove = new Button { Content = deleteAction, Foreground = danger };
            remove.Click += (_, _) => { DeleteRequested = true; DialogResult = true; };
            DockPanel.SetDock(remove, Dock.Left);
            buttons.Children.Add(remove);
        }
        var save = new Button { Content = saveAction, IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        DockPanel.SetDock(save, Dock.Right);
        save.Click += (_, _) =>
        {
            error.Text = ValidateInput?.Invoke() ?? "";
            error.Visibility = error.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (error.Text.Length == 0)
                DialogResult = true;
        };
        buttons.Children.Add(save);
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(cancel);
        layout.Children.Add(new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Loaded += (_, _) => firstField?.Focus();
    }

    public TextBox TextField(string label, string text, int maxLength, int lines = 1)
    {
        var input = new TextBox { Text = text, MaxLength = maxLength };
        if (lines > 1)
        {
            input.Height = 23 * lines;
            input.AcceptsReturn = true;
            input.TextWrapping = TextWrapping.Wrap;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        AddField(label, input);
        return input;
    }

    public TextBox FolderField(string value)
    {
        var row = new DockPanel();
        var browse = new Button { Content = "选择目录", Margin = new Thickness(6, 0, 0, 0) };
        var input = new TextBox { Text = value, MaxLength = 1000 };
        browse.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "选择项目工作目录" };
            if (Directory.Exists(input.Text))
                picker.InitialDirectory = input.Text;
            if (picker.ShowDialog(this) == true)
                input.Text = picker.FolderName;
        };
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(input);
        AddField("工作目录（可选）", row, input);
        return input;
    }

    public ComboBox Options<T>(string label, IEnumerable<Choice<T>> choices, T selected)
    {
        var items = choices.ToList();
        var input = new ComboBox { ItemsSource = items, SelectedItem = items.FirstOrDefault(choice => EqualityComparer<T>.Default.Equals(choice.Value, selected)) };
        AddField(label, input);
        return input;
    }

    public DatePicker DateField(string label, DateTime? value)
    {
        var input = new DatePicker { SelectedDate = value, Height = 33 };
        input.DateValidationError += (_, args) => args.ThrowException = false;
        AddField(label, input);
        return input;
    }

    public void AddField(string label, FrameworkElement element, Control? focus = null)
    {
        focus ??= element as Control;
        firstField ??= focus;
        fields.Children.Add(new Label { Content = label, Target = focus, Padding = new Thickness(0, 3, 0, 4), FontSize = 13 });
        element.Margin = new Thickness(0, 0, 0, 7);
        fields.Children.Add(element);
    }

    public static T Value<T>(ComboBox input) => ((Choice<T>)input.SelectedItem).Value;
}
