using System;
using System.Linq;
using System.Windows;

namespace Buckoff.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Buckoff starts this from its own folder, and Windows won't move a folder that a program is working in.
        Environment.CurrentDirectory = Environment.SystemDirectory;
        if (!e.Args.Contains("/S", StringComparer.OrdinalIgnoreCase))
        {
            new MainWindow().Show();
            return;
        }
        var updating = e.Args.Contains("/open", StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Setup.Installs) Setup.Install(_ => { });
            else Setup.Uninstall();
            if (updating) Setup.Open();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            // An update closed Buckoff, so without this the user would be left with nothing on screen.
            if (updating)
            {
                MessageBox.Show(ex.Message, "Buckoff wasn't updated", MessageBoxButton.OK, MessageBoxImage.Warning);
                if (Setup.InstalledVersion is not null) Setup.Open();
            }
            Shutdown(1);
        }
    }
}
