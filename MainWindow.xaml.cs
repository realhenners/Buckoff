using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Buckoff;

public partial class MainWindow : Window
{
    ICollectionView? view;
    readonly ObservableCollection<InstalledApp> apps = [];
    Action? go; // what the prompt's main button does
    bool removing;
    InstalledApp? unfinished; // its uninstaller may still be open after we stopped waiting
    InstalledApp? leftoversOf;
    CancellationTokenSource? running;
    bool reloading;

    public MainWindow() => InitializeComponent();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Title bar takes the window colour. Windows 10 ignores this.
        var c = ((SolidColorBrush)FindResource("Gate")).Color;
        var colorRef = c.R | c.G << 8 | c.B << 16;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 35 /* DWMWA_CAPTION_COLOR */, ref colorRef, sizeof(int));
        // The logo and name sit right below, and a green icon would vanish on the green title bar.
        long hide = 3L | 3L << 32; // flags, mask: WTNCA_NODRAWCAPTION | WTNCA_NODRAWICON
        SetWindowThemeAttribute(new WindowInteropHelper(this).Handle, 1 /* WTA_NONCLIENT */, ref hide, sizeof(long));
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Motion.Rise(Mascot);
        view = CollectionViewSource.GetDefaultView(apps);
        view.Filter = Matches;
        view.SortDescriptions.Add(new(nameof(InstalledApp.Name), ListSortDirection.Ascending));
        List.ItemsSource = view;
        List.Columns[0].SortDirection = ListSortDirection.Ascending;
        ShowBackupsButton();
        await Reload(store: false); // Store apps take a moment longer
        await Reload();
    }

    // Picks up anything installed or removed while the user was in another window.
    async void Window_Activated(object? sender, EventArgs e)
    {
        // Uninstall reloads by itself, after it has thrown the row off.
        if (running is not null) return;
        await Reload();
        if (LeftoverList.IsVisible && !removing && leftoversOf is { } app) await ShowLeftovers(app, again: true);
    }

    async Task Reload(bool store = true)
    {
        if (view is null || reloading) return;
        reloading = true;
        try
        {
            var found = (await Task.Run(() => InstalledApps.Read(store: store))).ToDictionary(a => a.Stamp);
            foreach (var gone in apps.Where(a => !found.ContainsKey(a.Stamp)).ToList()) apps.Remove(gone);
            var known = apps.Select(a => a.Stamp).ToHashSet();
            var added = found.Values.Where(a => !known.Contains(a.Stamp)).ToList();
            added.ForEach(apps.Add);
            ShowCount();

            // After the list is up, so a slow or offline drive can't hold it back.
            _ = Task.Run(() =>
            {
                foreach (var app in added)
                    if (app.IconSource is not null) app.Icon = InstalledApps.LoadIcon(app.IconSource);
            });
        }
        catch (Exception ex)
        {
            Summary.Text = "Couldn't read the list of installed apps";
            Message.Text = apps.Count == 0 ? ex.Message : "";
        }
        finally { reloading = false; }

        if (unfinished is { } late && running is null && !apps.Any(a => a.Stamp == late.Stamp) && !InstalledApps.IsInstalled(late))
        {
            unfinished = null;
            await ShowLeftovers(late);
        }
    }

    void RowUninstall_Click(object sender, RoutedEventArgs e) => Ask((InstalledApp)((FrameworkElement)sender).DataContext);

    void Ask(InstalledApp app)
    {
        if (running is not null || removing || !app.CanUninstall) return;
        leftoversOf = null;
        List.SelectedItem = app;
        ShowPrompt($"Uninstall {app.Name}?", app.Package is null
            ? "This opens the app's own uninstaller."
            : "Windows also deletes what the app has saved on this PC, like notes and sign-ins. That can't be undone.", "Keep it", "Uninstall", () => Uninstall(app));
        PromptDismiss.Focus();
    }

    void Go_Click(object sender, RoutedEventArgs e) => go?.Invoke();

    async void Uninstall(InstalledApp app)
    {
        unfinished = null;
        var gone = false;
        using var stop = running = new CancellationTokenSource();
        List.Tag = "busy";
        Motion.Buck(Mascot, keepGoing: true);
        ShowPrompt($"Uninstalling {app.Name}", app.Package is null ? "Finish the steps in its uninstaller." : "Windows is removing it.", "Stop waiting");
        try
        {
            gone = await Uninstaller.Run(app, stop.Token);
            if (!gone)
            {
                unfinished = app;
                ShowPrompt($"{app.Name} is still installed", "Its uninstaller closed without removing it. If a window is still open, finish there and come back.", "Close");
            }
        }
        catch (OperationCanceledException) { unfinished = app; }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // admin prompt declined
        {
            ShowPrompt($"{app.Name} is still installed", "Windows needed permission to run its uninstaller, and it was declined.", "Close");
        }
        catch (Exception ex) { ShowPrompt($"Couldn't uninstall {app.Name}", ex.Message, "Close"); }
        finally
        {
            running = null;
            if (!gone) List.Tag = null;
            Motion.Rest(Mascot);
        }
        if (gone)
        {
            Motion.Buck(Mascot);
            var putBack = await Motion.ThrowOff(List, [app]);
            await Reload();
            putBack();
            List.Tag = null;
            await ShowLeftovers(app);
        }
        else await Reload();
    }

    /// Shows what the app left behind, with nothing ticked.
    async Task ShowLeftovers(InstalledApp app, bool again = false)
    {
        if (app.Package is not null)
        {
            ShowPrompt($"{app.Name} is uninstalled", "Windows removed what it had saved too.", "Close");
            return;
        }
        leftoversOf = app;
        if (!again) ShowPrompt($"{app.Name} is uninstalled", "Looking for anything it left behind…", "Skip");
        List<Leftover> found;
        try
        {
            found = await Task.Run(() => Leftovers.Find(app, InstalledApps.Read(all: true)));
        }
        catch (Exception ex)
        {
            if (leftoversOf == app && !again) ShowPrompt($"{app.Name} is uninstalled", $"Couldn't check for leftovers: {ex.Message}", "Close");
            return;
        }
        if (leftoversOf != app) return; // skipped, or moved on to another app

        if (found.Count == 0)
        {
            ShowApps();
            ShowPrompt($"{app.Name} is uninstalled", "Buckoff found nothing left behind.", "Close");
            return;
        }
        if (removing) return;
        if (again)
        {
            var shown = Shown;
            if (found.Select(f => (f.Key, f.SizeKb)).SequenceEqual(shown.Select(f => (f.Key, f.SizeKb)))) return;
            KeepTicks(shown, found);
        }

        LeftoverList.ItemsSource = found;
        LeftoverList.Visibility = Visibility.Visible;
        AppsView.Visibility = SearchTab.Visibility = BackupList.Visibility = BackupsButton.Visibility = Visibility.Collapsed;
        if (!again) Motion.Enter(LeftoverList, from: 60);
        ShowChoice();
    }

    List<Leftover> Shown => (List<Leftover>?)LeftoverList.ItemsSource ?? [];

    static void KeepTicks(List<Leftover> from, List<Leftover> to)
    {
        var ticked = from.Where(f => f.Ticked).Select(f => f.Key).ToHashSet();
        foreach (var item in to) item.Ticked = ticked.Contains(item.Key);
    }

    static string Things(int count) => count == 1 ? "1 thing" : $"{count} things";

    void ShowChoice()
    {
        if (leftoversOf is not { } app || removing) return;
        var size = Shown.Sum(f => f.SizeKb ?? 0);
        var ticked = Shown.Count(f => f.Ticked);
        ShowPrompt($"{app.Name} left {Things(Shown.Count)} behind" + (size > 0 ? $", {InstalledApp.FormatSize(size)}" : ""),
            "Tick what to remove. Some of it may be your saves, settings or files.", "Back to apps",
            ticked == 0 ? "Remove" : $"Remove {ticked}", ticked == 0 ? null : () => RemoveTicked(app));
    }

    void Tick_Changed(object? sender, DataTransferEventArgs e) => ShowChoice();

    void LeftoverList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || removing || LeftoverList.SelectedItem is not Leftover item) return;
        item.Ticked = !item.Ticked;
        ShowChoice();
        e.Handled = true;
    }

    async void RemoveTicked(InstalledApp app)
    {
        if (removing) return;
        removing = true;
        var chosen = Shown.Where(f => f.Ticked).ToList();
        LeftoverList.IsHitTestVisible = false;
        ShowPrompt($"Removing {Things(chosen.Count)}", "Windows may ask for permission.", "");
        PromptDismiss.Visibility = Visibility.Collapsed;
        var window = new WindowInteropHelper(this).Handle;
        try
        {
            var (removed, left, backup, problem) = await Task.Run(() =>
            {
                List<Leftover> Scan() => Leftovers.Find(app, InstalledApps.Read(all: true));
                if (InstalledApps.IsInstalled(app)) throw new InvalidOperationException($"{app.Name} is installed again, so nothing was removed.");
                // Scan again first: only remove what is still nobody else's.
                var wanted = chosen.Select(c => c.Key).ToHashSet();
                var safe = Scan().Where(f => wanted.Contains(f.Key)).ToList();
                var result = Remover.Remove(app.Name, safe, window);
                var after = Scan();
                return (safe.Where(s => after.All(a => a.Key != s.Key)).ToList(), after, result.Backup, result.Problem);
            });
            var failed = chosen.Count - removed.Count;
            KeepTicks(chosen, left);
            if (removed.Count > 0) Motion.Buck(Mascot);
            var goneKeys = removed.Select(r => r.Key).ToHashSet();
            var putBack = await Motion.ThrowOff(LeftoverList, chosen.Where(c => goneKeys.Contains(c.Key)));
            LeftoverList.ItemsSource = left;
            putBack();
            if (left.Count == 0) ShowApps();

            var where = new List<string>();
            if (failed > 0) where.Add(problem ?? "The rest is in use, already gone or needs admin rights.");
            if (removed.Any(r => r.OnDisk)) where.Add("Files went to the Recycle Bin.");
            if (backup is not null) where.Add("Settings were backed up first.");
            ShowPrompt(failed == 0 ? $"Removed {Things(chosen.Count)}" : $"Removed {removed.Count} of {Things(chosen.Count)}",
                string.Join(" ", where), left.Count == 0 ? "Close" : "Back to apps",
                backup is null ? null : "Backups", backup is null ? null : ShowBackups);
        }
        catch (Exception ex) { ShowPrompt("Couldn't finish removing", ex.Message, "Back to apps"); }
        finally
        {
            removing = false;
            LeftoverList.IsHitTestVisible = true;
        }
    }

    void ShowBackupsButton() =>
        BackupsButton.Visibility = AppsView.IsVisible && Remover.Backups().Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    void Backups_Click(object sender, RoutedEventArgs e)
    {
        if (running is null) ShowBackups();
    }

    void ShowBackups()
    {
        leftoversOf = null;
        var backups = Remover.Backups();
        if (!BackupList.IsVisible) Motion.Enter(BackupList, from: 60);
        BackupList.ItemsSource = backups;
        BackupList.Visibility = Visibility.Visible;
        AppsView.Visibility = SearchTab.Visibility = LeftoverList.Visibility = BackupsButton.Visibility = Visibility.Collapsed;
        ShowPrompt(backups.Count == 1 ? "1 backup" : $"{backups.Count} backups",
            "Restore puts settings back. Files and folders are in the Recycle Bin.", "Back to apps");
    }

    void RowRestore_Click(object sender, RoutedEventArgs e)
    {
        if (removing) return;
        var backup = (Backup)((FrameworkElement)sender).DataContext;
        BackupList.SelectedItem = backup;
        ShowPrompt($"Restore {backup.App}'s settings?", "Any of them that changed since the backup will be overwritten.", "Cancel", "Restore", () => Restore(backup));
        PromptDismiss.Focus();
    }

    async void Restore(Backup backup)
    {
        if (removing) return;
        removing = true;
        ShowPrompt($"Restoring {backup.App}'s settings", "Windows may ask for permission.", "");
        PromptDismiss.Visibility = Visibility.Collapsed;
        var problem = await Task.Run(() => Remover.Restore(backup));
        removing = false;
        if (problem is null) Motion.Rise(Mascot);
        ShowPrompt(problem is null ? $"Restored {backup.App}'s settings" : "Couldn't restore everything",
            problem ?? (backup.NeedsRestart ? "Restart Windows to bring back its services and firewall rules." : "Files and folders are in the Recycle Bin."), "Back to apps");
    }

    void ShowApps()
    {
        leftoversOf = null;
        if (!AppsView.IsVisible) Motion.Enter(AppsView, from: -60);
        LeftoverList.Visibility = BackupList.Visibility = Visibility.Collapsed;
        LeftoverList.ItemsSource = null;
        AppsView.Visibility = SearchTab.Visibility = Visibility.Visible;
        ShowBackupsButton();
    }

    void ShowFile_Click(object sender, RoutedEventArgs e) => ShowInExplorer(((Leftover)((FrameworkElement)sender).DataContext).Path);

    static void ShowInExplorer(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"");

    void ShowPrompt(string title, string text, string dismiss, string? goText = null, Action? onGo = null)
    {
        PromptTitle.Text = title;
        PromptText.Text = text;
        PromptDismiss.Content = dismiss;
        PromptDismiss.Visibility = Visibility.Visible;
        PromptGo.Content = goText;
        PromptGo.Visibility = goText is null ? Visibility.Collapsed : Visibility.Visible;
        PromptGo.IsEnabled = onGo is not null;
        go = onGo;
        Motion.Slide(Prompt, 84, open: true);
    }

    void Dismiss_Click(object sender, RoutedEventArgs e) => Dismiss();

    void Dismiss()
    {
        if (removing) return;
        if (BackupList.IsVisible && go is not null) // cancelled a restore
        {
            ShowBackups();
            return;
        }
        go = null;
        running?.Cancel();
        Motion.Slide(Prompt, 84, open: false);
        ShowApps();
        List.Focus();
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) Search.Focus();
        else if (e.Key == Key.Delete && !Search.IsKeyboardFocused && List.IsVisible && List.SelectedItem is InstalledApp app) Ask(app);
        else if (e.Key == Key.Escape && Prompt.IsVisible && running is null) Dismiss();
        else if (e.Key == Key.Escape && Search.Text != "") Search.Clear();
        else return;
        e.Handled = true;
    }

    void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        Search.Focus();
    }

    bool Matches(object item)
    {
        var app = (InstalledApp)item;
        var text = Search.Text.Trim();
        return app.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || app.Publisher.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    }

    void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        if (view is null) return;
        view.Refresh();
        ShowCount();
    }

    void ShowCount()
    {
        var shown = List.Items.Count;
        Summary.Text = shown == apps.Count ? $"{shown} {(shown == 1 ? "app" : "apps")} installed" : $"{shown} of {apps.Count} apps";
        Message.Text = shown > 0 ? "" : apps.Count == 0 ? "No installed apps found." : $"No app or publisher matches “{Search.Text.Trim()}”.";
    }

    // Biggest and newest first is what people want on the first click.
    void List_Sorting(object sender, DataGridSortingEventArgs e)
    {
        if (e.Column.SortDirection is null && e.Column.SortMemberPath is nameof(InstalledApp.SizeKb) or nameof(InstalledApp.Installed))
            e.Column.SortDirection = ListSortDirection.Ascending; // the grid flips this to descending
    }

    [DllImport("uxtheme.dll")]
    static extern int SetWindowThemeAttribute(IntPtr window, int kind, ref long options, uint size);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
