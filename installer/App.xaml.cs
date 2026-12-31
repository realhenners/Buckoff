using System;
using System.Linq;
using System.Windows;

namespace Buckoff.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool Has(string option) => e.Args.Contains(option, StringComparer.OrdinalIgnoreCase);
        if (!Has("/S"))
        {
            new MainWindow().Show();
            return;
        }
        try
        {
            if (Setup.Installs) Setup.Install(_ => { });
            else Setup.Uninstall();
            if (Has("/open")) Setup.Open();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            // An update closed Buckoff, so without this the user would be left with nothing on screen.
            if (Has("/open")) MessageBox.Show(ex.Message, "Buckoff wasn't updated", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }
}
