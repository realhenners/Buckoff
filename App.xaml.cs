using System.Windows;

namespace Buckoff;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--remove" or "--restore" or "--startup", var file])
        {
            // The admin copy started by Remover: does its job without a window.
            try { Environment.Exit((e.Args[0] switch { "--remove" => Remover.RemoveAsAdmin(file), "--restore" => Remover.RestoreAsAdmin(file), _ => Buckoff.Startup.SetAsAdmin(file) }) ? 0 : 1); }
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
        if (e.Args.Contains("--old"))
        {
            // What each of the lists in the menu would show.
            var all = InstalledApps.Read(all: true);
            foreach (var app in Leftovers.Removed(all)) Console.WriteLine($"gone: {app.Name} | {app.InstallLocation}");
            foreach (var item in Leftovers.Old(Leftovers.Removed(all), all)) Console.WriteLine($"  {item.Kind}: {item.Path} ({item.Why})");
            foreach (var item in Buckoff.Startup.Read()) Console.WriteLine($"startup: {item.Name} | on={item.On} everyone={item.Everyone} store={item.Store} | {item.Command}");
            foreach (var item in Extensions.Read()) Console.WriteLine($"extension: {item.Name} {item.Version} | {item.Browser} | {item.Program is not null}");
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
