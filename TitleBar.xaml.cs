using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Buckoff;

public partial class TitleBar : UserControl
{
    Window? window;

    public TitleBar() => InitializeComponent();

    void TitleBar_Loaded(object sender, RoutedEventArgs e)
    {
        if (window is not null) return;
        window = Window.GetWindow(this);
        if (window.ResizeMode == ResizeMode.CanMinimize) Maximise.Visibility = Visibility.Collapsed;
        window.StateChanged += (_, _) => Fit();
        Fit();
    }

    void Fit()
    {
        var full = window!.WindowState == WindowState.Maximized;
        Maximise.Content = full ? "M0.75,3.25 L7.75,3.25 L7.75,10.25 L0.75,10.25 Z M3.25,3 L3.25,0.75 L10.25,0.75 L10.25,7.75 L8,7.75" : "M0.75,0.75 L10.25,0.75 L10.25,10.25 L0.75,10.25 Z";
        var name = full ? "Restore" : "Maximise";
        Maximise.ToolTip = name;
        AutomationProperties.SetName(Maximise, name);
        // Windows makes a maximised window a little bigger than the screen, and the overhang would cut off the edges.
        var overhang = full ? (GetSystemMetrics(32 /* SM_CXSIZEFRAME */) + GetSystemMetrics(92 /* SM_CXPADDEDBORDER */)) / VisualTreeHelper.GetDpi(this).DpiScaleX : 0;
        ((FrameworkElement)window.Content).Margin = new Thickness(overhang);
    }

    void Minimise_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(window);
    void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(window);

    void Maximise_Click(object sender, RoutedEventArgs e)
    {
        if (window!.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
        else SystemCommands.MaximizeWindow(window);
    }

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
}
