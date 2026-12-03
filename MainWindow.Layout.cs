using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace WorkList;

public partial class MainWindow
{
    private const int MinimumReadingZoom = 90;
    private const int MaximumReadingZoom = 180;
    private int readingZoom = 100;
    private bool readingMode;
    private bool projectColumnsSplit = true;
    private GridLength savedProjectListWidth;
    private GridLength savedProjectDetailWidth;
    private ResourceDictionary? themePalette;
    private WorkListTheme? appliedTheme;

    private void ChangeTheme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: WorkListTheme theme })
            return;
        if (store.Data.Theme == theme || !Save(data => data.Theme = theme))
            ApplyColorTheme();
    }

    private void ApplyColorTheme()
    {
        var theme = store.Data.Theme;
        if (appliedTheme != theme)
        {
            var paletteFile = theme switch
            {
                WorkListTheme.NeonTeal => "NeonTeal.xaml",
                WorkListTheme.NeonMagenta => "NeonMagenta.xaml",
                _ => null
            };
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            if (themePalette is not null)
                dictionaries.Remove(themePalette);
            themePalette = paletteFile is null ? null : new ResourceDictionary
            {
                Source = new Uri($"/工作清单;component/{paletteFile}", UriKind.Relative)
            };
            if (themePalette is not null)
                dictionaries.Add(themePalette);
            appliedTheme = theme;
        }
        IceBlueMenu.IsChecked = theme == WorkListTheme.IceBlue;
        NeonTealMenu.IsChecked = theme == WorkListTheme.NeonTeal;
        NeonMagentaMenu.IsChecked = theme == WorkListTheme.NeonMagenta;
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleMaximizeWindow_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void BackdropGlow_Click(object sender, RoutedEventArgs e) => UpdateReactorGlow();

    private void BackdropSurface_Loaded(object sender, RoutedEventArgs e) => AlignAmbientGlow();

    private void BackdropSurface_SizeChanged(object sender, SizeChangedEventArgs e) => AlignAmbientGlow();

    private void AlignAmbientGlow()
    {
        if (BackdropSurface.ActualWidth <= 0 || BackdropSurface.ActualHeight <= 0)
            return;

        var sourceCenter = new Point(Canvas.GetLeft(ReactorGlow) + ReactorGlow.Width / 2,
            Canvas.GetTop(ReactorGlow) + ReactorGlow.Height / 2);
        var center = BackdropArtwork.TranslatePoint(sourceCenter, BackdropSurface);
        var relativeCenter = new Point(center.X / BackdropSurface.ActualWidth, center.Y / BackdropSurface.ActualHeight);
        AmbientGradient.Center = relativeCenter;
        AmbientGradient.GradientOrigin = relativeCenter;
    }

    private void UpdateReactorGlow() =>
        ReactorGlow.Visibility = Visible(ShowBackdropGlow.IsChecked && WindowState != WindowState.Minimized);

    private void OpenViewOptions_Click(object sender, RoutedEventArgs e)
    {
        var menu = ViewOptions.ContextMenu!;
        menu.PlacementTarget = ViewOptions;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void BackdropCredit_Click(object sender, RoutedEventArgs e) =>
        OpenLink("https://cdn.sweezy-wallpapers.com/wallpapers/f0c93747-1ef1-4014-815c-1d524fd1be64/iron-man-minimalist-dark-arc-reactor-glow-desktop-wallpaper.jpg");

    private void ViewModule_Click(object sender, RoutedEventArgs e)
    {
        if (!ShowProjects.IsChecked && !ShowDetails.IsChecked)
        {
            // Keep a way to select or view the current project.
            (sender == ShowProjects ? ShowDetails : ShowProjects).IsChecked = true;
        }
        ApplyViewLayout();
    }

    private void ApplyViewLayout()
    {
        var projectView = screen == Screen.Projects;
        var hasProject = CurrentProject is not null;
        if (projectView && !hasProject)
            readingMode = false;

        var showNavigation = ShowNavigation.IsChecked && !readingMode;
        NavigationPanel.Visibility = Visible(showNavigation);
        NavigationColumn.Width = new GridLength(showNavigation ? 202 : 0);
        MetricsPanel.Visibility = Visible(ShowMetrics.IsChecked && !readingMode);

        var showList = ShowProjects.IsChecked && !readingMode;
        var showDetails = ShowDetails.IsChecked || readingMode;
        ApplyProjectColumns(showList, showDetails);

        ProjectOverviewPanel.Visibility = Visible(ShowOverview.IsChecked && !readingMode);
        AgentMembersPanel.Visibility = Visible(ShowMembers.IsChecked && !readingMode);
        AgentComposerPanel.Visibility = Visible(ShowComposer.IsChecked && !readingMode);
        var showContent = ShowContent.IsChecked || readingMode;
        ProjectContentPanel.Visibility = Visible(detailTab == DetailTab.Group || showContent);
        ChatHistoryPanel.Visibility = Visible(showContent);
        GlobalContentPanel.Visibility = Visible(showContent);

        ShowNavigation.IsEnabled = ShowMetrics.IsEnabled = ShowContent.IsEnabled = !readingMode;
        ShowProjects.IsEnabled = ShowDetails.IsEnabled = projectView && !readingMode;
        ShowOverview.IsEnabled = projectView && hasProject && !readingMode;
        ShowMembers.IsEnabled = ShowComposer.IsEnabled = projectView && hasProject && detailTab == DetailTab.Group && !readingMode;
        ReadingModeButton.IsEnabled = !projectView || hasProject;
        ReadingModeButton.Content = readingMode ? "退出专注" : "专注阅读";
    }

    private void ApplyProjectColumns(bool showList, bool showDetails)
    {
        var split = showList && showDetails;
        if (projectColumnsSplit && !split)
        {
            savedProjectListWidth = ProjectListColumn.Width;
            savedProjectDetailWidth = ProjectDetailColumn.Width;
        }

        ProjectListPanel.Visibility = Visible(showList);
        ProjectDetailPanel.Visibility = Visible(showDetails);
        ProjectDivider.Visibility = Visible(split);
        ProjectListColumn.MinWidth = showList ? 225 : 0;
        ProjectDetailColumn.MinWidth = showDetails ? 410 : 0;
        ProjectGapColumn.Width = new GridLength(split ? 13 : 0);

        if (!split)
        {
            ProjectListColumn.Width = showList ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            ProjectDetailColumn.Width = showDetails ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
        else if (!projectColumnsSplit)
        {
            ProjectListColumn.Width = savedProjectListWidth;
            ProjectDetailColumn.Width = savedProjectDetailWidth;
        }
        projectColumnsSplit = split;
    }

    private void ReadingMode_Click(object sender, RoutedEventArgs e)
    {
        readingMode = !readingMode;
        ApplyViewLayout();
    }

    private void ExpandModules_Click(object sender, RoutedEventArgs e)
    {
        readingMode = false;
        foreach (var item in new[] { ShowNavigation, ShowMetrics, ShowProjects, ShowDetails, ShowOverview, ShowMembers, ShowComposer, ShowContent })
            item.IsChecked = true;
        ApplyViewLayout();
    }

    private void SetReadingZoom(int percent)
    {
        readingZoom = Math.Clamp(percent, MinimumReadingZoom, MaximumReadingZoom);
        Resources["ReadingTextSize"] = 14d * readingZoom / 100;
        Resources["ReadingLineHeight"] = 22d * readingZoom / 100;
        Resources["ReadingDetailSize"] = 12d * readingZoom / 100;
        Resources["ReadingTitleSize"] = 20d * readingZoom / 100;
        ViewOptions.Content = readingZoom == 100 ? "视图 ▾" : $"视图 {readingZoom}% ▾";
        ZoomInOption.IsEnabled = readingZoom < MaximumReadingZoom;
        ZoomOutOption.IsEnabled = readingZoom > MinimumReadingZoom;
        ResetZoomOption.IsEnabled = readingZoom != 100;
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetReadingZoom(readingZoom + 10);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetReadingZoom(readingZoom - 10);
    private void ResetZoom_Click(object sender, RoutedEventArgs e) => SetReadingZoom(100);

    private void ReadingShortcuts_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && readingMode)
        {
            readingMode = false;
            ApplyViewLayout();
            e.Handled = true;
            return;
        }
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;

        var target = e.Key switch
        {
            Key.OemPlus or Key.Add => readingZoom + 10,
            Key.OemMinus or Key.Subtract => readingZoom - 10,
            Key.D0 or Key.NumPad0 => 100,
            _ => (int?)null
        };
        if (target is not { } percent)
            return;

        SetReadingZoom(percent);
        e.Handled = true;
    }
}
