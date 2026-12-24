using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IOPath = System.IO.Path;
using WF = System.Windows.Forms;
using SD = System.Drawing;

[assembly: AssemblyTitle("TaskBubble")]
[assembly: AssemblyVersion("8.6.0.0")]

namespace TaskBubble
{
    // ---------------------------------------------------------------- data
    public class TaskItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Note { get; set; }           // where I stopped, one line
        public string Notes { get; set; }          // free notes
        public string Folder { get; set; }         // folder or file to open
        public double Hue { get; set; }
        public DateTime LastActive { get; set; }   // UTC
        public DateTime? DoneAt { get; set; }      // UTC
        public string LastFile { get; set; }       // last file of its folder seen open
        public DateTime? LastFileAt { get; set; }  // UTC
        public string Day { get; set; }            // the day DaySecs belongs to
        public double DaySecs { get; set; }
        public double Secs { get; set; }           // work on it so far, all days
        public DateTime? Added { get; set; }       // UTC
        public DateTime? Started { get; set; }     // UTC, first work on it

        static string DayOf(DateTime utc) { return utc.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); }
        public int Today() { return Day == DayOf(DateTime.UtcNow) ? (int)DaySecs : 0; }
        public void Worked(double seconds, DateTime utc)
        {
            string d = DayOf(utc);
            if (Day != d) { Day = d; DaySecs = 0; }
            DaySecs += seconds; Secs += seconds;
            if (Started == null) Started = utc.AddSeconds(-seconds);
        }
    }

    public class Store
    {
        public List<TaskItem> Tasks { get; set; }
        public string CurrentId { get; set; }
        public bool HasPos { get; set; }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public int Motion { get; set; }           // 0 free (floats, sinks, bounces, rests), 2 stay
        public bool Cat { get; set; }
        public bool ShellMenu { get; set; }       // "add task" when right-clicking a folder in Windows
        public bool AskNote { get; set; }
        public bool English { get; set; }         // language of the program; Arabic unless chosen
        public bool Auto { get; set; }            // knows the task from the open file
        public bool Sheet { get; set; }           // finished tasks and hours of work go to an Excel file
        public bool Resume { get; set; }          // "carry on" card after being away
        public bool Calm { get; set; }            // rests on battery
        public bool Polite { get; set; }          // keeps away from the mouse and from typing; Ctrl holds it
        public bool Shy { get; set; }             // keeps off videos playing in a window
        public bool Cinema { get; set; }          // hides while something fills the screen
        public bool Veil { get; set; }            // left out of screen sharing and screenshots
        public DateTime? LastSeen { get; set; }   // UTC, last time the user was at the computer
        public string NudgeDay { get; set; }      // a forgotten task is mentioned once a day

        private string file;

        public Store() { Tasks = new List<TaskItem>(); AskNote = true; Cat = true; ShellMenu = true; Auto = Sheet = Resume = Calm = Cinema = Polite = Shy = Veil = true; }

        public static Store Load(string file)
        {
            Store s = null;
            if (File.Exists(file))
            {
                try { s = new JavaScriptSerializer().Deserialize<Store>(File.ReadAllText(file, Encoding.UTF8)); }
                catch (Exception)
                {
                    // never overwrite a file we could not read
                    File.Copy(file, file + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
                }
            }
            if (s == null) s = new Store();
            if (s.Tasks == null) s.Tasks = new List<TaskItem>();
            if (s.Motion != 2) s.Motion = 0;
            s.file = file;
            return s;
        }

        public void Save()
        {
            string json = new JavaScriptSerializer().Serialize(this);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, file + ".bak");
            else File.Move(tmp, file);
        }

        [ScriptIgnore]
        public IEnumerable<TaskItem> Open { get { return Tasks.Where(t => t.DoneAt == null); } }
        public TaskItem Current() { return Open.FirstOrDefault(t => t.Id == CurrentId); }

        public TaskItem Add(string title)
        {
            var t = new TaskItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = title,
                Note = "", Notes = "", Folder = "",
                Hue = (Tasks.Count * 137.5 + 200) % 360,
                LastActive = DateTime.UtcNow, Added = DateTime.UtcNow
            };
            Tasks.Add(t);
            if (Current() == null) CurrentId = t.Id;
            return t;
        }
    }

    // ---------------------------------------------------------------- text helpers
    // Arabic or English, chosen in the settings
    public static class Tr
    {
        public static bool En;
        public static string T(string ar, string en) { return En ? en : ar; }
        public static FlowDirection Flow { get { return En ? FlowDirection.LeftToRight : FlowDirection.RightToLeft; } }
        public static TextAlignment Near { get { return En ? TextAlignment.Left : TextAlignment.Right; } }      // for file names, which always read left to right
        public static MessageBoxOptions Box { get { return En ? MessageBoxOptions.None : MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign; } }
    }

    public static class Ar
    {
        static string Few(int n, string one, string many) { return n + " " + (n == 1 ? one : many); }

        static string Count(int n, string one, string two, string few, string many)
        {
            if (n == 1) return "من " + one;
            if (n == 2) return "من " + two;
            if (n <= 10) return "من " + n + " " + few;
            return "من " + n + " " + many;
        }

        public static string Ago(DateTime utc)
        {
            TimeSpan d = DateTime.UtcNow - utc;
            if (Tr.En) return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? (int)d.TotalMinutes + " min ago" : d.TotalDays < 1 ? Few((int)d.TotalHours, "hour", "hours") + " ago" : Few((int)d.TotalDays, "day", "days") + " ago";
            if (d.TotalMinutes < 1) return "دلوقتي";
            if (d.TotalHours < 1) return Count((int)d.TotalMinutes, "دقيقة", "دقيقتين", "دقايق", "دقيقة");
            if (d.TotalDays < 1) return Count((int)d.TotalHours, "ساعة", "ساعتين", "ساعات", "ساعة");
            return Count((int)d.TotalDays, "يوم", "يومين", "أيام", "يوم");
        }

        static string Some(int n, string one, string two, string few, string many) { return n == 1 ? one : n == 2 ? two : n + " " + (n <= 10 ? few : many); }

        // a length of time: "ساعة و 20 دقيقة"
        public static string Span(double seconds)
        {
            int m = (int)(seconds / 60), h = m / 60;
            if (Tr.En) return m < 1 ? "under a minute" : h >= 24 ? Few(h / 24, "day", "days") : h == 0 ? m + " min" : h + " h" + (m % 60 == 0 ? "" : " " + m % 60 + " min");
            if (m < 1) return "أقل من دقيقة";
            if (h >= 24) return Some(h / 24, "يوم", "يومين", "أيام", "يوم");
            string min = Some(m % 60, "دقيقة", "دقيقتين", "دقايق", "دقيقة");
            if (h == 0) return min;
            string hour = Some(h, "ساعة", "ساعتين", "ساعات", "ساعة");
            return m % 60 == 0 ? hour : hour + " و " + min;
        }

        // hours really worked, short enough for a bubble; never turned into days
        public static string Worked(double seconds, bool touched = false)
        {
            int m = (int)(seconds / 60), h = m / 60;
            if (m < 1 && seconds >= 1) return Tr.T("أقل من دقيقة", "Under a minute");
            if (m < 1) return touched ? Tr.T("مفيش وقت لسه", "No time yet") : Tr.T("لسه ما بدأتش", "Not started");     // touched: its files changed, but not in front of the user
            if (h == 0) return Tr.En ? m + " min" : Some(m, "دقيقة", "دقيقتين", "دقايق", "دقيقة");
            return Tr.En ? h + " h" + (m % 60 == 0 ? "" : " " + m % 60 + " min") : m % 60 == 0 ? Some(h, "ساعة", "ساعتين", "ساعات", "ساعة") : h + " س و " + m % 60 + " د";
        }

        public static bool Stale(DateTime utc) { return (DateTime.UtcNow - utc).TotalDays >= 3; }
    }

    // ---------------------------------------------------------------- small cards
    public class Card : Window
    {
        protected readonly StackPanel Body = new StackPanel { Margin = new Thickness(20, 14, 20, 16) };

        public Card(double width, bool activate)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = activate;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            Width = width;
            Title = "TaskBubble";
            FlowDirection = Tr.Flow;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            Content = Glass.Wrap(this, Body);
            SourceInitialized += delegate { Veil.Apply(new WindowInteropHelper(this).Handle); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        }

        protected TextBlock Label(string s, double size, bool dim)
        {
            var t = new TextBlock
            {
                Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(dim ? Color.FromRgb(214, 226, 250) : Colors.White), Effect = Glass.Shadow(),
                Margin = new Thickness(0, 4, 0, 4)
            };
            Body.Children.Add(t);
            return t;
        }

        protected TextBox Box(string s, int lines)
        {
            var t = new TextBox
            {
                Text = s ?? "", FontSize = 15, Padding = new Thickness(8, 6, 8, 6),
                TextWrapping = TextWrapping.Wrap, AcceptsReturn = lines > 1,
                MinHeight = lines > 1 ? 26 * lines : 36, MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Color.FromArgb(232, 255, 255, 255)), BorderBrush = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255))
            };
            Body.Children.Add(t);
            return t;
        }

        protected void Buttons(string ok, Action save)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            var c = Glass.Pill(Tr.T("إلغاء", "Cancel"), false, Close);
            c.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(Glass.Pill(ok, true, save)); row.Children.Add(c);
            Body.Children.Add(row);
        }
    }

    public class AddCard : Card
    {
        public readonly TextBox Titles;
        public AddCard(Action<string[]> done) : base(380, true)
        {
            Label(Tr.T("تاسك جديد", "New task"), 17, false).FontWeight = FontWeights.SemiBold;
            Titles = Box("", 3);
            Label(Tr.T("كل سطر بيبقى تاسك لوحده · Ctrl+Enter يحفظ", "One task per line · Ctrl+Enter saves"), 12, true);
            Action save = delegate
            {
                var lines = Titles.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                Close();
                if (lines.Length > 0) done(lines);
            };
            Buttons(Tr.T("ضيف", "Add"), save);
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            { if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { e.Handled = true; save(); } };
            Loaded += delegate { Activate(); Titles.Focus(); };
        }
    }

    public class EditCard : Card
    {
        public readonly TextBox TitleBox, NoteBox, NotesBox, FolderBox;
        public readonly Action Save;

        public EditCard(TaskItem t, bool toNotes, Action done) : base(420, true)
        {
            Label(Tr.T("التاسك", "Task"), 13, true);
            TitleBox = Box(t.Title, 1);
            Label(Tr.T("وقفت فين؟", "Where did you stop?"), 13, true);
            NoteBox = Box(t.Note, 1);
            Label(Tr.T("ملاحظات", "Notes"), 13, true);
            NotesBox = Box(t.Notes, 4);
            Label(Tr.T("الفولدر أو الملف (أو اسحبه من ويندوز وارميه على الفقاعة)", "Folder or file (or drag it onto the bubble)"), 13, true);
            FolderBox = Box(t.Folder, 1);
            FolderBox.FlowDirection = FlowDirection.LeftToRight;
            FolderBox.TextWrapping = TextWrapping.NoWrap;
            FolderBox.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            Body.Children.Remove(FolderBox);
            var row = new DockPanel();
            foreach (bool one in new[] { true, false })
            {
                bool file = one;
                var pick = Glass.Pill(file ? Tr.T("ملف…", "File…") : Tr.T("فولدر…", "Folder…"), false, delegate
                {
                    string p = Shell.Pick(new WindowInteropHelper(this).Handle, Shell.Clean(FolderBox.Text), file);
                    if (p != null) FolderBox.Text = p;
                });
                pick.Margin = new Thickness(6, 0, 0, 0); pick.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(pick, Dock.Right);
                row.Children.Add(pick);
            }
            row.Children.Add(FolderBox);
            Body.Children.Add(row);
            Save = delegate
            {
                if (TitleBox.Text.Trim().Length > 0) t.Title = TitleBox.Text.Trim();
                t.Note = NoteBox.Text.Trim();
                t.Notes = NotesBox.Text.Trim();
                t.Folder = Shell.Clean(FolderBox.Text);
                Close();
                done();
            };
            Buttons(Tr.T("احفظ", "Save"), Save);
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter) return;
                var tb = Keyboard.FocusedElement as TextBox;
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 || (tb != null && !tb.AcceptsReturn)) { e.Handled = true; Save(); }
            };
            Loaded += delegate { Activate(); var b = toNotes ? NotesBox : NoteBox; b.Focus(); b.CaretIndex = b.Text.Length; };
        }
    }

    // appears after switching, never takes the keyboard by itself, goes away if ignored
    public class NoteCard : Card
    {
        public NoteCard(TaskItem t, Action<string> done) : base(320, false)
        {
            string name = t.Title.Length > 40 ? t.Title.Substring(0, 40) + "…" : t.Title;
            Label(Tr.T("وقفت فين في «", "Where did you stop in “") + name + Tr.T("»؟", "”?"), 14, false);
            var box = Box(t.Note, 1);
            Label(Tr.T("Enter يحفظ · لو سبتها هتختفي لوحدها", "Enter saves · ignore it and it goes away"), 11.5, true);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
            timer.Tick += delegate { if (!box.IsKeyboardFocused && !IsMouseOver) Close(); };
            timer.Start();
            Closed += delegate { timer.Stop(); };
            box.GotKeyboardFocus += delegate { box.SelectAll(); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e)
            { if (e.Key == Key.Enter) { e.Handled = true; string v = box.Text.Trim(); Close(); done(v); } };
        }
    }

    // ---------------------------------------------------------------- right click menu
    public class MenuEntry
    {
        public string Text;          // null = separator
        public Action Act;
        public bool Checked;
        public MenuEntry(string text, Action act, bool on) { Text = text; Act = act; Checked = on; }
    }

    public class MenuCard : Card
    {
        bool closing;
        public MenuCard(string title, List<MenuEntry> items) : base(256, true)
        {
            Body.Margin = new Thickness(10, 12, 10, 12);
            if (title != null)
            {
                var h = Label(title, 13.5, false);
                h.FontWeight = FontWeights.Bold; h.Margin = new Thickness(12, 2, 12, 6);
                h.TextWrapping = TextWrapping.NoWrap; h.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            foreach (var m in items)
            {
                if (m.Text == null) { Body.Children.Add(new Border { Height = 1, Margin = new Thickness(14, 5, 14, 5), Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)) }); continue; }
                MenuEntry e = m;
                var t = new TextBlock { Text = (m.Checked ? "✓  " : "") + m.Text, Foreground = Brushes.White, FontSize = 14.5, Effect = Glass.Shadow() };
                if (m.Checked) t.FontWeight = FontWeights.SemiBold;
                Body.Children.Add(Glass.Row(t, delegate { Shut(); e.Act(); }));
            }
            KeyboardNavigation.SetDirectionalNavigation(Body, KeyboardNavigationMode.Cycle);
            Closing += delegate { closing = true; };
            Deactivated += delegate { Shut(); };
            Loaded += delegate { Activate(); Focus(); };
        }
        void Shut() { if (!closing) { closing = true; Close(); } }
    }

    // ---------------------------------------------------------------- what happened in the folder
    public class HistoryCard : Card
    {
        static readonly Dictionary<string, Color> tints = new Dictionary<string, Color> { { "new", Color.FromRgb(150, 245, 180) }, { "mod", Color.FromRgb(150, 215, 255) }, { "del", Color.FromRgb(255, 170, 165) }, { "ren", Color.FromRgb(255, 224, 130) }, { "many", Color.FromRgb(225, 190, 255) } };

        public static string FileOf(LogEntry e) { return e.Kind == "many" ? e.Old + Tr.T(" ملف", " files") : IOPath.GetFileName(e.Path); }
        public static string What(LogEntry e)
        {
            return e.Kind == "new" ? Tr.T("جديد", "New") : e.Kind == "mod" ? Tr.T("اتعدّل", "Changed") : e.Kind == "del" ? Tr.T("اتمسح", "Deleted") : e.Kind == "ren" ? Tr.T("اسمه اتغيّر", "Renamed") : e.Kind == "many" ? Tr.T("تغييرات كتير", "Many changes") : e.Kind;
        }

        public HistoryCard(TaskItem t, TaskLog log, bool watching, Action<string> open) : base(400, true)
        {
            var h = Label(Tr.T("تحديثات «", "Changes in “") + t.Title + Tr.T("»", "”"), 16, false);
            h.FontWeight = FontWeights.Bold; h.MaxHeight = 44; h.TextTrimming = TextTrimming.CharacterEllipsis;
            if (!watching) Label(Tr.T("المكان ده مش متاح دلوقتي، هحاول تاني لوحدي", "It is not available now, I will keep trying"), 12, true);
            var list = new StackPanel();
            foreach (var x in Enumerable.Reverse(log.Items).Take(100))
            {
                LogEntry e = x;
                var top = new DockPanel();
                var when = new TextBlock { Text = Ar.Ago(e.At), FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(214, 226, 250)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                var kind = new TextBlock { Text = What(e), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(tints.ContainsKey(e.Kind) ? tints[e.Kind] : Colors.White), Width = Tr.En ? 98 : 82, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(when, Dock.Right); DockPanel.SetDock(kind, Dock.Left);
                top.Children.Add(kind); top.Children.Add(when);
                top.Children.Add(new TextBlock { Text = FileOf(e), FontSize = 13.5, Foreground = Brushes.White, FlowDirection = FlowDirection.LeftToRight, TextAlignment = Tr.Near, TextTrimming = TextTrimming.CharacterEllipsis });
                top.Effect = Glass.Shadow();
                var row = Glass.Row(top, delegate { Close(); open(e.Path); });
                row.Padding = new Thickness(8, 5, 8, 5);
                row.IsEnabled = e.Kind != "del";
                row.ToolTip = (e.Kind == "ren" ? Tr.T("كان: ", "Was: ") + IOPath.GetFileName(e.Old) + "\n" : "") + e.Path + "\n" + e.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                list.Children.Add(row);
            }
            if (list.Children.Count == 0) Label(Tr.T("لسه مفيش تحديثات. أي ملف يتضاف أو يتعدّل هنا هيتسجل لوحده.", "Nothing yet. Files added or changed here are noted by themselves."), 13.5, true);
            else Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(-6, 4, -6, 0) });
            var close = Glass.Pill(Tr.T("اقفل", "Close"), false, Close);
            close.HorizontalAlignment = HorizontalAlignment.Left; close.Margin = new Thickness(0, 10, 0, 0);
            Body.Children.Add(close);
            Loaded += delegate { Activate(); };
        }
    }
}
