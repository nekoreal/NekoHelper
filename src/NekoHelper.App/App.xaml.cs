using System.Windows;

namespace NekoHelper.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--admin-session", string pipe, string parent] && uint.TryParse(parent, out uint pid))
        {
            AdminSession.Run(pipe, pid);
            Shutdown();
            return;
        }
        new MainWindow().Show();
    }
}
