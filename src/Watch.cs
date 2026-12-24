using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace TaskBubble
{
    public class LogEntry
    {
        public DateTime At { get; set; }     // UTC
        public string Kind { get; set; }     // new, mod, del, ren, many
        public string Path { get; set; }
        public string Old { get; set; }      // previous name for ren, count for many
    }

    // What happened in one task's folder. Kept in history\<task id>.json. Used from the UI thread only.
    public class TaskLog
    {
        const int Max = 300;
        public string Folder { get; set; }
        public DateTime SeenUntil { get; set; }
        public List<LogEntry> Items { get; set; }   // oldest first
        string file;

        public TaskLog() { Items = new List<LogEntry>(); }

        public static TaskLog Load(string file)
        {
            TaskLog l = null;
            try { if (File.Exists(file)) l = new JavaScriptSerializer { MaxJsonLength = 20000000 }.Deserialize<TaskLog>(File.ReadAllText(file, Encoding.UTF8)); }
            catch (Exception) { File.Copy(file, file + ".bad", true); }
            if (l == null) l = new TaskLog();
            if (l.Items == null) l.Items = new List<LogEntry>();
            l.file = file;
            return l;
        }

        public LogEntry Last { get { return Items.Count == 0 ? null : Items[Items.Count - 1]; } }

        public void Merge(IEnumerable<LogEntry> fresh)
        {
            foreach (var e in fresh.OrderBy(x => x.At))
            {
                var same = Items.LastOrDefault(x => string.Equals(x.Path, e.Path, StringComparison.OrdinalIgnoreCase));
                // saving the same file again and again is one line with the latest time
                if (e.Kind == "mod" && same != null && same.Kind != "del" && same.Kind != "many" && (e.At - same.At).TotalMinutes < 10)
                {
                    if (e.At > same.At) { same.At = e.At; Items.Remove(same); Items.Add(same); }
                    continue;
                }
                Items.Add(e);
            }
            Items = Items.OrderBy(x => x.At).ToList();
            if (Items.Count > Max) Items.RemoveRange(0, Items.Count - Max);
            Save();
        }

        public void Save()
        {
            SeenUntil = DateTime.UtcNow;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer { MaxJsonLength = 20000000 }.Serialize(this), new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }
    }

    // Watches one folder (or one file). Read only: it never opens or changes the files.
    public class FolderWatch : IDisposable
    {
        class Pend { public DateTime Last; public bool New, Del, Mod, ViaTemp; public string From; }

        const int MaxNames = 20000;
        public readonly string Target;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Names = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // file name -> where it is
        int named;
        void Name(string path) { if (named < MaxNames && Names.TryAdd(Path.GetFileName(path), path)) named++; }
        readonly string[] own;                  // our own data must not report itself
        readonly Action<List<LogEntry>, bool> found;  // called on a worker thread; true = from the catch-up scan
        readonly DateTime since;
        readonly Dictionary<string, Pend> pending = new Dictionary<string, Pend>(StringComparer.OrdinalIgnoreCase);
        readonly Timer timer;
        FileSystemWatcher fsw;
        string root; volatile string only;
        public string Only { get { return only; } }                 // the file's name, when just one file is watched
        readonly Action<string> moved;                             // that file was given another name
        string newName;
        volatile bool dead;
        int busy;
        DateTime nextTry = DateTime.MinValue, scanFrom;

        static readonly Regex junk = new Regex(@"^(~.*|.*\.(tmp|temp|crdownload|part|partial|lock|ldb|laccdb)|thumbs\.db|desktop\.ini|[0-9a-f]{8})$", RegexOptions.IgnoreCase);
        static readonly Regex junkDir = new Regex(@"\\(\.git|node_modules|__pycache__|\$recycle\.bin|system volume information)(\\|$)", RegexOptions.IgnoreCase);

        public FolderWatch(string target, DateTime since, string dataFile, Action<List<LogEntry>, bool> found, Action<string> moved = null)
        {
            Target = target; this.since = scanFrom = since; this.found = found; this.moved = moved;
            string dir = Path.GetDirectoryName(dataFile);
            own = new[] { dataFile, Path.Combine(dir, "errors.log"), Path.Combine(dir, "history"), Path.Combine(dir, "inbox"), Path.Combine(dir, "worklog.json"), Path.Combine(dir, "Work log.xlsx") };
            timer = new Timer(delegate { Tick(); }, null, 50, 700);
        }

        public bool Watching { get { return fsw != null || nextTry == DateTime.MinValue; } }   // false only after a failed try

        bool Ignored(string p)
        {
            if (only != null) return !string.Equals(Path.GetFileName(p), only, StringComparison.OrdinalIgnoreCase);      // chosen by hand: any type will do
            return junk.IsMatch(Path.GetFileName(p)) || junkDir.IsMatch(p) || own.Any(o => p.StartsWith(o, StringComparison.OrdinalIgnoreCase));
        }

        void Tick()
        {
            if (dead || Interlocked.Exchange(ref busy, 1) == 1) return;
            try
            {
                if (fsw == null)
                {
                    if (DateTime.UtcNow < nextTry) return;
                    nextTry = DateTime.UtcNow.AddSeconds(45);   // a disconnected drive is tried again later
                    if (Directory.Exists(Target)) root = Target;
                    else if (File.Exists(Target)) { root = Path.GetDirectoryName(Target); only = Path.GetFileName(Target); }
                    else return;
                    DateTime from = scanFrom;
                    Listen();
                    Scan(from);
                }
                Flush();
            }
            catch (Exception) { Drop(); }
            finally { busy = 0; }
        }

        void Listen()
        {
            var w = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = only == null, InternalBufferSize = 65536,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            w.Created += delegate(object s, FileSystemEventArgs e) { if (!Ignored(e.FullPath)) lock (pending) Created(e.FullPath, false); };
            w.Changed += delegate(object s, FileSystemEventArgs e)
            { if (!Ignored(e.FullPath)) lock (pending) { var p = Get(e.FullPath); if (!p.New && !p.Del) p.Mod = true; } };
            w.Deleted += delegate(object s, FileSystemEventArgs e) { if (!Ignored(e.FullPath)) lock (pending) Deleted(e.FullPath); };
            w.Renamed += delegate(object s, RenamedEventArgs e)
            {
                bool a = Ignored(e.OldFullPath), b = Ignored(e.FullPath);
                lock (pending)
                {
                    // Word and Excel save by writing a temporary file and swapping names
                    if (a && b) return;
                    if (b) { Deleted(e.OldFullPath); if (only != null) newName = junk.IsMatch(Path.GetFileName(e.FullPath)) ? null : e.FullPath; return; }
                    if (a) { Created(e.FullPath, true); return; }
                    Pend o; pending.TryGetValue(e.OldFullPath, out o);
                    pending.Remove(e.OldFullPath);
                    var n = Get(e.FullPath);
                    if (o != null && o.New) n.New = true; else n.From = o != null && o.From != null ? o.From : e.OldFullPath;
                }
            };
            w.Error += delegate { scanFrom = DateTime.UtcNow.AddSeconds(-30); nextTry = DateTime.UtcNow.AddSeconds(5); Drop(); };
            w.EnableRaisingEvents = true;
            fsw = w;
        }

        void Drop() { var w = fsw; fsw = null; if (w != null) w.Dispose(); }

        Pend Get(string p)
        {
            Pend x;
            if (!pending.TryGetValue(p, out x)) pending[p] = x = new Pend();
            x.Last = DateTime.UtcNow;
            return x;
        }

        void Created(string p, bool viaTemp)
        {
            var x = Get(p);
            if (x.Del) { x.Del = false; x.Mod = true; } else if (!x.Mod) { x.New = true; x.ViaTemp = viaTemp; }
        }

        void Deleted(string p)
        {
            var x = Get(p);
            if (x.New) { pending.Remove(p); return; }
            x.Del = true; x.Mod = false; x.From = null;
        }

        void Flush()
        {
            List<KeyValuePair<string, Pend>> ready;
            lock (pending)
            {
                DateTime old = DateTime.UtcNow.AddSeconds(-2);
                ready = pending.Where(k => k.Value.Last < old).ToList();
                foreach (var k in ready) pending.Remove(k.Key);
            }
            if (ready.Count == 0) return;
            var res = new List<LogEntry>();
            if (ready.Count > 60) res.Add(new LogEntry { At = DateTime.UtcNow, Kind = "many", Path = root, Old = ready.Count.ToString() });
            else foreach (var k in ready)
                {
                    var p = k.Value;
                    // the one file is gone and the new name is there: renamed. (Some programs rename the old one and write a new one; then it is still there.)
                    if (only != null && p.Del && newName != null && !File.Exists(Target) && File.Exists(newName))
                    {
                        res.Add(new LogEntry { At = p.Last, Kind = "ren", Path = newName, Old = Target });
                        if (!dead) { found(res, false); if (moved != null) moved(newName); }
                        return;
                    }
                    string kind = p.Del ? "del" : p.From != null ? "ren" : p.New ? "new" : "mod";
                    if (kind == "new" && p.ViaTemp && File.Exists(k.Key) && (DateTime.UtcNow - File.GetCreationTimeUtc(k.Key)).TotalMinutes > 1) kind = "mod";
                    if (kind == "del") { string gone; if (Names.TryGetValue(Path.GetFileName(k.Key), out gone) && gone == k.Key && Names.TryRemove(Path.GetFileName(k.Key), out gone)) named--; }
                    else if (File.Exists(k.Key)) Name(k.Key);
                    if (kind == "mod" && !File.Exists(k.Key)) continue;     // folders "change" whenever something inside does
                    res.Add(new LogEntry { At = p.Last, Kind = kind, Path = k.Key, Old = p.From });
                }
            if (res.Count > 0 && !dead) found(res, false);
        }

        // Catches up on what changed while the bubble was closed. Dates only; bounded in time and size.
        void Scan(DateTime from)
        {
            var res = new List<LogEntry>();
            if (only != null)
            {
                var f = new FileInfo(Target); Name(Target);
                if (f.Exists && f.LastWriteTimeUtc > from && !dead) found(new List<LogEntry> { new LogEntry { At = f.LastWriteTimeUtc > DateTime.UtcNow ? DateTime.UtcNow : f.LastWriteTimeUtc, Kind = "mod", Path = Target } }, true);
                return;
            }
            var clock = Stopwatch.StartNew();
            var todo = new Queue<string>();
            todo.Enqueue(root);
            int seen = 0;
            while (todo.Count > 0 && seen < 60000 && clock.Elapsed.TotalSeconds < 20 && !dead)
            {
                string d = todo.Dequeue();
                try
                {
                    foreach (var i in new DirectoryInfo(d).EnumerateFileSystemInfos())
                    {
                        if (++seen % 500 == 0) Thread.Sleep(5);
                        if ((i.Attributes & FileAttributes.Directory) != 0)
                        {
                            if (only == null && (i.Attributes & FileAttributes.ReparsePoint) == 0 && !Ignored(i.FullName)) todo.Enqueue(i.FullName);
                            continue;
                        }
                        if (Ignored(i.FullName)) continue;
                        Name(i.FullName);
                        bool fresh = i.CreationTimeUtc > from;
                        if (!fresh && i.LastWriteTimeUtc <= from) continue;
                        DateTime at = i.LastWriteTimeUtc > i.CreationTimeUtc ? i.LastWriteTimeUtc : i.CreationTimeUtc;
                        if (at > DateTime.UtcNow) at = DateTime.UtcNow;
                        res.Add(new LogEntry { At = at, Kind = fresh ? "new" : "mod", Path = i.FullName });
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            res = res.OrderByDescending(x => x.At).Take(40).ToList();
            if (res.Count > 0 && !dead) found(res, true);
        }

        public void Dispose() { dead = true; timer.Dispose(); Drop(); }
    }
}
