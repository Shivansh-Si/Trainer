using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BCTrainer
{
    // ------------------------------------------------------------------ native
    static class N
    {
        public const uint ACCESS = 0x1C38; // VM_OPERATION|VM_READ|VM_WRITE|QUERY_INFORMATION|SUSPEND_RESUME|QUERY_LIMITED

        [StructLayout(LayoutKind.Sequential)]
        public struct MODULEINFO { public IntPtr BaseOfDll; public uint SizeOfImage; public IntPtr EntryPoint; }

        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr h, out uint code);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool IsWow64Process(IntPtr h, out bool wow64);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, IntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, IntPtr size, uint newProt, out uint oldProt);
        [DllImport("kernel32.dll")] public static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, IntPtr size);
        [DllImport("kernel32.dll")] public static extern bool Beep(uint freq, uint ms);
        [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr h);
        [DllImport("psapi.dll", SetLastError = true)] public static extern bool EnumProcessModulesEx(IntPtr h, IntPtr[] mods, int cb, out int needed, uint filter);
        [DllImport("psapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern int GetModuleFileNameEx(IntPtr h, IntPtr mod, StringBuilder sb, int size);
        [DllImport("psapi.dll", SetLastError = true)] public static extern bool GetModuleInformation(IntPtr h, IntPtr mod, out MODULEINFO mi, int cb);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int len, out int ret);

        public static bool IsElevated(IntPtr process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, 0x8, out token)) return false;
            try
            {
                int elevated; int ret;
                if (!GetTokenInformation(token, 20, out elevated, 4, out ret)) return false;
                return elevated != 0;
            }
            finally { CloseHandle(token); }
        }

        public static bool KeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        public static void BeepAsync(uint freq, uint ms)
        {
            if (!Cfg.BeepOn) return;
            ThreadPool.QueueUserWorkItem(delegate(object o) { try { Beep(freq, ms); } catch { } });
        }

        public static void Popup(string text, bool error)
        {
            try
            {
                // MB_TOPMOST | MB_SETFOREGROUND so it shows above a full-screen game
                uint flags = 0x50000u | (error ? 0x10u : 0x40u);
                MessageBoxW(IntPtr.Zero, text, "Belmont's Curse trainer", flags);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ logging
    static class Log
    {
        static readonly object Gate = new object();
        static string path;

        public static void Init(string dir)
        {
            path = Path.Combine(dir, "trainer.log");
            try
            {
                FileInfo fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 512 * 1024) File.Delete(path);
            }
            catch { }
            Write("INFO", "---- trainer started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ----", ConsoleColor.DarkGray, false);
        }
        public static void Info(string m) { Write("INFO", m, ConsoleColor.Gray, true); }
        public static void Ok(string m) { Write("OK", m, ConsoleColor.Green, true); }
        public static void Warn(string m) { Write("WARN", m, ConsoleColor.Yellow, true); }
        public static void Error(string m) { Write("ERROR", m, ConsoleColor.Red, true); }

        static void Write(string level, string m, ConsoleColor color, bool console)
        {
            lock (Gate)
            {
                string line = DateTime.Now.ToString("HH:mm:ss") + " [" + level + "] " + m;
                try { File.AppendAllText(path, line + Environment.NewLine); } catch { }
                if (console)
                {
                    try { Console.ForegroundColor = color; Console.WriteLine(line); Console.ResetColor(); } catch { }
                }
            }
        }
    }

    // ------------------------------------------------------------------ config
    static class Cfg
    {
        public static bool OnlyWhenFocused = true;
        public static bool BeepOn = true;
        public static string GamePath = "";
        public static string ProcessNames = "";
        public static string IniPath;
        public static Dictionary<string, string> Hot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static readonly string[] ActionIds = new string[] {
            "health", "invincibility", "mana", "potions", "jumps", "maxdamage", "mercy", "alloff", "quit" };

        const string DefaultIni =
@"# Belmont's Curse trainer settings. Lines starting with # are comments.
# Delete this file to get a fresh copy with the defaults.

[general]
# true = hotkeys only react while the game window is the active window
only_when_game_focused=true
# beeps when a cheat turns on (high), off (low) or fails (buzz)
beep=true
# full path to the game exe, only needed for --launch if the trainer is not in the game folder
game_path=
# extra process names to treat as the game, comma separated, without .exe (optional)
process_names=

[hotkeys]
# Format: modifiers+key. Modifiers: Ctrl, Alt, Shift. Keys: A-Z, 0-9, F1-F24,
# NumPad0-NumPad9, Insert, Delete, Home, End, PageUp, PageDown, Space, Tab, etc.
# Several alternatives can be separated by commas, e.g.  health=Ctrl+Shift+1, F1
# Leave a value empty to disable that action.
health=Ctrl+Shift+1
invincibility=Ctrl+Shift+2
mana=Ctrl+Shift+3
potions=Ctrl+Shift+4
jumps=Ctrl+Shift+5
maxdamage=Ctrl+Shift+6
mercy=Ctrl+Shift+7
alloff=Ctrl+Shift+8
quit=Ctrl+Shift+0
";

        public static void Load(string dir)
        {
            IniPath = Path.Combine(dir, "trainer.ini");
            try
            {
                if (!File.Exists(IniPath)) File.WriteAllText(IniPath, DefaultIni);
            }
            catch (Exception ex) { Log.Warn("could not create trainer.ini: " + ex.Message); }

            string[] lines = DefaultIni.Replace("\r", "").Split('\n');
            try { if (File.Exists(IniPath)) lines = File.ReadAllLines(IniPath); }
            catch (Exception ex) { Log.Warn("could not read trainer.ini, using defaults: " + ex.Message); }

            Hot.Clear();
            Dictionary<string, string> defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string l in DefaultIni.Replace("\r", "").Split('\n'))
            {
                string[] kv = SplitKv(l);
                if (kv != null) defaults[kv[0]] = kv[1];
            }
            foreach (string id in ActionIds) { string dv; if (defaults.TryGetValue(id, out dv)) Hot[id] = dv; }

            foreach (string l in lines)
            {
                string[] kv = SplitKv(l);
                if (kv == null) continue;
                string k = kv[0].ToLowerInvariant(); string v = kv[1];
                if (k == "only_when_game_focused") OnlyWhenFocused = !(v.ToLowerInvariant() == "false" || v == "0");
                else if (k == "beep") BeepOn = !(v.ToLowerInvariant() == "false" || v == "0");
                else if (k == "game_path") GamePath = v;
                else if (k == "process_names") ProcessNames = v;
                else if (Array.IndexOf(ActionIds, k) >= 0) Hot[k] = v;
            }
        }

        static string[] SplitKv(string line)
        {
            string t = line.Trim();
            if (t.Length == 0 || t[0] == '#' || t[0] == ';' || t[0] == '[') return null;
            int eq = t.IndexOf('=');
            if (eq <= 0) return null;
            return new string[] { t.Substring(0, eq).Trim(), t.Substring(eq + 1).Trim() };
        }
    }

    // ------------------------------------------------------------------ hotkeys
    class Binding
    {
        public string Action;
        public string Text;
        public int Vk;
        public bool Ctrl, Alt, Shift;
        public bool Prev;
    }

    static class KeyNames
    {
        public static bool TryParseKey(string name, out int vk)
        {
            vk = 0;
            string u = name.Trim().ToUpperInvariant();
            if (u.Length == 0) return false;
            if (u.Length == 1)
            {
                char c = u[0];
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) { vk = c; return true; }
                switch (c)
                {
                    case '-': vk = 0xBD; return true;
                    case '=': vk = 0xBB; return true;
                    case ',': vk = 0xBC; return true;
                    case '.': vk = 0xBE; return true;
                    case ';': vk = 0xBA; return true;
                    case '/': vk = 0xBF; return true;
                    case '[': vk = 0xDB; return true;
                    case ']': vk = 0xDD; return true;
                    case '\\': vk = 0xDC; return true;
                    case '`': vk = 0xC0; return true;
                }
            }
            int n;
            if (u[0] == 'F' && int.TryParse(u.Substring(1), out n) && n >= 1 && n <= 24) { vk = 0x6F + n; return true; }
            if (u.StartsWith("NUMPAD") && int.TryParse(u.Substring(6), out n) && n >= 0 && n <= 9) { vk = 0x60 + n; return true; }
            switch (u)
            {
                case "INSERT": vk = 0x2D; return true;
                case "DELETE": vk = 0x2E; return true;
                case "HOME": vk = 0x24; return true;
                case "END": vk = 0x23; return true;
                case "PAGEUP": vk = 0x21; return true;
                case "PAGEDOWN": vk = 0x22; return true;
                case "UP": vk = 0x26; return true;
                case "DOWN": vk = 0x28; return true;
                case "LEFT": vk = 0x25; return true;
                case "RIGHT": vk = 0x27; return true;
                case "SPACE": vk = 0x20; return true;
                case "TAB": vk = 0x09; return true;
                case "BACKSPACE": vk = 0x08; return true;
                case "ENTER": vk = 0x0D; return true;
                case "ESCAPE": vk = 0x1B; return true;
                case "PAUSE": vk = 0x13; return true;
                case "SCROLLLOCK": vk = 0x91; return true;
                case "MINUS": vk = 0xBD; return true;
                case "PLUS": vk = 0xBB; return true;
                case "COMMA": vk = 0xBC; return true;
                case "PERIOD": vk = 0xBE; return true;
                case "BACKTICK": vk = 0xC0; return true;
            }
            return false;
        }

        public static string VkName(int vk)
        {
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk >= 0x60 && vk <= 0x69) return "NumPad" + (vk - 0x60);
            switch (vk)
            {
                case 0x10: return "Shift"; case 0x11: return "Ctrl"; case 0x12: return "Alt";
                case 0xA0: return "LShift"; case 0xA1: return "RShift"; case 0xA2: return "LCtrl";
                case 0xA3: return "RCtrl"; case 0xA4: return "LAlt"; case 0xA5: return "RAlt";
                case 0x5B: return "LWin"; case 0x5C: return "RWin";
                case 0x1B: return "Esc"; case 0x20: return "Space"; case 0x09: return "Tab"; case 0x0D: return "Enter";
                case 0x2D: return "Insert"; case 0x2E: return "Delete"; case 0x24: return "Home"; case 0x23: return "End";
                case 0x21: return "PageUp"; case 0x22: return "PageDown";
                case 0x01: return "MouseL"; case 0x02: return "MouseR"; case 0x04: return "MouseM";
            }
            return "0x" + vk.ToString("X2");
        }

        public static List<Binding> Parse(string action, string text, out string problem)
        {
            problem = null;
            List<Binding> list = new List<Binding>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (string alt in text.Split(','))
            {
                string t = alt.Trim();
                if (t.Length == 0) continue;
                Binding b = new Binding();
                b.Action = action; b.Text = t;
                bool haveKey = false; bool ok = true;
                foreach (string raw in t.Split('+'))
                {
                    string part = raw.Trim();
                    string pl = part.ToLowerInvariant();
                    if (pl == "ctrl" || pl == "control") b.Ctrl = true;
                    else if (pl == "alt") b.Alt = true;
                    else if (pl == "shift") b.Shift = true;
                    else
                    {
                        int vk;
                        if (haveKey || !TryParseKey(part, out vk)) { ok = false; break; }
                        b.Vk = vk; haveKey = true;
                    }
                }
                if (!ok || !haveKey) { problem = "cannot understand hotkey '" + t + "' for " + action; continue; }
                list.Add(b);
            }
            return list;
        }

        public static bool ChordDown(Binding b)
        {
            if (!N.KeyDown(b.Vk)) return false;
            if (N.KeyDown(0x11) != b.Ctrl) return false;
            if (N.KeyDown(0x12) != b.Alt) return false;
            if (N.KeyDown(0x10) != b.Shift) return false;
            return true;
        }
    }

    // ------------------------------------------------------------------ hooks
    class Hook
    {
        public string Name;
        public long Rva;
        public int Len;
        public byte[] Orig, Sig, Code;
        public string[] Fix;
        public int Req;
        public int Slot;
        public bool Installed, Written, SigOk;

        public Hook(string name, long rva, int len, string orig, string sig, string code, string[] fix, int req)
        {
            Name = name; Rva = rva; Len = len;
            Orig = FromHex(orig); Sig = FromHex(sig); Code = FromHex(code);
            Fix = fix; Req = req;
        }

        static byte[] FromHex(string s)
        {
            byte[] b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return b;
        }
    }

    class Cheat
    {
        public string Id;
        public string Name;
        public string[] HookNames;
        public bool On;
        public List<Binding> Keys = new List<Binding>();
        public Cheat(string id, string name, params string[] hooks) { Id = id; Name = name; HookNames = hooks; }
    }

    // ------------------------------------------------------------------ session (one attached game process)
    class Session
    {
        public Process Proc;
        public int Pid;
        public IntPtr H = IntPtr.Zero;
        public long GA, GASize;
        public string GAPath, GAMd5, ProfileName;
        public Hook[] Hooks;
        public List<Cheat> Cheats = new List<Cheat>();
        public List<Binding> Bindings = new List<Binding>();
        public bool QuitRequested;
        long cave;
        bool manual;

        public Session(Process p, bool manualMode)
        {
            Proc = p; Pid = p.Id; manual = manualMode;
            Cheats.Add(new Cheat("health", "Infinite Health", "health"));
            Cheats.Add(new Cheat("invincibility", "Invincibility", "fallRecovery", "invincibility", "harm", "traps"));
            Cheats.Add(new Cheat("mana", "Infinite Mana", "mana", "manaRefill"));
            Cheats.Add(new Cheat("potions", "Infinite Potions", "potions"));
            Cheats.Add(new Cheat("jumps", "Infinite Jumps", "jump1", "jump2"));
            Cheats.Add(new Cheat("maxdamage", "Max Damage", "maxDamage"));
            foreach (string id in Cfg.ActionIds)
            {
                string txt; Cfg.Hot.TryGetValue(id, out txt);
                string problem;
                List<Binding> bl = KeyNames.Parse(id, txt, out problem);
                if (problem != null) Log.Warn(problem);
                Bindings.AddRange(bl);
                foreach (Cheat c in Cheats) { if (c.Id == id) c.Keys = bl; }
            }
        }

        // ---- memory helpers
        public byte[] Read(long addr, int n)
        {
            byte[] buf = new byte[n];
            IntPtr got;
            if (!N.ReadProcessMemory(H, new IntPtr(addr), buf, new IntPtr(n), out got)) return null;
            if (got.ToInt64() != n) return null;
            return buf;
        }

        bool WriteRaw(long addr, byte[] data)
        {
            IntPtr w;
            if (!N.WriteProcessMemory(H, new IntPtr(addr), data, new IntPtr(data.Length), out w)) return false;
            return w.ToInt64() == data.Length;
        }

        bool WriteCode(long addr, byte[] data)
        {
            uint old;
            N.VirtualProtectEx(H, new IntPtr(addr), new IntPtr(data.Length), 0x40, out old);
            bool ok = WriteRaw(addr, data);
            uint tmp;
            N.VirtualProtectEx(H, new IntPtr(addr), new IntPtr(data.Length), old, out tmp);
            N.FlushInstructionCache(H, new IntPtr(addr), new IntPtr(data.Length));
            return ok;
        }

        static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) { if (a[i] != b[i]) return false; }
            return true;
        }

        public bool Alive()
        {
            uint code;
            if (!N.GetExitCodeProcess(H, out code)) return false;
            return code == 259; // STILL_ACTIVE
        }

        static string Md5Of(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] hash = MD5.Create().ComputeHash(fs);
                    StringBuilder sb = new StringBuilder();
                    foreach (byte b in hash) sb.Append(b.ToString("x2"));
                    return sb.ToString();
                }
            }
            catch (Exception ex) { return "unreadable (" + ex.Message + ")"; }
        }

        // ---- finding GameAssembly.dll in the game process
        bool FindGameAssembly(out string err)
        {
            err = null;
            IntPtr[] mods = new IntPtr[2048];
            int needed;
            if (N.EnumProcessModulesEx(H, mods, mods.Length * IntPtr.Size, out needed, 3))
            {
                int count = needed / IntPtr.Size;
                if (count > mods.Length) count = mods.Length;
                for (int i = 0; i < count; i++)
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int len = N.GetModuleFileNameEx(H, mods[i], sb, sb.Capacity);
                    if (len <= 0) continue;
                    string p = sb.ToString();
                    if (p.EndsWith("\\GameAssembly.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        N.MODULEINFO mi;
                        if (N.GetModuleInformation(H, mods[i], out mi, Marshal.SizeOf(typeof(N.MODULEINFO))))
                        {
                            GA = mi.BaseOfDll.ToInt64(); GASize = (long)mi.SizeOfImage; GAPath = p;
                            return true;
                        }
                    }
                }
                err = "not loaded yet (" + count + " modules seen)";
            }
            else
            {
                err = "EnumProcessModulesEx failed, Win32 error " + Marshal.GetLastWin32Error();
            }
            try
            {
                foreach (ProcessModule m in Proc.Modules)
                {
                    if (string.Equals(m.ModuleName, "GameAssembly.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        GA = m.BaseAddress.ToInt64(); GASize = (long)m.ModuleMemorySize; GAPath = m.FileName;
                        return true;
                    }
                }
            }
            catch (Exception ex) { err = err + "; Process.Modules: " + ex.Message; }
            return false;
        }

        // ---- attach: open process, find module, pick the matching hook profile
        public bool Init(out string failure, out bool needElevation)
        {
            failure = null; needElevation = false;
            H = N.OpenProcess(N.ACCESS, false, Pid);
            if (H == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                Log.Error("OpenProcess failed for pid " + Pid + ", Win32 error " + err + (err == 5 ? " (access denied)" : ""));
                if (err == 5) { needElevation = true; failure = "Windows denied access to the game process (it is probably running as administrator)."; }
                else failure = "Could not open the game process (Win32 error " + err + ").";
                return false;
            }
            bool wow;
            if (N.IsWow64Process(H, out wow) && wow)
            {
                failure = "The game process is 32-bit. This trainer only supports the 64-bit game.";
                return false;
            }
            Log.Info("Opened game process " + Pid + " (game elevated: " + N.IsElevated(H) + ", trainer elevated: " + N.IsElevated(N.GetCurrentProcess()) + ")");

            int timeoutSec = manual ? 45 : 180;
            DateTime end = DateTime.UtcNow.AddSeconds(timeoutSec);
            string lastErr = null;
            while (true)
            {
                if (!Alive()) { failure = "The game closed before the trainer could attach."; return false; }
                string e;
                if (FindGameAssembly(out e)) break;
                if (e != lastErr) { Log.Info("Waiting for GameAssembly.dll: " + e); lastErr = e; }
                if (DateTime.UtcNow > end)
                {
                    failure = "GameAssembly.dll was not found inside the game process after " + timeoutSec + " seconds. Last problem: " + e;
                    return false;
                }
                Thread.Sleep(500);
            }
            Thread.Sleep(1500); // let the loader finish

            GAMd5 = Md5Of(GAPath);
            Log.Info("GameAssembly.dll at 0x" + GA.ToString("X") + ", size 0x" + GASize.ToString("X") + ", MD5 " + GAMd5);

            int best = -1; int bestCount = -1; Hook[] bestHooks = null;
            for (int i = 0; i < Profiles.Count; i++)
            {
                Hook[] hs = Profiles.Build(i);
                int count = 0;
                foreach (Hook hk in hs)
                {
                    hk.SigOk = Same(Read(GA + hk.Rva, hk.Sig.Length), hk.Sig);
                    if (hk.SigOk) count++;
                }
                bool md5Match = string.Equals(Profiles.Md5[i], GAMd5, StringComparison.OrdinalIgnoreCase);
                Log.Info("Profile '" + Profiles.Names[i] + "': " + count + " of " + hs.Length + " hooks match" + (md5Match ? " (MD5 matches)" : ""));
                if (count > bestCount || (count == bestCount && md5Match)) { best = i; bestCount = count; bestHooks = hs; }
            }
            if (bestCount <= 0)
            {
                failure = "This GameAssembly.dll (MD5 " + GAMd5 + ") does not match any build the trainer knows, so nothing was patched. Send trainer.log to get support added for it.";
                return false;
            }
            Hooks = bestHooks; ProfileName = Profiles.Names[best];
            foreach (Hook hk in Hooks)
            {
                if (!hk.SigOk) Log.Warn("hook " + hk.Name + " does not match this build and is disabled");
            }
            return true;
        }

        public void ReportModules()
        {
            IntPtr[] mods = new IntPtr[2048];
            int needed;
            if (!N.EnumProcessModulesEx(H, mods, mods.Length * IntPtr.Size, out needed, 3)) { Log.Warn("module list unavailable"); return; }
            int count = needed / IntPtr.Size;
            Log.Info("process has " + count + " loaded modules; Unity-related ones:");
            for (int i = 0; i < count && i < mods.Length; i++)
            {
                StringBuilder sb = new StringBuilder(1024);
                if (N.GetModuleFileNameEx(H, mods[i], sb, sb.Capacity) <= 0) continue;
                string p = sb.ToString();
                string l = p.ToLowerInvariant();
                if (l.Contains("gameassembly") || l.Contains("unityplayer") || l.EndsWith(".exe")) Log.Info("   " + p);
            }
        }

        public void ReportHooks()
        {
            foreach (Hook hk in Hooks)
                Log.Info("   hook " + hk.Name.PadRight(14) + " site RVA 0x" + hk.Rva.ToString("X") + "  " + (hk.SigOk ? "verified" : "NOT matching"));
        }

        // ---- hooks
        Hook FindHook(string name)
        {
            foreach (Hook hk in Hooks) { if (hk.Name == name) return hk; }
            return null;
        }

        long AllocCave()
        {
            long size = 0x10000;
            long mask = ~0xFFFFL;
            long a = (GA - size) & mask;
            long lo = GA - 0x70000000L;
            while (a > lo && a > 0x10000)
            {
                IntPtr r = N.VirtualAllocEx(H, new IntPtr(a), new IntPtr(size), 0x3000, 0x40);
                if (r != IntPtr.Zero) return r.ToInt64();
                a -= 0x10000;
            }
            a = (GA + GASize + 0xFFFF) & mask;
            long hi = GA + GASize + 0x70000000L;
            while (a < hi)
            {
                IntPtr r = N.VirtualAllocEx(H, new IntPtr(a), new IntPtr(size), 0x3000, 0x40);
                if (r != IntPtr.Zero) return r.ToInt64();
                a += 0x10000;
            }
            return 0;
        }

        bool InstallHook(Hook hk, out string why)
        {
            why = null;
            if (hk.Installed) return true;
            if (!hk.SigOk) { why = "code does not match this game build"; return false; }
            long site = GA + hk.Rva;
            if (!Same(Read(site, hk.Len), hk.Orig)) { why = "original bytes not found at the patch site"; return false; }
            if (cave == 0) cave = AllocCave();
            if (cave == 0) { why = "no free memory within 2 GB of GameAssembly.dll"; return false; }
            long caveAddr = cave + hk.Slot * 0x800L;

            if (!hk.Written)
            {
                byte[] code = (byte[])hk.Code.Clone();
                foreach (string f in hk.Fix)
                {
                    string[] p = f.Split(':');
                    int off = Convert.ToInt32(p[1], 16);
                    long val;
                    if (p[0] == "R") val = site + hk.Len;
                    else val = GA + Convert.ToInt64(p[2], 16);
                    BitConverter.GetBytes(val).CopyTo(code, off);
                }
                if (!WriteRaw(caveAddr, code)) { why = "could not write the hook code into the game"; return false; }
                hk.Written = true;
            }

            long rel = caveAddr - (site + 5);
            if (rel > int.MaxValue || rel < int.MinValue) { why = "hook memory is out of jump range"; return false; }
            byte[] patch = new byte[hk.Len];
            patch[0] = 0xE9;
            BitConverter.GetBytes((int)rel).CopyTo(patch, 1);
            for (int i = 5; i < hk.Len; i++) patch[i] = 0x90;

            bool ok = false;
            N.NtSuspendProcess(H);
            try { ok = WriteCode(site, patch) && Same(Read(site, hk.Len), patch); }
            finally { N.NtResumeProcess(H); }
            if (!ok) { why = "writing the patch failed or did not verify"; return false; }
            hk.Installed = true;
            Log.Info("hook " + hk.Name + " installed");
            return true;
        }

        bool RemoveHook(Hook hk, out string why)
        {
            why = null;
            if (!hk.Installed) return true;
            if (hk.Req >= 0 && cave != 0)
            {
                byte[] rq = Read(cave + hk.Slot * 0x800L + hk.Req, 4);
                if (rq != null && BitConverter.ToInt32(rq, 0) == 2) { why = "Works of Mercy is still running, try again in a moment"; return false; }
            }
            long site = GA + hk.Rva;
            bool ok = false;
            N.NtSuspendProcess(H);
            try { ok = WriteCode(site, hk.Orig) && Same(Read(site, hk.Len), hk.Orig); }
            finally { N.NtResumeProcess(H); }
            if (!ok) { why = "could not restore the original code for " + hk.Name; return false; }
            hk.Installed = false;
            Log.Info("hook " + hk.Name + " removed");
            return true;
        }

        bool Available(Cheat c)
        {
            foreach (string n in c.HookNames)
            {
                Hook hk = FindHook(n);
                if (hk == null || !hk.SigOk) return false;
            }
            return true;
        }

        bool SetCheat(Cheat c, bool on, out string why)
        {
            why = null;
            if (on)
            {
                if (!Available(c)) { why = "not available on this game build"; return false; }
                List<Hook> done = new List<Hook>();
                foreach (string n in c.HookNames)
                {
                    Hook hk = FindHook(n);
                    string w;
                    if (InstallHook(hk, out w)) done.Add(hk);
                    else
                    {
                        why = n + ": " + w;
                        foreach (Hook d in done) { string x; RemoveHook(d, out x); }
                        return false;
                    }
                }
                c.On = true;
                return true;
            }
            foreach (string n in c.HookNames)
            {
                Hook hk = FindHook(n);
                string w;
                if (hk != null && !RemoveHook(hk, out w)) { why = n + ": " + w; return false; }
            }
            c.On = false;
            return true;
        }

        // ---- hotkey handling
        bool GameIsForeground()
        {
            uint fp;
            N.GetWindowThreadProcessId(N.GetForegroundWindow(), out fp);
            return fp == (uint)Pid;
        }

        void Toggle(Cheat c)
        {
            bool want = !c.On;
            string why;
            if (SetCheat(c, want, out why))
            {
                Log.Ok(c.Name + (want ? " ON" : " OFF"));
                N.BeepAsync(want ? 1200u : 600u, 120);
            }
            else
            {
                Log.Error(c.Name + " could not be turned " + (want ? "on" : "off") + ": " + why);
                N.BeepAsync(300, 400);
            }
        }

        void DoMercy()
        {
            Hook hk = FindHook("mercy");
            string why = null;
            if (hk == null || !hk.SigOk) { Log.Error("Works of Mercy is not available on this game build."); N.BeepAsync(300, 400); return; }
            if (!InstallHook(hk, out why)) { Log.Error("Works of Mercy failed: " + why); N.BeepAsync(300, 400); return; }
            long addr = cave + hk.Slot * 0x800L + hk.Req;
            byte[] rq = Read(addr, 4);
            int state = (rq == null) ? -1 : BitConverter.ToInt32(rq, 0);
            if (state != 0) { Log.Warn("Works of Mercy: previous request still pending (state " + state + "), keep playing a moment."); N.BeepAsync(300, 200); return; }
            if (!WriteRaw(addr, BitConverter.GetBytes(1))) { Log.Error("Works of Mercy: could not queue the request."); N.BeepAsync(300, 400); return; }
            Log.Ok("Works of Mercy queued; it runs on the next gameplay update.");
            N.BeepAsync(900, 150);
        }

        void AllOff()
        {
            foreach (Cheat c in Cheats)
            {
                if (!c.On) continue;
                string why;
                if (!SetCheat(c, false, out why)) Log.Error(c.Name + ": " + why);
            }
            Log.Ok("All cheats off.");
            N.BeepAsync(600, 200);
        }

        void OnAction(Binding b)
        {
            Log.Info("Hotkey " + b.Text + " -> " + b.Action);
            if (b.Action == "alloff") { AllOff(); PrintStatus(); return; }
            if (b.Action == "quit") { QuitRequested = true; return; }
            if (b.Action == "mercy") { DoMercy(); return; }
            foreach (Cheat c in Cheats)
            {
                if (c.Id == b.Action) { Toggle(c); PrintStatus(); return; }
            }
        }

        public void PrintStatus()
        {
            Log.Info("---------------- status (" + ProfileName + ") ----------------");
            foreach (Cheat c in Cheats)
            {
                List<string> keys = new List<string>();
                foreach (Binding b in c.Keys) keys.Add(b.Text);
                string state = !Available(c) ? "UNAVAILABLE on this build" : (c.On ? "ON" : "off");
                Log.Info(("  " + c.Name).PadRight(26) + state.PadRight(26) + string.Join(" / ", keys.ToArray()));
            }
            string mk = Cfg.Hot.ContainsKey("mercy") ? Cfg.Hot["mercy"] : "";
            Log.Info("  Complete Works of Mercy   (one-shot)".PadRight(52) + mk);
        }

        public int Loop()
        {
            Log.Ok("Trainer ready. Hotkeys are active " + (Cfg.OnlyWhenFocused ? "while the game window is focused." : "everywhere."));
            PrintStatus();
            Log.Info("Press Ctrl+C in this window (or your quit hotkey) to stop and restore the game.");
            N.BeepAsync(1000, 180);
            while (!Program.Stop && !QuitRequested)
            {
                if (!Alive()) { Log.Info("The game closed."); return Program.RC_OK; }
                bool focused = !Cfg.OnlyWhenFocused || GameIsForeground();
                foreach (Binding b in Bindings)
                {
                    bool down = KeyNames.ChordDown(b);
                    if (down && !b.Prev)
                    {
                        b.Prev = true;
                        if (focused) OnAction(b);
                        else Log.Info("Hotkey " + b.Text + " seen but ignored: the game window is not the active window.");
                    }
                    else if (!down) b.Prev = false;
                }
                Thread.Sleep(20);
            }
            return Program.RC_QUIT;
        }

        public void Close()
        {
            if (H == IntPtr.Zero) return;
            try
            {
                if (Hooks != null && Alive())
                {
                    bool any = false;
                    foreach (Hook hk in Hooks)
                    {
                        string w;
                        if (hk.Installed) { RemoveHook(hk, out w); any = true; }
                    }
                    if (any) Log.Info("Original game code restored.");
                }
            }
            catch (Exception ex) { Log.Warn("cleanup problem: " + ex.Message); }
            N.CloseHandle(H);
            H = IntPtr.Zero;
        }
    }

    // ------------------------------------------------------------------ program
    static class Program
    {
        public const int RC_OK = 0, RC_FAILED = 1, RC_QUIT = 2, RC_RELAUNCHED = 3, RC_ALREADY = 4;
        public static volatile bool Stop;
        static string dir;
        static string[] argv;
        static bool selfElevated;

        static bool Has(string flag)
        {
            foreach (string a in argv) { if (string.Equals(a, flag, StringComparison.OrdinalIgnoreCase)) return true; }
            return false;
        }

        static int Main(string[] args)
        {
            argv = args;
            dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            Log.Init(dir);
            Cfg.Load(dir);
            try { Console.Title = "Belmont's Curse trainer"; } catch { }
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs ev) { ev.Cancel = true; Stop = true; };
            selfElevated = N.IsElevated(N.GetCurrentProcess());
            Log.Info("Belmont's Curse trainer started. Administrator: " + selfElevated + ". Log file: " + Path.Combine(dir, "trainer.log"));

            int rc = RC_OK;
            try
            {
                if (Has("--help") || Has("-h") || Has("/?")) Usage();
                else if (Has("--diag")) Diag();
                else if (Has("--keytest")) KeyTest();
                else if (Has("--shortcuts")) MakeShortcuts();
                else if (Has("--attach")) rc = ManualMode(false);
                else if (Has("--launch")) rc = ManualMode(true);
                else rc = AutoMode();
            }
            catch (Exception ex)
            {
                Log.Error("Unexpected error: " + ex);
                Fail("The trainer hit an unexpected error:\n\n" + ex.Message, true);
                rc = RC_FAILED;
            }
            if (rc == RC_RELAUNCHED) return 0;
            if (!Has("--nopause"))
            {
                Console.WriteLine();
                Console.WriteLine("Press Enter to close this window...");
                try { Console.ReadLine(); } catch { }
            }
            return rc;
        }

        static void Usage()
        {
            Console.WriteLine("BCTrainer.exe                 automatic mode: waits for the game, attaches whenever it starts");
            Console.WriteLine("BCTrainer.exe --attach        manual mode: attach to the game that is already running");
            Console.WriteLine("BCTrainer.exe --launch        start the game from the trainer folder, then attach");
            Console.WriteLine("BCTrainer.exe --diag          check everything and write a report to trainer.log");
            Console.WriteLine("BCTrainer.exe --keytest       show which keys/hotkeys Windows detects (30 seconds)");
            Console.WriteLine("BCTrainer.exe --shortcuts     create desktop shortcuts for the modes above");
            Console.WriteLine("Options: --nopause (do not wait for Enter at the end)");
            Console.WriteLine("Settings and hotkeys: trainer.ini (next to the trainer).");
        }

        static void Fail(string msg, bool popup)
        {
            Log.Error(msg);
            N.BeepAsync(300, 500);
            if (popup) N.Popup(msg + "\n\nDetails are in trainer.log (in the trainer folder).", true);
        }

        // ---- finding the game
        public static List<Process> FindGames()
        {
            List<Process> list = new List<Process>();
            int self = Process.GetCurrentProcess().Id;
            string[] extra = Cfg.ProcessNames.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == self) continue;
                    string n = p.ProcessName;
                    string l = n.ToLowerInvariant();
                    bool match = l.Contains("belmont") || l.Contains("castlevania");
                    foreach (string x in extra) { if (string.Equals(n, x.Trim(), StringComparison.OrdinalIgnoreCase)) match = true; }
                    if (l.Contains("trainer") || l.Contains("crash") || l.StartsWith("unins")) match = false;
                    if (match) list.Add(p);
                }
                catch { }
            }
            return list;
        }

        static bool LaunchGame()
        {
            string exe = Cfg.GamePath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                exe = Path.Combine(dir, "Castlevania Belmont's Curse.exe");
                if (!File.Exists(exe))
                {
                    exe = null;
                    foreach (string f in Directory.GetFiles(dir, "*.exe"))
                    {
                        string n = Path.GetFileName(f).ToLowerInvariant();
                        if ((n.Contains("belmont") || n.Contains("castlevania")) && !n.Contains("trainer") && !n.StartsWith("unins") && !n.Contains("crash")) { exe = f; break; }
                    }
                }
            }
            if (exe == null)
            {
                Log.Error("Could not find the game exe. Put the trainer in the game folder, or set game_path in trainer.ini.");
                return false;
            }
            try
            {
                Log.Info("Starting the game: " + exe);
                ProcessStartInfo psi = new ProcessStartInfo(exe);
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Could not start the game: " + ex.Message);
                return false;
            }
        }

        static bool RelaunchElevated()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location);
                List<string> a = new List<string>(argv);
                if (!a.Contains("--elevated")) a.Add("--elevated");
                psi.Arguments = string.Join(" ", a.ToArray());
                psi.WorkingDirectory = dir;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Could not restart as administrator: " + ex.Message);
                return false;
            }
        }

        static Mutex OpenMutex(string name, out bool created)
        {
            created = false;
            try { return new Mutex(true, name, out created); }
            catch (UnauthorizedAccessException) { return null; } // owned by an elevated instance of the trainer
        }

        // ---- one attach session (shared by automatic and manual mode)
        static int RunSession(Process p, bool manual, bool popupOnFailure)
        {
            bool created;
            Mutex mx = OpenMutex("Local\\BCTrainer_" + p.Id, out created);
            if (mx == null || !created)
            {
                Log.Warn("Another trainer window is already attached to this game (pid " + p.Id + ").");
                if (mx != null) mx.Close();
                return RC_ALREADY;
            }
            Session s = new Session(p, manual);
            try
            {
                string failure; bool needElevation;
                if (!s.Init(out failure, out needElevation))
                {
                    if (needElevation && !selfElevated && !Has("--elevated"))
                    {
                        Log.Warn(failure + " Restarting the trainer with administrator rights (click Yes on the Windows prompt)...");
                        if (RelaunchElevated()) return RC_RELAUNCHED;
                        failure = failure + " Starting as administrator was cancelled or failed.";
                    }
                    Fail(failure, popupOnFailure);
                    return RC_FAILED;
                }
                return s.Loop();
            }
            finally
            {
                s.Close();
                try { mx.ReleaseMutex(); } catch { }
                mx.Close();
            }
        }

        // ---- automatic mode: wait for the game, attach, repeat
        static int AutoMode()
        {
            bool createdWatcher;
            Mutex watcher = OpenMutex("Local\\BCTrainer_watcher", out createdWatcher);
            if (watcher == null || !createdWatcher)
            {
                Log.Warn("The automatic trainer is already running in another window. Use --attach for a manual attach, or close the other window.");
                if (watcher != null) watcher.Close();
                return RC_FAILED;
            }
            try
            {
                Log.Info("AUTOMATIC MODE: waiting for the game. Start it whenever you like. Press Ctrl+C to stop.");
                Dictionary<int, int> failures = new Dictionary<int, int>();
                bool announcedWait = false;
                while (!Stop)
                {
                    Process target = null;
                    foreach (Process g in FindGames())
                    {
                        int f;
                        failures.TryGetValue(g.Id, out f);
                        if (f < 3) { target = g; break; }
                    }
                    if (target == null)
                    {
                        if (!announcedWait) { Log.Info("No game process yet..."); announcedWait = true; }
                        Thread.Sleep(1000);
                        continue;
                    }
                    announcedWait = false;
                    Log.Info("Game found (pid " + target.Id + "). Attaching...");
                    int prior; failures.TryGetValue(target.Id, out prior);
                    int rc = RunSession(target, false, prior == 0);
                    if (rc == RC_RELAUNCHED) return RC_RELAUNCHED;
                    if (rc == RC_QUIT) return RC_OK;
                    if (rc == RC_FAILED)
                    {
                        failures[target.Id] = prior + 1;
                        if (prior + 1 >= 3) Log.Warn("Giving up on this game process after 3 failed attempts. Fix the problem above, then run BCTrainer.exe --attach (or restart the game).");
                        else Log.Info("Will retry in 5 seconds...");
                        Thread.Sleep(5000);
                    }
                    else if (rc == RC_ALREADY) Thread.Sleep(3000);
                    else
                    {
                        Log.Info("Game session ended. Waiting for the game to start again...");
                        Thread.Sleep(1500);
                    }
                }
                return RC_OK;
            }
            finally
            {
                try { watcher.ReleaseMutex(); } catch { }
                watcher.Close();
            }
        }

        // ---- manual mode: attach to the running game now (never waits for a game to appear)
        static int ManualMode(bool launch)
        {
            Process target = null;
            if (launch)
            {
                if (!LaunchGame()) { Fail("Could not start the game.", true); return RC_FAILED; }
                DateTime end = DateTime.UtcNow.AddSeconds(60);
                while (DateTime.UtcNow < end && target == null && !Stop)
                {
                    List<Process> g = FindGames();
                    if (g.Count > 0) target = g[0];
                    else Thread.Sleep(500);
                }
            }
            else
            {
                List<Process> g = FindGames();
                if (g.Count > 0) target = g[0];
            }
            if (target == null)
            {
                Fail("The game is not running. Start the game first, then run the trainer again (or use automatic mode / --launch).", true);
                return RC_FAILED;
            }
            Log.Info("MANUAL MODE: attaching to " + target.ProcessName + " (pid " + target.Id + ").");
            int rc = RunSession(target, true, true);
            if (rc == RC_QUIT) return RC_OK;
            return rc;
        }

        // ---- diagnostics
        static void Diag()
        {
            Log.Info("===== DIAGNOSTICS =====");
            Log.Info("Windows: " + Environment.OSVersion.VersionString + " | 64-bit Windows: " + Environment.Is64BitOperatingSystem + " | trainer is 64-bit: " + Environment.Is64BitProcess);
            Log.Info("Trainer running as administrator: " + selfElevated);
            Log.Info("Trainer folder: " + dir);
            Log.Info("Settings: " + Cfg.IniPath + " | only_when_game_focused=" + Cfg.OnlyWhenFocused + " | beep=" + Cfg.BeepOn);
            foreach (string id in Cfg.ActionIds)
            {
                string txt; Cfg.Hot.TryGetValue(id, out txt);
                string problem;
                List<Binding> bl = KeyNames.Parse(id, txt, out problem);
                Log.Info("hotkey " + id.PadRight(14) + " = '" + txt + "' -> " + bl.Count + " valid binding(s)" + (problem != null ? "   PROBLEM: " + problem : ""));
            }
            uint fg; N.GetWindowThreadProcessId(N.GetForegroundWindow(), out fg);
            Log.Info("Active window belongs to pid " + fg);

            List<Process> games = FindGames();
            if (games.Count == 0)
            {
                Log.Warn("No game process found. Start the game, then run --diag again.");
                return;
            }
            foreach (Process p in games)
            {
                Log.Info("--- game process " + p.ProcessName + ", pid " + p.Id + " ---");
                try { Log.Info("session " + p.SessionId + ", started " + p.StartTime); } catch (Exception ex) { Log.Warn("cannot read process details: " + ex.Message); }
                Session s = new Session(p, true);
                try
                {
                    string failure; bool needElevation;
                    if (s.Init(out failure, out needElevation))
                    {
                        Log.Ok("ATTACH CHECK PASSED. Hook profile: " + s.ProfileName);
                        s.ReportModules();
                        s.ReportHooks();
                    }
                    else
                    {
                        Log.Error("ATTACH CHECK FAILED: " + failure + (needElevation ? " [fix: run the trainer as administrator]" : ""));
                    }
                }
                finally { s.Close(); }
            }
            Log.Info("Next: run  BCTrainer.exe --keytest  to confirm Windows sees your hotkeys.");
        }

        static void KeyTest()
        {
            Log.Info("KEY TEST for 30 seconds. Press keys now (click into the game first to test it in-game).");
            Log.Info("Lines appear for every key Windows reports. If a key never shows up, Windows is not sending it (try Fn Lock or pick another key in trainer.ini).");
            List<Binding> all = new List<Binding>();
            foreach (string id in Cfg.ActionIds)
            {
                string txt; Cfg.Hot.TryGetValue(id, out txt);
                string problem;
                all.AddRange(KeyNames.Parse(id, txt, out problem));
            }
            int gamePid = 0;
            List<Process> g = FindGames();
            if (g.Count > 0) gamePid = g[0].Id;
            bool[] prev = new bool[256];
            uint lastFg = 0;
            DateTime end = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < end && !Stop)
            {
                uint fg; N.GetWindowThreadProcessId(N.GetForegroundWindow(), out fg);
                if (fg != lastFg)
                {
                    lastFg = fg;
                    Log.Info("active window now belongs to pid " + fg + (gamePid != 0 && fg == (uint)gamePid ? " (the game)" : ""));
                }
                for (int vk = 7; vk < 255; vk++)
                {
                    if (vk == 0x10 || vk == 0x11 || vk == 0x12) continue;
                    bool d = N.KeyDown(vk);
                    if (d && !prev[vk])
                    {
                        string mods = (N.KeyDown(0x11) ? "Ctrl " : "") + (N.KeyDown(0x12) ? "Alt " : "") + (N.KeyDown(0x10) ? "Shift " : "");
                        Log.Info("key down: " + KeyNames.VkName(vk) + " (VK 0x" + vk.ToString("X2") + "), modifiers held: " + (mods.Length == 0 ? "none" : mods.Trim()));
                    }
                    prev[vk] = d;
                }
                foreach (Binding b in all)
                {
                    bool down = KeyNames.ChordDown(b);
                    if (down && !b.Prev) Log.Ok("HOTKEY RECOGNISED: " + b.Text + " -> " + b.Action);
                    b.Prev = down;
                }
                Thread.Sleep(15);
            }
            Log.Info("Key test finished.");
        }

        // ---- desktop shortcuts
        static void MakeShortcuts()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            Shortcut(desktop, "Belmont Trainer - Auto (waits for the game)", exe, "", "Waits for the game and attaches automatically");
            Shortcut(desktop, "Belmont Trainer - Attach to running game", exe, "--attach", "Attach to a game that is already running");
            Shortcut(desktop, "Belmont Trainer - Launch game and trainer", exe, "--launch", "Start the game and attach");
            Shortcut(desktop, "Belmont Trainer - Diagnose", exe, "--diag", "Check why the trainer does or does not work");
        }

        static void Shortcut(string folder, string name, string exe, string args, string desc)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { Path.Combine(folder, name + ".lnk") });
                Type lt = lnk.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { exe });
                lt.InvokeMember("Arguments", BindingFlags.SetProperty, null, lnk, new object[] { args });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(exe) });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { desc });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                Log.Ok("created desktop shortcut: " + name);
            }
            catch (Exception ex) { Log.Error("could not create shortcut '" + name + "': " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ known game builds (generated from the .CT table / analysis)
    static class Profiles
    {
        public static readonly string[] Names = new string[] { "Steam build 26485918 v1.15 (original CT table)", "Your build (GameAssembly MD5 5244b78a...)" };
        public static readonly string[] Md5 = new string[] { "e65fdebe299e7cf1b0bbe16a9064334a", "5244b78a5085d71b7665d92a987c60c8" };
        public static int Count { get { return Names.Length; } }

        public static Hook[] Build(int index)
        {
            Hook[] hs = (index == 0) ? P0() : P1();
            for (int i = 0; i < hs.Length; i++) hs[i].Slot = i;
            return hs;
        }

        static Hook[] P0()
        {
            return new Hook[] {
                new Hook("health", 0x519BD0L, 6, "40534883EC20", "40534883EC20803D413DC50300488BD97537488D0DB7DFA003E8628AEFFF488D", "50515241504151415241534881ECB00000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC249000000080796C00745A488B51484885D2745131C94531C0FF158800000084C07442488B8C24D800000031D2E86A000000898424A0000000488B8C24D800000031D2FF1566000000398424A00000007D1389C2488B8C24D80000004531C0FF15520000000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B0000000415B415A415941585A5958534883EC20FF25180000000000000000000000000000000000000000000000000000000000000000000000", new string[] { "G:D8:519600", "G:E0:519DD0", "G:E8:519E20", "R:F0:0" }, -1),
                new Hook("mana", 0x567990L, 7, "488BC448895808", "488BC44889580848897010488978184C89702055488D68B14881ECD000000080", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B9424A00000004885D2742131C94531C0FF155800000084C074120F57C00F2F4424507308C7442450000000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A59584889E048895808FF250C0000000F1F400000000000000000000000000000000000", new string[] { "G:A0:519600", "R:A8:0" }, -1),
                new Hook("manaRefill", 0x7C6B6CL, 6, "0F2F773C736B", "0F2F773C736BF30F1047440F2FC6760AF3410F5CC0F30F1147440F2F77447251", "50515241504151415241534881ECB80000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC24900000004C89FA4885D20F848700000031C94531C0FF15CB00000084C074784889F94C89FA4531C0FF15C0000000F30F118424A00000004889F94C89FA4531C0FF15B0000000F30F2AD80F2F9C24A000000076434889F94C89FA4531C90F28D3FF15980000004889F94C89FA4531C0FF15790000000F28D8F30F114424204C89E94C89FA4C8B471048C744242800000000FF156F0000000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B8000000415B415A415941585A59580F2F773C7206FF2534000000FF2536000000660F1F4400000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000", new string[] { "G:118:519600", "G:120:568850", "G:128:568970", "G:130:568BD0", "G:138:5684D0", "G:140:7C6BDD", "R:148:0" }, -1),
                new Hook("invincibility", 0x7554B0L, 7, "4881ECC8010000", "4881ECC8010000837A3C0241B9030000000F858D000000488BC24C8D44242045", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B52084885D2744331C94531C0FF157C00000084C074340F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A595831C0C30F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A59584881ECC8010000FF250E000000660F1F44000000000000000000000000000000000000", new string[] { "G:C0:519600", "R:C8:0" }, -1),
                new Hook("harm", 0x5179A0L, 6, "405553564155", "4055535641554156488DAC24B0FAFFFF4881EC50060000803D685FC50300498B", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B9424A00000004885D2744131C94531C0FF157800000084C074320F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A5958C30F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A59585553564155FF250E000000660F1F44000000000000000000000000000000000000", new string[] { "G:C0:519600", "R:C8:0" }, -1),
                new Hook("traps", 0x6B3260L, 5, "4055535657", "4055535657488DAC2468FFFFFF4881EC98010000803D46B7AB0300488BF2488B", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C247083792402740683792403754E488B9424A00000004885D2744131C94531C0FF157400000084C074320F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A5958C30F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A595855535657FF250B0000000F1F0000000000000000000000000000000000", new string[] { "G:C8:519600", "R:D0:0" }, -1),
                new Hook("fallRecovery", 0x6B336EL, 5, "385F207504", "385F2075048BC3EB12488B1532D28703488BCEE84A9175000FB6C04484F00F85", "50515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C2470837F2401774E4889F24885D2744631C94531C0FF157F00000084C074370F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958FF254C0000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958385F207406FF2510000000FF25120000006690000000000000000000000000000000000000000000000000", new string[] { "G:C8:519600", "G:D0:6B3377", "R:D8:0" }, -1),
                new Hook("potions", 0xA0DC87L, 6, "4533C00F28CB", "4533C00F28CB498BCEE8DB1FD5FF488B4B284885C97449488B014C8BC70F1063", "50515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B034885C0745D488B00488B40104885C0745149BB4865616C7468506F4C3918754249BB74696F6E437572724C3958087532817810656E740075294889F24885D2742131C94531C0FF155900000084C07412F30F105C2450F3410F5F5E18F30F115C24500F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A59584531C00F28CBFF250E000000660F1F44000000000000000000000000000000000000", new string[] { "G:D8:519600", "R:E0:0" }, -1),
                new Hook("jump1", 0xA29519L, 7, "84C074148B4F28", "84C074148B4F2885C9743A83E901741883F901755E0FB6C1488B742430488B5C", "84C07506FF25C600000050515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C24704889DA4885D2744831C94531C0FF158B00000084C074390F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958B001FF25460000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A595884C07506FF250B0000008B4F28FF25120000006690000000000000000000000000000000000000000000000000", new string[] { "G:D0:A29531", "G:D8:519600", "R:E0:0" }, -1),
                new Hook("jump2", 0xA1A3D9L, 7, "84C074148B4F20", "84C074148B4F2085C9743A83E901741883F901755E0FB6C1488B742430488B5C", "84C07506FF25C600000050515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C24704889DA4885D2744831C94531C0FF158B00000084C074390F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958B001FF25460000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A595884C07506FF250B0000008B4F20FF25120000006690000000000000000000000000000000000000000000000000", new string[] { "G:D0:A1A3F1", "G:D8:519600", "R:E0:0" }, -1),
                new Hook("mercy", 0x5599F0L, 5, "48895C2408", "48895C2408574883EC204533C0488BFA488BD9E898DFFFFF80BB900000000074", "53555657415441554156415750515241504151415241534881ECB00000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC2490000000833D4F010000010F85FA000000488B9424D00000004885D20F84E900000031C94531C0FF153501000084C00F84D6000000B801000000BA02000000F00FB115130100000F85BE0000004C8BA424D80000004C8BAC24D0000000498B4424404885C00F8496000000448B78184C8B70104D85F60F8485000000453B7E18777F31DB4439FB7378498B44DE204885C0746A488B70284885F674618B6E1831FF39EF7358488B54FE204885D2744A488B02488B401049BB417263616E6154614C3918751049BB736B4E65766572004C39580874244C89E14531C0FF158900000084C075144C89E14C89EA4C8B44FE204531C9FF1579000000FFC7EBA4FFC3EB83C7054F000000000000000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B0000000415B415A415941585A5958415F415E415D415C5F5E5D5B48895C2408FF25210000009000000000900F1F000000000000000000000000000000000000000000000000000000000000000000", new string[] { "G:1A0:519600", "G:1A8:557710", "G:1B0:559050", "R:1B8:0" }, 408),
                new Hook("maxDamage", 0x517AE1L, 6, "2B8584030000", "2B858403000033C985C00F4EC14533C08BD0498BCEE825230000488B46284885", "50515241504151415241534881ECB80000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC249000000083BC24E8000000000F8EEF00000083BD84030000000F8EE20000004D85ED0F84D90000004889F231C94531C0FF151001000084C00F85C30000004C89E931D2FF15050100004885C074164889C231C94531C0FF15EA00000084C00F85900000004C89AC24A0000000C78424A800000010000000488B0DD8000000FF15DA000000488B9424A00000004885D2747031C94531C0FF15AA00000084C07554FF8C24A8000000745848C78424B000000000000000488B8C24A0000000488D9424B00000004C8B058A0000004D8B00FF159100000084C07428488B8424B00000004885C0741B488B402048898424A0000000EB908B8424E80000008985840300000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B8000000415B415A415941585A59582B8584030000FF252A0000006690000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000", new string[] { "G:178:519600", "G:180:7605E0", "G:188:3F42F70", "G:190:412650", "G:198:E0C660", "R:1A0:0" }, -1)
            };
        }

        static Hook[] P1()
        {
            return new Hook[] {
                new Hook("health", 0x51AE00L, 6, "40534883EC20", "40534883EC20803DD2F5C40300488BD97537488D0D9F94A003E8B277EFFF488D", "50515241504151415241534881ECB00000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC249000000080796C00745A488B51484885D2745131C94531C0FF158800000084C07442488B8C24D800000031D2E86A000000898424A0000000488B8C24D800000031D2FF1566000000398424A00000007D1389C2488B8C24D80000004531C0FF15520000000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B0000000415B415A415941585A5958534883EC20FF25180000000000000000000000000000000000000000000000000000000000000000000000", new string[] { "G:D8:51A830", "G:E0:51B000", "G:E8:51B050", "R:F0:0" }, -1),
                new Hook("mana", 0x567270L, 7, "488BC448895808", "488BC44889580848897010488978184C89702055488D68B14881ECD000000080", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B9424A00000004885D2742131C94531C0FF155800000084C074120F57C00F2F4424507308C7442450000000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A59584889E048895808FF250C0000000F1F400000000000000000000000000000000000", new string[] { "G:A0:51A830", "R:A8:0" }, -1),
                new Hook("manaRefill", 0x7C565CL, 6, "0F2F773C736B", "0F2F773C736BF30F1047440F2FC6760AF3410F5CC0F30F1147440F2F77447251", "50515241504151415241534881ECB80000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC24900000004C89FA4885D20F848700000031C94531C0FF15CB00000084C074784889F94C89FA4531C0FF15C0000000F30F118424A00000004889F94C89FA4531C0FF15B0000000F30F2AD80F2F9C24A000000076434889F94C89FA4531C90F28D3FF15980000004889F94C89FA4531C0FF15790000000F28D8F30F114424204C89E94C89FA4C8B471048C744242800000000FF156F0000000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B8000000415B415A415941585A59580F2F773C7206FF2534000000FF2536000000660F1F4400000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000", new string[] { "G:118:51A830", "G:120:568130", "G:128:568250", "G:130:5684B0", "G:138:567870", "G:140:7C56CD", "R:148:0" }, -1),
                new Hook("invincibility", 0x753FA0L, 7, "4881ECC8010000", "4881ECC8010000837A3C0241B9030000000F858D000000488BC24C8D44242045", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B52084885D2744331C94531C0FF157C00000084C074340F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A595831C0C30F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A59584881ECC8010000FF250E000000660F1F44000000000000000000000000000000000000", new string[] { "G:C0:51A830", "R:C8:0" }, -1),
                new Hook("harm", 0x518BD0L, 6, "405553564155", "4055535641554156488DAC24B0FAFFFF4881EC50060000803DF917C50300498B", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B9424A00000004885D2744131C94531C0FF157800000084C074320F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A5958C30F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A59585553564155FF250E000000660F1F44000000000000000000000000000000000000", new string[] { "G:C0:51A830", "R:C8:0" }, -1),
                new Hook("traps", 0x6B25D0L, 5, "4055535657", "4055535657488DAC2468FFFFFF4881EC98010000803D898EAB0300488BF2488B", "50515241504151415241534881EC800000000F114424200F114C24300F115424400F115C24500F116424600F116C247083792402740683792403754E488B9424A00000004885D2744131C94531C0FF157400000084C074320F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A5958C30F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42480000000415B415A415941585A595855535657FF250B0000000F1F0000000000000000000000000000000000", new string[] { "G:C8:51A830", "R:D0:0" }, -1),
                new Hook("fallRecovery", 0x6B26DEL, 5, "385F207504", "385F2075048BC3EB12488B15F29F8703488BCEE8CA7B75000FB6C04484F00F85", "50515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C2470837F2401774E4889F24885D2744631C94531C0FF157F00000084C074370F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958FF254C0000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958385F207406FF2510000000FF25120000006690000000000000000000000000000000000000000000000000", new string[] { "G:C8:51A830", "G:D0:6B26E7", "R:D8:0" }, -1),
                new Hook("potions", 0xA0BE77L, 6, "4533C00F28CB", "4533C00F28CB498BCEE8DB28D5FF488B4B284885C97449488B014C8BC70F1063", "50515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C2470488B034885C0745D488B00488B40104885C0745149BB4865616C7468506F4C3918754249BB74696F6E437572724C3958087532817810656E740075294889F24885D2742131C94531C0FF155900000084C07412F30F105C2450F3410F5F5E18F30F115C24500F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A59584531C00F28CBFF250E000000660F1F44000000000000000000000000000000000000", new string[] { "G:D8:51A830", "R:E0:0" }, -1),
                new Hook("jump1", 0xA271B9L, 7, "84C074148B4F28", "84C074148B4F2885C9743A83E901741883F901755E0FB6C1488B742430488B5C", "84C07506FF25C600000050515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C24704889DA4885D2744831C94531C0FF158B00000084C074390F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958B001FF25460000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A595884C07506FF250B0000008B4F28FF25120000006690000000000000000000000000000000000000000000000000", new string[] { "G:D0:A271D1", "G:D8:51A830", "R:E0:0" }, -1),
                new Hook("jump2", 0xA185C9L, 7, "84C074148B4F20", "84C074148B4F2085C9743A83E901741883F901755E0FB6C1488B742430488B5C", "84C07506FF25C600000050515241504151415241534881EC880000000F114424200F114C24300F115424400F115C24500F116424600F116C24704889DA4885D2744831C94531C0FF158B00000084C074390F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A5958B001FF25460000000F104424200F104C24300F105424400F105C24500F106424600F106C2470488DA42488000000415B415A415941585A595884C07506FF250B0000008B4F20FF25120000006690000000000000000000000000000000000000000000000000", new string[] { "G:D0:A185E1", "G:D8:51A830", "R:E0:0" }, -1),
                new Hook("mercy", 0x5593A0L, 5, "48895C2408", "48895C2408574883EC204533C0488BFA488BD9E898DFFFFF80BB900000000074", "53555657415441554156415750515241504151415241534881ECB00000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC2490000000833D4F010000010F85FA000000488B9424D00000004885D20F84E900000031C94531C0FF153501000084C00F84D6000000B801000000BA02000000F00FB115130100000F85BE0000004C8BA424D80000004C8BAC24D0000000498B4424404885C00F8496000000448B78184C8B70104D85F60F8485000000453B7E18777F31DB4439FB7378498B44DE204885C0746A488B70284885F674618B6E1831FF39EF7358488B54FE204885D2744A488B02488B401049BB417263616E6154614C3918751049BB736B4E65766572004C39580874244C89E14531C0FF158900000084C075144C89E14C89EA4C8B44FE204531C9FF1579000000FFC7EBA4FFC3EB83C7054F000000000000000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B0000000415B415A415941585A5958415F415E415D415C5F5E5D5B48895C2408FF25210000009000000000900F1F000000000000000000000000000000000000000000000000000000000000000000", new string[] { "G:1A0:51A830", "G:1A8:5570C0", "G:1B0:558A00", "R:1B8:0" }, 408),
                new Hook("maxDamage", 0x518D11L, 6, "2B8584030000", "2B858403000033C985C00F4EC14533C08BD0498BCEE825230000488B46284885", "50515241504151415241534881ECB80000000F114424400F114C24500F115424600F115C24700F11A424800000000F11AC249000000083BC24E8000000007E5183BD84030000007E484D85ED74434889F231C94531C0FF157C00000084C075314C89E931D2FF15750000004885C074124889C231C94531C0FF155A00000084C07502EB0D8B8424E80000008985840300000F104424400F104C24500F105424600F105C24700F10A424800000000F10AC2490000000488DA424B8000000415B415A415941585A59582B8584030000FF25140000000F1F4000000000000000000000000000000000000000000000000000", new string[] { "G:D8:51A830", "G:E0:75F0D0", "R:E8:0" }, -1)
            };
        }
    }
}
