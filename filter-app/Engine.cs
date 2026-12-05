// MIDI engine: opens the controller input and the virtual output by name, runs the filter on its own
// thread, reopens devices after unplugging. Shared by the window and the --console mode.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace MidiFilter
{
    struct RawIn
    {
        public uint Raw;
        public double T;
    }

    // What the window gets to see: every raw message and every filter decision (repeats skipped).
    struct UiEvent
    {
        public bool Decision;   // false: raw input, true: filter decision
        public string Key;
        public double V;
        public double T;
        public string Why;      // decision: null = forwarded
    }

    class Engine
    {
        readonly Stopwatch clock = Stopwatch.StartNew();
        public double Now() { return clock.Elapsed.TotalMilliseconds; }

        readonly ConcurrentQueue<RawIn> inbox = new ConcurrentQueue<RawIn>();
        public readonly ConcurrentQueue<UiEvent> Ui = new ConcurrentQueue<UiEvent>();
        public readonly ConcurrentQueue<string> LogQ = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<Action<Filter>> commands = new ConcurrentQueue<Action<Filter>>();
        readonly object outLock = new object();
        readonly Winmm.MidiInProc inProc; // kept in a field so the GC never collects it
        IntPtr inHandle = IntPtr.Zero, outHandle = IntPtr.Zero;
        Thread worker;
        StreamWriter logFile;

        public readonly Filter Filter;
        public string InName, OutName;              // OutName "" = preview only, nothing is sent
        public string InStatus = "–", OutStatus = "–", InOpenName = null, OutOpenName = null;
        public volatile bool Bypass, UiEnabled;
        volatile bool running = true;
        public volatile Dictionary<string, long> StatsSnapshot = new Dictionary<string, long>();

        public Engine(Filter filter, string inName, string outName, string logDir)
        {
            Filter = filter; InName = inName; OutName = outName ?? "";
            inProc = OnMidiIn;
            Directory.CreateDirectory(logDir);
            logFile = new StreamWriter(Path.Combine(logDir, "filter-" + DateTime.Now.ToString("yyyy-MM-dd") + ".log"), true, new UTF8Encoding(false)) { AutoFlush = true };
            Filter.Forward = m => { Send(m.Raw); Push(true, m.Key, m.V, m.T, null); };
            Filter.Drop = (m, why) => { if (why != "repeat") Push(true, m.Key, m.V, m.T, why); };
            Filter.Event = e => Log(e);
        }

        void Push(bool decision, string key, double v, double t, string why)
        {
            if (!UiEnabled || Ui.Count > 100000) return; // window not listening or stuck: drop UI events, never MIDI
            Ui.Enqueue(new UiEvent { Decision = decision, Key = key, V = v, T = t, Why = why });
        }

        public void Log(string s) { LogQ.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s); }

        // Writes queued log lines to the file and hands them to the screen.
        public void DrainLog(Action<string> sink)
        {
            string line;
            while (LogQ.TryDequeue(out line)) { logFile.WriteLine(line); if (sink != null) sink(line); }
        }

        public void Command(Action<Filter> a) { commands.Enqueue(a); }

        // Demo mode: fake controller messages, as if they came from the input.
        public void Inject(uint raw) { inbox.Enqueue(new RawIn { Raw = raw, T = Now() }); }

        void OnMidiIn(IntPtr h, uint msg, IntPtr inst, IntPtr p1, IntPtr p2)
        {
            if (msg != Winmm.MIM_DATA) return;
            inbox.Enqueue(new RawIn { Raw = (uint)p1.ToInt64(), T = Now() });
        }

        public static string KeyOf(uint raw, out double v)
        {
            uint status = raw & 0xFF, d1 = (raw >> 8) & 0x7F, d2 = (raw >> 16) & 0x7F;
            uint type = status & 0xF0, ch = (status & 0x0F) + 1;
            v = d2;
            if (type == 0xB0) return "cc:" + ch + ":" + d1;
            if (type == 0x90) return "note:" + ch + ":" + d1;
            if (type == 0x80) { v = 0; return "note:" + ch + ":" + d1; }
            if (type == 0xE0) { v = ((d2 << 7) | d1) / 128.0; return "pb:" + ch + ":0"; }
            return null; // anything else is passed straight through
        }

        public bool IsControllerName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var n = name.ToLowerInvariant();
            return n.Contains("leonardo") || n.Contains("arduino")
                || (!string.IsNullOrEmpty(InName) && string.Equals(name, InName, StringComparison.OrdinalIgnoreCase))
                || (InOpenName != null && string.Equals(name, InOpenName, StringComparison.OrdinalIgnoreCase));
        }

        void Send(uint raw)
        {
            lock (outLock)
            {
                if (outHandle != IntPtr.Zero) Winmm.midiOutShortMsg(outHandle, raw);
            }
        }

        public void Start()
        {
            Winmm.timeBeginPeriod(1);
            worker = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "filter" };
            worker.Start();
        }

        void Work()
        {
            double nextSnap = 0;
            while (running)
            {
                Action<Filter> cmd;
                while (commands.TryDequeue(out cmd)) { try { cmd(Filter); } catch (Exception e) { Log("BŁĄD polecenia: " + e.Message); } }
                RawIn item;
                while (inbox.TryDequeue(out item))
                {
                    double v;
                    string key = KeyOf(item.Raw, out v);
                    if (key != null) Push(false, key, v, item.T, null);
                    if (Bypass || key == null) { Send(item.Raw); if (key != null && Bypass) Push(true, key, v, item.T, null); continue; }
                    try { Filter.Input(new Msg { Key = key, V = v, T = item.T, Raw = item.Raw }); }
                    catch (Exception e) { Send(item.Raw); Log("BŁĄD filtra, przepuszczam: " + e.Message); }
                }
                double now = Now();
                try { Filter.Process(now); }
                catch (Exception e) { Log("BŁĄD filtra: " + e.Message); }
                if (now >= nextSnap) { StatsSnapshot = new Dictionary<string, long>(Filter.Stats); nextSnap = now + 200; }
                Thread.Sleep(1);
            }
        }

        public void SetBypass(bool on)
        {
            if (on == Bypass) return;
            if (on) Command(f => f.Flush()); // decide what is waiting before raw pass-through starts
            Bypass = on;
            Log(on ? "BYPASS włączony: wszystko idzie bez filtra" : "BYPASS wyłączony: filtr działa");
        }

        // Called from the window/console thread only.
        public void SetInput(string name)
        {
            CloseInput("zmiana wejścia");
            InName = name ?? ""; InStatus = "–";
            Log("wejście ustawione: \"" + InName + "\"");
        }

        public void SetOutput(string name)
        {
            CloseOutput("zmiana wyjścia");
            OutName = name ?? ""; OutStatus = OutName == "" ? "PODGLĄD (nic nie wysyłam)" : "–";
            Log(OutName == "" ? "wyjście: tylko podgląd" : "wyjście ustawione: \"" + OutName + "\"");
        }

        void CloseInput(string why)
        {
            if (inHandle == IntPtr.Zero) return;
            Winmm.midiInStop(inHandle); Winmm.midiInReset(inHandle); Winmm.midiInClose(inHandle);
            inHandle = IntPtr.Zero; Log("wejście zamknięte (" + why + "): " + InOpenName); InOpenName = null;
        }

        void CloseOutput(string why)
        {
            lock (outLock)
            {
                if (outHandle == IntPtr.Zero) return;
                Winmm.midiOutClose(outHandle); outHandle = IntPtr.Zero;
                Log("wyjście zamknięte (" + why + "): " + OutOpenName); OutOpenName = null;
            }
        }

        // Open by name, reopen after unplug. Call every ~2 s from the window/console thread.
        public void PollDevices()
        {
            var ins = Winmm.Inputs();
            int ii = string.IsNullOrEmpty(InName) ? -1 : ins.FindIndex(n => n.IndexOf(InName, StringComparison.OrdinalIgnoreCase) >= 0);
            if (inHandle != IntPtr.Zero && (ii < 0 || ins[ii] != InOpenName)) { CloseInput("odłączone"); InStatus = "ODŁĄCZONE"; }
            if (inHandle == IntPtr.Zero && ii >= 0)
            {
                IntPtr h;
                uint r = Winmm.midiInOpen(out h, (uint)ii, inProc, IntPtr.Zero, Winmm.CALLBACK_FUNCTION);
                if (r == 0) { Winmm.midiInStart(h); inHandle = h; InOpenName = ins[ii]; InStatus = "OK"; Log("wejście otwarte: " + ins[ii]); }
                else
                {
                    string s = r == 4 ? "ZAJĘTE (wyłącz kontroler w Resolume: Preferences > MIDI)" : "błąd " + r;
                    if (InStatus != s) Log("wejście " + ins[ii] + ": " + s);
                    InStatus = s;
                }
            }
            else if (ii < 0 && inHandle == IntPtr.Zero && InStatus != "BRAK") { InStatus = "BRAK"; Log("brak wejścia pasującego do \"" + InName + "\""); }

            if (OutName == "") { CloseOutput("podgląd"); OutStatus = "PODGLĄD (nic nie wysyłam)"; return; }
            var outs = Winmm.Outputs();
            int oi = outs.FindIndex(n => n.IndexOf(OutName, StringComparison.OrdinalIgnoreCase) >= 0);
            if (outHandle != IntPtr.Zero && (oi < 0 || outs[oi] != OutOpenName)) { CloseOutput("zniknęło"); OutStatus = "ODŁĄCZONE"; }
            if (outHandle == IntPtr.Zero && oi >= 0)
            {
                if (IsControllerName(outs[oi])) { OutStatus = "ODMOWA: to port kontrolera"; return; }
                IntPtr h;
                uint r = Winmm.midiOutOpen(out h, (uint)oi, IntPtr.Zero, IntPtr.Zero, 0);
                lock (outLock)
                {
                    if (r == 0) { outHandle = h; OutOpenName = outs[oi]; OutStatus = "OK"; Log("wyjście otwarte: " + outs[oi]); }
                    else { string s = "błąd " + r; if (OutStatus != s) Log("wyjście " + outs[oi] + ": " + s); OutStatus = s; }
                }
            }
            else if (oi < 0 && outHandle == IntPtr.Zero && OutStatus != "BRAK") { OutStatus = "BRAK"; Log("brak wyjścia \"" + OutName + "\" (załóż port w loopMIDI)"); }
        }

        public void Stop()
        {
            running = false;
            if (worker != null) worker.Join(500);
            CloseInput("koniec");
            CloseOutput("koniec");
            Winmm.timeEndPeriod(1);
            DrainLog(null);
        }

        public static string StatsLine(Dictionary<string, long> st)
        {
            Func<string, long> g = k => st.ContainsKey(k) ? st[k] : 0;
            return string.Format("we {0} → Resolume {1} | odrzucone: burst {2}, twin {3}, pełzanie {4}, powtórki {5}, ign. {6}, uszk. {7}",
                g("in"), g("forwarded"), g("burst"), g("twin"), g("drift"), g("repeat"), g("ignored"), g("blocked"));
        }
    }
}
