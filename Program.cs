// Shows the battery level of connected wireless devices on the taskbar, left of the tray.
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
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("Wireless Battery")] // the name in Task Manager
[assembly: AssemblyVersion("1.3.1.0")] // same as in store/AppxManifest.xml; test.ps1 checks

static partial class App
{
    // What users see. BtBattery stays the internal name: file, startup entry, window class.
    const string AppName = "Wireless Battery";
    // Tune to your devices: many die well before their reported 0%, so warn early.
    const int LowPercent = 25;
    const int PillAlpha = 204; // 0-255, how solid the background behind the levels is
    const int PollMs = 30000, DirectMs = 60000, ChangeMs = 5000, VisibilityMs = 1000;
    const int StackBytes = 256 * 1024; // .NET takes the whole stack of a thread at once, 1 MB by default
    const char Mouse = '\uE962', Keyboard = '\uE765', Headset = '\uE7F6', Controller = '\uE7FC', Generic = '\uE702';

    class Reading
    {
        public string Id, Name; public bool Bluetooth; public char Glyph; public int Raw; public DateTime At; // Raw < 0: connected, but Windows has no battery level
        public string Text; // for devices that only know a rough level
        public bool Charging; // only when the device says so; full counts as not charging
        public string Level { get { return Raw < 0 ? "-" : Text ?? Raw + "%"; } }
        // For a device that didn't answer: its last level still holds, but it may have left the charger.
        public Reading Silent() { var r = (Reading)MemberwiseClone(); r.Charging = false; return r; }
    }
    class Item { public Reading R; public string Text; public uint Color; public int X0, X1; }

    static IntPtr hwnd, bar, tip, tray, notify, moveHook; // hwnd: hidden, gets the messages; bar: the levels, inside the taskbar
    static List<Item> items = new List<Item>();
    static int drawnH = -1, drawnDpi, drawnRoom, width, fullWidth;
    static bool small; // drawn as bars and small numbers, because the full version would cover app icons
    static bool shown;
    static string drawnReadings;
    static uint taskbarCreated, aboutMessage;
    static string status = ""; // the tooltip text
    static bool aboutOpen;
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
            direct = ReadDirect(direct);
            foreach (var r in Read())
                Console.WriteLine("{0,-30} {1,4}  glyph U+{2:X4}  {3}{4}", r.Name, r.Level, (int)r.Glyph, r.Charging ? "charging, " : "", r.At == default(DateTime) ? "no report time" : r.At.ToString("'reported' HH:mm:ss"));
            return;
        }
        if (SetupCommand(args)) return;
        bool first;
        using (new Mutex(true, @"Local\BtBattery", out first))
            if (first) Run();
            else
            {
                // Opened again: the running copy says what it shows and where.
                AllowSetForegroundWindow(-1);
                PostMessageW(FindWindowW("BtBattery", "BtBattery"), RegisterWindowMessageW("BtBatteryAbout"), IntPtr.Zero, IntPtr.Zero);
            }
    }

    static void Run()
    {
        if (Installed()) RegisterUpdate(); // starting with Windows is chosen in the setup window
        else SetStartup(true, Here);
        var icc = new INITCOMMONCONTROLSEX { dwSize = 8, dwICC = 0xFF };
        InitCommonControlsEx(ref icc);
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        aboutMessage = RegisterWindowMessageW("BtBatteryAbout");
        var inst = GetModuleHandleW(null);
        var wc = new WNDCLASSEX { lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc), hInstance = inst, lpszClassName = "BtBattery", hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512) };
        wc.cbSize = (uint)Marshal.SizeOf(wc);
        RegisterClassExW(ref wc);
        hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, "BtBattery", "BtBattery", WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        tip = CreateWindowExW(WS_EX_TOPMOST, "tooltips_class32", null, WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX, 0, 0, 0, 0, hwnd, IntPtr.Zero, inst, IntPtr.Zero);
        SendMessageW(tip, TTM_SETMAXTIPWIDTH, IntPtr.Zero, (IntPtr)800);

        // Own thread: a sleeping device never answers, and waiting for it would freeze the UI. The ChangeMs timer picks up the result.
        new Thread(() =>
        {
            while (true)
            {
                try { if (licence.State != Entitlement.Expired) direct = ReadDirect(direct); }
                catch (Exception) { } // a misbehaving device or driver must not take the app down: keep the last levels
                GC.Collect(); // left alone, .NET lets garbage grow to the size of the CPU cache first
                directWake.WaitOne(DirectMs);
            }
        }, StackBytes) { IsBackground = true }.Start();
        if (packaged) new Thread(WatchLicence) { IsBackground = true }.Start(); // default stack: it runs Windows' Store code, not tried with less
        Hook();
        new Thread(WatchWidgets, StackBytes) { IsBackground = true }.Start();
        Refresh();
        SetTimer(hwnd, (IntPtr)1, PollMs, IntPtr.Zero);
        SetTimer(hwnd, (IntPtr)4, ChangeMs, IntPtr.Zero);
        SetTimer(hwnd, (IntPtr)3, VisibilityMs, IntPtr.Zero);
        SetTimer(hwnd, (IntPtr)5, UpdateMs, IntPtr.Zero);
        if (Vertical() || packaged && FirstRun()) About(packaged);
        MSG m;
        while (GetMessageW(out m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessageW(ref m); }
        // .NET still pumps messages while it shuts down: a hook event arriving then would call managed code and crash.
        UnhookWinEvent(moveHook);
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
    [ThreadStatic] static byte[] buf; // Prop's result; the UI and the direct reader each have their own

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
        foreach (var d in direct)
        {
            if (d.Bluetooth)
            {
                // Windows' own level wins; ours only fills the gap, and only while the device is connected.
                var known = result.Find(o => o.Id == d.Id);
                if (known != null) known.Charging = d.Charging; // Windows doesn't keep this
                if (known != null && known.Raw < 0) { known.Raw = d.Raw; known.At = d.At; if (d.Glyph != Generic) known.Glyph = d.Glyph; }
            }
            // An Xbox controller on Bluetooth is already listed by Windows.
            else if (d.Text == null || !result.Exists(o => o.Name.IndexOf("Xbox", StringComparison.OrdinalIgnoreCase) >= 0 && o.Raw >= 0)) result.Add(d);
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
        if (buf == null) buf = new byte[1024];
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

    // ---------- data: devices Windows keeps no battery level for (USB receivers mostly); ask them directly ----------

    static volatile List<Reading> direct = new List<Reading>();
    static readonly AutoResetEvent directWake = new AutoResetEvent(false);

    // Runs off the UI thread. Only sends queries, never changes a device setting.
    static List<Reading> ReadDirect(List<Reading> previous)
    {
        var result = new List<Reading>();
        foreach (var path in HidPaths())
            try
            {
                ReadStandard(path, previous, result);
                if (path.IndexOf("vid_046d", StringComparison.OrdinalIgnoreCase) >= 0 && !InTable(path)) ReadLogitech(path, previous, result);
            }
            catch (IOException) { } // unplugged meanwhile
            catch (UnauthorizedAccessException) { }
        // On its cable a Logitech device answers there (#255) and its receiver no longer hears it: list it once.
        result.RemoveAll(o => !o.Id.EndsWith("#255") && result.Exists(x => x.Id.EndsWith("#255") && x.Name == o.Name));
        ReadTable(previous, result);
        ReadXbox(result);
        return result;
    }

    // Any brand that declares a battery the way the HID standard describes it.
    static void ReadStandard(string path, List<Reading> previous, List<Reading> result)
    {
        using (var h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) // no access needed for this; keyboards and mice refuse any
        {
            IntPtr data;
            if (h.IsInvalid || !HidD_GetPreparsedData(h, out data)) return;
            try
            {
                var caps = new ushort[32];
                HidP_GetCaps(data, caps);
                if (caps[1] == 0x0D) return; // touchscreens declare a battery for a pen that may not exist
                foreach (int type in new[] { 0, 2 }) // input, feature
                {
                    ushort count = caps[type == 0 ? 24 : 30], length = caps[type == 0 ? 2 : 4];
                    if (count == 0 || length == 0) continue;
                    var values = new byte[count * 72]; // HIDP_VALUE_CAPS
                    if (HidP_GetValueCaps(type, values, ref count, data) != HIDP_SUCCESS) continue;
                    for (int o = 0; o < count * 72; o += 72)
                    {
                        ushort page = BitConverter.ToUInt16(values, o), usage = BitConverter.ToUInt16(values, o + 56);
                        // Battery Strength, or Relative / Absolute State Of Charge
                        if (!(page == 0x06 && usage == 0x20 || page == 0x85 && (usage == 0x64 || usage == 0x65))) continue;
                        var r = Owner(path);
                        if (result.Exists(x => x.Id == r.Id)) return;
                        var report = new byte[length];
                        report[0] = values[o + 2];
                        int min = BitConverter.ToInt32(values, o + 40), max = BitConverter.ToInt32(values, o + 44), v;
                        bool ok = type == 0 ? HidD_GetInputReport(h, report, length) : HidD_GetFeature(h, report, length);
                        if (ok && max > min && HidP_GetUsageValue(type, page, 0, usage, out v, data, report, length) == HIDP_SUCCESS && v > min && v <= max) // min: usually "unknown"
                        {
                            r.Raw = page == 0x85 ? Math.Min(v, 100) : (int)Math.Round((v - min) * 100.0 / (max - min));
                            r.At = DateTime.Now;
                            var name = new byte[254];
                            r.Name = HidD_GetProductString(h, name, name.Length) ? Encoding.Unicode.GetString(name).Split('\0')[0].Trim() : "";
                            if (r.Name == "") r.Name = "USB device";
                        }
                        else if ((r = previous.Find(x => x.Id == r.Id)) == null) continue;
                        else r = r.Silent();
                        result.Add(r);
                        return;
                    }
                }
            }
            finally { HidD_FreePreparsedData(data); }
        }
    }

    // The physical device behind a HID interface: its Bluetooth address, or else its topmost USB node.
    static Reading Owner(string path)
    {
        var r = new Reading { Id = path, Glyph = Generic };
        int dev;
        // \\?\hid#vid_1234&pid_5678#instance#{interface class} -> hid\vid_1234&pid_5678\instance
        if (CM_Locate_DevNodeW(out dev, path.Substring(4, path.LastIndexOf('#') - 4).Replace('#', '\\'), 0) != 0) return r;
        int top = dev;
        do
        {
            var aep = PropString(dev, AepIdKey);
            if (aep != null) { r.Id = aep; r.Bluetooth = true; top = dev; break; }
            var id = new StringBuilder(201);
            if (CM_Get_Device_IDW(dev, id, 201, 0) != 0) break;
            if (id.ToString().StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase))
            {
                r.Id = id.ToString();
                top = dev;
                if (r.Id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0) break;
            }
        } while (CM_Get_Parent(out dev, dev, 0) == 0);
        r.Glyph = Glyph(top);
        return r;
    }

    // ---------- the protocol table (Protocols.cs) ----------

    class Collection { public string Path, Name; public int Vendor, Product, Page, Usage, Interface, In, Out, Feature; }

    static Collection Open(string path)
    {
        using (var h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            var a = new HIDD_ATTRIBUTES { Size = 12 };
            IntPtr data;
            if (h.IsInvalid || !HidD_GetAttributes(h, ref a) || !HidD_GetPreparsedData(h, out data)) return null;
            var caps = new ushort[32];
            HidP_GetCaps(data, caps);
            HidD_FreePreparsedData(data);
            var name = new byte[254];
            var mi = Regex.Match(path, "mi_([0-9a-f]{2})", RegexOptions.IgnoreCase);
            return new Collection { Path = path, Vendor = a.Vendor, Product = a.Product, Usage = caps[0], Page = caps[1], In = caps[2], Out = caps[3], Feature = caps[4],
                Interface = mi.Success ? Convert.ToInt32(mi.Groups[1].Value, 16) : -1,
                Name = HidD_GetProductString(h, name, name.Length) ? Encoding.Unicode.GetString(name).Split('\0')[0].Trim() : "" };
        }
    }

    static bool InTable(string path)
    {
        var c = Open(path);
        return c != null && Rows(c).Count > 0;
    }

    // Exact ids win over "vendor:*".
    static List<string[]> Rows(Collection c)
    {
        string vendor = c.Vendor.ToString("x4"), product = c.Product.ToString("x4");
        List<string[]> exact = new List<string[]>(), any = new List<string[]>();
        foreach (var p in Protocols)
        {
            if (p.IndexOf(vendor, StringComparison.Ordinal) < 0) continue; // most rows: don't make garbage of them
            var row = p.Split(new[] { '|' }, 6);
            foreach (var ids in row[2].Split(' '))
            {
                if (!ids.StartsWith(vendor) || row.Length > 5 && !Regex.IsMatch(c.Name, row[5], RegexOptions.IgnoreCase)) continue;
                if (ids.EndsWith("*")) any.Add(row);
                else if (Array.IndexOf(ids.Substring(5).Split(','), product) >= 0) exact.Add(row);
            }
        }
        return exact.Count > 0 ? exact : any;
    }

    static void ReadTable(List<Reading> previous, List<Reading> result)
    {
        var devices = new Dictionary<string, List<Collection>>(); // a device has several collections
        foreach (var path in HidPaths())
        {
            var c = Open(path);
            if (c == null || Rows(c).Count == 0) continue;
            var id = Owner(path).Id;
            if (!devices.ContainsKey(id)) devices[id] = new List<Collection>();
            devices[id].Add(c);
        }
        foreach (var d in devices)
        {
            if (result.Exists(o => o.Id == d.Key)) continue;
            var r = Ask(d.Value);
            if (r == null && (r = previous.Find(o => o.Id == d.Key)) != null) r = r.Silent(); // asleep: keep the last level
            if (r == null) continue;
            r.Id = d.Key;
            r.Bluetooth = Owner(d.Value[0].Path).Bluetooth;
            result.Add(r);
        }
    }

    static Reading Ask(List<Collection> device)
    {
        foreach (var row in Rows(device[0]))
            foreach (var c in Pick(row[3], device))
            {
                int level = -1;
                try { level = Run(row[4], c); }
                catch (IOException) { } // this collection doesn't take the request: try the next
                catch (UnauthorizedAccessException) { }
                if (level < 0) continue;
                // Receivers often have no real name.
                bool named = c.Name != "" && !Regex.IsMatch(c.Name, "2\\.4|receiver|dongle|^usb|^wireless|^gaming", RegexOptions.IgnoreCase);
                return new Reading { Name = named ? c.Name : row[0], Raw = level & ~ChargingBit, Charging = (level & ChargingBit) != 0, At = DateTime.Now,
                    Glyph = row[1] == "m" ? Mouse : row[1] == "k" ? Keyboard : row[1] == "h" ? Headset : Controller };
            }
        return null;
    }

    static List<Collection> Pick(string rules, List<Collection> device)
    {
        var picked = new List<Collection>();
        foreach (var rule in rules.Split(' '))
        {
            var parts = rule.Split('&');
            if (parts.Length > 1 && !device.Exists(c => Fits(parts[1], c))) continue;
            foreach (var c in device) if (Fits(parts[0], c) && !picked.Contains(c)) picked.Add(c);
        }
        return picked;
    }

    static bool Fits(string rule, Collection c)
    {
        if (rule == "any") return true;
        if (rule == "vendor") return c.Page >= 0xFF00;
        var m = Regex.Match(rule, "^([0-9a-f]+)?(?:/([0-9a-f]+))?(?:@([0-9]+))?$");
        return (!m.Groups[1].Success || Convert.ToInt32(m.Groups[1].Value, 16) == c.Page)
            && (!m.Groups[2].Success || Convert.ToInt32(m.Groups[2].Value, 16) == c.Usage)
            && (!m.Groups[3].Success || c.Interface < 0 || int.Parse(m.Groups[3].Value) == c.Interface);
    }

    // Level 0-100, plus ChargingBit, or -1 when the device doesn't answer.
    static int Run(string steps, Collection c)
    {
        int level = -1;
        foreach (var step in steps.Split(';'))
        {
            var halves = step.Split('>');
            string ask = halves[0].Trim(), reply = halves[1].Trim();
            bool setFeature = ask.StartsWith("F") || ask.StartsWith("I"), getFeature = ask.StartsWith("F");
            if (setFeature) ask = ask.Substring(1).Trim();
            int size = setFeature ? c.Feature : c.Out;
            var request = ask == "" ? null : Bytes(ask, size);
            if (ask != "" && request == null || getFeature && c.Feature == 0) return -1; // reports of another size: not this protocol
            level = getFeature ? AskFeature(c, request, reply) : AskReport(c, request, reply, setFeature);
            if (level == NoMatch) return -1;
        }
        return level;
    }

    static int AskFeature(Collection c, byte[] request, string reply)
    {
        using (var h = OpenFeature(c.Path))
            for (int send = 0; send < 2; send++)
            {
                if (h.IsInvalid || request != null && !HidD_SetFeature(h, request, request.Length)) return NoMatch;
                for (int i = 0; i < 6; i++)
                {
                    if (request != null) Thread.Sleep(50);
                    var a = new byte[c.Feature];
                    a[0] = request != null ? request[0] : Convert.ToByte(reply.Substring(0, 2), 16);
                    if (!HidD_GetFeature(h, a, a.Length)) return NoMatch;
                    int level = Match(reply, a);
                    if (level != NoMatch) return level;
                }
            }
        return NoMatch;
    }

    static int AskReport(Collection c, byte[] request, string reply, bool setFeature)
    {
        if (c.In == 0) return NoMatch;
        using (var h = CreateFileW(c.Path, request == null || setFeature ? 0x80000000 : 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))
        {
            if (h.IsInvalid) return NoMatch;
            using (var s = new FileStream(h, request == null || setFeature ? FileAccess.Read : FileAccess.ReadWrite, 8, true))
            {
                Task<int> pending = null;
                var input = new byte[c.In];
                for (int send = 0; send < 3; send++) // some receivers ignore a single request
                {
                    if (setFeature)
                    {
                        using (var f = OpenFeature(c.Path)) if (f.IsInvalid || !HidD_SetFeature(f, request, request.Length)) return NoMatch;
                    }
                    else if (request != null) { s.Write(request, 0, request.Length); s.Flush(); }
                    var clock = Stopwatch.StartNew();
                    while (true)
                    {
                        if (pending == null) pending = s.ReadAsync(input, 0, input.Length);
                        int left = 400 - (int)clock.ElapsedMilliseconds;
                        try { if (left <= 0 || !pending.Wait(left)) break; }
                        catch (AggregateException e) { throw new IOException("HID read failed", e); }
                        var a = (byte[])input.Clone();
                        pending = null;
                        if (a[0] == 0) { a = new byte[input.Length - 1]; Array.Copy(input, 1, a, 0, a.Length); } // no report id
                        int level = Match(reply, a);
                        if (level != NoMatch) return level;
                    }
                }
            }
        }
        return NoMatch;
    }

    // Windows keeps keyboards and mice to itself; feature reports work on those without asking for access.
    static SafeFileHandle OpenFeature(string path)
    {
        var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        return h.IsInvalid ? CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero) : h;
    }

    // Request text to a report of this size; null when it doesn't fit.
    static byte[] Bytes(string text, int size)
    {
        var b = new byte[size];
        int i = 0;
        foreach (var t in text.Split(' '))
        {
            if (t[0] == ':') { if (int.Parse(t.Substring(1)) != size) return null; }
            else if (t[0] == '@') i = int.Parse(t.Substring(1));
            else if (t == "+") { int sum = 0; foreach (var x in b) sum += x; b[size - 1] = (byte)sum; }
            else if (i >= size) return null;
            else b[i++] = Convert.ToByte(t, 16);
        }
        return b;
    }

    const int NoMatch = -2, ChargingBit = 0x100;

    // Level 0-100, plus ChargingBit when the reply says so; -1 when the reply fits a pattern without level; NoMatch when it is some other report.
    static int Match(string pattern, byte[] a)
    {
        int i = 0, level = -1;
        bool charging = false;
        foreach (var t in pattern.Split(' '))
        {
            if (t[0] == '@') { i = int.Parse(t.Substring(1)); continue; }
            if (t[0] == '=' || t[0] == '&')
            {
                int flag = Convert.ToInt32(t.Substring(1), 16), at = i++;
                if (at < a.Length) charging |= t[0] == '=' ? a[at] == flag : (a[at] & flag) != 0; // a reply too short for it still has a level
                continue;
            }
            if (i >= a.Length) return NoMatch;
            int b = a[i++];
            if (t == "..") continue;
            if (t[0] == '!') { if (b == Convert.ToInt32(t.Substring(1), 16)) return NoMatch; continue; }
            if (t[0] != '%') { if (b != Convert.ToInt32(t, 16)) return NoMatch; continue; }
            var kind = t.Substring(1);
            if (kind == "w" || kind == "V" || kind == "v")
            {
                if (i >= a.Length) return NoMatch;
                int word = kind == "V" ? b << 8 | a[i++] : b | a[i++] << 8;
                if (kind != "w" && (word < 2500 || word > 4500)) return NoMatch;
                level = kind == "w" ? (word + 5) / 10 : FromVoltage(word);
            }
            else if (kind == "") level = b;
            else if (kind == "m") level = b & 0x7F;
            else if (kind == "a") level = ((b & 0x7F) - 1) * 5;
            else if (kind == "n+") level = Math.Min((b & 0xF) * 10 + 5, 100);
            else level = (int)Math.Round(b * 100.0 / int.Parse(kind));
            // 0 nearly always means "asleep" or "unknown"; only coarse scales have a real 0.
            if (level < 0 || level > 100 || level == 0 && kind != "4" && kind != "8" && kind != "a") return NoMatch;
        }
        return charging && level >= 0 && level < 100 ? level | ChargingBit : level; // at 100 many keep saying "charging" while on the cable
    }

    // Xbox-style controllers know only four steps.
    static void ReadXbox(List<Reading> result)
    {
        for (int i = 0; i < 4; i++)
        {
            XINPUT_BATTERY b;
            if (XInputGetBatteryInformation(i, 0, out b) != 0 || b.Type == 0 || b.Type == 1 || b.Type == 0xFF || b.Level > 3) continue; // absent, wired, unknown
            result.Add(new Reading { Id = "xinput" + i, Name = "Xbox controller " + (i + 1), Glyph = Controller, At = DateTime.Now,
                Raw = new[] { 5, 25, 60, 100 }[b.Level], Text = new[] { "Empty", "Low", "Medium", "Full" }[b.Level] });
        }
    }

    // Logitech receivers and gaming devices: HID++ 2.0.
    static void ReadLogitech(string path, List<Reading> previous, List<Reading> result)
    {
        using (var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero)) // read+write, shared, OPEN_EXISTING, overlapped
        {
            if (h.IsInvalid || !IsHidpp(h)) return;
            using (var hid = new Hidpp(h))
                foreach (byte slot in new byte[] { 1, 2, 3, 4, 5, 6, 0xFF }) // paired to a receiver, or 0xFF: plugged in directly
                {
                    var id = path + "#" + slot;
                    var old = previous.Find(o => o.Id == id);
                    // A sleeping device doesn't answer: keep its last level, the tooltip says how old it is.
                    var r = hid.Read(slot);
                    if (r == null && old != null) r = old.Silent();
                    if (r == null) continue;
                    if (r.Raw < 0 && r.Charging && old != null) r.Raw = old.Raw; // some give no level while charging
                    if (r.Name == null) { r.Name = old == null ? "Logitech device" : old.Name; if (old != null) r.Glyph = old.Glyph; }
                    r.Id = id;
                    result.Add(r);
                }
        }
    }

    static string[] HidPaths()
    {
        var hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030"); // GUID_DEVINTERFACE_HID
        int len;
        if (CM_Get_Device_Interface_List_SizeW(out len, ref hid, null, 0) != 0) return new string[0];
        var chars = new byte[len * 2];
        if (CM_Get_Device_Interface_ListW(ref hid, null, chars, len, 0) != 0) return new string[0];
        return Encoding.Unicode.GetString(chars).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
    }

    // The vendor collection carrying 20-byte HID++ messages.
    static bool IsHidpp(SafeFileHandle h)
    {
        IntPtr data;
        if (!HidD_GetPreparsedData(h, out data)) return false;
        var caps = new ushort[32]; // HIDP_CAPS: usage, usage page, input length, output length, ...
        HidP_GetCaps(data, caps);
        HidD_FreePreparsedData(data);
        return (caps[1] == 0xFF00 || caps[1] == 0xFF43) && caps[2] == 20 && caps[3] == 20;
    }

    // ponytail: one typical lithium curve for every model, so a few percent off; per-model curves if that matters.
    static int FromVoltage(int mV)
    {
        int[] v = { 3500, 3579, 3646, 3671, 3717, 3751, 3778, 3811, 3859, 3922, 3989, 4067, 4186 }, p = { 1, 2, 5, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };
        if (mV <= v[0]) return p[0];
        for (int i = 1; i < v.Length; i++)
            if (mV <= v[i]) return p[i - 1] + (p[i] - p[i - 1]) * (mV - v[i - 1]) / (v[i] - v[i - 1]);
        return 100;
    }

    // The status bytes of the three HID++ battery features. "Full" and errors are not charging.
    static bool LogitechCharging(int feature, byte[] a)
    {
        if (feature == 0x1004) return a[2] == 1 || a[2] == 2;
        if (feature == 0x1000) return a[2] == 1 || a[2] == 2 || a[2] == 4;
        return (a[2] & 0x87) == 0x80; // 0x1001: on external power, and neither full nor refusing to charge
    }

    class Hidpp : IDisposable
    {
        const byte SoftwareId = 0xB; // tags our queries, so replies to G HUB aren't mistaken for ours
        readonly FileStream s;
        readonly byte[] input = new byte[20];
        Task<int> pending;
        public Hidpp(SafeFileHandle h) { s = new FileStream(h, FileAccess.ReadWrite, 20, true); }
        public void Dispose() { s.Dispose(); }

        public Reading Read(byte slot)
        {
            int f, raw = -1, id = 0x1004;
            byte[] a = null;
            if ((f = Feature(slot, id)) > 0) { if ((a = Ask(slot, f, 1)) != null) raw = a[0]; }
            else if (f < 0) return null; // nobody there: don't wait for the other questions
            else if ((f = Feature(slot, id = 0x1000)) > 0) { if ((a = Ask(slot, f, 0)) != null) raw = a[0]; }
            else if ((f = Feature(slot, id = 0x1001)) > 0) { if ((a = Ask(slot, f, 0)) != null) raw = FromVoltage(a[0] << 8 | a[1]); }
            if (a == null) return null;
            var r = new Reading { Glyph = Generic, Raw = raw == 0 || raw > 100 ? -1 : raw, Charging = raw < 100 && LogitechCharging(id, a), At = DateTime.Now }; // 0: unknown
            int n = Feature(slot, 0x0005);
            if (n <= 0) return r;
            var type = Ask(slot, n, 2);
            if (type != null) r.Glyph = type[0] == 0 ? Keyboard : type[0] == 3 ? Mouse : type[0] == 8 ? Headset : Generic;
            var count = Ask(slot, n, 0);
            var name = "";
            while (count != null && name.Length < count[0])
            {
                var part = Ask(slot, n, 1, (byte)name.Length);
                if (part == null) break;
                name += Encoding.ASCII.GetString(part, 0, Math.Min(16, count[0] - name.Length));
            }
            name = name.Trim('\0', ' ');
            if (name != "") r.Name = name;
            return r;
        }

        // Index of a feature on this device; 0: not supported, -1: no answer.
        int Feature(byte slot, int id)
        {
            var a = Ask(slot, 0, 0, (byte)(id >> 8), (byte)id);
            return a == null ? -1 : a[0];
        }

        byte[] Ask(byte slot, int feature, int function, byte p0 = 0, byte p1 = 0)
        {
            var q = new byte[20];
            q[0] = 0x11; q[1] = slot; q[2] = (byte)feature; q[3] = (byte)(function << 4 | SoftwareId); q[4] = p0; q[5] = p1;
            s.Write(q, 0, 20);
            s.Flush();
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (pending == null) pending = s.ReadAsync(input, 0, 20);
                int left = 500 - (int)clock.ElapsedMilliseconds;
                try { if (left <= 0 || !pending.Wait(left)) return null; } // the unfinished read serves the next question
                catch (AggregateException e) { throw new IOException("HID read failed", e); }
                var a = (byte[])input.Clone();
                pending = null;
                if (a[0] != 0x11 || a[1] != slot) continue;
                if (a[2] == 0xFF && a[3] == q[2] && a[4] == q[3]) return null; // error reply
                if (a[2] != q[2] || a[3] != q[3]) continue;
                var result = new byte[16];
                Array.Copy(a, 4, result, 0, 16);
                return result;
            }
        }
    }

    // ---------- UI ----------

    static string Fingerprint(List<Reading> readings)
    {
        var s = new StringBuilder();
        foreach (var r in readings) s.Append(r.Id).Append('|').Append(r.Name).Append('|').Append(r.Glyph).Append(r.Raw).Append(r.Charging).Append('|').Append(r.At.Ticks).Append('\n');
        return s.ToString();
    }

    static void Refresh()
    {
        drawnLicence = licence;
        bool expired = drawnLicence.State == Entitlement.Expired;
        var readings = Read();
        drawnReadings = Fingerprint(readings);
        if (expired) readings.Clear();
        readings.Sort((a, b) => a.Raw < 0 != b.Raw < 0 ? (a.Raw < 0 ? 1 : -1) : a.Glyph.CompareTo(b.Glyph)); // no level: last
        bool light = LightTaskbar();
        uint fg = light ? 0x000000u : 0xFFFFFFu, green = light ? 0x0E7A0Du : 0x6CCB5Fu;
        var text = new StringBuilder();
        items = new List<Item>();
        foreach (var r in readings)
        {
            if (text.Length > 0) text.Append("\r\n");
            text.AppendFormat("{0}: {1}", r.Name, r.Level);
            if (r.Charging) text.Append(", charging");
            if (r.Raw < 0) continue; // tooltip only
            bool low = r.Raw <= LowPercent && !r.Charging;
            items.Add(new Item { R = r, Text = r.Level + (low ? "!" : ""), Color = low ? 0xFF4500u : r.Charging ? green : fg });
            if (low) text.Append(", LOW");
            if (r.At != default(DateTime)) text.AppendFormat(", reported {0:HH:mm}", r.At);
        }
        // Nothing reports a level: one plain icon, so there is still something to hover.
        // The Store build shows it even with no device: opening an app from Start must visibly do something.
        if (items.Count == 0 && (readings.Count > 0 || packaged)) items.Add(new Item { R = new Reading { Glyph = Generic }, Text = "", Color = fg });
        status = expired ? "Your free trial has ended" : text.Length == 0 ? "No devices connected" : text.ToString();
        if (drawnLicence.State == Entitlement.Trial && drawnLicence.End.Year < 9999) status += "\r\nFree trial: " + TimeLeft(drawnLicence.End - DateTimeOffset.Now) + " left";
        var ti = Tool(status);
        SendMessageW(tip, TTM_UPDATETIPTEXTW, IntPtr.Zero, ref ti);
        drawnH = -1;
        Reposition();
    }

    static void Hook()
    {
        if (moveHook != IntPtr.Zero) UnhookWinEvent(moveHook);
        tray = FindWindowW("Shell_TrayWnd", null);
        notify = FindWindowExW(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        uint pid;
        GetWindowThreadProcessId(tray, out pid);
        // Event-driven instead of polling: follow the tray when it resizes.
        moveHook = tray == IntPtr.Zero ? IntPtr.Zero : SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, winEvent, pid, 0, 0);
        // A child of the taskbar, so Windows shows, hides and stacks the two together, also over a fullscreen game.
        // Windows destroys it when Explorer ends; hwnd survives that and hears of the new taskbar.
        if (IsWindow(bar)) DestroyWindow(bar);
        shown = false;
        bar = tray == IntPtr.Zero ? IntPtr.Zero : CreateWindowExW(WS_EX_LAYERED | WS_EX_NOACTIVATE, "BtBattery", null, WS_CHILD | WS_CLIPSIBLINGS, 0, 0, 0, 0, tray, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        var ti = Tool(" ");
        if (bar != IntPtr.Zero) SendMessageW(tip, TTM_ADDTOOLW, IntPtr.Zero, ref ti);
    }

    static void OnWinEvent(IntPtr hook, uint ev, IntPtr w, int obj, int child, uint thread, uint time)
    {
        if (obj == 0 && (w == tray || w == notify)) Reposition();
    }

    static volatile int widgets; // from the left edge of the Widgets (weather) button to the tray; 0: not between us and the tray
    static volatile int apps = int.MaxValue; // right edge of the last app icon left of us, in screen pixels; 0: unknown; at start no room until we know
    static int placedWidgets, placedApps;

    // Windows 11 puts that button next to the tray when the taskbar is left-aligned. It has no window of its own, only UI
    // Automation knows where it is. The same goes for the app icons, which we must not cover. Own thread: this asks Explorer, which may be slow to answer.
    static void WatchWidgets()
    {
        IUIAutomation automation = null;
        IUIAutomationElement button = null;
        object isWidgets = null, isOther = null;
        while (true)
        {
            int found = 0, last = 0;
            try
            {
                RECT tb, n;
                if (automation == null)
                {
                    automation = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e")));
                    isWidgets = automation.CreatePropertyCondition(30011, "WidgetsButton"); // AutomationId
                    // The other buttons. Filtered by Windows: we never read their ids, which can name an app (see PRIVACY.md).
                    isOther = automation.CreateAndCondition(automation.CreatePropertyCondition(30003, 50000), automation.CreateNotCondition(isWidgets)); // ControlType, Button
                }
                if (GetWindowRect(tray, out tb) && GetWindowRect(notify, out n))
                {
                    var bar = automation.ElementFromHandle(tray);
                    if (button == null) button = bar.FindFirst(4, isWidgets); // descendants
                    if (button != null)
                    {
                        var r = (double[])button.GetCurrentPropertyValue(30001); // BoundingRectangle: left, top, width, height
                        if (r[2] > 0 && r[0] > (tb.Left + tb.Right) / 2 && r[0] < n.Left) found = n.Left - (int)r[0];
                    }
                    // Every button counts, also Start, Search and the "..." of a full taskbar.
                    var all = bar.FindAll(4, isOther); // without the Widgets button: it may have moved since we measured it above
                    for (int i = 0; i < all.Length; i++)
                    {
                        var r = (double[])all.GetElement(i).GetCurrentPropertyValue(30001);
                        if (r[2] > 0 && r[0] < n.Left - found) last = Math.Max(last, (int)(r[0] + r[2]));
                    }
                }
            }
            catch (Exception) { button = null; } // widgets turned off, Explorer restarted or busy; only the position depends on this
            widgets = found; // the 1 s timer moves the window
            apps = last;
            Thread.Sleep(2000);
        }
    }

    // Windows 10 allows a taskbar on the left or right edge; there is no room for us there.
    static bool Vertical()
    {
        RECT tb;
        return GetWindowRect(tray, out tb) && tb.Bottom - tb.Top > tb.Right - tb.Left;
    }

    static bool ShouldShow(out RECT tb)
    {
        tb = new RECT();
        return items.Count > 0 && IsWindow(bar) && !Vertical() && GetWindowRect(tray, out tb);
    }

    static bool Fullscreen()
    {
        int state;
        return (GetWindowLongW(tray, -20) & WS_EX_TOPMOST) == 0 // GWL_EXSTYLE; the taskbar is not topmost behind a fullscreen app
            || SHQueryUserNotificationState(out state) == 0 && state >= 2 && state <= 4; // fullscreen/presentation
    }

    // ponytail: assumes a bottom taskbar on the primary monitor; other edges/monitors need their own placement.
    static void Reposition()
    {
        RECT tb, n;
        if (!ShouldShow(out tb))
        {
            if (shown) ShowWindow(bar, 0);
            shown = false;
            return;
        }
        int dpi = (int)GetDpiForWindow(tray), h = tb.Bottom - tb.Top;
        int right = notify != IntPtr.Zero && GetWindowRect(notify, out n) && n.Right > n.Left ? n.Left - (placedWidgets = widgets) : tb.Right - 300 * dpi / 96;
        right -= 4 * dpi / 96;
        placedApps = apps;
        int room = placedApps == 0 ? int.MaxValue : right - placedApps;
        if (h != drawnH || dpi != drawnDpi || fullWidth > room != small || small && room != drawnRoom) Draw(h, dpi, room);
        if (width > room)
        {
            if (shown) ShowWindow(bar, 0);
            shown = false; // so the 1 s timer keeps trying
            return;
        }
        SetWindowPos(bar, IntPtr.Zero, right - width - tb.Left, 0, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW); // on top of the taskbar's other children
        shown = true;
    }

    static unsafe void Draw(int h, int dpi, int room)
    {
        drawnH = h;
        drawnDpi = dpi;
        drawnRoom = room;
        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        // GDI snaps letters to whole pixels, which looks jagged. So draw everything Smooth times larger and scale it down below.
        const int Smooth = 4;
        int big = Smooth * dpi, bigH = Smooth * h;
        var iconFont = Font(dc, 16 * big / 96, "Segoe Fluent Icons", "Segoe MDL2 Assets");
        var textFont = Font(dc, 13 * big / 96, "Segoe UI Variable Text Semibold", "Segoe UI Semibold");
        int margin = 7 * big / 96, gap = 4 * big / 96, pad = 5 * big / 96, x = pad;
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
        width = fullWidth = (x + pad + Smooth - 1) / Smooth;
        small = fullWidth > room;
        int unit = Math.Min(big, bigH * 96 / 40); // the small version is 40 px high; a lower taskbar shrinks it
        int cell = 21 * unit / 96;
        var show = items;
        if (small)
        {
            SelectObject(dc, oldFont);
            DeleteObject(iconFont);
            DeleteObject(textFont);
            iconFont = Font(dc, 16 * unit / 96, "Segoe Fluent Icons", "Segoe MDL2 Assets");
            textFont = Font(dc, 11 * unit / 96, "Segoe UI Variable Text Semibold", "Segoe UI Semibold");
            pad = 5 * unit / 96;
            // Not even room for all of these: the lowest ones that fit, the rest is in the tooltip.
            show = new List<Item>(items);
            while (show.Count > 1 && (2 * pad + show.Count * cell + Smooth - 1) / Smooth > room)
            {
                int high = 0;
                for (int i = 1; i < show.Count; i++) if (show[i].R.Raw >= show[high].R.Raw) high = i;
                show.RemoveAt(high);
            }
            for (int i = 0; i < show.Count; i++)
            {
                show[i].X0 = pad + i * cell;
                show[i].X1 = show[i].X0 + cell;
            }
            width = (2 * pad + show.Count * cell + Smooth - 1) / Smooth;
        }
        int bigW = width * Smooth;

        // White text on black; its brightness then becomes per-pixel alpha, so it blends over any taskbar.
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = bigW, biHeight = -bigH, biPlanes = 1, biBitCount = 32 };
        IntPtr bits;
        var bmp = CreateDIBSection(dc, ref bmi, 0, out bits, IntPtr.Zero, 0);
        var oldBmp = SelectObject(dc, bmp);
        SetBkMode(dc, 1);
        SetTextColor(dc, 0xFFFFFF);
        for (int i = 0; i < show.Count; i++)
        {
            var it = show[i];
            SelectObject(dc, iconFont);
            if (small)
            {
                var icon = it.R.Glyph.ToString();
                SIZE s;
                GetTextExtentPoint32W(dc, icon, 1, out s);
                int left = it.X0 + (cell - s.cx) / 2, middle = bigH / 2 - (it.Text == "" ? 0 : 8 * unit / 96);
                TextOutW(dc, left, middle - s.cy / 2, icon, 1);
                if (it.R.Charging) DrawBolt(dc, left + s.cx, middle, unit);
                if (it.Text == "" || it.R.Text != null) continue; // a rough level: only the bar, a number would look exact
                SelectObject(dc, textFont);
                var number = it.R.Raw.ToString();
                GetTextExtentPoint32W(dc, number, number.Length, out s);
                TextOutW(dc, it.X0 + (cell - s.cx) / 2, bigH / 2 + 4 * unit / 96, number, number.Length);
                continue;
            }
            TextOutW(dc, it.X0 + margin, (bigH - sizes[2 * i].cy) / 2, it.R.Glyph.ToString(), 1);
            if (it.R.Charging) DrawBolt(dc, it.X0 + margin + sizes[2 * i].cx, bigH / 2, big);
            SelectObject(dc, textFont);
            var t = it.Text;
            TextOutW(dc, it.X0 + margin + sizes[2 * i].cx + gap, (bigH - sizes[2 * i + 1].cy) / 2, t, t.Length);
        }
        GdiFlush();
        var p = (uint*)bits;
        if (small)
            foreach (var it in show)
            {
                if (it.Text == "") continue;
                int left = it.X0 + (cell - 16 * unit / 96) / 2, length = 16 * unit / 96, top = bigH / 2 + 2 * unit / 96;
                for (int yy = top; yy < top + 3 * unit / 96; yy++)
                    for (int xx = 0; xx < length; xx++) p[yy * bigW + left + xx] = xx * 100 < it.R.Raw * length ? 0xFFFFFFu : 0x606060u; // grey: the empty part
            }
        // A see-through capsule behind the text keeps it readable when a tool makes the taskbar transparent, whatever the wallpaper.
        double tall = Math.Min(h, (small ? 40 : 28) * dpi / 96) / 2.0, radius = Math.Min(tall, 14 * dpi / 96), line = dpi / 96.0;
        double back = LightTaskbar() ? 255 : 0;
        // The result goes into the top left corner of the same bitmap: each pixel lands where the large picture was already read.
        for (int yy = 0; yy < h; yy++)
            for (int xx = 0, i = 0; xx < width; xx++)
            {
                if (xx * Smooth >= show[i].X1 && i < show.Count - 1) i++;
                uint sum = 0, color = show[i].Color;
                for (int sy = 0; sy < Smooth; sy++)
                    for (int sx = 0; sx < Smooth; sx++) sum += p[(yy * Smooth + sy) * bigW + xx * Smooth + sx] & 0xFF; // grey: any channel will do
                double text = sum / (255.0 * Smooth * Smooth);
                double dx = Math.Max(0, Math.Abs(xx + 0.5 - width / 2.0) - width / 2.0 + radius), dy = Math.Max(0, Math.Abs(yy + 0.5 - h / 2.0) - tall + radius);
                double depth = radius - Math.Sqrt(dx * dx + dy * dy) + 0.5; // how far inside the capsule's edge
                double inside = Math.Max(0, Math.Min(1, depth)), border = 0.18 * (inside - Math.Max(0, Math.Min(1, depth - line)));
                double pill = PillAlpha / 255.0 * inside * (1 - border);
                double under = (back * pill + (255 - back) * border) * (1 - text), alpha = 255 * (text + (pill + border) * (1 - text));
                // Alpha 1 instead of 0 keeps the empty area clickable for the right-click menu.
                p[yy * bigW + xx] = Math.Max((uint)alpha, 1) << 24 | (uint)(((color >> 16) & 0xFF) * text + under) << 16
                    | (uint)(((color >> 8) & 0xFF) * text + under) << 8 | (uint)((color & 0xFF) * text + under);
            }
        var size = new SIZE { cx = width, cy = h };
        var src = new POINT();
        var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = 1 };
        UpdateLayeredWindow(bar, screen, IntPtr.Zero, ref size, dc, ref src, 0, ref blend, 2);

        SelectObject(dc, oldBmp);
        SelectObject(dc, oldFont);
        DeleteObject(bmp);
        DeleteObject(iconFont);
        DeleteObject(textFont);
        DeleteDC(dc);
        ReleaseDC(IntPtr.Zero, screen);
    }

    // A bolt on the lower right corner of the icon, with a gap cut out around it. The fonts' own bolts are too thin at this size.
    static void DrawBolt(IntPtr dc, int right, int middle, int dpi)
    {
        var shape = new[] { 42, 0, 0, 58, 30, 58, 23, 100, 68, 40, 38, 40, 53, 0 }; // x, y in % of the height
        var p = new POINT[shape.Length / 2];
        for (int i = 0; i < p.Length; i++)
            p[i] = new POINT { X = right + (shape[2 * i] - 55) * dpi / 960, Y = middle + (shape[2 * i + 1] - 5) * dpi / 960 }; // 10 px high
        var gap = CreatePen(0, 7 * dpi / 192, 0); // black: nothing drawn
        var oldBrush = SelectObject(dc, GetStockObject(0)); // WHITE_BRUSH
        var oldPen = SelectObject(dc, gap);
        Polygon(dc, p, p.Length);
        SelectObject(dc, GetStockObject(6)); // WHITE_PEN
        Polygon(dc, p, p.Length);
        SelectObject(dc, oldPen);
        SelectObject(dc, oldBrush);
        DeleteObject(gap);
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
                    // The Widgets button and the app icons move without any event we hook.
                    RECT tb;
                    if (ShouldShow(out tb) != shown || shown && (widgets != placedWidgets || apps != placedApps)) Reposition();
                    if (licence != drawnLicence) Refresh();
                    // Never over a fullscreen game or presentation.
                    if (licence.State != Entitlement.Expired) trialEndTold = false;
                    else if (shown && !trialEndTold && !aboutOpen && !Fullscreen()) TrialEnded();
                    return IntPtr.Zero;
                }
                if (w == (IntPtr)5) { StartUpdate(); return IntPtr.Zero; }
                // Same reason: between full refreshes, redraw only when a reading changed.
                if (w == (IntPtr)4 && Fingerprint(Read()) == drawnReadings) return IntPtr.Zero;
                if (w == (IntPtr)2) { KillTimer(h, w); directWake.Set(); }
                if (!IsWindow(bar)) Hook();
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
                if (h == hwnd) PostQuitMessage(0); // not when Explorer takes the bar down
                return IntPtr.Zero;
        }
        if (msg == aboutMessage && msg != 0) { About(false); return IntPtr.Zero; }
        if (msg == taskbarCreated) { Hook(); Refresh(); return IntPtr.Zero; }
        return DefWindowProcW(h, msg, w, l);
    }

    static void Menu()
    {
        var m = CreatePopupMenu();
        AppendMenuW(m, 0, (IntPtr)1, "Refresh now");
        if (licence.State == Entitlement.Trial || licence.State == Entitlement.Expired) AppendMenuW(m, 0, (IntPtr)4, "Buy " + AppName + "...");
        AppendMenuW(m, 0, (IntPtr)2, packaged ? "Startup settings..." : "Exit and don't start with Windows");
        AppendMenuW(m, 0, (IntPtr)3, "Exit");
        POINT pt;
        GetCursorPos(out pt);
        SetForegroundWindow(hwnd);
        int cmd = TrackPopupMenu(m, 0x100 | 0x2, pt.X, pt.Y, 0, hwnd, IntPtr.Zero); // TPM_RETURNCMD | TPM_RIGHTBUTTON
        DestroyMenu(m);
        if (cmd == 1) { directWake.Set(); Refresh(); }
        if (cmd == 2 && packaged) { OpenUri(StartupPage); return; }
        if (cmd == 4) { OpenStorePage(); return; }
        if (cmd == 2) SetStartup(false, null);
        if (cmd >= 2) DestroyWindow(hwnd);
    }

    // ---------- Store licence (Store version only) ----------

    enum Entitlement { Unknown, Full, Trial, Expired }
    class Licence { public Entitlement State; public DateTimeOffset End = DateTimeOffset.MaxValue; public string StoreId; } // End: of the trial
    static volatile Licence licence = new Licence();
    static Licence drawnLicence;
    static bool trialEndTold;
    static readonly AutoResetEvent licenceWake = new AutoResetEvent(false);

    // Windows refuses to start an app whose trial is over, but this one runs for weeks: it has to notice by itself.
    // Only an end date that has passed locks. Without a licence (seen with a package not from the Store) Windows answers
    // "inactive trial until the year 9999": that is Unknown, and a licensing hiccup must not hit someone who paid.
    static Entitlement Judge(bool active, bool trial, DateTimeOffset end, DateTimeOffset now)
    {
        if (active && !trial) return Entitlement.Full;
        if (end <= now) return Entitlement.Expired;
        return active ? Entitlement.Trial : Entitlement.Unknown;
    }

    // The end of the trial, given the one known so far: an answer without a real date doesn't erase it, a purchase does.
    static DateTimeOffset TrialEnd(bool active, bool trial, DateTimeOffset expires, DateTimeOffset known)
    {
        if (active && !trial) return DateTimeOffset.MaxValue;
        return trial && expires.Year < 9999 ? expires : known;
    }

    static void WatchLicence()
    {
        bool active = false, trial = false;
        DateTimeOffset end = DateTimeOffset.MaxValue, expires = end;
        string id = null;
        while (true)
        {
            try { QueryLicence(ref active, ref trial, ref expires, ref id); }
            catch (Exception) { } // keep what we knew; a known end date still counts
            end = TrialEnd(active, trial, expires, end);
            var now = DateTimeOffset.Now;
            var state = Judge(active, trial, end, now);
            if (state != licence.State || end != licence.End || id != licence.StoreId) licence = new Licence { State = state, End = end, StoreId = id };
            // The event below reports a purchase; the wait is for the trial's end, and a fallback.
            double wait = state == Entitlement.Expired ? 60000 : 3600000;
            if (state == Entitlement.Trial) wait = Math.Min(wait, Math.Max(1000, (end - now).TotalMilliseconds + 1000));
            licenceWake.WaitOne((int)wait);
        }
    }

    static object store; // keeps the StoreContext, and with it the event, alive

    // The only code that touches Windows Runtime types, so the plain exe never loads them.
    static void QueryLicence(ref bool active, ref bool trial, ref DateTimeOffset expires, ref string id)
    {
        var context = (Windows.Services.Store.StoreContext)store;
        if (context == null)
        {
            context = Windows.Services.Store.StoreContext.GetDefault();
            ((IInitializeWithWindow)(object)context).Initialize(hwnd); // required for desktop apps
            context.OfflineLicensesChanged += (s, e) => licenceWake.Set();
            store = context;
        }
        var ask = context.GetAppLicenseAsync();
        for (int i = 0; ask.Status == Windows.Foundation.AsyncStatus.Started; i++)
        {
            if (i == 300) { ask.Cancel(); throw new TimeoutException(); }
            Thread.Sleep(100);
        }
        var l = ask.GetResults();
        active = l.IsActive;
        trial = l.IsTrial;
        expires = l.ExpirationDate;
        if (!string.IsNullOrEmpty(l.SkuStoreId)) id = l.SkuStoreId.Split('/')[0];
    }

    static string TimeLeft(TimeSpan t)
    {
        int n = Math.Max(1, (int)Math.Ceiling(t.TotalHours < 24 ? t.TotalHours : t.TotalDays));
        return n + (t.TotalHours < 24 ? " hour" : " day") + (n == 1 ? "" : "s");
    }

    static void TrialEnded()
    {
        aboutOpen = trialEndTold = true;
        int answer = MessageBoxW(IntPtr.Zero, "Your free trial of " + AppName + " has ended.\r\n\r\nDo you want to buy it in the Microsoft Store? Battery levels come back by themselves after the purchase.\r\n\r\nChoose No to close the app.",
            AppName, 0x40 | 0x4 | 0x10000 | 0x40000); // information, Yes/No, foreground, topmost
        aboutOpen = false;
        if (answer == 6) OpenStorePage();
        else if (licence.State == Entitlement.Expired) DestroyWindow(hwnd); // unless bought meanwhile
    }

    static void OpenStorePage()
    {
        var id = licence.StoreId;
        var family = new StringBuilder(256);
        int len = family.Capacity;
        if (id == null && GetCurrentPackageFamilyName(ref len, family) != 0) return;
        OpenUri("ms-windows-store://pdp/?" + (id != null ? "ProductId=" + id : "PFN=" + family));
    }

    static void OpenUri(string uri)
    {
        try { Process.Start(uri); }
        catch (System.ComponentModel.Win32Exception) { } // blocked by policy
    }

    // Also the way to the levels for keyboard and screen reader users: open the app again from Start.
    static void About(bool offerStartup)
    {
        if (aboutOpen) return;
        if (licence.State == Entitlement.Expired) { TrialEnded(); return; }
        aboutOpen = true;
        var text = Vertical() ? AppName + " needs the taskbar at the bottom of the screen. Move it there to see the battery levels."
            : AppName + " shows battery levels on the taskbar of your main display, left of the tray.\r\n\r\nHover over them for details. Right-click for the menu. If app icons fill the taskbar, the levels hide until there is room.";
        const uint Info = 0x40, YesNo = 0x4, DefaultNo = 0x100, Foreground = 0x10000, TopMost = 0x40000;
        if (offerStartup)
        {
            text += "\r\n\r\nFrom now on " + AppName + " starts with Windows, unless you turn that off in Startup settings. Open Startup settings now?";
            if (MessageBoxW(IntPtr.Zero, text, AppName, Info | YesNo | DefaultNo | Foreground | TopMost) == 6) OpenUri(StartupPage);
        }
        else MessageBoxW(IntPtr.Zero, status + "\r\n\r\n" + text, AppName, Info | Foreground | TopMost);
        aboutOpen = false;
    }

    const string StartupPage = "ms-settings:startupapps";

    // Store version only: the key is private to the package and goes away with it.
    static bool FirstRun()
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\BtBattery"))
            {
                if (k.GetValue("Welcomed") != null) return false;
                k.SetValue("Welcomed", 1);
                return true;
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        catch (IOException) { }
        return false;
    }

    static bool IsPackaged()
    {
        int len = 0;
        return GetCurrentPackageFullName(ref len, null) != 15700; // APPMODEL_ERROR_NO_PACKAGE
    }

    static void SetStartup(bool on, string exe)
    {
        if (packaged) return; // Run-key writes are private to the package; store/AppxManifest.xml declares a startup task instead
        // Policy may lock the Run key; showing batteries matters more than autostart.
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                if (on) k.SetValue("BtBattery", "\"" + exe + "\"");
                else k.DeleteValue("BtBattery", false);
        }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        catch (IOException) { }
    }

    static bool StartsWithWindows()
    {
        return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", "BtBattery", null) != null;
    }

    static bool LightTaskbar()
    {
        var v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
        return v is int && (int)v == 1;
    }

    static TOOLINFO Tool(string text)
    {
        var t = new TOOLINFO { uFlags = 0x1 | 0x10, hwnd = bar, uId = bar, lpszText = text }; // TTF_IDISHWND | TTF_SUBCLASS
        t.cbSize = (uint)Marshal.SizeOf(t);
        return t;
    }

    // ---------- Win32 ----------

    const int HIDP_SUCCESS = 0x110000;
    const uint WS_POPUP = 0x80000000, WS_CHILD = 0x40000000, WS_CLIPSIBLINGS = 0x4000000, TTS_ALWAYSTIP = 0x1, TTS_NOPREFIX = 0x2;
    const uint WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
    const uint WM_DESTROY = 0x2, WM_SETTINGCHANGE = 0x1A, WM_MOUSEACTIVATE = 0x21, WM_DISPLAYCHANGE = 0x7E, WM_TIMER = 0x113,
        WM_RBUTTONUP = 0x205, WM_DEVICECHANGE = 0x219, WM_DPICHANGED = 0x2E0;
    const uint TTM_SETMAXTIPWIDTH = 0x418, TTM_ADDTOOLW = 0x432, TTM_UPDATETIPTEXTW = 0x439;
    const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

    [ComImport, Guid("3E68D4BD-7135-4D10-8018-9FB6D9F33FA1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IInitializeWithWindow { void Initialize(IntPtr hwnd); }

    // Windows' own UI Automation; the .NET one loads WPF, 10 MB and more. The order of the methods is the interface: _x are unused ones.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        void _1(); void _2(); void _3();
        IUIAutomationElement ElementFromHandle(IntPtr hwnd);
        void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void _12();
        void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20();
        [return: MarshalAs(UnmanagedType.IUnknown)] object CreatePropertyCondition(int property, object value);
        void _22();
        [return: MarshalAs(UnmanagedType.IUnknown)] object CreateAndCondition([MarshalAs(UnmanagedType.IUnknown)] object a, [MarshalAs(UnmanagedType.IUnknown)] object b);
        void _24(); void _25(); void _26(); void _27(); void _28();
        [return: MarshalAs(UnmanagedType.IUnknown)] object CreateNotCondition([MarshalAs(UnmanagedType.IUnknown)] object condition);
    }
    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void _1(); void _2();
        IUIAutomationElement FindFirst(int scope, [MarshalAs(UnmanagedType.IUnknown)] object condition);
        IUIAutomationElementArray FindAll(int scope, [MarshalAs(UnmanagedType.IUnknown)] object condition);
        void _5(); void _6(); void _7();
        object GetCurrentPropertyValue(int property);
    }
    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElementArray
    {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    delegate IntPtr WndProcFn(IntPtr h, uint msg, IntPtr w, IntPtr l);
    delegate void WinEventFn(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }
    struct HIDD_ATTRIBUTES { public int Size; public ushort Vendor, Product, Version; }
    struct XINPUT_BATTERY { public byte Type, Level; }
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
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid cls, string id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid cls, string id, byte[] buffer, int len, int flags);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out int parent, int dev, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(int dev, StringBuilder id, int len, int flags);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] report, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] report, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] report, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] name, int len);
    [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, [Out] byte[] caps, ref ushort count, IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out int value, IntPtr data, byte[] report, int len);
    [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int user, byte devType, out XINPUT_BATTERY info);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, [Out] ushort[] caps);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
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
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int i);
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr m, uint flags, IntPtr id, string text);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(IntPtr m, uint flags, int x, int y, int reserved, IntPtr h, IntPtr rect);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr m);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("comctl32.dll")] static extern bool InitCommonControlsEx(ref INITCOMMONCONTROLSEX icc);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFamilyName(ref int len, StringBuilder name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFullName(ref int len, StringBuilder name);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern int GetFileType(IntPtr h);

    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    [DllImport("gdi32.dll")] static extern IntPtr CreatePen(int style, int width, uint color);
    [DllImport("gdi32.dll")] static extern bool Polygon(IntPtr dc, POINT[] points, int count);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetTextFaceW(IntPtr dc, int n, StringBuilder face);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetTextExtentPoint32W(IntPtr dc, string s, int n, out SIZE size);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool TextOutW(IntPtr dc, int x, int y, string s, int n);
    [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
}
