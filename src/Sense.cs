using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TaskBubble
{
    // One look at what the user is doing. Never stored; only a file inside a task's own folder is remembered.
    public class Seen
    {
        public string Title = "", Exe = "", Folder;      // Folder: what an Explorer window is showing, or where a Claude conversation works
        public string Home;                              // where that conversation was started
        public double Idle;                              // seconds without keyboard or mouse
        public bool Full, Battery;                       // something fills the screen / running on battery
    }

    public class Match { public string TaskId, File, Key; }

    // Finds the task a window belongs to, from the file name or path in its title.
    public static class Finder
    {
        static readonly string[] exts = { ".xlsx", ".docx", ".pdf", ".pptx", ".xlsm", ".xls", ".doc", ".ppt", ".dwg", ".csv", ".txt", ".docm", ".mpp", ".vsdx", ".psd", ".ai", ".pub", ".msg", ".jpg", ".png" };
        static readonly string[] marks = { " - ", " – ", " — ", " | ", " • ", " [", "[", "]", " (", ": " };
        static readonly HashSet<string> browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "firefox", "chrome", "msedge", "opera", "brave", "zen", "vivaldi" };
        // file managers that show only the folder's name in their title
        static readonly HashSet<string> managers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "rustyfiles", "files", "dopus", "doublecmd", "onecommander" };

        public static bool ShowsFiles(string exe) { return managers.Contains(exe) || string.Equals(exe, "explorer", StringComparison.OrdinalIgnoreCase); }

        static readonly char[] notInNames = Path.GetInvalidFileNameChars();

        // a message can have the same subject as a file
        static readonly HashSet<string> chats = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "outlook", "olk", "thunderbird", "ms-teams", "teams", "whatsapp", "whatsapp.root", "telegram", "slack" };

        // "report" in Word is not report.xlsx
        static bool Opens(string exe, string file)
        {
            string x = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            switch ((exe ?? "").ToLowerInvariant())
            {
                case "excel": return x.StartsWith(".xl") || x == ".csv" || x == ".ods" || x == ".txt";
                case "winword": return x.StartsWith(".do") || x == ".rtf" || x == ".odt" || x == ".txt" || x == ".pdf";
                case "powerpnt": return x.StartsWith(".pp") || x == ".odp";
                default: return true;
            }
        }

        public static string Plain(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (char c in s) if (!(c >= '\u200B' && c <= '\u200F') && !(c >= '\u202A' && c <= '\u202E') && !(c >= '\u2066' && c <= '\u2069')) b.Append(c == '\u00A0' ? ' ' : c);
            return b.ToString().Trim();
        }

        // every stretch of the title between two separators, longest first
        public static List<string> Pieces(string title)
        {
            var from = new SortedSet<int> { 0 }; var to = new SortedSet<int> { title.Length };
            foreach (string m in marks)
                for (int i = title.IndexOf(m, StringComparison.Ordinal); i >= 0; i = title.IndexOf(m, i + 1, StringComparison.Ordinal)) { to.Add(i); from.Add(i + m.Length); }
            var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int a in from.Take(10)) foreach (int b in to.Take(10))
                    if (b - a >= 3) { string p = title.Substring(a, b - a).Trim().TrimStart('*', '●', '•', '◦').TrimEnd('*').Trim(); if (p.Length >= 3) res.Add(p); }
            return res.OrderByDescending(p => p.Length).ToList();
        }

        static bool Under(string path, string folder)
        {
            string f = folder.TrimEnd('\\');
            return string.Equals(path.TrimEnd('\\'), f, StringComparison.OrdinalIgnoreCase) || path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
        }

        // tasks: id -> watch. current wins when two tasks hold a file with the same name.
        public static Match Find(Seen s, IEnumerable<KeyValuePair<string, FolderWatch>> tasks, string current)
        {
            var all = tasks.ToList();
            if (all.Count == 0) return null;
            if (!string.IsNullOrEmpty(s.Folder))
            {
                var at = ByPath(s.Folder, all, current, null);
                if (string.IsNullOrEmpty(s.Home)) return at;
                at = at ?? ByPath(s.Home, all, current, null);
                if (at != null) at.Key = at.TaskId + "|talk";                // it moves between folders; still the same work
                return at;
            }
            string title = Plain(s.Title ?? "");
            if (title.Length < 3) return null;
            if (managers.Contains(s.Exe ?? ""))
            {
                // just the task's own folder: names of folders inside it ("صور", "src") are found all over the disk
                foreach (string p in Pieces(title))
                {
                    if (p.IndexOf('\\') > 0) { var inside = ByPath(p, all, current, null); if (inside != null) return inside; continue; }
                    var named = all.Where(k => string.Equals(Path.GetFileName(k.Value.Target.TrimEnd('\\')), p, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (named.Count == 0) continue;
                    var t = named.Count == 1 ? named[0] : named.FirstOrDefault(k => k.Key == current);
                    return t.Key == null ? null : new Match { TaskId = t.Key, Key = t.Key + "|" + p };
                }
                return null;
            }
            bool web = browsers.Contains(s.Exe ?? "");
            // tasks that are one file: any type, and before folders that hold a file of the same name
            var single = all.Where(k => k.Value.Only != null).ToList();
            if (single.Count > 0)
                foreach (string p in Pieces(title))
                {
                    var hits = single.Where(k => string.Equals(p, k.Value.Only, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hits.Count == 0 && !web && !chats.Contains(s.Exe ?? "")) hits = single.Where(k => string.Equals(p, Path.GetFileNameWithoutExtension(k.Value.Only), StringComparison.OrdinalIgnoreCase) && Opens(s.Exe, k.Value.Only)).ToList();
                    if (hits.Count == 0) continue;
                    var one = hits.Count == 1 ? hits[0] : hits.FirstOrDefault(k => k.Key == current);
                    return one.Key == null ? null : new Match { TaskId = one.Key, File = one.Value.Target, Key = one.Key + "|" + one.Value.Only };
                }
            foreach (string p in Pieces(title))
            {
                if (p.Length > 3 && (p[1] == ':' && p[2] == '\\' || p.StartsWith("\\\\")))
                {
                    var byPath = ByPath(p, all, current, p);
                    if (byPath != null) return byPath;
                }
                if (p.IndexOfAny(notInNames) >= 0) continue;               // "a | b", quotes: no file is called that
                // a web page can be called anything, so there only a full file name counts
                IEnumerable<string> names = Path.HasExtension(p) ? new[] { p } : new string[0];
                if (!web && p.Length >= 4) names = names.Concat(exts.Select(e => p + e));
                foreach (string n in names)
                {
                    string path;
                    var hits = all.Where(k => k.Value.Only == null && k.Value.Names.ContainsKey(n)).ToList();
                    if (hits.Count == 0) continue;
                    var one = hits.Count == 1 ? hits[0] : hits.FirstOrDefault(k => k.Key == current);
                    if (one.Key == null) return null;                       // could be either: don't guess
                    one.Value.Names.TryGetValue(n, out path);
                    return new Match { TaskId = one.Key, File = path, Key = one.Key + "|" + n };
                }
            }
            return null;
        }

        static Match ByPath(string path, List<KeyValuePair<string, FolderWatch>> all, string current, string file)
        {
            var hits = all.Where(k => Under(path, k.Value.Target)).OrderByDescending(k => k.Value.Target.TrimEnd('\\').Length).ToList();
            if (hits.Count == 0) return null;
            int best = hits[0].Value.Target.TrimEnd('\\').Length;
            var top = hits.Where(k => k.Value.Target.TrimEnd('\\').Length == best).ToList();
            var one = top.Count == 1 ? top[0] : top.FirstOrDefault(k => k.Key == current);
            return one.Key == null ? null : new Match { TaskId = one.Key, File = file, Key = one.Key + "|" + path };
        }
    }

    // Work done through Claude: its window shows the name of the conversation, not of a file. Claude Code keeps every
    // conversation in a file of its own, and only two things are taken from it: its name, and the folder it works in.
    public class Talks
    {
        class Talk { public long Size; public string Title, Home, Now; }

        readonly string root;
        readonly Dictionary<string, Talk> known = new Dictionary<string, Talk>(StringComparer.OrdinalIgnoreCase);
        string title; Talk last; DateTime lookedAt = DateTime.MinValue;

        public Talks(string root) { this.root = root; }

        public static string Place()
        {
            string d = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return Path.Combine(string.IsNullOrEmpty(d) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude") : d, "projects");
        }

        // fills in the folders when the window in front is a conversation that works on this computer
        public void Fill(Seen s)
        {
            if (!string.Equals(s.Exe, "claude", StringComparison.OrdinalIgnoreCase)) return;
            string t = Finder.Plain(s.Title ?? "");
            foreach (string end in new[] { " — Claude", " - Claude" }) if (t.EndsWith(end, StringComparison.Ordinal)) t = t.Substring(0, t.Length - end.Length).Trim();
            if (t.Length == 0 || t == "Claude") return;
            if (t != title || (DateTime.UtcNow - lookedAt).TotalSeconds > 20) { title = t; last = Look(t); lookedAt = DateTime.UtcNow; }
            if (last != null) { s.Folder = last.Now; s.Home = last.Home; }
        }

        Talk Look(string name)
        {
            if (!Directory.Exists(root)) return null;
            var files = new List<FileInfo>();
            foreach (string d in Directory.GetDirectories(root))
                try { files.AddRange(new DirectoryInfo(d).GetFiles("*.jsonl")); } catch (Exception) { }
            // two conversations of the same name: the one used last
            foreach (var f in files.OrderByDescending(x => x.LastWriteTimeUtc).Take(60))
            {
                Talk k;
                if (!known.TryGetValue(f.FullName, out k) || k.Size != f.Length)
                {
                    try { k = Read(f.FullName, k == null ? null : k.Home); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
                    known[f.FullName] = k;
                }
                if (k.Now != null && k.Title == name) return k;
            }
            return null;
        }

        static readonly Regex name = new Regex(@"^\{""type"":""custom-title"",""customTitle"":(""(?:[^""\\]|\\.)*"")", RegexOptions.Multiline);
        static readonly Regex place = new Regex(@"""cwd"":(""(?:[^""\\]|\\.)*""),""sessionId""");

        static string Text(string json) { return new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<string>(json); }

        static string Part(FileStream f, long from, long count)
        {
            var b = new byte[count]; int n = 0, r;
            f.Position = from;
            while (n < b.Length && (r = f.Read(b, n, b.Length - n)) > 0) n += r;
            return Encoding.UTF8.GetString(b, 0, n);
        }

        // both are written again and again, so the end of the file is enough
        static Talk Read(string path, string home)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var k = new Talk { Size = f.Length };
                for (long n = 256 * 1024; ; n *= 4)
                {
                    long take = Math.Min(n, k.Size);
                    string s = Part(f, k.Size - take, take);
                    var t = name.Matches(s); var p = place.Matches(s);
                    if (t.Count > 0) k.Title = Finder.Plain(Text(t[t.Count - 1].Groups[1].Value));
                    if (p.Count > 0) k.Now = Text(p[p.Count - 1].Groups[1].Value);
                    if (k.Title != null && k.Now != null || take == k.Size || n >= 4096 * 1024) break;
                }
                k.Home = home;                                       // where it began never changes
                if (home == null) { var h = place.Match(Part(f, 0, Math.Min(2048 * 1024, k.Size))); k.Home = h.Success ? Text(h.Groups[1].Value) : k.Now; }
                return k;
            }
        }
    }

    // Looks every two seconds, on its own thread, so a slow Explorer never makes the bubble stutter.
    public class Sense
    {
        [StructLayout(LayoutKind.Sequential)] struct LII { public uint Size, Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LII l);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

        readonly Action<Seen> tell;
        volatile bool stop;
        public volatile bool Titles = true;       // off: windows are not looked at, only idle time, battery and full screen
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        string lastKey, lastFolder;
        uint lastPid; string lastExe = "";
        readonly Talks talks = new Talks(Talks.Place());

        public Sense(Action<Seen> tell)
        {
            this.tell = tell;
            var t = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public void Stop() { stop = true; }

        void Loop()
        {
            while (!stop)
            {
                try { tell(Look()); } catch (Exception) { }
                Thread.Sleep(2000);
            }
        }

        public Seen Look()
        {
            var s = new Seen();
            var l = new LII { Size = 8 };
            if (GetLastInputInfo(ref l)) s.Idle = unchecked((uint)Environment.TickCount - l.Time) / 1000.0;
            int state;
            if (SHQueryUserNotificationState(out state) == 0) s.Full = state == 4;
            s.Battery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;

            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return s;
            RECT r;
            if ((state == 2 || state == 3) && GetWindowRect(h, out r))      // some overlays claim to be full screen all day: believe only a window that is
            {
                var m = System.Windows.Forms.Screen.FromHandle(h).Bounds;
                s.Full = r.L <= m.Left && r.T <= m.Top && r.R >= m.Right && r.B >= m.Bottom;
            }
            if (!Titles) return s;
            var b = new StringBuilder(600);
            GetWindowText(h, b, b.Capacity); s.Title = b.ToString();
            b.Length = 0; GetClassName(h, b, b.Capacity); string cls = b.ToString();
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid != lastPid) { lastPid = pid; try { using (var p = Process.GetProcessById((int)pid)) lastExe = p.ProcessName; } catch (Exception) { lastExe = ""; } }
            s.Exe = lastExe;
            if (cls == "CabinetWClass")
            {
                string key = h + "|" + s.Title;
                if (key != lastKey) { lastFolder = ExplorerFolder(h, s.Title); lastKey = key; }
                s.Folder = lastFolder;
            }
            talks.Fill(s);
            return s;
        }

        static object Get(object o, string name, params object[] a) { return o.GetType().InvokeMember(name, a.Length == 0 ? BindingFlags.GetProperty : BindingFlags.InvokeMethod, null, o, a); }

        // the folder shown by an Explorer window; with several tabs, the one whose name is in the title
        static string ExplorerFolder(IntPtr h, string title)
        {
            object shell = null; string first = null; int found = 0;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                object wins = shell.GetType().InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
                int n = Convert.ToInt32(Get(wins, "Count"));
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        object w = Get(wins, "Item", i);
                        if (w == null || Convert.ToInt64(Get(w, "HWND")) != h.ToInt64()) continue;
                        string path = Convert.ToString(Get(Get(Get(Get(w, "Document"), "Folder"), "Self"), "Path"));
                        if (path.Length < 3 || path.StartsWith("::")) continue;
                        found++;
                        if (title.StartsWith(Convert.ToString(Get(w, "LocationName")), StringComparison.OrdinalIgnoreCase)) return path;
                        first = path;
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            finally { if (shell != null) Marshal.ReleaseComObject(shell); }
            return found == 1 ? first : null;
        }
    }
}
