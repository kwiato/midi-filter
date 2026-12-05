// Filter rules + winmm bindings. midi-filter.exe: reads the controller's MIDI input, drops faulty signals, writes the rest to a
// virtual MIDI port (loopMIDI) that Resolume listens to. It never writes to the controller.
// Same rules as filter-core.mjs (the mapper's filter); --replay checks that on a recorded log.
// Built with the C# 5 compiler that ships with Windows (.NET Framework 4): see build.ps1.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MidiFilter
{
    class Msg
    {
        public string Key;
        public double V;
        public double T;
        public uint Raw;
    }

    class Settings
    {
        public double DelayMs = 5, BurstWindow = 15, BurstHold = 300, TwinMs = 3, TwinTol = 1, TwinHold = 300;
        public double DriftWindow = 250, DriftMin = 2, DriftActive = 300;
        public int BurstMin = 8;
    }

    // Port of filter-core.mjs. Keep the two in step.
    class Filter
    {
        public readonly Settings Cfg;
        readonly HashSet<string> ignored, blocked, drift;
        readonly Queue<Msg> pending = new Queue<Msg>();
        readonly List<Msg> recent = new List<Msg>();
        readonly List<Msg> recentChanges = new List<Msg>();
        readonly Dictionary<string, double> lastRaw = new Dictionary<string, double>();
        readonly Dictionary<string, double> lastOut = new Dictionary<string, double>();
        readonly List<double[]> bursts = new List<double[]>();
        readonly Dictionary<string, double[]> twins = new Dictionary<string, double[]>();
        readonly Dictionary<string, List<Msg>> driftHist = new Dictionary<string, List<Msg>>();
        readonly Dictionary<string, double> driftActive = new Dictionary<string, double>();
        public readonly Dictionary<string, long> Stats = new Dictionary<string, long>();
        public Action<Msg> Forward = delegate { };
        public Action<Msg, string> Drop = delegate { };
        public Action<string> Event = delegate { };

        public Filter(Settings cfg, IEnumerable<string> ignoredKeys, IEnumerable<string> blockedKeys, IEnumerable<string> driftKeys)
        {
            Cfg = cfg;
            ignored = new HashSet<string>(ignoredKeys);
            blocked = new HashSet<string>(blockedKeys);
            drift = new HashSet<string>(driftKeys);
            foreach (var k in new[] { "in", "forwarded", "ignored", "blocked", "burst", "twin", "drift", "repeat", "bursts", "twinEvents" }) Stats[k] = 0;
        }

        bool AddRange(List<double[]> list, double start, double end)
        {
            if (list.Count > 0)
            {
                var last = list[list.Count - 1];
                if (start <= last[1]) { last[1] = Math.Max(last[1], end); return false; }
            }
            list.Add(new[] { start, end });
            return true;
        }

        public void Input(Msg m)
        {
            Stats["in"]++;
            pending.Enqueue(m);
            if (ignored.Contains(m.Key) || blocked.Contains(m.Key)) return;

            recent.Add(m);
            while (recent.Count > 0 && recent[0].T < m.T - Cfg.BurstWindow) recent.RemoveAt(0);
            var distinct = new HashSet<string>(recent.Select(r => r.Key));
            if (distinct.Count >= Cfg.BurstMin)
            {
                if (AddRange(bursts, recent[0].T, m.T + Cfg.BurstHold))
                {
                    Stats["bursts"]++;
                    Event("burst: " + distinct.Count + " sygnałów w " + Cfg.BurstWindow + " ms");
                }
            }

            double prev;
            if (!lastRaw.TryGetValue(m.Key, out prev) || prev != m.V)
            {
                while (recentChanges.Count > 0 && recentChanges[0].T < m.T - Cfg.TwinMs) recentChanges.RemoveAt(0);
                foreach (var o in recentChanges)
                {
                    if (o.Key != m.Key && Math.Abs(o.V - m.V) <= Cfg.TwinTol)
                    {
                        foreach (var k in new[] { o.Key, m.Key })
                        {
                            double[] r;
                            if (twins.TryGetValue(k, out r) && o.T <= r[1]) r[1] = Math.Max(r[1], m.T + Cfg.TwinHold);
                            else twins[k] = new[] { o.T, m.T + Cfg.TwinHold };
                        }
                        Stats["twinEvents"]++;
                        Event("twin: " + o.Key + " + " + m.Key + " = " + m.V);
                    }
                }
                recentChanges.Add(m);
            }
            lastRaw[m.Key] = m.V;
        }

        bool InBurst(double t)
        {
            foreach (var b in bursts) if (t >= b[0] && t <= b[1]) return true;
            return false;
        }

        bool DriftPasses(Msg m)
        {
            List<Msg> h;
            if (!driftHist.TryGetValue(m.Key, out h)) { h = new List<Msg>(); driftHist[m.Key] = h; }
            h.Add(m);
            var old = h[0];
            foreach (var x in h) { if (x.T <= m.T - Cfg.DriftWindow) old = x; else break; }
            while (h.Count > 2 && h[1].T <= m.T - Cfg.DriftWindow) h.RemoveAt(0);
            if (Math.Abs(m.V - old.V) >= Cfg.DriftMin) { driftActive[m.Key] = m.T + Cfg.DriftActive; return true; }
            double until;
            return driftActive.TryGetValue(m.Key, out until) && m.T <= until;
        }

        void Decide(Msg m)
        {
            string why = null;
            double lo;
            bool same = lastOut.TryGetValue(m.Key, out lo) && lo == m.V;
            if (ignored.Contains(m.Key)) why = "ignored";
            else if (blocked.Contains(m.Key)) why = "blocked";
            else if (InBurst(m.T)) why = "burst";
            else
            {
                double[] r;
                if (twins.TryGetValue(m.Key, out r) && m.T >= r[0] && m.T <= r[1]) why = "twin";
            }
            if (why == null && drift.Contains(m.Key) && !DriftPasses(m)) why = same ? "repeat" : "drift";
            if (why == null && same) why = "repeat";
            if (why != null) { Stats[why]++; Drop(m, why); return; }
            lastOut[m.Key] = m.V;
            Stats["forwarded"]++;
            Forward(m);
        }

        public void Process(double now)
        {
            while (pending.Count > 0 && pending.Peek().T <= now - Cfg.DelayMs) Decide(pending.Dequeue());
            while (bursts.Count > 1 && bursts[0][1] < now - 1000) bursts.RemoveAt(0);
        }

        public void Flush()
        {
            while (pending.Count > 0) Decide(pending.Dequeue());
        }

        // Config changes from the window; they only swap the key sets, the rules stay the same.
        public void SetIgnored(IEnumerable<string> keys) { ignored.Clear(); foreach (var k in keys) ignored.Add(k); }
        public void SetBlocked(IEnumerable<string> keys) { blocked.Clear(); foreach (var k in keys) blocked.Add(k); }
        public void SetDrift(IEnumerable<string> keys) { drift.Clear(); foreach (var k in keys) drift.Add(k); }
    }

    static class Winmm
    {
        public const uint CALLBACK_FUNCTION = 0x30000, MIM_DATA = 0x3C3;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MIDIINCAPS
        {
            public ushort wMid, wPid; public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint dwSupport;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MIDIOUTCAPS
        {
            public ushort wMid, wPid; public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public ushort wTechnology, wVoices, wNotes, wChannelMask; public uint dwSupport;
        }

        public delegate void MidiInProc(IntPtr h, uint msg, IntPtr inst, IntPtr p1, IntPtr p2);
        [DllImport("winmm.dll")] public static extern uint midiInGetNumDevs();
        [DllImport("winmm.dll")] public static extern uint midiOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] public static extern uint midiInGetDevCapsW(UIntPtr id, out MIDIINCAPS c, uint sz);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] public static extern uint midiOutGetDevCapsW(UIntPtr id, out MIDIOUTCAPS c, uint sz);
        [DllImport("winmm.dll")] public static extern uint midiInOpen(out IntPtr h, uint id, MidiInProc cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] public static extern uint midiInStart(IntPtr h);
        [DllImport("winmm.dll")] public static extern uint midiInStop(IntPtr h);
        [DllImport("winmm.dll")] public static extern uint midiInReset(IntPtr h);
        [DllImport("winmm.dll")] public static extern uint midiInClose(IntPtr h);
        [DllImport("winmm.dll")] public static extern uint midiOutOpen(out IntPtr h, uint id, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] public static extern uint midiOutShortMsg(IntPtr h, uint msg);
        [DllImport("winmm.dll")] public static extern uint midiOutClose(IntPtr h);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);

        public static List<string> Inputs()
        {
            var l = new List<string>();
            uint n = midiInGetNumDevs();
            for (uint i = 0; i < n; i++)
            {
                MIDIINCAPS c;
                l.Add(midiInGetDevCapsW((UIntPtr)i, out c, (uint)Marshal.SizeOf(typeof(MIDIINCAPS))) == 0 ? c.szPname : "?");
            }
            return l;
        }

        public static List<string> Outputs()
        {
            var l = new List<string>();
            uint n = midiOutGetNumDevs();
            for (uint i = 0; i < n; i++)
            {
                MIDIOUTCAPS c;
                l.Add(midiOutGetDevCapsW((UIntPtr)i, out c, (uint)Marshal.SizeOf(typeof(MIDIOUTCAPS))) == 0 ? c.szPname : "?");
            }
            return l;
        }
    }

}
