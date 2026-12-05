// Entry point: window (default), --console, --list, --replay. Config = midi-map.json, same format
// as the web mapper's export, so files move both ways.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MidiFilter
{
    class Ctl
    {
        public string Key, Kind, Type, Name;
        public int Ch, Num, X, Y;
        public bool Broken, Drift;
    }

    class MapDoc
    {
        public string Path;
        public Dictionary<string, Ctl> Controls = new Dictionary<string, Ctl>();
        public HashSet<string> Ignored = new HashSet<string>();
        public HashSet<string> ExtraBlocked = new HashSet<string>(), ExtraDrift = new HashSet<string>(); // listed without a control on the map
        public Dictionary<string, object> FilterSettings;
        public string Input, Output;
        bool backedUp;

        static JavaScriptSerializer Js() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static string KeyOfEntry(object item)
        {
            var s = item as string;
            if (s != null) return s;
            var d = item as Dictionary<string, object>;
            return d == null ? null : d["kind"] + ":" + d["ch"] + ":" + d["num"];
        }

        static IEnumerable<string> ListOf(Dictionary<string, object> cfg, string name)
        {
            object o;
            if (!cfg.TryGetValue(name, out o) || !(o is ArrayList)) yield break;
            foreach (var item in (ArrayList)o) { var k = KeyOfEntry(item); if (k != null) yield return k; }
        }

        static string Str(Dictionary<string, object> d, string k, string def) { object o; return d.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : def; }
        static int Int(Dictionary<string, object> d, string k, int def) { object o; return d.TryGetValue(k, out o) && o != null ? Convert.ToInt32(o, CultureInfo.InvariantCulture) : def; }
        static bool Bool(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o is bool && (bool)o; }

        public static MapDoc Load(string path)
        {
            var doc = new MapDoc { Path = path };
            var cfg = Js().Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
            object o;
            if (cfg.TryGetValue("controls", out o) && o is ArrayList)
            {
                foreach (var item in (ArrayList)o)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("key")) continue;
                    var key = Str(d, "key", "");
                    var parts = key.Split(':');
                    var c = new Ctl
                    {
                        Key = key, Kind = Str(d, "kind", parts[0]), Ch = Int(d, "ch", parts.Length > 1 ? int.Parse(parts[1]) : 1),
                        Num = Int(d, "num", parts.Length > 2 ? int.Parse(parts[2]) : 0), Type = Str(d, "type", "knob"),
                        Name = Str(d, "name", key), X = Int(d, "x", 40), Y = Int(d, "y", 40), Broken = Bool(d, "broken"), Drift = Bool(d, "drift"),
                    };
                    doc.Controls[key] = c;
                }
            }
            foreach (var k in ListOf(cfg, "ignored")) doc.Ignored.Add(k);
            foreach (var k in ListOf(cfg, "blocked")) { Ctl c; if (doc.Controls.TryGetValue(k, out c)) c.Broken = true; else doc.ExtraBlocked.Add(k); }
            foreach (var k in ListOf(cfg, "drift")) { Ctl c; if (doc.Controls.TryGetValue(k, out c)) c.Drift = true; else doc.ExtraDrift.Add(k); }
            if (cfg.TryGetValue("filter", out o)) doc.FilterSettings = o as Dictionary<string, object>;
            if (cfg.TryGetValue("filterApp", out o) && o is Dictionary<string, object>)
            {
                var fa = (Dictionary<string, object>)o;
                doc.Input = Str(fa, "input", null); doc.Output = Str(fa, "output", null);
            }
            return doc;
        }

        public IEnumerable<string> BlockedKeys() { return Controls.Values.Where(c => c.Broken).Select(c => c.Key).Concat(ExtraBlocked); }
        public IEnumerable<string> DriftKeys() { return Controls.Values.Where(c => c.Drift && !c.Broken).Select(c => c.Key).Concat(ExtraDrift); }

        public Settings BuildSettings()
        {
            var s = new Settings();
            var d = FilterSettings;
            if (d == null) return s;
            Func<string, double, double> num = (k, def) => d.ContainsKey(k) ? Convert.ToDouble(d[k], CultureInfo.InvariantCulture) : def;
            s.DelayMs = num("delayMs", s.DelayMs); s.BurstWindow = num("burstWindow", s.BurstWindow);
            s.BurstMin = (int)num("burstMin", s.BurstMin); s.BurstHold = num("burstHold", s.BurstHold);
            s.TwinMs = num("twinMs", s.TwinMs); s.TwinTol = num("twinTol", s.TwinTol); s.TwinHold = num("twinHold", s.TwinHold);
            s.DriftWindow = num("driftWindow", s.DriftWindow); s.DriftMin = num("driftMin", s.DriftMin); s.DriftActive = num("driftActive", s.DriftActive);
            return s;
        }

        public Filter BuildFilter() { return new Filter(BuildSettings(), Ignored, BlockedKeys(), DriftKeys()); }

        public static int CompareKeys(string a, string b)
        {
            var pa = a.Split(':'); var pb = b.Split(':');
            int c = string.CompareOrdinal(pa[0], pb[0]);
            if (c != 0 || pa.Length < 3 || pb.Length < 3) return c;
            int x, y;
            if (int.TryParse(pa[1], out x) && int.TryParse(pb[1], out y) && x != y) return x.CompareTo(y);
            if (int.TryParse(pa[2], out x) && int.TryParse(pb[2], out y)) return x.CompareTo(y);
            return string.CompareOrdinal(a, b);
        }

        static Dictionary<string, object> Kcn(string key)
        {
            var p = key.Split(':');
            return new Dictionary<string, object> { { "kind", p[0] }, { "ch", int.Parse(p[1]) }, { "num", int.Parse(p[2]) } };
        }

        // Atomic write; the very first save of a session keeps a copy of the file as it was.
        public void Save()
        {
            var keys = Controls.Keys.ToList(); keys.Sort(CompareKeys);
            var root = new Dictionary<string, object>();
            root["exported"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            root["source"] = "midi-filter.exe";
            root["controls"] = keys.Select(k =>
            {
                var c = Controls[k];
                return (object)new Dictionary<string, object> {
                    { "key", c.Key }, { "kind", c.Kind }, { "ch", c.Ch }, { "num", c.Num }, { "type", c.Type }, { "name", c.Name },
                    { "x", c.X }, { "y", c.Y }, { "broken", c.Broken }, { "drift", c.Drift } };
            }).ToList();
            var bl = BlockedKeys().ToList(); bl.Sort(CompareKeys);
            var dr = DriftKeys().ToList(); dr.Sort(CompareKeys);
            var ig = Ignored.ToList(); ig.Sort(CompareKeys);
            root["blocked"] = bl.Select(k => (object)Kcn(k)).ToList();
            root["drift"] = dr.Select(k => (object)Kcn(k)).ToList();
            root["ignored"] = ig;
            if (FilterSettings != null) root["filter"] = FilterSettings;
            root["filterApp"] = new Dictionary<string, object> { { "input", Input ?? "" }, { "output", Output ?? "" } };

            if (!backedUp && File.Exists(Path))
            {
                var dir = System.IO.Path.GetDirectoryName(Path);
                File.Copy(Path, System.IO.Path.Combine(dir, "midi-map.backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"), true);
                backedUp = true;
            }
            var tmp = Path + ".tmp";
            File.WriteAllText(tmp, Pretty(Js().Serialize(root)), new UTF8Encoding(false));
            if (File.Exists(Path)) File.Replace(tmp, Path, null); else File.Move(tmp, Path);
        }

        // Indents compact JSON so the file stays readable.
        static string Pretty(string json)
        {
            var sb = new StringBuilder(); int ind = 0; bool str = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (str) { sb.Append(ch); if (ch == '\\') { sb.Append(json[++i]); } else if (ch == '"') str = false; continue; }
                switch (ch)
                {
                    case '"': str = true; sb.Append(ch); break;
                    case '{': case '[':
                        sb.Append(ch);
                        if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(json[++i]); break; }
                        sb.Append('\n').Append(' ', (++ind) * 2); break;
                    case '}': case ']': sb.Append('\n').Append(' ', (--ind) * 2).Append(ch); break;
                    case ',': sb.Append(",\n").Append(' ', ind * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString() + "\n";
        }
    }

    static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] static extern bool AllocConsole();
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);

        static void EnsureConsole(bool allocate)
        {
            var h = GetStdHandle(-11);
            if (h != IntPtr.Zero && h != new IntPtr(-1)) return; // output already redirected (pipe/file)
            if (!AttachConsole(-1) && allocate) AllocConsole();
        }

        // Offline check: run a mapper session log through the filter (same code as live).
        static int Replay(string logPath, MapDoc doc, string outPath)
        {
            var f = doc.BuildFilter();
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var lines = new List<string>();
            f.Forward = m => lines.Add(m.T.ToString("0.00", CultureInfo.InvariantCulture) + " " + m.Key + " " + m.V.ToString(CultureInfo.InvariantCulture));
            foreach (var line in File.ReadLines(logPath))
            {
                if (line.IndexOf("\"ev\":\"midi\"", StringComparison.Ordinal) < 0) continue;
                var r = js.Deserialize<Dictionary<string, object>>(line);
                double t = Convert.ToDouble(r["pt"], CultureInfo.InvariantCulture);
                f.Process(t);
                f.Input(new Msg { Key = (string)r["key"], V = Convert.ToDouble(r["v"], CultureInfo.InvariantCulture), T = t });
            }
            f.Flush();
            Console.WriteLine(js.Serialize(f.Stats));
            if (outPath != null) File.WriteAllLines(outPath, lines);
            return 0;
        }

        static int RunConsole(Engine eng)
        {
            Console.OutputEncoding = Encoding.UTF8;
            bool running = true;
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; running = false; };
            eng.Start();
            Console.WriteLine("MIDI filtr (konsola). Klawisze: [b] bypass  [q] zakończ");
            double nextPoll = 0, nextStatus = 0, nextStatsLog = eng.Now() + 60000;
            while (running)
            {
                double now = eng.Now();
                if (now >= nextPoll) { try { eng.PollDevices(); } catch (Exception e) { eng.Log("BŁĄD urządzeń: " + e.Message); } nextPoll = now + 2000; }
                eng.DrainLog(l => Console.WriteLine("\r" + l.PadRight(Width())));
                if (now >= nextStatsLog) { eng.Log(Engine.StatsLine(eng.StatsSnapshot)); nextStatsLog = now + 60000; }
                if (now >= nextStatus)
                {
                    string st = (eng.Bypass ? "[BYPASS] " : "") + "wejście: " + eng.InStatus + " | wyjście: " + eng.OutStatus + " | " + Engine.StatsLine(eng.StatsSnapshot);
                    int w = Width();
                    Console.Write("\r" + (st.Length > w ? st.Substring(0, w) : st.PadRight(w)));
                    nextStatus = now + 500;
                }
                try
                {
                    while (Console.KeyAvailable)
                    {
                        var k = Console.ReadKey(true).Key;
                        if (k == ConsoleKey.Q) running = false;
                        if (k == ConsoleKey.B) eng.SetBypass(!eng.Bypass);
                    }
                }
                catch (InvalidOperationException) { } // no interactive console
                Thread.Sleep(50);
            }
            eng.Log("koniec; " + Engine.StatsLine(eng.StatsSnapshot));
            eng.Stop();
            return 0;
        }

        // Fake signals: slow random moves on mapped controls, now and then a burst of everything.
        static void StartDemo(Engine eng, MapDoc doc)
        {
            eng.Log("TRYB DEMO: sztuczne sygnały, żadne porty nie są otwierane");
            var keys = doc.Controls.Values.Where(c => c.Kind == "cc").Select(c => c.Num).ToList();
            if (keys.Count == 0) keys = new List<int> { 3, 4, 14, 25 };
            var t = new Thread(() =>
            {
                var rnd = new Random(1); var val = new Dictionary<int, int>();
                int cur = keys[0], steps = 0;
                while (true)
                {
                    if (steps-- <= 0) { cur = keys[rnd.Next(keys.Count)]; steps = 15 + rnd.Next(30); }
                    int v; val.TryGetValue(cur, out v);
                    v = Math.Max(0, Math.Min(127, v + rnd.Next(-6, 9)));
                    val[cur] = v;
                    eng.Inject(0xB0u | ((uint)cur << 8) | ((uint)v << 16));
                    if (rnd.Next(300) == 0) foreach (var k in keys) { int x; val.TryGetValue(k, out x); eng.Inject(0xB0u | ((uint)k << 8) | ((uint)x << 16)); }
                    if (rnd.Next(500) == 0) eng.Inject(0xB0u | (120u << 8) | ((uint)rnd.Next(128) << 16)); // a signal that is not on the map
                    Thread.Sleep(33);
                }
            }) { IsBackground = true };
            t.Start();
        }

        static int Width() { try { return Math.Max(Console.WindowWidth - 1, 20); } catch (IOException) { return 120; } }

        [STAThread]
        static int Main(string[] args)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string config = System.IO.Path.Combine(dir, "midi-map.json"), replay = null, replayOut = null, inArg = null, outArg = null;
            bool console = false, list = false, demo = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i], next = i + 1 < args.Length ? args[i + 1] : null;
                if (a == "--config" && next != null) { config = next; i++; }
                else if (a == "--in" && next != null) { inArg = next; i++; }
                else if (a == "--out" && next != null) { outArg = next; i++; }
                else if (a == "--replay" && next != null) { replay = next; i++; }
                else if (a == "--replay-out" && next != null) { replayOut = next; i++; }
                else if (a == "--console") console = true;
                else if (a == "--list") list = true;
                else if (a == "--demo") demo = true;
                else { EnsureConsole(false); Console.WriteLine("nieznany argument: " + a); return 2; }
            }

            if (list)
            {
                EnsureConsole(false);
                Console.WriteLine("Wejścia MIDI:"); foreach (var n in Winmm.Inputs()) Console.WriteLine("  " + n);
                Console.WriteLine("Wyjścia MIDI:"); foreach (var n in Winmm.Outputs()) Console.WriteLine("  " + n);
                return 0;
            }
            if (!File.Exists(config))
            {
                string msg = "Brak pliku konfiguracji: " + config;
                if (console || replay != null) { EnsureConsole(console); Console.WriteLine(msg); } else MessageBox.Show(msg, "MIDI filtr");
                return 2;
            }
            var doc = MapDoc.Load(config);
            if (replay != null) { EnsureConsole(false); return Replay(replay, doc, replayOut); }

            // one filter at a time: two would fight over the same ports
            bool first;
            using (var mutex = new Mutex(true, "Local\\MidiFilter-kontroler", out first))
            {
                if (!first)
                {
                    string msg = "Filtr już działa (drugie okno?). Zamknij tamto, zanim uruchomisz nowe.";
                    if (console) { EnsureConsole(true); Console.WriteLine(msg); } else MessageBox.Show(msg, "MIDI filtr");
                    return 3;
                }
                string inName = inArg ?? (string.IsNullOrEmpty(doc.Input) ? "Arduino Leonardo" : doc.Input);
                string outName = outArg ?? (doc.Output ?? "Kontroler-Filtered");
                if (demo) { inName = ""; outName = ""; } // demo: no real ports at all
                var eng = new Engine(doc.BuildFilter(), inName, outName, System.IO.Path.Combine(dir, "logs"));
                if (eng.IsControllerName(outName))
                {
                    string msg = "Odmowa: wyjście \"" + outName + "\" wygląda na port kontrolera. Filtr nigdy nie pisze do kontrolera.";
                    if (console) { EnsureConsole(true); Console.WriteLine(msg); } else MessageBox.Show(msg, "MIDI filtr");
                    eng.Stop();
                    return 2;
                }
                eng.Log("start; konfiguracja " + config + "; wejście \"" + inName + "\" → wyjście \"" + outName + "\"");
                if (console) { EnsureConsole(true); return RunConsole(eng); }

                if (demo) StartDemo(eng, doc);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(doc, eng));
                return 0;
            }
        }
    }
}
