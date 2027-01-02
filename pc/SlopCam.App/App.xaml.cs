using System.Windows;

namespace SlopCam.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Before the window: it starts the server. Leaving at once means that no window is ever made.
        // The test bench makes an App too, and has no use for the question.
        if (System.Reflection.Assembly.GetEntryAssembly() == typeof(App).Assembly && !FirewallSetup.Ensure()) Environment.Exit(0);
        base.OnStartup(e);
    }
}