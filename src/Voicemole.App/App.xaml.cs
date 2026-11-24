using System.Windows;
using System.IO;
namespace Voicemole.App;
public partial class App : Application
{
    private Mutex? instance;
    private bool ownsInstance;
    protected override void OnStartup(StartupEventArgs e)
    {
        bool isolatedFeature=Environment.GetEnvironmentVariable("VOICEMOLE_ROOT") is string qaRoot&&
            (e.Args.Contains("--feature-test")&&File.Exists(Path.Combine(qaRoot,"feature-qa.marker"))||
             e.Args.Contains("--live-workflow-test")&&File.Exists(Path.Combine(qaRoot,"live-qa.marker")));
        if (!isolatedFeature&&!e.Args.Any(a => a is "--render-preview" or "--render-all" or "--render-themes" or "--theme-test"))
        {
            instance = new Mutex(true, "Local\\Voicemole.Desktop.Personal", out ownsInstance);
            if (!ownsInstance) { MessageBox.Show("Voicemole is already running. Use its open window to protect your voice library from concurrent edits.", "Voicemole"); Shutdown(); return; }
        }
        base.OnStartup(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        if (ownsInstance) instance?.ReleaseMutex(); instance?.Dispose(); base.OnExit(e);
    }
}
