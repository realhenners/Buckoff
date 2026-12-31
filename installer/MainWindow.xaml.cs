using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Buckoff.Setup;

public partial class MainWindow : Window
{
    bool working, done;

    public MainWindow()
    {
        InitializeComponent();
        if (!Setup.Installs)
        {
            About.Text = "Sorry to see you go.";
            Say("Uninstall Buckoff?", "Settings it backed up are kept.", "Keep it", "Uninstall");
            return;
        }
        About.Text = "Uninstall Windows apps and clear what they leave behind.";
        var installed = Setup.InstalledVersion;
        Say(installed is null ? $"Install Buckoff {Setup.Version}" : $"Update to {Setup.Version}",
            installed is null ? "Free software under the GPL 3.0." : $"You have {installed}.", "Cancel", installed is null ? "Install" : "Update");
    }

    void Say(string heading, string detail, string? close, string? go)
    {
        Heading.Text = heading;
        Detail.Text = detail;
        Close_.Content = close;
        Close_.Visibility = close is null ? Visibility.Collapsed : Visibility.Visible;
        Go.Content = go;
        Go.Visibility = go is null ? Visibility.Collapsed : Visibility.Visible;
    }

    async void Go_Click(object sender, RoutedEventArgs e)
    {
        if (working) return;
        if (done)
        {
            Setup.Open();
            Close();
            return;
        }
        working = true;
        Say(Setup.Installs ? "Installing Buckoff" : "Uninstalling Buckoff", "This takes a few seconds.", null, null);
        try
        {
            if (Setup.Installs) await Task.Run(() => Setup.Install(part => Dispatcher.BeginInvoke(() => Bar.Width = ActualWidth * part)));
            else await Task.Run(Setup.Uninstall);
            done = true;
            Bar.Width = 0;
            Kick();
            if (Setup.Installs) Say("Buckoff is installed", "It's in your Start menu.", "Close", "Open Buckoff");
            else Say("Buckoff is uninstalled", "Thanks for trying it.", "Close", null);
        }
        catch (Exception ex)
        {
            Bar.Width = 0;
            Say(Setup.Installs ? "Couldn't install Buckoff" : "Couldn't uninstall Buckoff", ex.Message, "Close", "Try again");
        }
        finally { working = false; }
    }

    void Kick()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var turn = new RotateTransform(0, Mascot.ActualWidth * 0.3, Mascot.ActualHeight);
        Mascot.RenderTransform = turn;
        turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-14, 0, TimeSpan.FromMilliseconds(700)) { EasingFunction = new ElasticEase { Oscillations = 2, Springiness = 5 } });
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = working; // half an install is worse than a short wait
        base.OnClosing(e);
    }
}
