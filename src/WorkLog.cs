using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace TaskBubble
{
    // ---------------------------------------------------------------- what was worked on, kept apart from the tasks: it outlives them
    public class DoneRow
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Folder { get; set; }
        public DateTime Started { get; set; }      // UTC
        public DateTime? Ended { get; set; }       // UTC; empty when it was brought back
        public double Secs { get; set; }
        public bool Dirty { get; set; }            // not in the sheet yet
        public int Stamp { get; set; }
    }

    public class DayPart { public string Id { get; set; } public string Title { get; set; } public double Secs { get; set; } }

    public class DayRow
    {
        public string Day { get; set; }            // yyyy-MM-dd, local
        public List<DayPart> Parts { get; set; }
        public bool Dirty { get; set; }
        public int Stamp { get; set; }
        public double Total() { return Parts.Sum(p => p.Secs); }
    }

    public class WorkLog
    {
        public List<DoneRow> Done { get; set; }
        public List<DayRow> Days { get; set; }
        string file; bool unsaved;

        public WorkLog() { Done = new List<DoneRow>(); Days = new List<DayRow>(); }

        public static WorkLog Load(string file)
        {
            WorkLog w = null;
            if (File.Exists(file))
            {
                try { w = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<WorkLog>(File.ReadAllText(file, Encoding.UTF8)); }
                catch (Exception) { File.Copy(file, file + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); }      // never overwrite a file we could not read
            }
            if (w == null) w = new WorkLog();
            w.file = file;
            return w;
        }

        public void Save()
        {
            if (!unsaved) return;
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(this), new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, file + ".bak"); else File.Move(tmp, file);
            unsaved = false;
        }

        [ScriptIgnore] public bool Dirty { get { return Done.Any(d => d.Dirty) || Days.Any(d => d.Dirty); } }

        static string DayOf(DateTime utc) { return utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }

        public double On(DateTime utc) { string k = DayOf(utc); var d = Days.LastOrDefault(x => x.Day == k); return d == null ? 0 : d.Total(); }

        public void Add(TaskItem t, double secs, DateTime utc)
        {
            string k = DayOf(utc);
            var d = Days.LastOrDefault(x => x.Day == k);
            if (d == null) Days.Add(d = new DayRow { Day = k, Parts = new List<DayPart>() });
            var p = d.Parts.FirstOrDefault(x => x.Id == t.Id);
            if (p == null) d.Parts.Add(p = new DayPart { Id = t.Id });
            p.Title = t.Title; p.Secs += secs;
            d.Dirty = unsaved = true; d.Stamp++;
        }

        public void Finish(TaskItem t)
        {
            var r = Done.FirstOrDefault(x => x.Id == t.Id);
            if (r == null) Done.Add(r = new DoneRow { Id = t.Id });
            r.Title = t.Title; r.Folder = t.Folder; r.Secs = t.Secs; r.Ended = t.DoneAt;
            r.Started = t.Started ?? t.Added ?? t.LastActive;
            r.Dirty = unsaved = true; r.Stamp++;
        }

        public void Reopen(TaskItem t)
        {
            var r = Done.FirstOrDefault(x => x.Id == t.Id);
            if (r != null) { r.Ended = null; r.Dirty = unsaved = true; r.Stamp++; }
        }

        // a copy to write from, while the counting goes on
        public WorkLog Copy()
        {
            var j = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return j.Deserialize<WorkLog>(j.Serialize(this));
        }

        public void Written(WorkLog copy)
        {
            foreach (var c in copy.Done) { var r = Done.FirstOrDefault(x => x.Id == c.Id); if (r != null && r.Stamp == c.Stamp) r.Dirty = false; }
            foreach (var c in copy.Days) { var r = Days.FirstOrDefault(x => x.Day == c.Day); if (r != null && r.Stamp == c.Stamp) r.Dirty = false; }
            unsaved = true;
        }
    }

    // ---------------------------------------------------------------- the Excel file. Rows are added to the file as it is,
    // so colours, notes or columns the user put in it stay.
    public static class Sheet
    {
        class Unknown : Exception { }              // not laid out as ours any more

        const string M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string TypeBook = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", TypeSheet = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml", TypeStyle = "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml";

        //                                   0 title            1 start date       2 start time        3 end date        4 end time          5 time               6 folder      7
        static readonly string[] doneAr = { "المهمة", "تاريخ البداية", "وقت البداية", "تاريخ النهاية", "وقت النهاية", "الوقت الفعلي", "الفولدر أو الملف", "ID" };
        static readonly string[] doneEn = { "Task", "Start date", "Start time", "End date", "End time", "Actual time", "Folder or file", "ID" };
        static readonly string[] dayAr = { "التاريخ", "اليوم", "ساعات العمل الفعلية", "اشتغلت على" };
        static readonly string[] dayEn = { "Date", "Day", "Actual working hours", "Worked on" };
        static readonly int[] doneStyle = { 2, 3, 4, 3, 4, 5, 2, 2 }, dayStyle = { 3, 2, 5, 2 };
        static readonly double[] doneWide = { 44, 14, 13, 14, 13, 14, 60, 10 }, dayWide = { 14, 13, 21, 90 };

        // false: the file is open in Excel (or cannot be written now); nothing was changed
        public static bool Write(string file, WorkLog log)
        {
            string tmp = file + ".tmp";
            try
            {
                if (File.Exists(file))
                {
                    using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    try
                    {
                        File.Copy(file, tmp, true);
                        using (var p = Package.Open(tmp, FileMode.Open, FileAccess.ReadWrite)) Fill(p, log, false);
                        File.Replace(tmp, file, null);
                        return true;
                    }
                    catch (IOException) { throw; }
                    catch (UnauthorizedAccessException) { throw; }
                    catch (Exception)
                    {
                        // it cannot be understood any more: it is kept under another name, and a new one is made from the log
                        string name = Path.GetFileNameWithoutExtension(file), dir = Path.GetDirectoryName(file);
                        File.Move(file, Path.Combine(dir, name + " " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture) + ".xlsx"));
                    }
                }
                using (var p = Package.Open(tmp, FileMode.Create, FileAccess.ReadWrite)) { Make(p); Fill(p, log, true); }
                File.Move(tmp, file);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { } }
        }

        static void Put(PackagePart p, string xml) { using (var s = p.GetStream(FileMode.Create)) { var b = new UTF8Encoding(false).GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + xml); s.Write(b, 0, b.Length); } }

        static string Letter(int c) { string s = ""; for (c++; c > 0; c = (c - 1) / 26) s = (char)('A' + (c - 1) % 26) + s; return s; }

        static void Make(Package p)
        {
            var book = p.CreatePart(new Uri("/xl/workbook.xml", UriKind.Relative), TypeBook, CompressionOption.Normal);
            p.CreateRelationship(book.Uri, TargetMode.Internal, R + "/officeDocument");
            Put(book, "<workbook xmlns=\"" + M + "\" xmlns:r=\"" + R + "\"><sheets><sheet name=\"" + Tr.T("المهام اللي خلصت", "Finished tasks") + "\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"" + Tr.T("ساعات كل يوم", "Daily hours") + "\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>");
            var style = p.CreatePart(new Uri("/xl/styles.xml", UriKind.Relative), TypeStyle, CompressionOption.Normal);
            book.CreateRelationship(style.Uri, TargetMode.Internal, R + "/styles", "rId3");
            string font = "<name val=\"Segoe UI\"/>", mid = "applyAlignment=\"1\"><alignment vertical=\"center\"", xf = "<xf fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" ";
            Put(style, "<styleSheet xmlns=\"" + M + "\"><numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"d\\ mmm\\ yyyy\"/><numFmt numFmtId=\"165\" formatCode=\"[h]:mm\"/></numFmts>"
                + "<fonts count=\"3\"><font><sz val=\"11\"/>" + font + "</font><font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/>" + font + "</font><font><b/><sz val=\"11\"/><color rgb=\"FF1F4E79\"/>" + font + "</font></fonts>"
                + "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF2F6EA5\"/></patternFill></fill></fills>"
                + "<borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"6\">" + xf + "/>"
                + "<xf fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" " + mid + " horizontal=\"center\"/></xf>"
                + xf + mid + "/></xf>" + xf + "numFmtId=\"164\" applyNumberFormat=\"1\" " + mid + " horizontal=\"center\"/></xf>" + xf + "numFmtId=\"18\" applyNumberFormat=\"1\" " + mid + " horizontal=\"center\"/></xf>"
                + "<xf fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" numFmtId=\"165\" applyFont=\"1\" applyNumberFormat=\"1\" " + mid + " horizontal=\"center\"/></xf></cellXfs></styleSheet>");
            for (int n = 0; n < 2; n++)
            {
                var part = p.CreatePart(new Uri("/xl/worksheets/sheet" + (n + 1) + ".xml", UriKind.Relative), TypeSheet, CompressionOption.Normal);
                book.CreateRelationship(part.Uri, TargetMode.Internal, R + "/worksheet", "rId" + (n + 1));
                string[] names = n == 0 ? Tr.En ? doneEn : doneAr : Tr.En ? dayEn : dayAr;
                int[] st = n == 0 ? doneStyle : dayStyle; double[] wide = n == 0 ? doneWide : dayWide;
                int shown = n == 0 ? names.Length - 1 : names.Length;
                var x = new StringBuilder("<worksheet xmlns=\"" + M + "\"><sheetViews><sheetView " + (Tr.En ? "" : "rightToLeft=\"1\" ") + (n == 0 ? "tabSelected=\"1\" " : "") + "workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><sheetFormatPr defaultRowHeight=\"20\" customHeight=\"1\"/><cols>");
                for (int i = 0; i < names.Length; i++) x.Append("<col min=\"" + (i + 1) + "\" max=\"" + (i + 1) + "\" width=\"" + wide[i].ToString(CultureInfo.InvariantCulture) + "\" style=\"" + st[i] + "\" customWidth=\"1\"" + (i >= shown ? " hidden=\"1\"" : "") + "/>");
                x.Append("</cols><sheetData><row r=\"1\" ht=\"26\" customHeight=\"1\">");
                for (int i = 0; i < names.Length; i++) x.Append("<c r=\"" + Letter(i) + "1\" s=\"1\" t=\"inlineStr\"><is><t>" + names[i] + "</t></is></c>");
                Put(part, x + "</row></sheetData><autoFilter ref=\"A1:" + Letter(shown - 1) + "1\"/></worksheet>");
            }
            // the workbook needs a view for the panes to belong to
            Put(book, Text(book).Replace("<sheets>", "<bookViews><workbookView/></bookViews><sheets>"));
        }

        static string Text(PackagePart p) { using (var r = new StreamReader(p.GetStream(FileMode.Open, FileAccess.Read), Encoding.UTF8)) { string s = r.ReadToEnd(); return s.StartsWith("<?xml") ? s.Substring(s.IndexOf("?>") + 2).TrimStart() : s; } }

        // one sheet, open for changes
        class Page
        {
            public XmlDocument X = new XmlDocument { PreserveWhitespace = true };
            public PackagePart Part; public XmlNamespaceManager N; public XmlElement Data; public string[] Shared;
            public int[] Col;                      // where each of our columns is now

            public Page(PackagePart part, string[] shared, string[] ar, string[] en)
            {
                Part = part; Shared = shared;
                using (var s = part.GetStream(FileMode.Open, FileAccess.Read)) X.Load(s);
                N = new XmlNamespaceManager(X.NameTable); N.AddNamespace("m", M);
                Data = X.SelectSingleNode("/m:worksheet/m:sheetData", N) as XmlElement;
                var head = Data == null ? null : Data.SelectSingleNode("m:row[@r='1']", N) as XmlElement;
                if (head == null) throw new Unknown();
                Col = new int[ar.Length];
                for (int i = 0; i < ar.Length; i++)
                {
                    var c = head.SelectNodes("m:c", N).Cast<XmlElement>().FirstOrDefault(k => { string v = Value(k); return v == ar[i] || v == en[i] || ar[i] == "الفولدر أو الملف" && (v == "الفولدر" || v == "Folder"); });
                    if (c == null) throw new Unknown();
                    Col[i] = Column(c);
                    string now = Tr.T(ar[i], en[i]);
                    if (Value(c) != now) SetText(c, now);
                }
                var view = X.SelectSingleNode("/m:worksheet/m:sheetViews/m:sheetView", N) as XmlElement;
                if (view != null) { if (Tr.En) view.RemoveAttribute("rightToLeft"); else view.SetAttribute("rightToLeft", "1"); }
            }

            static int Column(XmlElement c) { int n = 0; foreach (char k in c.GetAttribute("r")) { if (k < 'A' || k > 'Z') break; n = n * 26 + k - 'A' + 1; } return n - 1; }

            public string Value(XmlElement c)
            {
                if (c == null) return "";
                var v = c.SelectSingleNode("m:v", N); string t = c.GetAttribute("t");
                if (t == "inlineStr") return string.Concat(c.SelectNodes("m:is//m:t", N).Cast<XmlNode>().Select(k => k.InnerText));
                if (v == null) return "";
                int i; return t == "s" && int.TryParse(v.InnerText, out i) && i >= 0 && i < Shared.Length ? Shared[i] : v.InnerText;
            }

            public XmlElement Cell(XmlElement row, int c, bool make)
            {
                XmlElement after = null;
                foreach (XmlElement k in row.SelectNodes("m:c", N)) { int at = Column(k); if (at == c) return k; if (at > c) { after = k; break; } }
                if (!make) return null;
                var x = X.CreateElement("c", M);
                x.SetAttribute("r", Letter(c) + row.GetAttribute("r"));
                foreach (XmlElement k in X.SelectNodes("/m:worksheet/m:cols/m:col", N))      // the look of its column
                    if (int.Parse(k.GetAttribute("min")) <= c + 1 && int.Parse(k.GetAttribute("max")) >= c + 1 && k.HasAttribute("style")) x.SetAttribute("s", k.GetAttribute("style"));
                row.InsertBefore(x, after);
                return x;
            }

            static void Empty(XmlElement c) { while (c.FirstChild != null) c.RemoveChild(c.FirstChild); c.RemoveAttribute("t"); }

            public void SetText(XmlElement c, string s)
            {
                Empty(c); if (string.IsNullOrEmpty(s)) return;
                c.SetAttribute("t", "inlineStr");
                var t = X.CreateElement("t", M); var sp = X.CreateAttribute("xml", "space", "http://www.w3.org/XML/1998/namespace"); sp.Value = "preserve"; t.Attributes.Append(sp);
                t.InnerText = new string(s.Where(k => XmlConvert.IsXmlChar(k) || char.IsSurrogate(k)).ToArray());
                c.AppendChild(X.CreateElement("is", M)).AppendChild(t);
            }

            public void SetNumber(XmlElement c, double? v)
            {
                Empty(c); if (v == null) return;
                var x = X.CreateElement("v", M); x.InnerText = v.Value.ToString("R", CultureInfo.InvariantCulture); c.AppendChild(x);
            }

            public Dictionary<string, XmlElement> Rows(int key)
            {
                var d = new Dictionary<string, XmlElement>();
                foreach (XmlElement r in Data.SelectNodes("m:row", N)) { string v = Value(Cell(r, Col[key], false)); if (v != "") d[v] = r; }
                return d;
            }

            int end;                               // last filled row, once known to have nothing below it

            // the first row under everything that is filled in
            public XmlElement Next()
            {
                if (end > 0) { var y = X.CreateElement("row", M); y.SetAttribute("r", (++end).ToString()); Data.AppendChild(y); return y; }
                int last = 1; XmlElement spare = null;
                foreach (XmlElement r in Data.SelectNodes("m:row", N))
                {
                    if (r.SelectNodes("m:c", N).Cast<XmlElement>().Any(c => c.SelectSingleNode("m:v|m:is|m:f", N) != null)) { last = int.Parse(r.GetAttribute("r")); spare = null; }
                    else if (spare == null) spare = r;
                }
                if (spare != null && int.Parse(spare.GetAttribute("r")) == last + 1) { spare.RemoveAttribute("spans"); return spare; }
                var x = X.CreateElement("row", M); x.SetAttribute("r", (last + 1).ToString());
                Data.InsertBefore(x, spare);
                if (spare == null) end = last + 1;
                return x;
            }

            public int Last { get { return Data.SelectNodes("m:row", N).Cast<XmlElement>().Max(r => int.Parse(r.GetAttribute("r"))); } }

            public void Save()
            {
                var size = X.SelectSingleNode("/m:worksheet/m:dimension", N); if (size != null) size.ParentNode.RemoveChild(size);
                foreach (XmlElement r in Data.SelectNodes("m:row", N)) r.RemoveAttribute("spans");
                var f = X.SelectSingleNode("/m:worksheet/m:autoFilter", N) as XmlElement;
                if (f != null) f.SetAttribute("ref", Regex.Replace(f.GetAttribute("ref"), @"\d+$", Last.ToString()));
                using (var s = Part.GetStream(FileMode.Create)) X.Save(s);
            }
        }

        static double Serial(DateTime local) { return Math.Round(local.ToOADate(), 6); }

        static string Clock(double secs) { int m = (int)(secs / 60); return m / 60 + ":" + (m % 60).ToString("00"); }

        static void Fill(Package p, WorkLog log, bool all)
        {
            var root = p.GetRelationshipsByType(R + "/officeDocument").FirstOrDefault();
            if (root == null) throw new Unknown();
            var book = p.GetPart(PackUriHelper.ResolvePartUri(new Uri("/", UriKind.Relative), root.TargetUri));
            var b = new XmlDocument { PreserveWhitespace = true }; using (var s = book.GetStream(FileMode.Open, FileAccess.Read)) b.Load(s);
            var n = new XmlNamespaceManager(b.NameTable); n.AddNamespace("m", M);
            var shared = new string[0];
            var sr = book.GetRelationshipsByType(R + "/sharedStrings").FirstOrDefault();
            if (sr != null)
            {
                var x = new XmlDocument { PreserveWhitespace = true }; using (var s = p.GetPart(PackUriHelper.ResolvePartUri(book.Uri, sr.TargetUri)).GetStream(FileMode.Open, FileAccess.Read)) x.Load(s);
                shared = x.SelectNodes("/m:sst/m:si", n).Cast<XmlNode>().Select(k => string.Concat(k.SelectNodes("m:t|m:r/m:t", n).Cast<XmlNode>().Select(q => q.InnerText))).ToArray();
            }
            var pages = new Page[2];
            for (int i = 0; i < 2; i++)
            {
                var e = b.SelectSingleNode("/m:workbook/m:sheets/m:sheet[@sheetId='" + (i + 1) + "']", n) as XmlElement;      // stays the same when a sheet is renamed or moved
                if (e == null) throw new Unknown();
                pages[i] = new Page(p.GetPart(PackUriHelper.ResolvePartUri(book.Uri, book.GetRelationship(e.GetAttribute("id", R)).TargetUri)), shared, i == 0 ? doneAr : dayAr, i == 0 ? doneEn : dayEn);
            }

            var g = pages[0]; var rows = g.Rows(7);
            foreach (var d in log.Done.Where(d => all ? d.Ended != null : d.Dirty))
            {
                XmlElement r;
                if (!rows.TryGetValue(d.Id, out r)) { if (d.Ended == null) continue; r = g.Next(); }
                DateTime a = d.Started.ToLocalTime(); DateTime? z = d.Ended == null ? (DateTime?)null : d.Ended.Value.ToLocalTime();
                g.SetText(g.Cell(r, g.Col[0], true), d.Title);
                g.SetNumber(g.Cell(r, g.Col[1], true), Serial(a.Date)); g.SetNumber(g.Cell(r, g.Col[2], true), Serial(a) - Serial(a.Date));
                g.SetNumber(g.Cell(r, g.Col[3], true), z == null ? (double?)null : Serial(z.Value.Date)); g.SetNumber(g.Cell(r, g.Col[4], true), z == null ? (double?)null : Serial(z.Value) - Serial(z.Value.Date));
                g.SetNumber(g.Cell(r, g.Col[5], true), Math.Floor(d.Secs / 60) / 1440);
                g.SetText(g.Cell(r, g.Col[6], true), d.Folder); g.SetText(g.Cell(r, g.Col[7], true), d.Id);
            }
            g.Save();

            g = pages[1]; rows = g.Rows(0);
            foreach (var d in log.Days.Where(d => (all || d.Dirty) && d.Total() >= 60).OrderBy(d => d.Day, StringComparer.Ordinal))
            {
                DateTime day = DateTime.ParseExact(d.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture); XmlElement r;
                if (!rows.TryGetValue(((int)Serial(day)).ToString(), out r)) r = g.Next();
                g.SetNumber(g.Cell(r, g.Col[0], true), Serial(day));
                g.SetText(g.Cell(r, g.Col[1], true), Tr.En ? day.DayOfWeek.ToString() : new[] { "الأحد", "الاتنين", "التلات", "الأربع", "الخميس", "الجمعة", "السبت" }[(int)day.DayOfWeek]);
                g.SetNumber(g.Cell(r, g.Col[2], true), Math.Floor(d.Total() / 60) / 1440);
                g.SetText(g.Cell(r, g.Col[3], true), string.Join("  ·  ", d.Parts.Where(q => q.Secs >= 60).OrderByDescending(q => q.Secs).Select(q => q.Title + " (" + Clock(q.Secs) + ")")));
            }
            g.Save();

            // the filter's own note of its range
            bool changed = false;
            foreach (XmlElement e in b.SelectNodes("/m:workbook/m:definedNames/m:definedName[@name='_xlnm._FilterDatabase']", n))
            {
                var order = b.SelectNodes("/m:workbook/m:sheets/m:sheet", n).Cast<XmlElement>().Select(k => k.GetAttribute("sheetId")).ToList(); int at;
                if (!int.TryParse(e.GetAttribute("localSheetId"), out at) || at >= order.Count || order[at] != "1" && order[at] != "2") continue;
                e.InnerText = Regex.Replace(e.InnerText, @"\d+$", pages[order[at] == "1" ? 0 : 1].Last.ToString()); changed = true;
            }
            if (changed) using (var s = book.GetStream(FileMode.Create)) b.Save(s);
        }
    }
}
