#if DEBUG
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace Buckoff;

/// Run with: dotnet run -- --check
static class SelfCheck
{
    public static void Run()
    {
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

        Task.Run(UpdatesAreSafe).GetAwaiter().GetResult();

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

    sealed class FakeWeb(Func<string, byte[]?> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(answer(request.RequestUri!.AbsoluteUri) is { } body ? new HttpResponseMessage { Content = new ByteArrayContent(body) } : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    static async Task UpdatesAreSafe()
    {
        using var maker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = Convert.ToBase64String(maker.ExportSubjectPublicKeyInfo());
        var setup = new byte[300_000];
        Updates.Update Make(string version, ECDsa signer)
        {
            var unsigned = new Updates.Update(version, Convert.ToHexString(SHA256.HashData(setup)).ToLowerInvariant(), "");
            return unsigned with { Signature = Convert.ToBase64String(signer.SignData(unsigned.Signed, HashAlgorithmName.SHA256)) };
        }
        string Try(Updates.Update update, string with)
        {
            try { return Updates.Read(System.Text.Json.JsonSerializer.Serialize(update), new(1, 3, 0, 0), with)?.Version ?? "none"; }
            catch (CryptographicException) { return "refused"; }
        }
        var good = Make("1.4.0", maker);
        Equal("1.4.0", Try(good, key));
        Equal("none", Try(Make("1.3.0", maker), key));
        Equal("none", Try(Make("1.2.9", maker), key));
        Equal("refused", Try(good with { Version = "1.5.0" }, key));
        Equal("refused", Try(good with { Sha256 = new string('0', 64) }, key));
        Equal("refused", Try(good with { Signature = "x" }, key));
        Equal("refused", Try(Make("1.4.0/../../x", maker), key));
        using (var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256)) Equal("refused", Try(Make("1.4.0", stranger), key));
        Equal("refused", Try(good, ""));

        const string releases = "https://github.com/realhenners/Buckoff/releases/";
        async Task<string> Fetch(byte[] served)
        {
            using var web = new HttpClient(new FakeWeb(url => url == releases + "download/v1.4.0/Buckoff-Setup-1.4.0.exe" ? served
                : url == releases + "latest/download/update.json" ? System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(good) : null));
            var update = (await Updates.Check(new(1, 3, 0, 0), web, key))!;
            var used = "";
            try { await Updates.Download(update, _ => { }, file => used = Path.GetFileName(file) + new FileInfo(file).Length, default, web); }
            catch (CryptographicException) { used += "refused"; }
            return used;
        }
        Equal("Buckoff-Setup-1.4.0.exe300000", await Fetch(setup));
        Equal("refused", await Fetch([.. setup, 1]));
        using var empty = new HttpClient(new FakeWeb(_ => null));
        Equal(null, await Updates.Check(new(1, 3, 0, 0), empty, key));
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
