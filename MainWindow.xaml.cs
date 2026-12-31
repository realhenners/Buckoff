using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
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
    Action? go, extra; // what the prompt's main and third buttons do
    Action? back; // what closing the prompt does, when it isn't going back to the apps
    bool removing;
    InstalledApp? unfinished; // its uninstaller may still be open after we stopped waiting
    InstalledApp? leftoversOf;
    CancellationTokenSource? running;
    bool reloading, measuring;
    bool choosing; // the prompt is about the apps selected in the list
    Batch? batch;
    InstalledApp? forced; // being removed without its own uninstaller, so still installed
    Filter filter = Filters[0];

    /// Stands in for every app that was removed before Buckoff was here, so their leftovers use the same screen.
    static readonly InstalledApp OldApps = new() { Name = "Old apps", Hive = Microsoft.Win32.RegistryHive.CurrentUser, View = Microsoft.Win32.RegistryView.Default, Id = "Old apps" };
    List<InstalledApp> oldApps = []; // fixed when the screen opens, because removing the evidence would hide what's left

    /// Several apps being uninstalled: whose leftovers are still to be looked at, and how it went.
    sealed record Batch(int Count)
    {
        public Queue<InstalledApp> Review { get; } = [];
        public List<string> Failed { get; } = [];
    }

    sealed record Filter(string Name, Func<InstalledApp, bool> Shows);
    static readonly Filter[] Filters =
    [
        new("All apps", _ => true),
        new("Desktop apps", a => a.Package is null),
        new("Microsoft Store apps", a => a.Package is not null),
        new("Games", a => a.IsGame),
        new("1 GB or bigger", a => a.Kb >= 1024 * 1024),
        new("Installed in the last 30 days", a => a.Installed > DateTime.Now.AddDays(-31)),
        new("Files already gone", a => a.Broken),
    ];

    Settings settings = Settings.Load();

    public MainWindow()
    {
        InitializeComponent();
        // The screen may be smaller than last time.
        Width = Math.Clamp(settings.Width, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
        Height = Math.Clamp(settings.Height, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        if (settings.Maximized) WindowState = WindowState.Maximized;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        var sorted = List.Columns.FirstOrDefault(c => c.SortDirection is not null);
        (settings with
        {
            Width = RestoreBounds.Width, Height = RestoreBounds.Height, Maximized = WindowState == WindowState.Maximized,
            Sort = sorted?.SortMemberPath ?? nameof(InstalledApp.Name), Descending = sorted?.SortDirection == ListSortDirection.Descending,
        }).Save();
        base.OnClosing(e);
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Motion.Rise(Mascot);
        view = CollectionViewSource.GetDefaultView(apps);
        view.Filter = Matches;
        var sorted = List.Columns.FirstOrDefault(c => c.SortMemberPath == settings.Sort) ?? List.Columns[0];
        var direction = settings.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        view.SortDescriptions.Add(new(sorted.SortMemberPath, direction));
        List.ItemsSource = view;
        sorted.SortDirection = direction;
        foreach (var choice in Filters)
        {
            var item = new MenuItem { Header = choice.Name };
            item.Click += (_, _) => { filter = choice; view.Refresh(); ShowCount(); };
            FilterMenu.Items.Add(item);
        }
        await Reload(store: false); // Store apps take a moment longer
        await Reload();
        _ = Task.Run(Updates.CleanUp);
        if (Busy || Prompt.IsVisible) return;
        if (settings.CheckUpdates is null)
            ShowPrompt("Look for updates when Buckoff opens?", "Once a day at most, it asks GitHub for the newest version. Nothing about you or your apps is sent.", "No thanks",
                "Yes", () => { SetAutoUpdate(true); back = null; Dismiss(); CheckForUpdate(quiet: true); }, back: () => { SetAutoUpdate(false); back = null; Dismiss(); });
        else if (settings.CheckUpdates is true && DateTime.Now - settings.LastCheck > TimeSpan.FromDays(1)) CheckForUpdate(quiet: true);
    }

    void SetAutoUpdate(bool on)
    {
        settings = settings with { CheckUpdates = on };
        settings.Save();
    }

    void Update_Click(object sender, RoutedEventArgs e) => CheckForUpdate(quiet: false);
    void AutoUpdate_Click(object sender, RoutedEventArgs e) => SetAutoUpdate(settings.CheckUpdates is not true);

    /// Quiet means the user didn't ask, so only a new version is worth showing.
    async void CheckForUpdate(bool quiet)
    {
        if (!quiet) ShowPrompt("Checking for updates", "Asking GitHub for the newest version.", "Close");
        try
        {
            var update = await Updates.Check(typeof(MainWindow).Assembly.GetName().Version!);
            settings = settings with { LastCheck = DateTime.Now };
            if (Busy || quiet && Prompt.IsVisible) return;
            if (update is not null)
                ShowPrompt($"Buckoff {update} is available", $"You have {Version}." + (Updates.CanInstall ? "" : " This copy isn't installed, so you'll need to download it."), "Later",
                    Updates.CanInstall ? "Update" : "Download", Updates.CanInstall ? () => InstallUpdate(update) : () => Open(Updates.Page(update)), "What's new", () => Open(Updates.Page(update)));
            else if (!quiet) ShowPrompt("Buckoff is up to date", $"You have {Version}.", "Close");
        }
        catch (Exception ex)
        {
            if (!quiet && !Busy) ShowError("Couldn't check for updates", ex is OperationCanceledException ? "GitHub took too long to answer." : ex.Message, "Close", ex);
        }
    }

    async void InstallUpdate(Version update)
    {
        if (Busy) return;
        using var stop = running = new CancellationTokenSource();
        ShowPrompt($"Downloading Buckoff {update}", "Buckoff closes and opens again once it's ready. Windows will ask for permission.", "Cancel");
        try
        {
            var setup = await Updates.Download(update, part => PromptText.Text = $"{part:P0}. Buckoff closes and opens again once it's ready.", stop.Token);
            if (Process.Start(new ProcessStartInfo(setup, "/S /open") { UseShellExecute = true }) is not null) Close();
        }
        catch (OperationCanceledException) { }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { ShowPrompt("Buckoff wasn't updated", "Windows needed permission, and it was declined.", "Close"); }
        catch (Exception ex) { ShowError("Buckoff wasn't updated", ex.Message, "Close", ex); }
        finally { running = null; }
    }

    // Picks up anything installed or removed while the user was in another window.
    async void Window_Activated(object? sender, EventArgs e)
    {
        // Uninstall reloads by itself, after it has thrown the row off.
        if (running is not null) return;
        await Reload();
        if (ToolList.IsVisible) ShowTools();
        if (LeftoverList.IsVisible && !removing && leftoversOf is { } app && app != OldApps) await ShowLeftovers(app, again: true);
    }

    int unmeasured; // apps that arrived before the whole list was in

    async void Measure()
    {
        if (measuring) return;
        measuring = true;
        unmeasured = 0;
        var all = apps.ToList();
        await Task.Factory.StartNew(() => Sizes.Fill(all), TaskCreationOptions.LongRunning);
        measuring = false;
        // Sorting and filtering don't notice sizes by themselves. Leave the list alone while it is in use.
        if (running is null && batch is null && List.SelectedItems.Count == 0 && (filter != Filters[0] || List.Columns.Any(c => c.SortDirection is not null && c.SortMemberPath == nameof(InstalledApp.Kb))))
        {
            view!.Refresh();
            ShowCount();
        }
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
            if (store && added.Count + unmeasured > 0) Measure();
            else unmeasured += added.Count;
        }
        catch (Exception ex)
        {
            Summary.Text = "Couldn't read the list of installed apps";
            Message.Text = apps.Count == 0 ? ex.Message : "";
        }
        finally { reloading = false; }

        if (unfinished is { } late && running is null && batch is null && !apps.Any(a => a.Stamp == late.Stamp) && !InstalledApps.IsInstalled(late))
        {
            unfinished = null;
            await ShowLeftovers(late);
        }
    }

    void RowUninstall_Click(object sender, RoutedEventArgs e) => Ask((InstalledApp)((FrameworkElement)sender).DataContext);

    bool Busy => running is not null || removing || batch is not null;

    void Ask(InstalledApp app)
    {
        if (Busy || !app.CanUninstall) return;
        leftoversOf = null;
        List.SelectedItem = app;
        if (app.Broken)
            ShowPrompt($"Clear {app.Name} from the list?", "Its files are already gone, so there's nothing to uninstall. The entry is backed up first.", "Keep it", "Clear entry", () => Uninstall(app));
        else
            ShowPrompt($"Uninstall {app.Name}?", app.Package is not null
                ? "Windows also deletes what the app has saved on this PC, like notes and sign-ins. That can't be undone."
                : app.Launcher == "Steam" ? "Steam will ask you to confirm."
                : app.Launcher is not null ? "This opens Epic's launcher. In your Library, choose the three dots by the game, then Uninstall."
                : app.CanQuiet ? "This opens the app's own uninstaller. Quietly skips its questions, so it decides what to keep." : "This opens the app's own uninstaller.",
                "Keep it", "Uninstall", () => Uninstall(app), app.CanQuiet ? "Quietly" : null, () => Uninstall(app, quiet: true));
        PromptDismiss.Focus();
    }

    void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Busy || !List.IsVisible) return;
        var count = List.SelectedItems.Count;
        if (count > 1)
        {
            ShowPrompt($"{count} apps selected", "Buckoff uninstalls them one at a time, then shows what they left behind.", "Clear", $"Uninstall {count}", AskAll, back: List.UnselectAll);
            choosing = true;
        }
        else if (choosing)
        {
            choosing = false;
            back = go = null;
            Motion.Slide(Prompt, 84, open: false);
        }
    }

    void AskAll()
    {
        // In the order they are listed, not the order they were clicked.
        var chosen = List.Items.Cast<InstalledApp>().Where(a => List.SelectedItems.Contains(a) && a.CanUninstall).ToList();
        if (Busy || chosen.Count == 0) return;
        if (chosen.Count == 1) { Ask(chosen[0]); return; }
        var store = chosen.Count(a => a.Package is not null);
        ShowPrompt($"Uninstall these {chosen.Count} apps?", string.Join(", ", chosen.Select(a => a.Name))
            + (store > 0 ? ". What Store apps saved on this PC is deleted for good." : "") , "Keep them", $"Uninstall {chosen.Count}", () => UninstallAll(chosen, quiet: false),
            chosen.Any(a => a.CanQuiet) ? "Quietly" : null, () => UninstallAll(chosen, quiet: true), back: List.UnselectAll);
        PromptDismiss.Focus();
    }

    async void UninstallAll(List<InstalledApp> chosen, bool quiet)
    {
        if (Busy) return;
        var all = batch = new Batch(chosen.Count);
        foreach (var (i, app) in chosen.Index())
        {
            if (await RunOne(app, quiet && app.CanQuiet, $" ({i + 1} of {chosen.Count})") is not { } gone)
            {
                all.Failed.AddRange(chosen.Skip(i).Select(a => a.Name)); // stopped by the user
                break;
            }
            if (!gone) all.Failed.Add(app.Name);
            else if (app.Package is null) all.Review.Enqueue(app);
        }
        NextInBatch();
    }

    /// Goes through the leftovers of each app in turn, then says how it went.
    async void NextInBatch()
    {
        if (batch is not { } all) return;
        if (all.Review.TryDequeue(out var app))
        {
            await ShowLeftovers(app);
            return;
        }
        batch = null;
        ShowApps();
        ShowPrompt($"Uninstalled {all.Count - all.Failed.Count} of {all.Count} apps", all.Failed.Count == 0 ? "All done." : $"Still installed: {string.Join(", ", all.Failed)}", "Close");
    }

    /// What closing a leftovers prompt leads to.
    string Onward => batch is { Review.Count: > 0 } ? "Next app" : batch is not null ? "Finish" : "Back to apps";

    void Go_Click(object sender, RoutedEventArgs e) => go?.Invoke();

    async void Uninstall(InstalledApp app, bool quiet = false)
    {
        if (!Busy && await RunOne(app, quiet) is true) await ShowLeftovers(app);
    }

    /// True once the app is gone, false if it is still installed, and null if the user stopped waiting.
    async Task<bool?> RunOne(InstalledApp app, bool quiet, string step = "")
    {
        unfinished = forced = null;
        bool? gone = false;
        using var stop = running = new CancellationTokenSource();
        List.Tag = "busy";
        Motion.Buck(Mascot, keepGoing: true);
        ShowPrompt((app.Broken ? $"Clearing {app.Name}" : $"Uninstalling {app.Name}") + step, app.Broken ? "Windows may ask for permission."
            : app.Package is not null ? "Windows is removing it."
            : app.Launcher is not null ? $"Finish in {app.Launcher}. If you changed your mind, click Stop waiting." : quiet ? "This can take a minute. Windows may ask for permission." : "Finish the steps in its uninstaller.", "Stop waiting");
        try
        {
            if (app.Broken)
            {
                if (await Task.Run(() => Remover.ClearEntry(app)) is { } problem) throw new IOException(problem);
                gone = !InstalledApps.IsInstalled(app);
            }
            else gone = await Uninstaller.Run(app, quiet, stop.Token);
            if (gone is false)
            {
                unfinished = app;
                ShowPrompt($"{app.Name} is still installed", "Its uninstaller closed without removing it. If a window is still open, finish there and come back.", "Close",
                    extraText: batch is null && app.CanForce ? "Force uninstall" : null, onExtra: () => AskForce(app));
            }
        }
        catch (OperationCanceledException) { unfinished = app; gone = null; }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // admin prompt declined
        {
            ShowPrompt($"{app.Name} is still installed", "Windows needed permission to run its uninstaller, and it was declined.", "Close");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3 && batch is null && app.CanForce) // file or folder not found
        {
            ShowPrompt($"{app.Name}'s uninstaller is missing", "Buckoff can look for what it installed instead.", "Close", "Force uninstall", () => AskForce(app));
        }
        catch (Exception ex) { ShowError($"Couldn't uninstall {app.Name}", ex.Message, "Close", ex); }
        finally
        {
            running = null;
            if (gone is not true) List.Tag = null;
            Motion.Rest(Mascot);
        }
        if (gone is true)
        {
            Motion.Buck(Mascot);
            var putBack = await Motion.ThrowOff(List, [app]);
            await Reload();
            putBack();
            List.Tag = null;
        }
        else await Reload();
        return gone;
    }

    void AskForce(InstalledApp app)
    {
        if (Busy || !app.CanForce) return;
        leftoversOf = null;
        ShowPrompt($"Force uninstall {app.Name}?", "Only for when its own uninstaller doesn't work. You'll see everything first, and nothing is removed until you choose it.", "Keep it", "Show me", async () =>
        {
            unfinished = null;
            forced = app;
            await ShowLeftovers(app);
        });
        PromptDismiss.Focus();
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
        var force = forced == app;
        var old = app == OldApps;
        if (old && !again) ShowPrompt("Looking for old leftovers", "Finding what apps you removed before Buckoff left behind…", "Cancel");
        else if (!again) ShowPrompt(force ? $"Looking for {app.Name}" : $"{app.Name} is uninstalled", force ? "Finding what it installed…" : "Looking for anything it left behind…", force ? "Cancel" : "Skip");
        List<Leftover> found;
        try
        {
            if (old && !again) oldApps = await Task.Run(() => Leftovers.Removed(InstalledApps.Read(all: true)));
            found = await Task.Run(() => Scan(app, force));
        }
        catch (Exception ex)
        {
            if (leftoversOf == app && !again && force) ShowError($"Can't force uninstall {app.Name}", ex.Message, "Close", ex);
            else if (leftoversOf == app && !again) ShowError(old ? "Couldn't look for old leftovers" : $"{app.Name} is uninstalled", $"Couldn't check for leftovers: {ex.Message}", "Close", ex);
            return;
        }
        if (leftoversOf != app) return; // skipped, or moved on to another app

        if (found.Count == 0 && batch is not null)
        {
            NextInBatch();
            return;
        }
        if (found.Count == 0)
        {
            ShowApps();
            ShowPrompt(old ? "No old leftovers" : $"{app.Name} is uninstalled", old ? "Nothing on this PC still points to an app that's gone." : "Buckoff found nothing left behind.", "Close");
            return;
        }
        if (removing) return;
        if (again)
        {
            var shown = Shown;
            if (found.Select(f => (f.Key, f.SizeKb)).SequenceEqual(shown.Select(f => (f.Key, f.SizeKb)))) return;
            KeepTicks(shown, found);
        }

        LeftoverList.Columns[1].Header = force ? "Found" : "Left behind";
        LeftoverList.ItemsSource = found;
        Only(LeftoverList);
        if (!again) Motion.Enter(LeftoverList, from: 60);
        ShowChoice();
    }

    List<Leftover> Scan(InstalledApp app, bool force) =>
        app == OldApps ? Leftovers.Old(oldApps, InstalledApps.Read(all: true)) : Leftovers.Find(app, InstalledApps.Read(all: true), force: force);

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
        var all = ticked == Shown.Count;
        ShowPrompt((forced == app ? $"Found {Things(Shown.Count)} from {app.Name}" : app == OldApps ? $"Old apps left {Things(Shown.Count)} behind" : $"{app.Name} left {Things(Shown.Count)} behind") + (size > 0 ? $", {InstalledApp.FormatSize(size)}" : ""),
            all ? "Everything is ticked, including anything that may be your saves, settings or files." : "Tick what to remove. Some of it may be your saves, settings or files.", Onward,
            ticked == 0 ? "Remove" : $"Remove {ticked}", ticked == 0 ? null : () => RemoveTicked(app),
            all ? "Untick all" : "Select all", all ? () => TickAll(false) : AskTickAll);
    }

    void AskTickAll()
    {
        if (Shown.Count == 1) TickAll(true);
        else ShowPrompt($"Select all {Things(Shown.Count)}?", "Your saves, settings or files may be among them, so look through the list first.", "Cancel",
            "Select all", () => TickAll(true), back: ShowChoice);
    }

    void TickAll(bool on)
    {
        foreach (var item in Shown) item.Ticked = on;
        ShowChoice();
    }

    void Tick_Changed(object? sender, DataTransferEventArgs e) => ShowChoice();

    void LeftoverList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || removing || LeftoverList.SelectedItem is not Leftover item) return;
        item.Ticked = !item.Ticked;
        ShowChoice();
        e.Handled = true;
    }

    async void RemoveTicked(InstalledApp app, bool evenInUse = false)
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
            if (!evenInUse && await Task.Run(() => InUse.By(chosen.Where(c => c.OnDisk).Select(c => c.Path))) is { Count: > 0 } users)
            {
                removing = false;
                ShowPrompt($"Close {string.Join(", ", users)} first", "It has some of these files open. Close it, then carry on, or those files will stay.", "Cancel",
                    "Carry on", () => RemoveTicked(app, evenInUse: true), back: ShowChoice);
                return;
            }
            var (removed, left, backup, problem) = await Task.Run(() =>
            {
                if (forced != app && InstalledApps.IsInstalled(app)) throw new InvalidOperationException($"{app.Name} is installed again, so nothing was removed.");
                // Scan again first: only remove what is still nobody else's.
                var wanted = chosen.Select(c => c.Key).ToHashSet();
                var safe = Scan(app, forced == app).Where(f => wanted.Contains(f.Key)).ToList();
                var result = Remover.Remove(app.Name, safe, window);
                var after = Scan(app, forced == app);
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
            if (forced == app) _ = Reload(); // the app may be off the list now

            var where = new List<string>();
            if (failed > 0) where.Add(problem ?? "The rest is in use, already gone or needs admin rights.");
            if (backup is not null) where.Add(removed.Any(r => r.OnDisk) ? "Files went to the Recycle Bin. You can put everything back from Backups." : "You can put it back from Backups.");
            ShowPrompt(failed == 0 ? $"Removed {Things(chosen.Count)}" : $"Removed {removed.Count} of {Things(chosen.Count)}",
                string.Join(" ", where), left.Count == 0 && batch is null ? "Close" : Onward,
                backup is null ? null : "Backups", backup is null ? null : ShowBackups,
                failed == 0 ? null : "Copy details", () => CopyDetails(string.Join("\r\n", chosen.Where(c => !goneKeys.Contains(c.Key)).Select(c => $"Not removed: {c}"))));
        }
        catch (Exception ex) { ShowError("Couldn't finish removing", ex.Message, Onward, ex); }
        finally
        {
            removing = false;
            LeftoverList.IsHitTestVisible = true;
        }
    }

    void Backups_Click(object sender, RoutedEventArgs e)
    {
        if (running is null) ShowBackups();
    }

    void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        AutoUpdateItem.Header = $"Check a_utomatically: {(settings.CheckUpdates is true ? "on" : "off")}";
        BackupsItem.IsEnabled = Remover.Backups().Count > 0;
        MainMenu.PlacementTarget = MenuButton;
        MainMenu.IsOpen = true;
    }

    void About_Click(object sender, RoutedEventArgs e) =>
        ShowPrompt($"Buckoff {Version}", "By Henners. Free software under the GNU General Public License, version 3, with no warranty.", "Close",
            "GitHub", () => Open(Home), "Licence", () => Open(Home + "/blob/main/LICENSE"));

    const string Home = "https://github.com/realhenners/Buckoff";
    static string Version => typeof(MainWindow).Assembly.GetName().Version!.ToString(3);

    static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || !AppsView.IsVisible) return;
        FilterMenu.PlacementTarget = FilterButton;
        FilterMenu.IsOpen = true;
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "Installed apps", Filter = "Spreadsheet (*.csv)|*.csv|Text file (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        var shown = List.Items.Cast<InstalledApp>().ToList();
        try
        {
            File.WriteAllText(dialog.FileName, InstalledApps.Table(shown, csv: !dialog.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)), Encoding.UTF8);
            ShowPrompt($"Saved {shown.Count} {(shown.Count == 1 ? "app" : "apps")}", dialog.FileName, "Close", "Show file", () => ShowInExplorer(dialog.FileName));
        }
        catch (Exception ex) { ShowError("Couldn't save the list", ex.Message, "Close", ex); }
    }

    void List_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // The mouse has to be on a row; the keyboard's menu key (no position) uses the selected one.
        var onRow = e.CursorLeft < 0 || e.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(List, o) is DataGridRow;
        // Right-clicking one of several selected apps is about all of them.
        var many = List.SelectedItems.Count > 1;
        if (!onRow || List.SelectedItem is not InstalledApp app)
        {
            e.Handled = true;
            return;
        }
        UninstallItem.IsEnabled = app.CanUninstall && !Busy;
        UninstallItem.Header = many ? $"_Uninstall {List.SelectedItems.Count} apps" : app.Broken ? "_Clear entry" : "_Uninstall";
        ModifyItem.IsEnabled = !many && !Busy && app.ModifyCommand != "" && !app.Broken;
        RepairItem.IsEnabled = !many && !Busy && app.RepairCommand != "";
        ForceItem.IsEnabled = !many && !Busy && app.CanForce;
        FolderItem.IsEnabled = !many && Leftovers.HomeOf(app) is not null;
    }

    InstalledApp Chosen => (InstalledApp)List.SelectedItem;
    void UninstallItem_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItems.Count > 1) AskAll();
        else Ask(Chosen);
    }
    void ForceItem_Click(object sender, RoutedEventArgs e) => AskForce(Chosen);
    void ModifyItem_Click(object sender, RoutedEventArgs e) => Change(Chosen, Chosen.ModifyCommand);
    void RepairItem_Click(object sender, RoutedEventArgs e) => Change(Chosen, Chosen.RepairCommand);

    void Change(InstalledApp app, string command)
    {
        try { Uninstaller.Change(command); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // admin prompt declined
        catch (Exception ex) { ShowError($"Couldn't change {app.Name}", ex.Message, "Close", ex); }
    }

    void CopyItem_Click(object sender, RoutedEventArgs e) => Copy(Chosen.Name);
    void WebItem_Click(object sender, RoutedEventArgs e) => Open("https://duckduckgo.com/?q=" + Uri.EscapeDataString($"{Chosen.Name} {Chosen.Publisher}".Trim()));
    void FolderItem_Click(object sender, RoutedEventArgs e)
    {
        // Opened through Explorer by name, so a recorded path can't start a program.
        if (Leftovers.HomeOf(Chosen) is { } folder) Process.Start("explorer.exe", $"\"{folder}\"");
    }

    void ShowBackups()
    {
        leftoversOf = null;
        var backups = Remover.Backups();
        if (backups.Count == 0 && BackupList.IsVisible) // the last one was just deleted
        {
            back = null;
            Dismiss();
            return;
        }
        var old = backups.Where(b => b.When < DateTime.Now.AddDays(-30)).ToList();
        if (!BackupList.IsVisible) Motion.Enter(BackupList, from: 60);
        BackupList.ItemsSource = backups;
        Only(BackupList);
        ShowPrompt(backups.Count == 1 ? "1 backup" : $"{backups.Count} backups",
            "Open one to see what it puts back.", Onward,
            extraText: old.Count > 0 && old.Count < backups.Count ? "Delete old" : null, onExtra: () => AskDelete(old, "Everything older than 30 days goes to the Recycle Bin."));
    }

    void RowBackup_Click(object sender, RoutedEventArgs e) => OpenBackup((Backup)((FrameworkElement)sender).DataContext);

    void OpenBackup(Backup backup)
    {
        if (removing) return;
        try { BackupItems.ItemsSource = Remover.Contents(backup); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError("Couldn't open this backup", ex.Message, "Back", ex);
            return;
        }
        if (!BackupItems.IsVisible) Motion.Enter(BackupItems, from: 60);
        Only(BackupItems);
        ShowPrompt($"Restore {backup.Whose} {backup.What}?", "This is everything it puts back. Settings that changed since are overwritten. Files never are.", "Back", "Restore", () => Restore(backup),
            "Delete", () => AskDelete([backup], "It goes to the Recycle Bin. You won't be able to restore from here.", () => OpenBackup(backup)), back: ShowBackups);
    }

    void AskDelete(List<Backup> backups, string text, Action? cancel = null) =>
        ShowPrompt(backups.Count == 1 ? $"Delete the backup of {backups[0].App}?" : $"Delete {backups.Count} backups?", text, "Keep", "Delete", () =>
        {
            var window = new WindowInteropHelper(this).Handle;
            var kept = backups.Count(b => !Remover.DeleteBackup(b, window));
            Only(BackupList);
            ShowBackups();
            if (kept > 0) ShowError("Couldn't delete everything", "Some backups are in use, or deleting them was cancelled.", Onward);
        }, back: cancel ?? ShowBackups);

    async void Restore(Backup backup)
    {
        if (removing) return;
        removing = true;
        ShowPrompt($"Restoring {backup.Whose} {backup.What}", "Windows may ask for permission.", "");
        PromptDismiss.Visibility = Visibility.Collapsed;
        var window = new WindowInteropHelper(this).Handle;
        var problem = await Task.Run(() => Remover.Restore(backup, window));
        removing = false;
        if (problem is null) Motion.Rise(Mascot);
        if (problem is not null) ShowError("Couldn't restore everything", problem, "Back to apps");
        else 
        {
            _ = Reload(); // its entry in the list may be back
            ShowPrompt($"Restored {backup.Whose} {backup.What}", backup.NeedsRestart ? "Restart Windows to bring back its services and firewall rules."
                : backup.Files.Count == 0 ? "If it had files, they're in the Recycle Bin." : "Everything is back where it was.", "Back to apps");
        }
    }

    void ShowApps()
    {
        leftoversOf = null;
        if (!AppsView.IsVisible) Motion.Enter(AppsView, from: -60);
        Only(AppsView);
        LeftoverList.ItemsSource = null;
    }

    /// Shows one of the lists and hides the rest. Search and the menu belong to the apps.
    void Only(UIElement shown)
    {
        foreach (var list in new UIElement[] { AppsView, LeftoverList, BackupList, BackupItems, ToolList })
            list.Visibility = list == shown ? Visibility.Visible : Visibility.Collapsed;
        SearchTab.Visibility = MenuButton.Visibility = AppsView.Visibility;
    }

    async void OldItem_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        forced = null;
        await ShowLeftovers(OldApps);
    }

    /// Runs a setup file and records what's new afterwards. The user says when it's done, because many setups hand over to another program or open the app at the end.
    async void WatchItem_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose the setup file to watch", Filter = "Setup files (*.exe, *.msi)|*.exe;*.msi" };
        if (dialog.ShowDialog(this) != true) return;
        var name = Path.GetFileName(dialog.FileName);
        using var stop = running = new CancellationTokenSource();
        List.Tag = "busy";
        ShowPrompt($"Getting ready to watch {name}", "Noting what's on this PC now…", "Cancel");
        try
        {
            var (before, had) = await Task.Run(() => (Leftovers.Here(), InstalledApps.Read(store: false)));
            stop.Token.ThrowIfCancellationRequested();
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(dialog.FileName) })?.Dispose();
            var (title, text, button) = ($"Watching {name}", "Install it as usual and keep Buckoff open. Choose Done once it has finished.", "Done");
            while (true)
            {
                var done = new TaskCompletionSource();
                ShowPrompt(title, text, "Stop watching", button, () => done.TrySetResult());
                await done.Task.WaitAsync(stop.Token);
                ShowPrompt("Checking what's new", "This takes a few seconds.", "Stop watching");
                var (after, has) = await Task.Run(() => (Leftovers.Here(), InstalledApps.Read(store: false)));
                stop.Token.ThrowIfCancellationRequested();
                if (Leftovers.Added(had, has) is { Count: > 0 } added)
                {
                    var count = Leftovers.Remember(added, before, after);
                    ShowPrompt($"Recorded {string.Join(", ", added.Select(a => a.Name))}", count == 0 ? "It added nothing that Buckoff wouldn't find anyway."
                        : $"{Things(count)} appeared. When you uninstall it, Buckoff lists what's still there.", "Close");
                    break;
                }
                (title, text, button) = ("No new app yet", "If setup is still going, finish it first. Apps that don't go on Windows' list can't be recorded.", "Check again");
            }
        }
        catch (OperationCanceledException) { }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { ShowPrompt($"{name} didn't start", "Windows needed permission, and it was declined.", "Close"); }
        catch (Exception ex) { ShowError($"Couldn't watch {name}", ex.Message, "Close", ex); }
        finally
        {
            running = null;
            List.Tag = null;
        }
        await Reload();
    }

    /// A line in the startup or extension list.
    sealed record Tool(string Name, string About, string Where, string State, string Action, object Item)
    {
        public bool CanAct => Action != "";
        public override string ToString() => $"{Name}, {State}"; // screen readers use this as the row's name
    }

    bool extensions; // which of the two lists is showing

    void StartupItem_Click(object sender, RoutedEventArgs e) => OpenTools(false);
    void ExtensionsItem_Click(object sender, RoutedEventArgs e) => OpenTools(true);

    void OpenTools(bool which)
    {
        if (Busy) return;
        extensions = which;
        leftoversOf = null;
        ToolList.ItemsSource = null;
        foreach (var (column, header) in ToolList.Columns.Zip(which ? ["Extension", "What it says it does", "Browser", "Version"] : (string[])["Starts with Windows", "Runs", "For", "Now"])) column.Header = header;
        if (!ToolList.IsVisible) Motion.Enter(ToolList, from: 60);
        Only(ToolList);
        ShowPrompt(which ? "Browser extensions" : "Startup apps", "Looking…", "Back to apps");
        ShowTools(first: true);
    }

    async void ShowTools(bool first = false)
    {
        var which = extensions;
        List<Tool> found;
        try
        {
            found = await Task.Run(() => which
                ? Extensions.Read().Select(x => new Tool(x.Name, x.About, x.Browser, x.Version, x.Program is null ? "" : "Remove", x)).ToList()
                : Startup.Read().Select(s => new Tool(s.Name, s.Command, s.Everyone ? "Everyone" : "Just you", s.On ? "On" : "Off", s.On ? "Turn off" : "Turn on", s)).ToList());
        }
        catch (Exception ex)
        {
            if (first && ToolList.IsVisible) ShowError(which ? "Couldn't read browser extensions" : "Couldn't read startup apps", ex.Message, "Back to apps", ex);
            return;
        }
        if (!ToolList.IsVisible || which != extensions) return;
        var before = (ToolList.ItemsSource as List<Tool>)?.ToList();
        if (before is not null && before.Select(t => (t.Name, t.About, t.Where, t.State)).SequenceEqual(found.Select(t => (t.Name, t.About, t.Where, t.State)))) return;
        var selected = ToolList.SelectedIndex;
        ToolList.ItemsSource = found;
        ToolList.SelectedIndex = Math.Min(selected, found.Count - 1);
        if (which)
        {
            var gone = before?.Where(b => !found.Any(f => (f.Name, f.Where) == (b.Name, b.Where))).ToList() ?? [];
            ShowPrompt(gone.Count == 1 ? $"{gone[0].Name} is removed" : found.Count == 0 ? "No browser extensions" : found.Count == 1 ? "1 browser extension" : $"{found.Count} browser extensions",
                found.Count == 0 ? "Buckoff looks in Chrome, Edge, Brave, Vivaldi, Opera and Firefox." : "Buckoff opens the browser's own page, and you remove it there.", "Back to apps");
        }
        else ShowPrompt(found.Count == 0 ? "No startup apps" : $"{found.Count(t => t.State == "On")} of {found.Count} startup {(found.Count == 1 ? "app is" : "apps are")} on",
            "Turning one off only stops it starting by itself. You can still open it.", "Back to apps");
    }

    void Tool_Click(object sender, RoutedEventArgs e) => Act((Tool)((FrameworkElement)sender).DataContext);

    void ToolList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space) || ToolList.SelectedItem is not Tool { CanAct: true } tool) return;
        Act(tool);
        e.Handled = true;
    }

    async void Act(Tool tool)
    {
        if (removing) return;
        try
        {
            if (tool.Item is Extension extension)
            {
                if (extension.MustPaste)
                    ShowPrompt($"Remove {tool.Name}", $"{tool.Where} won't let other apps open this page. Buckoff copies its address: paste it into the address bar, then choose Remove.", "Back to apps",
                        "Copy and open", () =>
                        {
                            if (!Copy(extension.Page)) ShowError("Couldn't copy the address", "Another program is using the clipboard. Try again.", "Back to apps");
                            else TryOpen(extension);
                        });
                else ShowPrompt($"Remove {tool.Name}", $"This opens {tool.Where}'s add-ons page. Choose the three dots by it, then Remove.", "Back to apps", "Open", () => TryOpen(extension));
                return;
            }
            var item = (StartupItem)tool.Item;
            removing = true;
            if (item.Everyone) ShowPrompt($"Turning {tool.Name} {(item.On ? "off" : "on")}", "It starts for everyone on this PC, so Windows asks for permission.", "Back to apps");
            await Task.Run(() => Startup.Set(item, !item.On));
            removing = false;
            ShowTools();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { ShowPrompt($"{tool.Name} wasn't changed", "Windows needed permission, and it was declined.", "Back to apps"); }
        catch (Exception ex) { ShowError($"Couldn't change {tool.Name}", ex.Message, "Back to apps", ex); }
        finally { removing = false; }

        void TryOpen(Extension extension)
        {
            try { Extensions.Open(extension); }
            catch (Exception ex) { ShowError($"Couldn't open {tool.Where}", ex.Message, "Back to apps", ex); }
        }
    }

    bool aiming;
    InstalledApp? target;
    string? aimedAt;

    void Aim_Click(object sender, RoutedEventArgs e)
    {
        if (!Busy) ShowPrompt("Find an app by its window", "Hold the mouse on the crosshair, drag it onto the app's window, and let go.", "Close");
    }

    void Aim_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Busy) return;
        aiming = AimButton.CaptureMouse();
        target = null;
        aimedAt = null;
    }

    void Aim_MouseMove(object sender, MouseEventArgs e)
    {
        if (!aiming) return;
        Mouse.OverrideCursor = Cursors.Cross;
        var program = Pointer.Program();
        if (program == aimedAt) return;
        aimedAt = program;
        if (program is null || program.Equals(Path.GetFullPath(Environment.ProcessPath!), StringComparison.OrdinalIgnoreCase))
        {
            target = null;
            ShowPrompt("Drag onto the app's window", "If Buckoff is in the way, move or shrink it first.", "Cancel");
            return;
        }
        target = Leftovers.AppOf(program, apps);
        var windows = Leftovers.IsInside(program, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        ShowPrompt(target?.Name ?? (windows ? "That's part of Windows" : $"{Path.GetFileName(program)} isn't on the list"),
            target is not null ? "Let go to choose it. Buckoff asks before it uninstalls anything." : windows ? "Try another window." : "It may not need installing, or it hides from Windows' list.", "Cancel");
    }

    void Aim_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!aiming) return;
        var (found, moved) = (target, aimedAt);
        AimButton.ReleaseMouseCapture();
        if (moved is not null) e.Handled = true; // a drag, not a click
        if (found is null || !apps.Contains(found)) return;
        if (!List.Items.Contains(found)) // hidden by the search or the filter
        {
            Search.Clear();
            filter = Filters[0];
            view!.Refresh();
            ShowCount();
        }
        List.ScrollIntoView(found);
        Activate();
        if (found.CanUninstall) Ask(found);
        else ShowPrompt($"{found.Name} can't be uninstalled", "Its maker switched that off.", "Close");
    }

    void Aim_LostCapture(object sender, MouseEventArgs e)
    {
        aiming = false;
        Mouse.OverrideCursor = null;
    }

    void ShowFile_Click(object sender, RoutedEventArgs e) => ShowInExplorer(((Leftover)((FrameworkElement)sender).DataContext).Path);

    static void ShowInExplorer(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"");

    void ShowPrompt(string title, string text, string dismiss, string? goText = null, Action? onGo = null,
        string? extraText = null, Action? onExtra = null, Action? back = null)
    {
        PromptTitle.Text = title;
        PromptText.Text = text;
        PromptDismiss.Content = dismiss;
        PromptDismiss.Visibility = Visibility.Visible;
        PromptGo.Content = goText;
        PromptGo.Visibility = goText is null ? Visibility.Collapsed : Visibility.Visible;
        PromptGo.IsEnabled = onGo is not null;
        PromptExtra.Content = extraText;
        PromptExtra.Visibility = extraText is null ? Visibility.Collapsed : Visibility.Visible;
        (go, extra, this.back) = (onGo, onExtra, back);
        choosing = false;
        Motion.Slide(Prompt, 84, open: true);
    }

    void Extra_Click(object sender, RoutedEventArgs e) => extra?.Invoke();

    void ShowError(string title, string text, string dismiss, Exception? error = null) =>
        ShowPrompt(title, text, dismiss, extraText: "Copy details", onExtra: () => CopyDetails(error?.ToString()));

    void CopyDetails(string? more) => PromptExtra.Content = Copy(Details($"{PromptTitle.Text}\r\n{PromptText.Text}\r\n{more}")) ? "Copied" : "Couldn't copy";

    /// What to put in a bug report, without the user's name from their folder paths.
    public static string Details(string text) =>
        $"Buckoff {Version}, Windows {Environment.OSVersion.Version}\r\n{text}"
            .Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

    static bool Copy(string text)
    {
        try { Clipboard.SetText(text); return true; }
        catch (COMException) { return false; } // another program has the clipboard open
    }

    void Dismiss_Click(object sender, RoutedEventArgs e) => Dismiss();

    void Dismiss()
    {
        if (removing) return;
        if (back is { } where)
        {
            where();
            return;
        }
        if (batch is not null && running is null)
        {
            NextInBatch();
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
        else if (e.Key == Key.Delete && !Search.IsKeyboardFocused && List.IsVisible && List.SelectedItem is InstalledApp app)
        {
            if (List.SelectedItems.Count > 1) AskAll();
            else Ask(app);
        }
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
        return filter.Shows(app) && (app.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || app.Publisher.Contains(text, StringComparison.CurrentCultureIgnoreCase));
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
        FilterButton.IsEnabled = apps.Count > 0;
        Summary.Text = filter != Filters[0] ? $"{shown} of {apps.Count}: {filter.Name.ToLower()}" : shown == apps.Count ? $"{shown} {(shown == 1 ? "app" : "apps")} installed" : $"{shown} of {apps.Count} apps";
        Message.Text = shown > 0 ? "" : apps.Count == 0 ? "No installed apps found." : Search.Text.Trim() == "" ? "Nothing to show here." : $"No app or publisher matches “{Search.Text.Trim()}”.";
    }

    // Biggest and newest first is what people want on the first click.
    void List_Sorting(object sender, DataGridSortingEventArgs e)
    {
        if (e.Column.SortDirection is null && e.Column.SortMemberPath is nameof(InstalledApp.Kb) or nameof(InstalledApp.Installed))
            e.Column.SortDirection = ListSortDirection.Ascending; // the grid flips this to descending
    }
}
