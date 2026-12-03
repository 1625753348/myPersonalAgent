using System.Threading;
using System.Windows;

namespace WorkList;

public partial class App : Application
{
    private Mutex? instanceMutex;
    private bool ownsMutex;
    private static ResourceDictionary? themePalette;
    private static WorkListTheme? appliedTheme;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instanceMutex = new Mutex(false, "Local\\WorkList.Desktop");
        try
        {
            ownsMutex = instanceMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        if (!ownsMutex)
        {
            MessageBox.Show("工作清单已打开，请在任务栏中切换到现有窗口。", "工作清单");
            Shutdown();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var splash = new StartupWindow();
        var openingMainWindow = false;
        splash.Closed += (_, _) =>
        {
            if (!openingMainWindow)
                Shutdown();
        };
        splash.Show();

        try
        {
            var openingAnimation = Task.Delay(TimeSpan.FromMilliseconds(1800));
            var store = await Task.Run(() => new WorkspaceStore(WorkspaceStore.DefaultPath));
            if (!splash.IsVisible)
                return;
            ApplyTheme(store.Data.Theme);
            await openingAnimation;
            if (!splash.IsVisible)
                return;

            var window = new MainWindow(store);
            MainWindow = window;
            window.Show();
            openingMainWindow = true;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            splash.Close();
        }
        catch (Exception error) when (WorkspaceStore.IsDataError(error))
        {
            if (!splash.IsVisible)
                return;
            MessageBox.Show(splash, $"无法打开本地工作清单。请检查数据文件或从你保留的备份恢复。\n\n{WorkspaceStore.DefaultPath}\n\n{error.Message}",
                "工作清单", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal static void ApplyTheme(WorkListTheme theme)
    {
        if (appliedTheme == theme)
            return;

        var paletteFile = theme switch
        {
            WorkListTheme.NeonTeal => "NeonTeal.xaml",
            WorkListTheme.NeonMagenta => "NeonMagenta.xaml",
            _ => null
        };
        var dictionaries = Current.Resources.MergedDictionaries;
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

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsMutex)
            instanceMutex?.ReleaseMutex();
        instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
