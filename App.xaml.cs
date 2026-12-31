using System.Windows;

namespace Buckoff;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--remove" or "--restore", var file])
        {
            // The admin copy started by Remover: does its job without a window.
            try { Environment.Exit((e.Args[0] == "--remove" ? Remover.RemoveAsAdmin(file) : Remover.RestoreAsAdmin(file)) ? 0 : 1); }
            catch (Exception) { Environment.Exit(1); }
        }
#if DEBUG
        if (e.Args.Contains("--check"))
        {
            try { SelfCheck.Run(); Environment.Exit(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.Exit(1); }
        }
        if (e.Args.Contains("--scan"))
        {
            // Lists what the leftover scan would match for every app that is still installed.
            var all = InstalledApps.Read(all: true);
            foreach (var app in InstalledApps.Read().OrderBy(a => a.Name))
            {
                Console.WriteLine($"## {app.Name} [{app.Publisher}]");
                foreach (var item in Leftovers.Find(app, all, sizes: false)) Console.WriteLine($"  {item.Kind}: {item.Path} ({item.Why})");
            }
            Environment.Exit(0);
        }
#endif
        if (!Motion.On)
            foreach (var key in new[] { "Quick", "Medium", "Springy" }) Resources[key] = new Duration(TimeSpan.Zero);
        // Programs that Buckoff opens start in the same folder, and would stop an update from replacing it.
        Environment.CurrentDirectory = Environment.SystemDirectory;
        base.OnStartup(e);
    }
}
