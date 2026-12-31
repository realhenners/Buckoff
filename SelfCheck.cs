#if DEBUG
using System.IO;
using System.Net.Http;

namespace Buckoff;

/// Run with: dotnet run -- --check
static class SelfCheck
{
    static void NewLists()
    {
        Equal(new PathParts(@"HKLM\A\Run", @"\my app"), PathParts.Of(@"HKLM\A\Run\my app"));
        Equal(new PathParts("", "A rule (TCP in)"), PathParts.Of("A rule (TCP in)"));

        // Startup: the same marks Task Manager writes.
        Equal(true, Startup.IsOn(null));
        Equal(true, Startup.IsOn([2, 0, 0]));
        Equal(true, Startup.IsOn([6]));
        Equal(false, Startup.IsOn([3, 0, 0]));
        Equal(false, Startup.IsOn([7]));
        Equal(12, Startup.StateOf(true, DateTime.Now).Length);
        Equal(12, Startup.StateOf(false, DateTime.Now).Length);
        Equal(false, Startup.IsOn(Startup.StateOf(false, DateTime.Now)));

        Equal(@"C:\a b\x.exe", Leftovers.ProgramIn(@"""C:\a b\x.exe"" -tray"));
        Equal(@"C:\a b\x.exe", Leftovers.ProgramIn(@"C:\a b\x.exe /s C:\y.exe"));
        Equal(@"C:\a\x.sys", Leftovers.ProgramIn(@"\??\C:\a\x.sys"));
        Equal(null, Leftovers.ProgramIn("x.exe /s"));
        Equal(null, Leftovers.ProgramIn(@"C:\a\..\b\x.exe"));

        // An app is only gone when its whole folder is.
        const string pf = @"C:\Program Files", x86 = @"C:\Program Files (x86)";
        string? Gone(string program, params string[] there) => Leftovers.GoneApp(program, [pf, x86], there.Contains, f => f is pf or x86 || there.Contains(f)) is { } a ? $"{a.Name}|{a.Publisher}|{a.InstallLocation}" : null;
        Equal(@"Foo||C:\Program Files\Foo", Gone(pf + @"\Foo\bin\foo.exe"));
        Equal(@"Foo Bar|Foo|C:\Program Files\Foo\Bar", Gone(pf + @"\Foo\Bar\bar.exe", pf + @"\Foo"));
        Equal(null, Gone(pf + @"\Foo\foo.exe", pf + @"\Foo"));
        Equal(null, Gone(pf + @"\Foo\foo.exe", x86 + @"\Foo\foo.exe"));
        Equal(null, Gone(pf + @"\Common Files\Foo\foo.exe"));
        Equal(null, Gone(pf + @"\WindowsApps\Foo\foo.exe"));
        Equal(null, Gone(pf + @"\foo.exe"));
        Equal(null, Gone(@"D:\Foo\foo.exe"));

        InstalledApp In(string name, string folder) => new() { Name = name, InstallLocation = folder, Hive = default, View = default, Id = name };
        var installed = new[] { In("Steam", @"D:\Steam"), In("Game", @"D:\Steam\steamapps\common\Game"), In("Bad", @"C:\Windows") };
        Equal("Game", Leftovers.AppOf(@"D:\Steam\steamapps\common\Game\g.exe", installed)?.Name);
        Equal("Steam", Leftovers.AppOf(@"D:\Steam\steam.exe", installed)?.Name);
        Equal(null, Leftovers.AppOf(@"C:\Windows\explorer.exe", installed)?.Name);
        Equal(null, Leftovers.AppOf(@"D:\Steamy\x.exe", installed)?.Name);

        // Watching an install: shared names are never recorded, and another app's things are never offered.
        Equal(@"Foo|Foo\Bar|Pub", string.Join('|', Leftovers.TwoDeep(["Foo", "Microsoft", "Windows Kits", "Temp", "Buckoff", "Pub"], t => t == "Foo" ? ["Bar", "Cache"] : t == "Microsoft" ? ["New"] : [])));
        var rest = new List<InstalledApp> { new() { Name = "Other 2.0", Publisher = "Pub Inc.", InstallLocation = @"C:\Program Files\Elsewhere", Hive = default, View = default, Id = "o" } };
        var claimed = Leftovers.Claimed(rest);
        Equal(true, claimed(@"HKCU\Software\Pub"));
        Equal(false, claimed(@"HKCU\Software\Pub\Foo"));
        Equal(true, claimed(@"HKCU\Software\Pub\Other"));
        Equal(true, claimed(@"C:\ProgramData\Other\logs"));
        Equal(true, claimed(@"C:\Program Files\Elsewhere\bin"));
        Equal(true, claimed(@"C:\Start\Other.lnk"));
        Equal(false, claimed(@"C:\Start\Foo.lnk"));
        InstalledApp Ver(string id, string version) => new() { Name = id, Version = version, Hive = default, View = default, Id = id };
        Equal("b", string.Join('|', Leftovers.Added([Ver("a", "1")], [Ver("a", "2"), Ver("b", "1")])));
        Equal("a", string.Join('|', Leftovers.Added([Ver("a", "1"), Ver("b", "1")], [Ver("a", "2"), Ver("b", "1")])));
        Equal("", string.Join('|', Leftovers.Added([Ver("a", "1")], [Ver("a", "1")])));

        // Only looks. Several real rules at once, and one that doesn't exist.
        using (var rules = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Leftovers.FirewallKey))
        {
            var known = rules?.GetValueNames().Where(n => rules.GetValue(n) is string r && r.Contains("|App=")).OrderByDescending(n => n.Contains('\\')).Take(4).Order().ToList() ?? [];
            Equal(string.Join('\n', known), string.Join('\n', Remover.FirewallRules([.. known, "no such rule"]).Select(r => (string)r.Properties_.Item("InstanceID").Value).Order()));
        }

        var id = new string('a', 32);
        var profile = Directory.CreateTempSubdirectory("buckoff-check-").FullName;
        try
        {
            var version = Path.Combine(profile, "Extensions", id, "1.2_0");
            Directory.CreateDirectory(Path.Combine(version, "_locales", "en"));
            Directory.CreateDirectory(Path.Combine(profile, "Extensions", "Temp"));
            File.WriteAllText(Path.Combine(version, "manifest.json"), """{"name":"__MSG_AppName__","description":"Plain","version":"1.2","default_locale":"en"}""");
            File.WriteAllText(Path.Combine(version, "_locales", "en", "messages.json"), """{"appname":{"message":"Real name"}}""");
            var one = Extensions.InChromium(profile, "Chrome", "x", "chrome", []).Single();
            Equal(("Real name", "Plain", "1.2", $"chrome://extensions/?id={id}", true), (one.Name, one.About, one.Version, one.Page, one.MustPaste));
        }
        finally { Directory.Delete(profile, true); }
        var fox = Extensions.InFirefox("""{"addons":[{"id":"a","location":"app-profile","version":"1","defaultLocale":{"name":"Mine"}},{"id":"b","location":"app-builtin"},{"id":"c","location":"app-profile","hidden":true}]}""", "Firefox", "x", "p").Single();
        Equal(("Mine", false), (fox.Name, fox.MustPaste));
        Equal(0, Extensions.InFirefox("not json", "Firefox", "x", "p").Count());
    }

    public static void Run()
    {
        NewLists();
        Listed(true, ("DisplayName", "A"), ("UninstallString", "x"));
        Listed(true, ("DisplayName", "A"), ("WindowsInstaller", 1));
        Listed(false, ("UninstallString", "x"));
        Listed(false, ("DisplayName", " "), ("UninstallString", "x"));
        Listed(false, ("DisplayName", "A"));
        Listed(false, ("DisplayName", "A"), ("UninstallString", "x"), ("SystemComponent", 1));
        Listed(false, ("DisplayName", "A"), ("UninstallString", "x"), ("ParentKeyName", "Office"));
        Listed(false, ("DisplayName", "A"), ("UninstallString", "x"), ("ReleaseType", "Security Update"));

        Equal(new DateTime(2026, 12, 24), InstalledApps.ParseDate("20261224"));
        Equal(null, InstalledApps.ParseDate("20261399"));
        Equal(null, InstalledApps.ParseDate(null));

        Equal((@"C:\a, b\x.exe", 0), InstalledApps.ParseIcon(@"""C:\a, b\x.exe"""));
        Equal((@"C:\x.exe", -101), InstalledApps.ParseIcon(@"C:\x.exe,-101"));
        Equal((@"C:\x.exe", 2), InstalledApps.ParseIcon(@"""C:\x.exe"",2"));

        var msi = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        Command((msi, "/X{A}"), "MsiExec.exe /I{A}");
        Command((msi, "/X{A} /qb"), @"""C:\Windows\System32\msiexec.exe"" /i {A} /qb");
        Command((msi, "/X{ID}"), "");
        Command((@"C:\a b\un.exe", "/x \"q\""), @"""C:\a b\un.exe"" /x ""q""");
        Command((@"C:\Program Files\A\un.exe", "/S"), @"C:\Program Files\A\un.exe /S", @"C:\Program Files\A\un.exe", @"C:\Program");
        Command((@"C:\a b\un.exe", ""), @"C:\a b\un.exe", @"C:\a b\un.exe");
        var rundll = Path.Combine(Environment.SystemDirectory, "rundll32.exe");
        Command((rundll, "x.dll,Un"), "RunDll32 x.dll,Un", rundll);

        Task.Run(DownloadsUpdate).GetAwaiter().GetResult();
        const string tag = "https://github.com/realhenners/Buckoff/releases/tag/v";
        Equal(new Version(1, 10, 0), Updates.Newer(tag + "1.10.0", new(1, 3, 0, 0)));
        Equal(null, Updates.Newer(tag + "1.3.0", new(1, 3, 0, 0)));
        Equal(null, Updates.Newer(tag + "1.2.1", new(1, 3, 0, 0)));
        foreach (var bad in new[] { null, "https://example.com/v9.9.9", tag + "9/../x" })
        {
            var refused = false;
            try { Updates.Newer(bad, new(1, 3, 0, 0)); } catch (HttpRequestException) { refused = true; }
            Equal(true, refused);
        }

        // "Modify" must never uninstall.
        Equal(("", ""), InstalledApps.ChangeCommands("{A}", false, "MsiExec.exe /X{A}", false, false));
        Equal(("msiexec.exe /I{A}", "msiexec.exe /f{A}"), InstalledApps.ChangeCommands("{A}", true, "MsiExec.exe /X{A}", false, false));
        Equal(("", ""), InstalledApps.ChangeCommands("{A}", true, "MsiExec.exe /X{A}", true, true));
        Equal((@"C:\a\setup.exe /m", ""), InstalledApps.ChangeCommands("X", false, @"C:\a\setup.exe /m", false, false));
        Equal("/I{A}", Uninstaller.Command("msiexec.exe /I{A}", "", _ => false, change: true).Args);

        bool Broken(string uninstall, string location, string icon, params string[] folders) => Uninstaller.IsBroken(uninstall, location, icon, folders.Contains);
        Equal(true, Broken(@"C:\Program Files\A\un.exe /S", "", "", @"C:\"));
        Equal(true, Broken(@"""C:\A\un.exe"" /S", @"C:\A", @"C:\A\a.exe,0", @"C:\"));
        Equal(false, Broken(@"""C:\A\un.exe""", @"C:\B", "", @"C:\", @"C:\B"));
        Equal(false, Broken(@"""C:\A\un.exe""", "", "", @"C:\", @"C:\A"));
        Equal(false, Broken(@"""E:\A\un.exe""", "", "", @"C:\")); // unplugged drive
        Equal(false, Broken("un.exe", "", "", @"C:\"));
        Equal(false, Broken("", "", "", @"C:\"));

        Equal(@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\X", InstalledApps.EntryOf(new() { Name = "", Id = "X", Hive = Microsoft.Win32.RegistryHive.LocalMachine, View = Microsoft.Win32.RegistryView.Registry32 }));
        Equal(@"HKCU\A:(Default),x\""y|HKLM\B:", string.Join("|", Remover.ReadKeys("Windows Registry Editor\r\n\r\n[HKEY_CURRENT_USER\\A]\r\n@=\"d\"\r\n\"x\\\\\\\"y\"=hex(2):00,\\\r\n  00\r\n\r\n[HKEY_LOCAL_MACHINE\\B]\r\n").Select(k => $"{k.Key}:{string.Join(",", k.Values)}")));

        InstalledApp App(string name, string publisher) => new() { Name = name, Publisher = publisher, Id = name, Hive = 0, View = 0 };
        string Match(InstalledApp app, string[] top, params InstalledApp[] others) =>
            string.Join("|", new Leftovers.NameMatch(app, [.. others]).In(top, _ => ["Firefox", "Thunderbird", "Updates"]).Select(m => m.Path));
        Equal("7-Zip", Match(App("7-Zip 26.06 (x64)", "Igor Pavlov"), ["7-Zip", "7-Zip Tools", "Zip", "Microsoft"]));
        Equal(@"Mozilla\Firefox", Match(App("Mozilla Firefox (x64 en-GB)", "Mozilla"), ["Mozilla", "Mozilla Maintenance"]));
        Equal("Python", Match(App("Python 3.13.1", "PSF"), ["Python", "Python 3.12", "Python312"]));
        Equal("", Match(App("Python 3.13.1", "PSF"), ["Python"], App("Python 3.12.2", "PSF")));
        Equal("", Match(App("Valve", "Valve"), ["Valve"], App("Half-Life", "Valve Corporation")));
        Equal("PuTTY", Match(App("PuTTY release 0.85 (64-bit)", "Simon Tatham"), ["PuTTY"]));
        Equal("", Match(App("Update", "X"), ["Update"]));

        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var folder in new[] { @"C:\", @"C:\Users", programs, Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
            Equal(true, Leftovers.IsProtected(folder));
        Equal(false, Leftovers.IsProtected(programs + @"\Some App"));
        Equal(false, Leftovers.IsInside(@"C:\Apps2\x", @"C:\Apps"));

        const string run = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
        Equal((run, @"a\b"), Remover.SplitValue(run + @"\a\b"));
        Equal(@"""a\\\""b""=hex(2):25,00,00,00", Remover.ValueLine(@"a\""b", "%", Microsoft.Win32.RegistryValueKind.ExpandString));
        var file = Remover.DeletionFile([new("Registry key", @"HKLM\SOFTWARE\X", ""), new("Startup entry", run + @"\X", ""), new("Registry key", "HKCU\\Software\\A\r\n[-B", "")]);
        Equal(true, file.Contains(@"[-HKEY_LOCAL_MACHINE\SOFTWARE\X]") && file.Contains("\"X\"=-") && !file.Contains("[-B"));
        Equal(false, file.Contains(@"[-HKEY_CURRENT_USER\Software\Microsoft"));

        List<string> owned = [@"C:\Apps\Foo"];
        Equal(true, Leftovers.RunsFrom(@"""c:\apps\foo\x.exe"" -run", owned));
        Equal(true, Leftovers.RunsFrom(@"\??\C:\Apps\Foo\x.exe", owned));
        Equal(false, Leftovers.RunsFrom(@"C:\Apps\Foobar\x.exe", owned));
        Equal(false, Leftovers.RunsFrom(@"C:\Windows\cmd.exe /c C:\Apps\Foo\x.exe", owned));
        Equal(false, Leftovers.RunsFrom(@"C:\Apps\Foo\..\Bar\x.exe", owned));
        // A type that belongs to Windows must stay, even when the app took it over.
        const string opens = @"""C:\Apps\Foo\x.exe"" ""%1""", edits = @"C:\Windows\notepad.exe %1";
        Equal(true, Leftovers.IsOwnFileType([opens], @"C:\Apps\Foo\x.exe,1", owned));
        Equal(true, Leftovers.IsOwnFileType([opens, opens], null, owned));
        Equal(false, Leftovers.IsOwnFileType([opens], @"%SystemRoot%\system32\imageres.dll,-102", owned));
        Equal(false, Leftovers.IsOwnFileType([opens, edits], null, owned));
        Equal(false, Leftovers.IsOwnFileType([opens, null], null, owned));
        Equal(false, Leftovers.IsOwnFileType([], null, owned));
        Equal("Directory,HTTPS,.txt,*", string.Join(",", new[] { "Directory", "HTTPS", ".txt", "*", "Foo.Document" }.Where(Leftovers.IsSharedType)));

        InstalledApp Game(string id, string uninstall, string location) => new() { Name = "G", Id = id, UninstallString = uninstall, InstallLocation = location, IconSource = @"C:\Steam\steam\games\a.ico", CanUninstall = true, Hive = 0, View = 0 };
        var steam = Game("Steam App 10", @"""C:\Steam\steam.exe"" steam://uninstall/10", @"E:\Lib\steamapps\common\G");
        Equal("Steam|steam://rungameid/10|True", $"{steam.Launcher}|{steam.GameLink}|{steam.IsGame}");
        Equal(@"E:\Lib\steamapps\workshop\content\10|E:\Lib\steamapps\shadercache\10", string.Join("|", Leftovers.SteamFolders(steam)));
        Equal(0, Leftovers.SteamFolders(Game("Steam App 10", "", @"E:\Games\G")).Count());
        Equal(0, Leftovers.SteamFolders(Game("Steam App 1\\..", "", @"E:\Lib\steamapps\common\G")).Count());

        const string item = """{"DisplayName":"Some Game","AppName":"Abc","MainGameAppName":"Abc","InstallLocation":"E:/Epic/SomeGame","LaunchExecutable":"Bin/G.exe","InstallSize":2097152,"AppVersionString":"1.2"}""";
        var epic = InstalledApps.EpicGame(item, @"C:\x.item")!;
        Equal(@"Some Game|Epic Abc|1.2|2048|E:\Epic\SomeGame|E:\Epic\SomeGame\Bin/G.exe|Epic Games|False".Replace("Bin/", @"Bin\"), $"{epic.Name}|{epic.Id}|{epic.Version}|{epic.SizeKb}|{epic.InstallLocation}|{epic.IconSource}|{epic.Launcher}|{epic.CanForce}");
        Equal(null, InstalledApps.EpicGame(item.Replace("\"MainGameAppName\":\"Abc\"", "\"MainGameAppName\":\"Other\""), ""));
        Equal(null, InstalledApps.EpicGame("[]", ""));
        Equal(null, InstalledApps.EpicGame("{ broken", ""));
        Equal(false, new InstalledApp { Name = "", Id = "{A}", IsMsi = true, CanUninstall = true, Hive = 0, View = 0 }.CanForce);

        var deleted = new DateTime(2026, 12, 31, 1, 2, 3, DateTimeKind.Utc);
        byte[] Record(long version, byte[] rest) => [.. BitConverter.GetBytes(version), .. BitConverter.GetBytes(5L), .. BitConverter.GetBytes(deleted.ToFileTimeUtc()), .. rest];
        Equal((@"C:\é\x", deleted), Remover.ReadBinRecord(Record(2, [.. BitConverter.GetBytes(7), .. System.Text.Encoding.Unicode.GetBytes("C:\\é\\x\0")])));
        Equal((@"C:\a", deleted), Remover.ReadBinRecord(Record(1, [.. System.Text.Encoding.Unicode.GetBytes("C:\\a\0\0\0")])));
        Equal(null, Remover.ReadBinRecord(Record(9, new byte[30])));
        Equal(null, Remover.ReadBinRecord([1, 2]));
        Equal("1 folder, 2 COM entries|files and settings", new Backup("", default, [["Folder", @"C:\a"], ["COM entry", "a"], ["COM entry", "b"]], []) is var mixed ? $"{mixed.Contents}|{mixed.What}" : "");

        Equal((@"C:\a=b\x.exe", "X (UDP in)"), Leftovers.FirewallRule(@"v2.33|Action=Allow|Dir=In|Protocol=17|Profile=Public|App=C:\a=b\x.exe|Name=X|"));
        Equal(null, Leftovers.FirewallRule("v2.33|Action=Allow|Dir=Out|Name=Y|"));
        Equal("a.exe|b.exe", string.Join("|", Leftovers.TaskPrograms("<Task xmlns='http://x'><Actions><Exec><Command>a.exe</Command></Exec><Exec><Command>b.exe</Command></Exec></Actions></Task>")));

        var odd = new InstalledApp { Name = "=a\"b", Publisher = "P,Q", Installed = new(2026, 12, 31), Id = "", Hive = 0, View = 0 };
        Equal("\"'=a\"\"b\",\"P,Q\",\"\",\"\",\"2026-12-31\"", InstalledApps.Table([odd], csv: true).Split("\r\n")[1]);
        Equal("=a\"b\tP,Q\t\t\t2026-12-31", InstalledApps.Table([odd], csv: false).Split("\r\n")[1]);
        Equal(true, new InstalledApp { Name = "", IconSource = @"C:\x\buckoff.exe,0", Id = "", Hive = 0, View = 0 }.IsBuckoff);

        var temp = Directory.CreateTempSubdirectory("buckoff-check");
        try
        {
            var saved = Path.Combine(temp.FullName, "Settings.json");
            Equal(new Settings(), Settings.Load(saved));
            new Settings(1000, 700, true, "SizeKb", true).Save(saved);
            Equal(new Settings(1000, 700, true, "SizeKb", true), Settings.Load(saved));
            File.WriteAllText(saved, "{ broken");
            Equal(new Settings(), Settings.Load(saved));
            Equal(0, InUse.By([temp.FullName]).Count);
            using (File.Open(saved, FileMode.Open, FileAccess.Read, FileShare.None)) Equal(1, InUse.By([temp.FullName]).Count);
        }
        finally { temp.Delete(true); }

        Equal("", InstalledApp.FormatSize(null));
        Equal("1 MB", InstalledApp.FormatSize(12));
        Equal("500 MB", InstalledApp.FormatSize(500 * 1024));
        Equal((1.5).ToString("0.0") + " GB", InstalledApp.FormatSize(1536 * 1024));

        Equal("0202CE12AEA396012ADD8000B20303D9", InstalledApps.PackProductCode("{21EC2020-3AEA-1069-A2DD-08002B30309D}"));
        Equal(null, InstalledApps.PackProductCode("Steam App 10"));

        Equal("A.B_8wekyb", StoreApps.FamilyOf("A.B_1.2.0.0_x64__8wekyb"));
        Equal("A.B_8wekyb", StoreApps.FamilyOf("A.B_1.3.0.0_neutral_split.scale-100_8wekyb"));
        Equal("Café|A.B_8wekyb|2", string.Join("|", StoreApps.Parse(@"[[""A.B_2_x64__8wekyb"",""Caf\u00e9"",""P"",""20261224"",""""],[""X"","" "","""","""",""""]]").Select(a => $"{a.Name}|{a.Id}|{a.Version}")));
        Equal("2 registry keys, 1 startup entry, 2 startup entries", new Backup("", default, [["Registry key", "a"], ["Registry key", "b"], ["Startup entry", "c"]], []).Contents + ", " + new Backup("", default, [["Startup entry", "a"], ["Startup entry", "b"]], []).Contents);
        Equal(0, Leftovers.Find(StoreApps.Parse(@"[[""M_1_x64__8"",""Windows Media Player"",""Microsoft Corporation"","""",""""]]")[0], []).Count);
        Equal(true, new Backup("", default, [["Registry key", "a"], ["Service", "b"]], []).NeedsRestart);
    }

    sealed class FakeWeb(string address, byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(request.RequestUri!.AbsoluteUri == address ? new HttpResponseMessage { Content = new ByteArrayContent(body) } : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    static async Task DownloadsUpdate()
    {
        using var web = new HttpClient(new FakeWeb("https://github.com/realhenners/Buckoff/releases/download/v1.4.0/Buckoff-Setup-1.4.0.exe", new byte[300_000]));
        var progress = 0.0;
        var setup = await Updates.Download(new(1, 4, 0), part => progress = part, default, web);
        Equal("Buckoff-Setup-1.4.0.exe", Path.GetFileName(setup));
        Equal(300_000L, new FileInfo(setup).Length);
        Equal(1.0, progress);
        Directory.Delete(Path.GetDirectoryName(setup)!, true);
        var failed = false;
        try { await Updates.Download(new(1, 5, 0), _ => { }, default, web); } catch (HttpRequestException) { failed = true; }
        Equal(true, failed);
    }

    static void Listed(bool expected, params (string Key, object Value)[] values) =>
        Equal(expected, InstalledApps.IsListed(n => values.FirstOrDefault(v => v.Key == n).Value));

    static void Command((string, string) expected, string raw, params string[] files)
    {
        var (file, args) = Uninstaller.Command(raw, "{ID}", f => files.Contains(f, StringComparer.OrdinalIgnoreCase));
        Equal((expected.Item1.ToLowerInvariant(), expected.Item2), (file.ToLowerInvariant(), args));
    }

    static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected '{expected}', got '{actual}'");
    }
}
#endif
