// Installing, updating, repairing and uninstalling the GitHub version. The Microsoft Store does this for its own version.
// The app is its own installer: a copy whose file name contains "Setup" opens the setup window (Wizard.cs) instead of running.
// Not an .msi: when a silent update of one fails, Windows can't undo its own bookkeeping without administrator rights,
// and from then on that app can be neither updated nor uninstalled.
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

static partial class App
{
    const string Releases = "https://github.com/YiXuanSee/WirelessBattery/releases/";
    const string SettingsKey = @"Software\BtBattery", UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BtBattery";
    const int UpdateMs = 600000;

    static readonly string Here = Assembly.GetExecutingAssembly().Location;
    static string InstallDir = Registry.GetValue(@"HKEY_CURRENT_USER\" + UninstallKey, "InstallLocation", null) as string
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    static string InstalledExe { get { return Path.Combine(InstallDir, "BtBattery.exe"); } }
    static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); } }
    static string DesktopShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); } }
    static string MyVersion { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

    // Only the installed copy updates itself, not one that was built or downloaded.
    static bool Installed() { return !packaged && string.Equals(Here, InstalledExe, StringComparison.OrdinalIgnoreCase); }

    // Returns false when the app should just run.
    static bool SetupCommand(string[] args)
    {
        var command = args.Length == 1 ? args[0] : "";
        if (command == "--update") Update();
        else if (command == "--modify" || command == "--uninstall" || !packaged && Path.GetFileName(Here).IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0) Setup(command == "--uninstall");
        else return false;
        return true;
    }

    static void Setup(bool removing)
    {
        using (var w = new Wizard(removing))
        {
            System.Windows.Forms.Application.Run(w);
            if (w.Removed) DeleteFiles();
        }
    }

    // This version compared with the installed one: 1 if newer, 0 if the same or nothing is installed, -1 if older.
    static int Compare()
    {
        Version old;
        return File.Exists(InstalledExe) && Version.TryParse(FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion, out old)
            ? Assembly.GetExecutingAssembly().GetName().Version.CompareTo(old) : 0;
    }

    static void Install(Action<string> tell)
    {
        tell("Copying files...");
        Directory.CreateDirectory(InstallDir);
        Quit();
        Replace(File.ReadAllBytes(Here)); // not File.Copy: that keeps the "from the internet" mark, and Windows would ask at every start
        Register();
    }

    // Update or repair. Never puts an older download over a newer version; the installed copy fetches a fresh exe if it can.
    static void Repair(Action<string> tell)
    {
        byte[] exe = null;
        bool older = Compare() < 0;
        if (Installed() || older)
        {
            tell("Downloading the latest version...");
            try { exe = Download(LatestVersion()); }
            catch (WebException) { }
            catch (IOException) { }
        }
        else exe = File.ReadAllBytes(Here);
        tell("Copying files...");
        if (exe != null) Switch(exe, 3000);
        else
        {
            Quit();
            Register();
            Launch();
        }
        Link(Shortcut);
    }

    static void Launch() { Process.Start(InstalledExe).Dispose(); }

    static void Integrate(bool desktop, bool startup)
    {
        Link(Shortcut);
        if (desktop) Link(DesktopShortcut); else File.Delete(DesktopShortcut);
        SetStartup(startup, InstalledExe);
    }

    static void Link(string path)
    {
        dynamic link = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(path);
        link.TargetPath = InstalledExe;
        link.Save();
    }

    static void Unregister()
    {
        Quit();
        SetStartup(false, null);
        File.Delete(Shortcut);
        File.Delete(DesktopShortcut);
        Registry.CurrentUser.DeleteSubKeyTree(SettingsKey, false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
    }

    // A running exe can't delete itself: cmd does, trying for about 10 seconds. Only our own files; rd leaves a folder with others in it.
    static void DeleteFiles()
    {
        Cmd("for /l %i in (1,1,10) do if exist \"" + InstalledExe + "\" (ping -n 2 127.0.0.1 >nul & del /q \"" + InstalledExe + "\" \"" + InstalledExe + ".old\" \"" + InstalledExe + ".new\" \"" + Path.Combine(InstallDir, "THIRD-PARTY.txt") + "\" & rd \"" + InstallDir + "\")");
    }

    static void Cmd(string line)
    {
        Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"" + line + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() }).Dispose();
    }

    // What Windows Settings knows about the app.
    static void Register()
    {
        using (var notice = Assembly.GetExecutingAssembly().GetManifestResourceStream("THIRD-PARTY.txt"))
        using (var file = File.Create(Path.Combine(InstallDir, "THIRD-PARTY.txt"))) notice.CopyTo(file);
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", new Version(FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion).ToString(3));
            k.SetValue("Publisher", "Coffeemou");
            k.SetValue("DisplayIcon", InstalledExe);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
            k.SetValue("HelpLink", "https://github.com/YiXuanSee/WirelessBattery/issues");
            k.SetValue("ModifyPath", "\"" + InstalledExe + "\" --modify");
            k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
        }
    }

    // At every start of the installed copy: the entry must show this version, also after a failed update was undone.
    static void RegisterUpdate()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                if (k != null && (string)k.GetValue("DisplayVersion") == MyVersion) return;
            Register();
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        catch (IOException) { }
    }

    // ---------- updates ----------

    // On a timer. The work runs in a short-lived process of its own, so the network code doesn't stay in memory.
    static void StartUpdate()
    {
        try
        {
            if (!Installed() || CheckedToday()) return;
            Process.Start(new ProcessStartInfo(Here, "--update") { UseShellExecute = false }).Dispose();
        }
        catch (System.ComponentModel.Win32Exception) { } // blocked by policy
        catch (SecurityException) { }
        catch (IOException) { }
    }

    static string Today() { return DateTime.Now.ToString("yyyyMMdd"); }

    static bool CheckedToday()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey)) return k != null && (k.GetValue("UpdateChecked") as string) == Today();
    }

    // BtBattery.exe --update: installs the latest release if it is newer. Offline: tried again at the next timer tick.
    static void Update()
    {
        if (!Installed()) return;
        try
        {
            var latest = LatestVersion();
            // Before installing: an update that fails is tried once a day, not in a loop.
            using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue("UpdateChecked", Today());
            if (latest == null || new Version(latest) <= new Version(MyVersion)) return;
            Switch(Download(latest), 15000);
        }
        catch (WebException) { }
        catch (System.ComponentModel.Win32Exception) { }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        catch (IOException) { }
    }

    static HttpWebResponse Get(string address, string method)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; // without a project file .NET would offer older ones only
        var ask = (HttpWebRequest)WebRequest.Create(Releases + address);
        ask.Method = method;
        ask.UserAgent = "WirelessBattery";
        return (HttpWebResponse)ask.GetResponse();
    }

    // Null: no usable release.
    static string LatestVersion()
    {
        using (var answer = Get("latest", "HEAD")) return VersionOf(answer.ResponseUri.AbsoluteUri); // redirected to .../tag/v1.2.3
    }

    static string VersionOf(string page)
    {
        var m = Regex.Match(page, @"/tag/v(\d{1,5}\.\d{1,5}\.\d{1,5})$");
        return m.Success ? m.Groups[1].Value : null;
    }

    static byte[] Download(string version)
    {
        if (version == null) return null;
        using (var answer = Get("download/v" + version + "/WirelessBatterySetup.exe", "GET"))
        using (var body = answer.GetResponseStream())
        using (var all = new MemoryStream())
        {
            body.CopyTo(all);
            // .NET doesn't report a connection that broke halfway.
            if (all.Length != answer.ContentLength) throw new IOException("The download is incomplete.");
            return all.ToArray();
        }
    }

    // Runs the given exe instead of the installed one. If that fails, the old one is back and running.
    static void Switch(byte[] exe, int watchMs)
    {
        Quit();
        bool had = File.Exists(InstalledExe);
        try { Replace(exe); }
        catch (Exception) { if (had) Launch(); throw; }
        Register();
        // A version that can't start, or crashes at once, would never fetch its own fix.
        bool works = false;
        try { using (var p = Process.Start(InstalledExe)) works = !p.WaitForExit(watchMs) || p.ExitCode == 0; }
        catch (System.ComponentModel.Win32Exception) { }
        if (works) return;
        if (had)
        {
            File.Delete(InstalledExe);
            File.Move(InstalledExe + ".old", InstalledExe);
            Launch();
        }
        throw new IOException("This version doesn't start on this PC." + (had ? " The one before it is back." : ""));
    }

    // Puts a new exe in place, or leaves the old one there. Renaming works even while a file is running.
    static void Replace(byte[] exe)
    {
        string fresh = InstalledExe + ".new", old = InstalledExe + ".old";
        File.WriteAllBytes(fresh, exe);
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(fresh);
        if (info.FileDescription != AppName) { File.Delete(fresh); throw new IOException("The file is not " + AppName + "."); }
        File.Delete(old);
        if (File.Exists(InstalledExe)) File.Move(InstalledExe, old);
        try { File.Move(fresh, InstalledExe); }
        catch (Exception) { if (File.Exists(old)) File.Move(old, InstalledExe); throw; }
    }

    // Closes the running copy, wherever it was started from.
    static void Quit()
    {
        var w = FindWindowW("BtBattery", "BtBattery");
        uint id;
        if (w == IntPtr.Zero || GetWindowThreadProcessId(w, out id) == 0) return;
        try
        {
            using (var p = Process.GetProcessById((int)id))
            {
                PostMessageW(w, 0x10, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                if (!p.WaitForExit(5000)) { p.Kill(); p.WaitForExit(5000); }
            }
        }
        catch (ArgumentException) { } // already gone
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
