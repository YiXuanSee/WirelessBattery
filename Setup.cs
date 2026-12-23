// Installing, updating, repairing and uninstalling the GitHub version. The Microsoft Store does this for its own version.
// The app is its own installer: a copy whose file name contains "Setup" installs itself instead of running.
// Not an .msi: when a silent update of one fails, Windows can't undo its own bookkeeping without administrator rights,
// and from then on that app can be neither updated nor uninstalled.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

static partial class App
{
    const string Releases = "https://github.com/YiXuanSee/WirelessBattery/releases/";
    const string SettingsKey = @"Software\BtBattery", UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BtBattery";
    const int UpdateMs = 600000;

    static readonly string Here = Assembly.GetExecutingAssembly().Location;
    static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    static readonly string InstalledExe = Path.Combine(InstallDir, "BtBattery.exe");
    static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); } }
    static string MyVersion { get { return Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

    // Only the installed copy updates itself, not one that was built or downloaded.
    static bool Installed() { return !packaged && string.Equals(Here, InstalledExe, StringComparison.OrdinalIgnoreCase); }

    // Returns false when the app should just run.
    static bool SetupCommand(string[] args)
    {
        var command = args.Length == 1 ? args[0] : "";
        if (command == "--update") Update();
        else if (command == "--uninstall") Guarded(Uninstall);
        else if (command == "--modify" || !packaged && Path.GetFileName(Here).IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0) Guarded(Setup);
        else return false;
        return true;
    }

    static void Guarded(Action step)
    {
        try { step(); }
        catch (Exception e) { Ask("That didn't work", e.Message, "Close"); }
    }

    static void Setup()
    {
        bool present = File.Exists(InstalledExe);
        var had = present ? FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion : null;
        Version old;
        bool newer = present && Version.TryParse(had, out old) && Assembly.GetExecutingAssembly().GetName().Version > old;
        int choice = present
            ? Ask(AppName + " is installed", newer ? "This will update it to version " + MyVersion + "." : "Repair restores its files, its Start menu entry and starting with Windows.", newer ? "Update" : "Repair", "Uninstall", "Cancel")
            : Ask("Install " + AppName + " " + MyVersion + "?", "It shows the battery levels of your wireless devices on the taskbar, starts with Windows and keeps itself up to date.\n\nIt is installed for you only and needs no administrator rights.", "Install", "Cancel");
        if (present && choice == 1) { Uninstall(); return; }
        if (choice != 0) return;

        Directory.CreateDirectory(InstallDir);
        // Never replace a newer version by an older download. Repairing from the installed copy fetches a fresh one if it can.
        bool older = present && !newer && Version.TryParse(had, out old) && Assembly.GetExecutingAssembly().GetName().Version < old;
        byte[] exe = null;
        if (Installed() || older)
        {
            try { exe = Download(LatestVersion()); }
            catch (WebException) { }
            catch (IOException) { }
        }
        if (exe == null && !Installed() && !older) exe = File.ReadAllBytes(Here); // not File.Copy: that keeps the "from the internet" mark, and Windows would ask at every start
        if (exe != null) { Switch(exe, true); return; }
        Quit();
        Register(true);
        Process.Start(InstalledExe).Dispose();
    }

    static void Uninstall()
    {
        if (Ask("Uninstall " + AppName + "?", "This removes the app and everything it saved.", "Uninstall", "Cancel") != 0) return;
        Quit();
        SetStartup(false);
        Registry.CurrentUser.DeleteSubKeyTree(SettingsKey, false);
        File.Delete(Shortcut);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        // A running exe can't delete itself: cmd does, trying for about 10 seconds. Only our own files; rd leaves a folder with others in it.
        Cmd("for /l %i in (1,1,10) do if exist \"" + InstallDir + "\" (ping -n 2 127.0.0.1 >nul & del /q \"" + InstalledExe + "*\" \"" + Path.Combine(InstallDir, "THIRD-PARTY.txt") + "\" & rd \"" + InstallDir + "\")");
    }

    static void Cmd(string line)
    {
        Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"" + line + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() }).Dispose();
    }

    // What Windows Settings and the Start menu know about the app.
    static void Register(bool shortcut)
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
        if (!shortcut) return;
        dynamic link = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(Shortcut);
        link.TargetPath = InstalledExe;
        link.Save();
    }

    // At every start of the installed copy: the entry must show this version, also after a failed update was undone.
    static void RegisterUpdate()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                if (k != null && (string)k.GetValue("DisplayVersion") == MyVersion) return;
            Register(false);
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
            Switch(Download(latest), false);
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
    static void Switch(byte[] exe, bool shortcut)
    {
        Quit();
        bool had = File.Exists(InstalledExe);
        try { Replace(exe); }
        catch (Exception) { if (had) Process.Start(InstalledExe).Dispose(); throw; }
        Register(shortcut);
        // A version that can't start, or crashes at once, would never fetch its own fix.
        bool works = false;
        try { using (var p = Process.Start(InstalledExe)) works = !p.WaitForExit(15000) || p.ExitCode == 0; }
        catch (System.ComponentModel.Win32Exception) { }
        if (works) return;
        if (had)
        {
            File.Delete(InstalledExe);
            File.Move(InstalledExe + ".old", InstalledExe);
            Process.Start(InstalledExe).Dispose();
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

    // ---------- a standard Windows dialog with its own button texts ----------

    // Returns the index of the button; closing the dialog counts as the last one.
    static int Ask(string title, string text, params string[] buttons)
    {
        int size = Marshal.SizeOf(typeof(TASKDIALOG_BUTTON)), pressed;
        var strings = new List<IntPtr>();
        var array = Marshal.AllocHGlobal(size * buttons.Length);
        try
        {
            for (int i = 0; i < buttons.Length; i++)
            {
                strings.Add(Marshal.StringToHGlobalUni(buttons[i]));
                // The last one gets the id of Cancel, so Esc and the close button work.
                Marshal.StructureToPtr(new TASKDIALOG_BUTTON { id = i == buttons.Length - 1 ? 2 : 100 + i, text = strings[i] }, IntPtr.Add(array, i * size), false);
            }
            var c = new TASKDIALOGCONFIG { instance = GetModuleHandleW(null), flags = 0x8, title = AppName, icon = (IntPtr)32512, instruction = title, content = text, buttonCount = (uint)buttons.Length, buttons = array, defaultButton = buttons.Length == 1 ? 2 : 100 }; // flag: allow closing; icon: the one in the exe
            c.size = (uint)Marshal.SizeOf(c);
            Marshal.ThrowExceptionForHR(TaskDialogIndirect(ref c, out pressed, IntPtr.Zero, IntPtr.Zero));
            return pressed == 2 ? buttons.Length - 1 : pressed - 100;
        }
        finally
        {
            foreach (var s in strings) Marshal.FreeHGlobal(s);
            Marshal.FreeHGlobal(array);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct TASKDIALOG_BUTTON { public int id; public IntPtr text; }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    struct TASKDIALOGCONFIG
    {
        public uint size; public IntPtr parent, instance; public uint flags, commonButtons; public string title; public IntPtr icon; public string instruction, content;
        public uint buttonCount; public IntPtr buttons; public int defaultButton; public uint radioCount; public IntPtr radios; public int defaultRadio;
        public IntPtr verification, expanded, expandedControl, collapsedControl, footerIcon, footer, callback, data; public uint width;
    }

    [DllImport("comctl32.dll")] static extern int TaskDialogIndirect(ref TASKDIALOGCONFIG c, out int button, IntPtr radio, IntPtr verified);
}
