// Shows the battery level of connected Bluetooth devices on the taskbar, left of the tray.
// C# 5 / .NET Framework 4.8 (built into Windows), Win32 only. Build with build.cmd.
// Running it registers it to start with Windows; right-click it to undo.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32;

static class App
{
    // Tune to your devices: many die well before their reported 0%, so warn early.
    const int LowPercent = 25;
    const int PollMs = 30000, ChangeMs = 5000, VisibilityMs = 1000;
    const char Mouse = '\uE962', Keyboard = '\uE765', Headset = '\uE7F6', Generic = '\uE702';

    class Reading
    {
        public string Id, Name; public char Glyph; public int Raw; public DateTime At; // Raw < 0: connected, but Windows has no battery level
        public string Level { get { return Raw < 0 ? "-" : Raw + "%"; } }
    }
    class Item { public Reading R; public string Text; public uint Color; public int X0, X1; }

    static IntPtr hwnd, tip, tray, notify, fgHook, moveHook;
    static List<Item> items = new List<Item>();
    static int drawnH = -1, drawnDpi, width;
    static bool shown;
    static string drawnReadings;
    static uint taskbarCreated;
    static readonly bool packaged = IsPackaged();
    static readonly Dictionary<string, char> glyphs = new Dictionary<string, char>();
    static readonly WndProcFn wndProc = WindowProc;     // delegates handed to native code must stay referenced
    static readonly WinEventFn winEvent = OnWinEvent;

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--check")
        {
            // A winexe has no console: borrow the caller's, unless output is already redirected to a file or pipe.
            if (GetFileType(GetStdHandle(-11)) == 0) AttachConsole(-1);
            foreach (var r in Read())
                Console.WriteLine("{0,-30} {1,4}  glyph U+{2:X4}  {3}", r.Name, r.Level, (int)r.Glyph, r.At == default(DateTime) ? "no report time" : r.At.ToString("'reported' HH:mm:ss"));
            return;
        }
        bool first;
        using (new Mutex(true, @"Local\BtBattery", out first))
            if (first) Run();
    }

    static void Run()
    {
        SetStartup(true);
        var icc = new INITCOMMONCONTROLSEX { dwSize = 8, dwICC = 0xFF };
        InitCommonControlsEx(ref icc);
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        var inst = GetModuleHandleW(null);
        var wc = new WNDCLASSEX { lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc), hInstance = inst, lpszClassName = "BtBattery", hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512) };
        wc.cbSize = (uint)Marshal.SizeOf(wc);
        RegisterClassExW(ref wc);
        hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST, "BtBattery", "BtBattery", WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        tip = CreateWindowExW(WS_EX_TOPMOST, "tooltips_class32", null, WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX, 0, 0, 0, 0, hwnd, IntPtr.Zero, inst, IntPtr.Zero);
        var ti = Tool(" ");
        SendMessageW(tip, TTM_ADDTOOLW, IntPtr.Zero, ref ti);
        SendMessageW(tip, TTM_SETMAXTIPWIDTH, IntPtr.Zero, (IntPtr)800);

        Hook();
        Refresh();
        SetTimer(hwnd, (IntPtr)1, PollMs, IntPtr.Zero);
        SetTimer(hwnd, (IntPtr)4, ChangeMs, IntPtr.Zero);
        SetTimer(hwnd, (IntPtr)3, VisibilityMs, IntPtr.Zero);
        MSG m;
        while (GetMessageW(out m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessageW(ref m); }
    }

    // ---------- data: straight from the devnode properties Windows keeps for each Bluetooth device ----------

    // DEVPKEY_Bluetooth_Battery is what Settings shows. The Bluetooth drivers update it from the device's own
    // Battery Level notifications (BLE) or HFP battery reports (classic headsets). Don't read the GATT value
    // directly instead: the ZH980 keyboard answers reads with a frozen 94% while notifying its live level.
    static readonly DEVPROPKEY BatteryKey = new DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
    static readonly DEVPROPKEY BatteryTimeKey = new DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 7);
    static readonly DEVPROPKEY ConnectedKey = new DEVPROPKEY("83DA6326-97A6-4088-9453-A1923F573B29", 15);
    static readonly DEVPROPKEY AepIdKey = new DEVPROPKEY("3B2CE006-5E61-4FDE-BAB8-9B8AAC9B26DF", 8); // same for every node of one device
    static readonly DEVPROPKEY NameKey = new DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14); // FriendlyName; DEVPKEY_NAME isn't served by cfgmgr32
    static readonly DEVPROPKEY CategoryKey = new DEVPROPKEY("78C34FC8-104A-4ACA-9EA4-524D52996E57", 90);
    static readonly DEVPROPKEY ClassKey = new DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 10);
    static readonly Guid KeyboardClass = new Guid("4d36e96b-e325-11ce-bfc1-08002be10318"), MouseClass = new Guid("4d36e96f-e325-11ce-bfc1-08002be10318"),
        MediaClass = new Guid("4d36e96c-e325-11ce-bfc1-08002be10318"), AudioEndpointClass = new Guid("c166523c-fe0c-4a94-a586-f1a80cfbbf3e");
    static readonly byte[] buf = new byte[1024];

    static List<Reading> Read()
    {
        // Classic headsets keep the battery on the hands-free node but "connected" on the device node.
        var connected = new Dictionary<string, string>();
        var found = new Dictionary<string, Reading>();
        foreach (var e in new[] { "BTHLE", "BTHENUM" })
            foreach (var id in Ids(e))
            {
                int dev;
                if (CM_Locate_DevNodeW(out dev, id, 0) != 0) continue;
                var aep = PropString(dev, AepIdKey);
                if (aep == null) continue;
                if (Prop(dev, ConnectedKey) == 1 && buf[0] != 0) connected[aep] = PropString(dev, NameKey) ?? aep;
                if (found.ContainsKey(aep) || Prop(dev, BatteryKey) != 1) continue;
                var r = new Reading { Id = aep, Raw = buf[0] };
                if (Prop(dev, BatteryTimeKey) == 8) r.At = DateTime.FromFileTime(BitConverter.ToInt64(buf, 0));
                if (!glyphs.TryGetValue(aep, out r.Glyph))
                {
                    r.Glyph = Glyph(dev);
                    if (r.Glyph != Generic) glyphs[aep] = r.Glyph; // HID children may not exist yet right after connecting
                }
                found[aep] = r;
            }
        var result = new List<Reading>();
        foreach (var c in connected)
        {
            Reading r;
            if (!found.TryGetValue(c.Key, out r)) r = new Reading { Id = c.Key, Raw = -1, Glyph = Generic };
            r.Name = c.Value;
            result.Add(r);
        }
        return result;
    }

    static string[] Ids(string enumerator)
    {
        const int Flags = 0x1 | 0x100; // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
        int len;
        if (CM_Get_Device_ID_List_SizeW(out len, enumerator, Flags) != 0) return new string[0];
        var chars = new byte[len * 2];
        if (CM_Get_Device_ID_ListW(enumerator, chars, len, Flags) != 0) return new string[0];
        return Encoding.Unicode.GetString(chars).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
    }

    static int Prop(int dev, DEVPROPKEY key)
    {
        int type, size = buf.Length;
        return CM_Get_DevNode_PropertyW(dev, ref key, out type, buf, ref size, 0) == 0 ? size : -1;
    }

    static string PropString(int dev, DEVPROPKEY key)
    {
        int n = Prop(dev, key);
        return n < 2 ? null : Encoding.Unicode.GetString(buf, 0, n - 2);
    }

    // Container category when the device declares one; mice and keyboards both expose keyboard+mouse HID children.
    static char Glyph(int dev)
    {
        var cat = PropString(dev, CategoryKey) ?? "";
        if (cat.StartsWith("Input.Mouse")) return Mouse;
        if (cat.StartsWith("Input.Keyboard")) return Keyboard;
        if (cat.StartsWith("Audio.")) return Headset;
        bool kb = false, mouse = false, audio = false;
        Walk(dev, 0, ref kb, ref mouse, ref audio);
        return kb ? Keyboard : mouse ? Mouse : audio ? Headset : Generic;
    }

    static void Walk(int dev, int depth, ref bool kb, ref bool mouse, ref bool audio)
    {
        int child;
        if (depth > 4 || CM_Get_Child(out child, dev, 0) != 0) return;
        do
        {
            if (Prop(child, ClassKey) == 16)
            {
                var g = new byte[16];
                Array.Copy(buf, g, 16);
                var c = new Guid(g);
                kb |= c == KeyboardClass;
                mouse |= c == MouseClass;
                audio |= c == AudioEndpointClass || c == MediaClass;
            }
            Walk(child, depth + 1, ref kb, ref mouse, ref audio);
        } while (CM_Get_Sibling(out child, child, 0) == 0);
    }

    // ---------- UI ----------

    static string Fingerprint(List<Reading> readings)
    {
        var s = new StringBuilder();
        foreach (var r in readings) s.Append(r.Id).Append('|').Append(r.Name).Append('|').Append(r.Glyph).Append(r.Raw).Append('|').Append(r.At.Ticks).Append('\n');
        return s.ToString();
    }

    static void Refresh()
    {
        var readings = Read();
        drawnReadings = Fingerprint(readings);
        readings.Sort((a, b) => a.Raw < 0 != b.Raw < 0 ? (a.Raw < 0 ? 1 : -1) : a.Glyph.CompareTo(b.Glyph)); // no level: last
        var fg = LightTaskbar() ? 0x000000u : 0xFFFFFFu;
        var text = new StringBuilder();
        items = new List<Item>();
        foreach (var r in readings)
        {
            if (text.Length > 0) text.Append("\r\n");
            text.AppendFormat("{0}: {1}", r.Name, r.Level);
            if (r.Raw < 0) continue; // tooltip only
            bool low = r.Raw <= LowPercent;
            items.Add(new Item { R = r, Text = r.Level + (low ? "!" : ""), Color = low ? 0xFF4500u : fg });
            if (low) text.Append(", LOW");
            if (r.At != default(DateTime)) text.AppendFormat(", reported {0:HH:mm}", r.At);
        }
        // Nothing reports a level: one plain icon, so there is still something to hover.
        // The Store build shows it even with no device: opening an app from Start must visibly do something.
        if (items.Count == 0 && (readings.Count > 0 || packaged)) items.Add(new Item { R = new Reading { Glyph = Generic }, Text = "", Color = fg });
        var ti = Tool(text.Length == 0 ? "No Bluetooth devices connected" : text.ToString());
        SendMessageW(tip, TTM_UPDATETIPTEXTW, IntPtr.Zero, ref ti);
        drawnH = -1;
        Reposition();
    }

    static void Hook()
    {
        if (fgHook != IntPtr.Zero) UnhookWinEvent(fgHook);
        if (moveHook != IntPtr.Zero) UnhookWinEvent(moveHook);
        tray = FindWindowW("Shell_TrayWnd", null);
        notify = FindWindowExW(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        uint pid;
        GetWindowThreadProcessId(tray, out pid);
        // Event-driven instead of polling: re-raise when the taskbar takes focus, follow the tray when it resizes.
        fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, winEvent, 0, 0, 0);
        moveHook = tray == IntPtr.Zero ? IntPtr.Zero : SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, winEvent, pid, 0, 0);
    }

    static void OnWinEvent(IntPtr hook, uint ev, IntPtr w, int obj, int child, uint thread, uint time)
    {
        if (ev == EVENT_OBJECT_LOCATIONCHANGE && (obj != 0 || (w != tray && w != notify))) return;
        Reposition();
    }

    static bool ShouldShow(out RECT tb)
    {
        tb = new RECT();
        int state;
        return items.Count > 0 && IsWindow(tray) && GetWindowRect(tray, out tb)
            && tb.Top < GetSystemMetrics(1) - 2 // SM_CYSCREEN; an auto-hidden taskbar slides off-screen
            && (SHQueryUserNotificationState(out state) != 0 || state < 2 || state > 4); // 2-4: fullscreen/presentation
    }

    // ponytail: assumes a bottom taskbar on the primary monitor; other edges/monitors need their own placement.
    static void Reposition()
    {
        RECT tb, n;
        if (!ShouldShow(out tb))
        {
            if (shown) ShowWindow(hwnd, 0);
            shown = false;
            return;
        }
        int dpi = (int)GetDpiForWindow(tray), h = tb.Bottom - tb.Top;
        if (h != drawnH || dpi != drawnDpi) Draw(h, dpi);
        int right = notify != IntPtr.Zero && GetWindowRect(notify, out n) && n.Right > n.Left ? n.Left : tb.Right - 300 * dpi / 96;
        SetWindowPos(hwnd, HWND_TOPMOST, right - width - 4 * dpi / 96, tb.Top, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        shown = true;
    }

    static unsafe void Draw(int h, int dpi)
    {
        drawnH = h;
        drawnDpi = dpi;
        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        var iconFont = Font(dc, 15 * dpi / 96, "Segoe Fluent Icons", "Segoe MDL2 Assets");
        var textFont = Font(dc, 12 * dpi / 96, "Segoe UI Variable Text", "Segoe UI");
        int margin = 6 * dpi / 96, gap = 4 * dpi / 96, x = 0;
        var oldFont = SelectObject(dc, textFont);
        var sizes = new SIZE[items.Count * 2];
        for (int i = 0; i < items.Count; i++)
        {
            SelectObject(dc, iconFont);
            GetTextExtentPoint32W(dc, items[i].R.Glyph.ToString(), 1, out sizes[2 * i]);
            SelectObject(dc, textFont);
            var t = items[i].Text;
            GetTextExtentPoint32W(dc, t, t.Length, out sizes[2 * i + 1]);
            items[i].X0 = x;
            x += margin + sizes[2 * i].cx + gap + sizes[2 * i + 1].cx + margin;
            items[i].X1 = x;
        }
        width = Math.Max(x, 1);

        // White text on black, then turn brightness into per-pixel alpha so it blends over any taskbar.
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = width, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        IntPtr bits;
        var bmp = CreateDIBSection(dc, ref bmi, 0, out bits, IntPtr.Zero, 0);
        var oldBmp = SelectObject(dc, bmp);
        SetBkMode(dc, 1);
        SetTextColor(dc, 0xFFFFFF);
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            SelectObject(dc, iconFont);
            TextOutW(dc, it.X0 + margin, (h - sizes[2 * i].cy) / 2, it.R.Glyph.ToString(), 1);
            SelectObject(dc, textFont);
            var t = it.Text;
            TextOutW(dc, it.X0 + margin + sizes[2 * i].cx + gap, (h - sizes[2 * i + 1].cy) / 2, t, t.Length);
        }
        GdiFlush();
        var p = (uint*)bits;
        foreach (var it in items)
        {
            uint r = (it.Color >> 16) & 0xFF, g = (it.Color >> 8) & 0xFF, b = it.Color & 0xFF;
            for (int yy = 0; yy < h; yy++)
                for (int xx = it.X0; xx < it.X1; xx++)
                {
                    uint px = p[yy * width + xx];
                    uint a = Math.Max(px & 0xFF, Math.Max((px >> 8) & 0xFF, (px >> 16) & 0xFF));
                    // Alpha 1 instead of 0 keeps the empty area clickable for the right-click menu.
                    p[yy * width + xx] = a == 0 ? 0x01000000u : (a << 24) | (r * a / 255 << 16) | (g * a / 255 << 8) | (b * a / 255);
                }
        }
        var size = new SIZE { cx = width, cy = h };
        var src = new POINT();
        var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 };
        UpdateLayeredWindow(hwnd, screen, IntPtr.Zero, ref size, dc, ref src, 0, ref blend, 2);

        SelectObject(dc, oldBmp);
        SelectObject(dc, oldFont);
        DeleteObject(bmp);
        DeleteObject(iconFont);
        DeleteObject(textFont);
        DeleteDC(dc);
        ReleaseDC(IntPtr.Zero, screen);
    }

    static IntPtr Font(IntPtr dc, int px, string face, string fallback)
    {
        var f = CreateFontW(-px, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, face); // 4 = ANTIALIASED_QUALITY (grayscale)
        var old = SelectObject(dc, f);
        var got = new StringBuilder(64);
        GetTextFaceW(dc, 64, got);
        SelectObject(dc, old);
        if (string.Equals(got.ToString(), face, StringComparison.OrdinalIgnoreCase)) return f;
        DeleteObject(f);
        return CreateFontW(-px, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, fallback);
    }

    static IntPtr WindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        switch (msg)
        {
            case WM_TIMER:
                if (w == (IntPtr)3)
                {
                    // Apps can go fullscreen without any event we hook. Act only on a change: re-raising every second would cover menus.
                    RECT tb;
                    if (ShouldShow(out tb) != shown) Reposition();
                    return IntPtr.Zero;
                }
                // Same reason: between full refreshes, redraw only when a reading changed.
                if (w == (IntPtr)4 && Fingerprint(Read()) == drawnReadings) return IntPtr.Zero;
                if (w == (IntPtr)2) KillTimer(h, w);
                if (!IsWindow(tray)) Hook();
                Refresh();
                return IntPtr.Zero;
            case WM_DEVICECHANGE:
                if (w == (IntPtr)7) SetTimer(h, (IntPtr)2, 2000, IntPtr.Zero); // DBT_DEVNODES_CHANGED, debounced
                break;
            case WM_MOUSEACTIVATE:
                return (IntPtr)3; // MA_NOACTIVATE
            case WM_RBUTTONUP:
                Menu();
                return IntPtr.Zero;
            case WM_SETTINGCHANGE:
            case WM_DISPLAYCHANGE:
            case WM_DPICHANGED:
                Refresh();
                return IntPtr.Zero;
            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        if (msg == taskbarCreated) { Hook(); Refresh(); return IntPtr.Zero; }
        return DefWindowProcW(h, msg, w, l);
    }

    static void Menu()
    {
        var m = CreatePopupMenu();
        AppendMenuW(m, 0, (IntPtr)1, "Refresh now");
        AppendMenuW(m, 0, (IntPtr)2, packaged ? "Startup settings..." : "Exit and don't start with Windows");
        AppendMenuW(m, 0, (IntPtr)3, "Exit");
        POINT pt;
        GetCursorPos(out pt);
        SetForegroundWindow(hwnd);
        int cmd = TrackPopupMenu(m, 0x100 | 0x2, pt.X, pt.Y, 0, hwnd, IntPtr.Zero); // TPM_RETURNCMD | TPM_RIGHTBUTTON
        DestroyMenu(m);
        if (cmd == 1) Refresh();
        if (cmd == 2 && packaged) { Process.Start("ms-settings:startupapps"); return; }
        if (cmd == 2) SetStartup(false);
        if (cmd >= 2) DestroyWindow(hwnd);
    }

    static bool IsPackaged()
    {
        int len = 0;
        return GetCurrentPackageFullName(ref len, null) != 15700; // APPMODEL_ERROR_NO_PACKAGE
    }

    static void SetStartup(bool on)
    {
        if (packaged) return; // Run-key writes are private to the package; store/AppxManifest.xml declares a startup task instead
        // Policy may lock the Run key; showing batteries matters more than autostart.
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                if (on) k.SetValue("BtBattery", "\"" + Assembly.GetExecutingAssembly().Location + "\"");
                else k.DeleteValue("BtBattery", false);
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        catch (IOException) { }
    }

    static bool LightTaskbar()
    {
        var v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
        return v is int && (int)v == 1;
    }

    static TOOLINFO Tool(string text)
    {
        var t = new TOOLINFO { uFlags = 0x1 | 0x10, hwnd = hwnd, uId = hwnd, lpszText = text }; // TTF_IDISHWND | TTF_SUBCLASS
        t.cbSize = (uint)Marshal.SizeOf(t);
        return t;
    }

    // ---------- Win32 ----------

    const uint WS_POPUP = 0x80000000, TTS_ALWAYSTIP = 0x1, TTS_NOPREFIX = 0x2;
    const uint WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
    const uint WM_DESTROY = 0x2, WM_SETTINGCHANGE = 0x1A, WM_MOUSEACTIVATE = 0x21, WM_DISPLAYCHANGE = 0x7E, WM_TIMER = 0x113,
        WM_RBUTTONUP = 0x205, WM_DEVICECHANGE = 0x219, WM_DPICHANGED = 0x2E0;
    const uint TTM_SETMAXTIPWIDTH = 0x418, TTM_ADDTOOLW = 0x432, TTM_UPDATETIPTEXTW = 0x439;
    const uint EVENT_SYSTEM_FOREGROUND = 0x3, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    static readonly IntPtr HWND_TOPMOST = (IntPtr)(-1);

    delegate IntPtr WndProcFn(IntPtr h, uint msg, IntPtr w, IntPtr l);
    delegate void WinEventFn(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }
    struct RECT { public int Left, Top, Right, Bottom; }
    struct POINT { public int X, Y; }
    struct SIZE { public int cx, cy; }
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint priv; }
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    struct INITCOMMONCONTROLSEX { public uint dwSize, dwICC; }
    struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TOOLINFO { public uint cbSize, uFlags; public IntPtr hwnd, uId; public RECT rect; public IntPtr hinst; public string lpszText; public IntPtr lParam, lpReserved; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int len, string filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, byte[] buffer, int len, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out int dev, string id, int flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_PropertyW(int dev, ref DEVPROPKEY key, out int type, byte[] buffer, ref int size, int flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Child(out int child, int dev, int flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Sibling(out int sibling, int dev, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProcW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMessageW(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadCursorW(IntPtr inst, IntPtr id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, uint msg, IntPtr w, ref TOOLINFO l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr fn);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, IntPtr id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventFn fn, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pptDst, ref SIZE size, IntPtr src, ref POINT pptSrc, uint key, ref BLENDFUNCTION blend, uint flags);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr m, uint flags, IntPtr id, string text);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(IntPtr m, uint flags, int x, int y, int reserved, IntPtr h, IntPtr rect);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr m);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("comctl32.dll")] static extern bool InitCommonControlsEx(ref INITCOMMONCONTROLSEX icc);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFullName(ref int len, StringBuilder name);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern int GetFileType(IntPtr h);

    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetTextFaceW(IntPtr dc, int n, StringBuilder face);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetTextExtentPoint32W(IntPtr dc, string s, int n, out SIZE size);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool TextOutW(IntPtr dc, int x, int y, string s, int n);
    [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
}
