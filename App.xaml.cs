using System.Threading;
using System.Windows;

namespace WorkList;

public partial class App : Application
{
    private Mutex? instanceMutex;
    private bool ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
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

        try
        {
            var window = new MainWindow(new WorkspaceStore(WorkspaceStore.DefaultPath));
            MainWindow = window;
            window.Show();
        }
        catch (Exception error) when (WorkspaceStore.IsDataError(error))
        {
            MessageBox.Show($"无法打开本地工作清单。请检查数据文件或从你保留的备份恢复。\n\n{WorkspaceStore.DefaultPath}\n\n{error.Message}",
                "工作清单", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsMutex)
            instanceMutex?.ReleaseMutex();
        instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
