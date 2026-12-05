// The window: map of controls with live values and filter decisions, simple management
// (type, broken, drifting, ignore, layout), device choice and bypass. The filter itself runs in Engine.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MidiFilter
{
    static class Theme
    {
        public static readonly Color Bg = C("#121418"), Panel = C("#1b1e24"), Panel2 = C("#23272f"), Line = C("#2f3440"),
            Text = C("#e6e8ec"), Muted = C("#8b92a0"), Accent = C("#4fb3ff"), Ok = C("#4cd08a"), Warn = C("#ffb547"), Bad = C("#ff5d5d"),
            BrokenA = C("#2a1a1d"), BrokenB = C("#22161a"), BrokenLine = C("#6b2b33");
        static Color C(string h) { return ColorTranslator.FromHtml(h); }
        public static readonly Font Ui = new Font("Segoe UI", 9f), Small = new Font("Segoe UI", 7.5f), Bold = new Font("Segoe UI", 9f, FontStyle.Bold),
            Mono = new Font("Consolas", 8.5f), Title = new Font("Segoe UI", 11f, FontStyle.Bold);
    }

    class Live
    {
        public double V, Min = double.MaxValue, Max = double.MinValue, LastT, OutV = double.NaN, FlashUntil;
        public long Count, OutCount;
        public bool FlashBad;
        public readonly List<double[]> Hist = new List<double[]>();
        public readonly Dictionary<string, long> Drops = new Dictionary<string, long>();
    }

    class PortItem
    {
        public string Name, Label;
        public override string ToString() { return Label; }
    }

    class Canvas : Panel
    {
        public Canvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }
    }

    class MainForm : Form
    {
        const int Grid = 10;
        static readonly Dictionary<string, Size> SizeOf = new Dictionary<string, Size> {
            { "knob", new Size(84, 122) }, { "slider", new Size(64, 206) }, { "switch", new Size(76, 98) } };
        static readonly Dictionary<string, string> TypeLabel = new Dictionary<string, string> {
            { "knob", "Gałka" }, { "slider", "Suwak" }, { "switch", "Przełącznik" } };

        readonly MapDoc doc;
        readonly Engine eng;
        readonly Dictionary<string, Live> live = new Dictionary<string, Live>();
        readonly List<string> inbox = new List<string>();
        string selected;
        bool dirty = true, editMode, loadingDetail;
        Ctl dragging; Point dragStart; int dragOx, dragOy;
        string lastInList = "", lastOutList = "";

        Canvas board, spark;
        ListBox lstInbox, lstIgnored, lstLog;
        ComboBox cmbIn, cmbOut;
        Button btnBypass, btnRemove;
        CheckBox chkEdit, chkBroken, chkDrift;
        Label lblIn, lblOut, lblStats, lblKey, lblInfo, lblHint;
        TextBox txtName;
        Panel detailBody;
        readonly Dictionary<string, Button> typeButtons = new Dictionary<string, Button>();
        Timer uiTimer, slowTimer, pollTimer, renameTimer;

        public MainForm(MapDoc doc, Engine eng)
        {
            this.doc = doc; this.eng = eng;
            Text = "MIDI filtr: kontroler → Resolume";
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Ui;
            ClientSize = new Size(1500, 920);
            MinimumSize = new Size(1000, 600);
            StartPosition = FormStartPosition.CenterScreen;
            BuildUi();
            eng.UiEnabled = true;
            eng.Start();
            eng.PollDevices();
            RefreshPorts(true);
            RefreshIgnored();
            ShowDetail();

            uiTimer = new Timer { Interval = 33 }; uiTimer.Tick += (s, e) => UiTick(); uiTimer.Start();
            slowTimer = new Timer { Interval = 250 }; slowTimer.Tick += (s, e) => SlowTick(); slowTimer.Start();
            pollTimer = new Timer { Interval = 2000 }; pollTimer.Tick += (s, e) => { try { eng.PollDevices(); RefreshPorts(false); } catch (Exception ex) { eng.Log("BŁĄD urządzeń: " + ex.Message); } }; pollTimer.Start();
            renameTimer = new Timer { Interval = 800 }; renameTimer.Tick += (s, e) => { renameTimer.Stop(); SaveDoc(); };
            var statsTimer = new Timer { Interval = 60000 }; statsTimer.Tick += (s, e) => eng.Log(Engine.StatsLine(eng.StatsSnapshot)); statsTimer.Start();
            FormClosing += (s, e) => { uiTimer.Stop(); pollTimer.Stop(); eng.Log("koniec; " + Engine.StatsLine(eng.StatsSnapshot)); eng.Stop(); };
        }

        // ---------- layout ----------
        Button Btn(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Theme.Panel2, ForeColor = Theme.Text, Margin = new Padding(2), Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = Theme.Line;
            b.Click += click;
            return b;
        }

        Label Lbl(string text, Font f = null, Color? c = null)
        {
            return new Label { Text = text, AutoSize = true, Font = f ?? Theme.Ui, ForeColor = c ?? Theme.Text, Margin = new Padding(4, 6, 8, 2) };
        }

        ListBox MakeList(int height)
        {
            var l = new ListBox { BackColor = Theme.Panel2, ForeColor = Theme.Text, BorderStyle = BorderStyle.None, Height = height, Dock = DockStyle.Top, IntegralHeight = false };
            return l;
        }

        void BuildUi()
        {
            // top: two rows
            var top = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = Theme.Panel, Padding = new Padding(8, 4, 8, 4) };
            var row1 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
            var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
            row1.Controls.Add(Lbl("MIDI filtr", Theme.Title));
            lblIn = Lbl("wejście: –"); lblOut = Lbl("wyjście: –"); lblStats = Lbl("–", null, Theme.Muted);
            row1.Controls.AddRange(new Control[] { lblIn, lblOut, lblStats });

            cmbIn = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, FlatStyle = FlatStyle.Flat, BackColor = Theme.Bg, ForeColor = Theme.Text, Margin = new Padding(2, 5, 10, 2) };
            cmbOut = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, FlatStyle = FlatStyle.Flat, BackColor = Theme.Bg, ForeColor = Theme.Text, Margin = new Padding(2, 5, 10, 2) };
            cmbIn.SelectionChangeCommitted += (s, e) => { var p = cmbIn.SelectedItem as PortItem; if (p != null) ChooseInput(p.Name); };
            cmbOut.SelectionChangeCommitted += (s, e) => { var p = cmbOut.SelectedItem as PortItem; if (p != null) ChooseOutput(p.Name); };
            btnBypass = Btn("Bypass: wyłączony", (s, e) => { eng.SetBypass(!eng.Bypass); SlowTick(); });
            chkEdit = new CheckBox { Text = "Edycja układu (przeciąganie)", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(12, 8, 4, 2) };
            chkEdit.CheckedChanged += (s, e) => { editMode = chkEdit.Checked; };
            lblHint = Lbl("zapis automatyczny do midi-map.json", Theme.Small, Theme.Muted);
            row2.Controls.AddRange(new Control[] { Lbl("Wejście (kontroler):"), cmbIn, Lbl("Wyjście (do Resolume):"), cmbOut, btnBypass, chkEdit, lblHint });
            top.Controls.Add(row2); top.Controls.Add(row1);

            // left: new signals + ignored
            var left = new Panel { Dock = DockStyle.Left, Width = 250, BackColor = Theme.Panel, Padding = new Padding(8) };
            lstInbox = MakeList(330);
            lstInbox.DrawMode = DrawMode.OwnerDrawFixed; lstInbox.ItemHeight = 22;
            lstInbox.DrawItem += DrawInboxItem;
            var inboxBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
            foreach (var t in new[] { "knob", "slider", "switch" })
            {
                var type = t;
                inboxBtns.Controls.Add(Btn(TypeLabel[t], (s, e) => { var k = lstInbox.SelectedItem as string; if (k != null) Place(k, type); }));
            }
            inboxBtns.Controls.Add(Btn("Ignoruj", (s, e) => { var k = lstInbox.SelectedItem as string; if (k != null) Ignore(k); }));
            lstIgnored = MakeList(200);
            lstIgnored.FormattingEnabled = true;
            lstIgnored.Format += (s, e) => { var k = e.ListItem as string; if (k != null) e.Value = KeyLabel(k); };
            var restore = Btn("Przywróć zaznaczony", (s, e) => { var k = lstIgnored.SelectedItem as string; if (k != null) Restore(k); });
            restore.Dock = DockStyle.Top;
            var hdr1 = Lbl("NOWE SYGNAŁY (zaznacz i wybierz typ)", Theme.Small, Theme.Muted); hdr1.Dock = DockStyle.Top;
            var hdr2 = Lbl("IGNOROWANE", Theme.Small, Theme.Muted); hdr2.Dock = DockStyle.Top;
            left.Controls.AddRange(new Control[] { restore, lstIgnored, hdr2, inboxBtns, lstInbox, hdr1 });

            // right: details of the selected control
            var right = new Panel { Dock = DockStyle.Right, Width = 290, BackColor = Theme.Panel, Padding = new Padding(10) };
            detailBody = new Panel { Dock = DockStyle.Fill };
            lblKey = Lbl("Kliknij element na mapie.", Theme.Bold); lblKey.Location = new Point(0, 0);
            var lblName = Lbl("Nazwa", Theme.Small, Theme.Muted); lblName.Location = new Point(0, 28);
            txtName = new TextBox { Location = new Point(2, 46), Width = 260, BackColor = Theme.Bg, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
            txtName.TextChanged += (s, e) =>
            {
                Ctl c; if (loadingDetail || selected == null || !doc.Controls.TryGetValue(selected, out c)) return;
                c.Name = txtName.Text; dirty = true; renameTimer.Stop(); renameTimer.Start();
            };
            var lblType = Lbl("Typ", Theme.Small, Theme.Muted); lblType.Location = new Point(0, 76);
            int bx = 2;
            foreach (var t in new[] { "knob", "slider", "switch" })
            {
                var type = t;
                var b = Btn(TypeLabel[t], (s, e) => SetType(type));
                b.AutoSize = false; b.Size = new Size(84, 28); b.Location = new Point(bx, 94); bx += 88;
                typeButtons[t] = b; detailBody.Controls.Add(b);
            }
            chkBroken = new CheckBox { Text = "Uszkodzona: blokuj w filtrze", AutoSize = true, Location = new Point(2, 132), ForeColor = Theme.Text };
            chkDrift = new CheckBox { Text = "Pełza sama: filtruj wolne zmiany", AutoSize = true, Location = new Point(2, 156), ForeColor = Theme.Text };
            chkBroken.CheckedChanged += (s, e) => { if (!loadingDetail) SetFlag("broken", chkBroken.Checked); };
            chkDrift.CheckedChanged += (s, e) => { if (!loadingDetail) SetFlag("drift", chkDrift.Checked); };
            var lblSpark = Lbl("Sygnał, ostatnie 15 s (szary: wejście, kolor: do Resolume)", Theme.Small, Theme.Muted); lblSpark.Location = new Point(0, 184);
            spark = new Canvas { Location = new Point(2, 202), Size = new Size(262, 120), BackColor = Theme.Bg };
            spark.Paint += PaintSpark;
            lblInfo = new Label { Location = new Point(2, 330), Size = new Size(262, 120), ForeColor = Theme.Text, Font = Theme.Ui };
            btnRemove = Btn("Usuń z mapy", (s, e) => RemoveSelected());
            btnRemove.Location = new Point(2, 456); btnRemove.FlatAppearance.BorderColor = Theme.BrokenLine;
            detailBody.Controls.AddRange(new Control[] { lblKey, lblName, txtName, lblType, chkBroken, chkDrift, lblSpark, spark, lblInfo, btnRemove });
            right.Controls.Add(detailBody);

            // bottom: event log
            lstLog = new ListBox { Dock = DockStyle.Bottom, Height = 130, BackColor = Theme.Bg, ForeColor = Theme.Muted, BorderStyle = BorderStyle.None, Font = Theme.Mono, IntegralHeight = false };

            // centre: the map
            board = new Canvas { Dock = DockStyle.Fill, BackColor = Theme.Bg, AutoScroll = true, AutoScrollMinSize = new Size(2400, 1500) };
            board.Paint += PaintBoard;
            board.MouseDown += BoardDown; board.MouseMove += BoardMove; board.MouseUp += BoardUp;
            board.Scroll += (s, e) => board.Invalidate();
            board.MouseWheel += (s, e) => board.Invalidate();

            Controls.AddRange(new Control[] { board, lstLog, left, right, top });
            board.BringToFront(); // the fill control docks last
        }

        // ---------- live data ----------
        void UiTick()
        {
            double now = eng.Now();
            bool inboxChanged = false;
            UiEvent ev;
            int n = 0;
            while (n++ < 20000 && eng.Ui.TryDequeue(out ev))
            {
                Live l;
                if (!live.TryGetValue(ev.Key, out l)) { l = new Live(); live[ev.Key] = l; }
                if (!ev.Decision)
                {
                    l.V = ev.V; l.Count++; l.LastT = ev.T;
                    if (ev.V < l.Min) l.Min = ev.V;
                    if (ev.V > l.Max) l.Max = ev.V;
                    l.Hist.Add(new[] { ev.T, ev.V, 0 });
                    if (!doc.Controls.ContainsKey(ev.Key) && !doc.Ignored.Contains(ev.Key) && !inbox.Contains(ev.Key))
                    {
                        inbox.Add(ev.Key); inbox.Sort(MapDoc.CompareKeys); inboxChanged = true;
                        eng.Log("nowy sygnał: " + KeyLabel(ev.Key) + " = " + ev.V);
                    }
                }
                else if (ev.Why == null)
                {
                    l.OutV = ev.V; l.OutCount++; l.FlashUntil = now + 150; l.FlashBad = false;
                    l.Hist.Add(new[] { ev.T, ev.V, 1 });
                }
                else
                {
                    long c; l.Drops.TryGetValue(ev.Why, out c); l.Drops[ev.Why] = c + 1;
                    l.FlashUntil = now + 500; l.FlashBad = true;
                }
                if (l.Hist.Count > 600 || (l.Hist.Count > 0 && l.Hist[0][0] < now - 16000))
                    l.Hist.RemoveAll(h => h[0] < now - 15000);
                dirty = true;
            }
            eng.DrainLog(AddLog);
            if (inboxChanged) RefreshInbox();
            if (dirty) { board.Invalidate(); lstInbox.Invalidate(); if (selected != null) spark.Invalidate(); dirty = false; }
        }

        void AddLog(string line)
        {
            lstLog.Items.Add(line);
            while (lstLog.Items.Count > 400) lstLog.Items.RemoveAt(0);
            lstLog.TopIndex = Math.Max(0, lstLog.Items.Count - 1);
        }

        void SlowTick()
        {
            lblIn.Text = "wejście: " + eng.InStatus;
            lblIn.ForeColor = eng.InStatus == "OK" ? Theme.Ok : Theme.Bad;
            lblOut.Text = "wyjście: " + eng.OutStatus;
            lblOut.ForeColor = eng.OutStatus == "OK" ? Theme.Ok : eng.OutName == "" ? Theme.Warn : Theme.Bad;
            lblStats.Text = Engine.StatsLine(eng.StatsSnapshot);
            btnBypass.Text = eng.Bypass ? "BYPASS WŁĄCZONY (kliknij, żeby wrócić do filtra)" : "Bypass: wyłączony";
            btnBypass.BackColor = eng.Bypass ? Theme.Bad : Theme.Panel2;
            btnBypass.ForeColor = eng.Bypass ? Color.Black : Theme.Text;
            UpdateInfo();
        }

        // ---------- ports ----------
        void RefreshPorts(bool force)
        {
            var ins = Winmm.Inputs(); var outs = Winmm.Outputs();
            string si = string.Join("|", ins), so = string.Join("|", outs);
            if (!force && si == lastInList && so == lastOutList) return;
            lastInList = si; lastOutList = so;

            cmbIn.Items.Clear();
            PortItem selIn = null;
            foreach (var n in ins)
            {
                var p = new PortItem { Name = n, Label = n };
                cmbIn.Items.Add(p);
                if (selIn == null && !string.IsNullOrEmpty(eng.InName) && n.IndexOf(eng.InName, StringComparison.OrdinalIgnoreCase) >= 0) selIn = p;
            }
            if (selIn == null && !string.IsNullOrEmpty(eng.InName)) { selIn = new PortItem { Name = eng.InName, Label = eng.InName + " (niepodłączone)" }; cmbIn.Items.Insert(0, selIn); }
            cmbIn.SelectedItem = selIn;

            cmbOut.Items.Clear();
            var none = new PortItem { Name = "", Label = "tylko podgląd (nic nie wysyłam)" };
            cmbOut.Items.Add(none);
            PortItem selOut = eng.OutName == "" ? none : null;
            foreach (var n in outs)
            {
                if (eng.IsControllerName(n) || n.IndexOf("GS Wavetable", StringComparison.OrdinalIgnoreCase) >= 0) continue; // never the controller
                var p = new PortItem { Name = n, Label = n };
                cmbOut.Items.Add(p);
                if (selOut == null && n.IndexOf(eng.OutName, StringComparison.OrdinalIgnoreCase) >= 0) selOut = p;
            }
            if (selOut == null) { selOut = new PortItem { Name = eng.OutName, Label = eng.OutName + " (brak: załóż w loopMIDI)" }; cmbOut.Items.Insert(1, selOut); }
            cmbOut.SelectedItem = selOut;
        }

        void ChooseInput(string name)
        {
            if (name == eng.InName) return;
            eng.SetInput(name); doc.Input = name; SaveDoc();
            eng.PollDevices(); RefreshPorts(true); SlowTick();
        }

        void ChooseOutput(string name)
        {
            if (name == eng.OutName) return;
            if (eng.IsControllerName(name)) { eng.Log("ODMOWA: " + name + " to port kontrolera"); RefreshPorts(true); return; }
            eng.SetOutput(name); doc.Output = name; SaveDoc();
            eng.PollDevices(); RefreshPorts(true); SlowTick();
        }

        // ---------- config changes ----------
        void ApplyFilterConfig()
        {
            var ig = doc.Ignored.ToArray(); var bl = doc.BlockedKeys().ToArray(); var dr = doc.DriftKeys().ToArray();
            eng.Command(f => { f.SetIgnored(ig); f.SetBlocked(bl); f.SetDrift(dr); });
        }

        void SaveDoc()
        {
            try { doc.Save(); }
            catch (Exception e) { eng.Log("BŁĄD zapisu midi-map.json: " + e.Message); }
        }

        void Changed(string what)
        {
            eng.Log("akcja: " + what);
            ApplyFilterConfig(); SaveDoc(); dirty = true;
        }

        Point FreeSpot(string type)
        {
            var size = SizeOf[type];
            int sx = (-board.AutoScrollPosition.X + 40) / Grid * Grid, sy = (-board.AutoScrollPosition.Y + 40) / Grid * Grid;
            var rects = doc.Controls.Values.Select(c => new Rectangle(c.X - 10, c.Y - 10, SizeOf[c.Type].Width + 20, SizeOf[c.Type].Height + 20)).ToList();
            for (int y = sy; y < sy + 1200; y += 20)
                for (int x = sx; x < sx + Math.Max(board.ClientSize.Width - size.Width - 40, 100); x += 20)
                {
                    var r = new Rectangle(x, y, size.Width, size.Height);
                    if (!rects.Any(o => o.IntersectsWith(r))) return new Point(x, y);
                }
            return new Point(sx, sy);
        }

        void Place(string key, string type)
        {
            var p = key.Split(':');
            var pt = FreeSpot(type);
            doc.Controls[key] = new Ctl { Key = key, Kind = p[0], Ch = int.Parse(p[1]), Num = int.Parse(p[2]), Type = type,
                Name = TypeLabel[type] + " " + (p[0] == "cc" ? "CC" + p[2] : p[2]), X = pt.X, Y = pt.Y };
            inbox.Remove(key); RefreshInbox();
            Changed("na mapę " + KeyLabel(key) + " jako " + TypeLabel[type]);
            Select(key);
        }

        void Ignore(string key)
        {
            inbox.Remove(key); doc.Ignored.Add(key);
            RefreshInbox(); RefreshIgnored();
            Changed("ignoruj " + KeyLabel(key));
        }

        void Restore(string key)
        {
            doc.Ignored.Remove(key);
            if (live.ContainsKey(key) && !doc.Controls.ContainsKey(key) && !inbox.Contains(key)) { inbox.Add(key); inbox.Sort(MapDoc.CompareKeys); }
            RefreshInbox(); RefreshIgnored();
            Changed("przywróć " + KeyLabel(key));
        }

        void SetType(string type)
        {
            Ctl c; if (selected == null || !doc.Controls.TryGetValue(selected, out c) || c.Type == type) return;
            c.Type = type; Changed("typ " + KeyLabel(c.Key) + " = " + TypeLabel[type]); ShowDetail();
        }

        void SetFlag(string flag, bool on)
        {
            Ctl c; if (selected == null || !doc.Controls.TryGetValue(selected, out c)) return;
            if (flag == "broken") c.Broken = on; else c.Drift = on;
            Changed((flag == "broken" ? "uszkodzona " : "pełza sama ") + KeyLabel(c.Key) + " = " + (on ? "tak" : "nie"));
        }

        void RemoveSelected()
        {
            Ctl c; if (selected == null || !doc.Controls.TryGetValue(selected, out c)) return;
            if (MessageBox.Show("Usunąć " + c.Name + " z mapy? (sygnał wróci do listy nowych)", "MIDI filtr", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            doc.Controls.Remove(c.Key);
            if (live.ContainsKey(c.Key) && !inbox.Contains(c.Key)) { inbox.Add(c.Key); inbox.Sort(MapDoc.CompareKeys); RefreshInbox(); }
            Changed("usuń z mapy " + KeyLabel(c.Key));
            Select(null);
        }

        void RefreshInbox()
        {
            var sel = lstInbox.SelectedItem as string;
            lstInbox.BeginUpdate(); lstInbox.Items.Clear();
            foreach (var k in inbox) lstInbox.Items.Add(k);
            if (sel != null && inbox.Contains(sel)) lstInbox.SelectedItem = sel;
            lstInbox.EndUpdate();
        }

        void RefreshIgnored()
        {
            var keys = doc.Ignored.ToList(); keys.Sort(MapDoc.CompareKeys);
            lstIgnored.Items.Clear();
            foreach (var k in keys) lstIgnored.Items.Add(k);
        }

        static string KeyLabel(string key)
        {
            var p = key.Split(':');
            if (p.Length < 3) return key;
            string k = p[0] == "cc" ? "CC " + p[2] : p[0] == "note" ? "Nuta " + p[2] : "Pitch bend";
            return k + " · kan. " + p[1];
        }

        void DrawInboxItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var key = (string)lstInbox.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var bg = new SolidBrush(sel ? Theme.Line : Theme.Panel2)) e.Graphics.FillRectangle(bg, e.Bounds);
            Live l; live.TryGetValue(key, out l);
            bool flash = l != null && l.LastT > eng.Now() - 150;
            TextRenderer.DrawText(e.Graphics, KeyLabel(key), Theme.Ui, new Point(e.Bounds.X + 4, e.Bounds.Y + 3), flash ? Theme.Accent : Theme.Text);
            if (l != null)
                TextRenderer.DrawText(e.Graphics, Math.Round(l.V) + "  (" + l.Count + ")", Theme.Small, new Rectangle(e.Bounds.X, e.Bounds.Y + 4, e.Bounds.Width - 6, e.Bounds.Height),
                    Theme.Muted, TextFormatFlags.Right);
        }

        // ---------- selection + details ----------
        void Select(string key)
        {
            selected = key;
            ShowDetail();
            dirty = true;
        }

        void ShowDetail()
        {
            Ctl c = null;
            if (selected != null) doc.Controls.TryGetValue(selected, out c);
            loadingDetail = true;
            foreach (Control x in detailBody.Controls) if (x != lblKey) x.Visible = c != null;
            if (c == null) { lblKey.Text = "Kliknij element na mapie."; loadingDetail = false; return; }
            lblKey.Text = KeyLabel(c.Key);
            txtName.Text = c.Name;
            foreach (var kv in typeButtons) { kv.Value.BackColor = kv.Key == c.Type ? Theme.Accent : Theme.Panel2; kv.Value.ForeColor = kv.Key == c.Type ? Color.Black : Theme.Text; }
            chkBroken.Checked = c.Broken;
            chkDrift.Checked = c.Drift;
            loadingDetail = false;
            UpdateInfo();
            spark.Invalidate();
        }

        void UpdateInfo()
        {
            Ctl c = null;
            if (selected == null || !doc.Controls.TryGetValue(selected, out c)) return;
            Live l; live.TryGetValue(c.Key, out l);
            if (l == null) { lblInfo.Text = "Brak sygnału od uruchomienia."; return; }
            string drops = l.Drops.Count == 0 ? "–" : string.Join(", ", l.Drops.Select(kv => kv.Key + " " + kv.Value));
            lblInfo.Text =
                "Wartość:  " + Math.Round(l.V) + "\n" +
                "Zakres:  " + Math.Round(l.Min) + "–" + Math.Round(l.Max) + "\n" +
                "Wiadomości:  " + l.Count + "\n" +
                "Do Resolume:  " + (double.IsNaN(l.OutV) ? "–" : Math.Round(l.OutV) + "  (przeszło " + l.OutCount + ")") + "\n" +
                "Odrzucone:  " + drops + "\n" +
                "Ostatnio:  " + ((eng.Now() - l.LastT) / 1000).ToString("0.0") + " s temu";
        }

        void PaintSpark(object sender, PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            int W = spark.Width, H = spark.Height;
            using (var p = new Pen(Theme.Line)) for (int i = 1; i < 4; i++) g.DrawLine(p, 0, H * i / 4, W, H * i / 4);
            Ctl c; Live l;
            if (selected == null || !doc.Controls.TryGetValue(selected, out c) || !live.TryGetValue(selected, out l) || l.Hist.Count == 0) return;
            double now = eng.Now();
            Func<double, float> X = t => (float)(W - (now - t) / 15000.0 * W);
            Func<double, float> Y = v => (float)(H - 6 - v / 127.0 * (H - 12));
            for (int pass = 0; pass < 2; pass++)
            {
                var pts = new List<PointF>();
                double last = double.NaN;
                foreach (var h in l.Hist)
                {
                    if ((int)h[2] != pass) continue;
                    float x = X(h[0]);
                    if (!double.IsNaN(last)) pts.Add(new PointF(x, Y(last)));
                    pts.Add(new PointF(x, Y(h[1])));
                    last = h[1];
                }
                if (pts.Count == 0) continue;
                pts.Add(new PointF(W, pts[pts.Count - 1].Y));
                var color = pass == 0 ? Theme.Muted : (c.Broken ? Theme.Bad : Theme.Accent);
                using (var pen = new Pen(color, pass == 0 ? 1f : 2f)) if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
            }
        }

        // ---------- the map ----------
        Rectangle RectOf(Ctl c)
        {
            var s = SizeOf.ContainsKey(c.Type) ? SizeOf[c.Type] : SizeOf["knob"];
            return new Rectangle(c.X + board.AutoScrollPosition.X, c.Y + board.AutoScrollPosition.Y, s.Width, s.Height);
        }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath(); int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        void PaintBoard(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var off = board.AutoScrollPosition;
            using (var dot = new SolidBrush(Color.FromArgb(42, 47, 58)))
                for (int y = (off.Y % 20 + 20) % 20; y < board.ClientSize.Height; y += 20)
                    for (int x = (off.X % 20 + 20) % 20; x < board.ClientSize.Width; x += 20)
                        g.FillRectangle(dot, x, y, 1, 1);
            double now = eng.Now();
            foreach (var c in doc.Controls.Values) PaintCtl(g, c, now);
        }

        void PaintCtl(Graphics g, Ctl c, double now)
        {
            var r = RectOf(c);
            if (!r.IntersectsWith(board.ClientRectangle)) return;
            Live l; live.TryGetValue(c.Key, out l);
            using (var path = Round(r, 10))
            {
                if (c.Broken) using (var hb = new HatchBrush(HatchStyle.WideDownwardDiagonal, Theme.BrokenA, Theme.BrokenB)) g.FillPath(hb, path);
                else using (var b = new SolidBrush(Theme.Panel)) g.FillPath(b, path);
                var border = c.Key == selected ? Theme.Accent : c.Broken ? Theme.BrokenLine : Theme.Line;
                using (var p = new Pen(border, c.Key == selected ? 2f : 1f)) g.DrawPath(p, path);
            }
            string prefix = c.Broken ? "✕ " : c.Drift ? "~ " : "";
            TextRenderer.DrawText(g, prefix + c.Name, Theme.Small, new Rectangle(r.X + 3, r.Y + 4, r.Width - 6, 14), c.Broken ? Theme.Bad : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            double v = l != null ? l.V : 0, t = Math.Max(0, Math.Min(1, v / 127.0));
            int cx = r.X + r.Width / 2;
            if (c.Type == "slider")
            {
                int top = r.Y + 24, len = 128; float y = (float)(top + len * (1 - t));
                using (var b = new SolidBrush(Theme.Line)) g.FillRectangle(b, cx - 2, top, 4, len);
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, cx - 2, y, 4, top + len - y);
                using (var b = new SolidBrush(Theme.Text)) g.FillRectangle(b, cx - 12, y - 6, 24, 12);
            }
            else if (c.Type == "switch")
            {
                bool on = v >= 64;
                var pill = new Rectangle(cx - 24, r.Y + 24, 48, 26);
                using (var path = Round(pill, 12)) using (var b = new SolidBrush(on ? Theme.Ok : Theme.Line)) g.FillPath(b, path);
                using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, on ? pill.Right - 23 : pill.X + 3, pill.Y + 3, 20, 20);
            }
            else
            {
                int cy = r.Y + 50, rad = 22;
                var box = new Rectangle(cx - rad, cy - rad, rad * 2, rad * 2);
                using (var p = new Pen(Theme.Line, 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, box, 135, 270);
                if (t > 0.004) using (var p = new Pen(Theme.Accent, 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, box, 135, (float)(270 * t));
                double a = (135 + 270 * t) * Math.PI / 180;
                using (var p = new Pen(Theme.Text, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(p, cx, cy, (float)(cx + 16 * Math.Cos(a)), (float)(cy + 16 * Math.Sin(a)));
            }
            int valY = c.Type == "slider" ? r.Y + 160 : c.Type == "switch" ? r.Y + 54 : r.Y + 78;
            string val = l == null ? "–" : c.Type == "switch" ? (v >= 64 ? "ON · " : "OFF · ") + Math.Round(v) : Math.Round(v).ToString();
            TextRenderer.DrawText(g, val, Theme.Ui, new Rectangle(r.X, valY, r.Width, 16), Theme.Text, TextFormatFlags.HorizontalCenter);
            string outTxt = l == null || double.IsNaN(l.OutV) ? "" : "→ " + Math.Round(l.OutV);
            TextRenderer.DrawText(g, outTxt, Theme.Small, new Rectangle(r.X, valY + 16, r.Width, 13), Theme.Muted, TextFormatFlags.HorizontalCenter);
            string num = (c.Kind == "cc" ? "CC " : c.Kind == "note" ? "N " : "PB ") + c.Num + " · k" + c.Ch;
            TextRenderer.DrawText(g, num, Theme.Small, new Rectangle(r.X, valY + 29, r.Width, 13), Theme.Muted, TextFormatFlags.HorizontalCenter);
            if (l != null && l.FlashUntil > now)
                using (var b = new SolidBrush(l.FlashBad ? Theme.Bad : Theme.Ok)) g.FillRectangle(b, r.X + 6, r.Bottom - 5, r.Width - 12, 3);
            if (l != null && l.FlashUntil > now - 30) dirty = true; // repaint until the flash fades
        }

        Ctl HitTest(Point p)
        {
            foreach (var c in doc.Controls.Values.Reverse()) if (RectOf(c).Contains(p)) return c;
            return null;
        }

        void BoardDown(object sender, MouseEventArgs e)
        {
            var c = HitTest(e.Location);
            Select(c == null ? null : c.Key);
            if (c != null && editMode && e.Button == MouseButtons.Left) { dragging = c; dragStart = e.Location; dragOx = c.X; dragOy = c.Y; board.Cursor = Cursors.SizeAll; }
        }

        void BoardMove(object sender, MouseEventArgs e)
        {
            if (dragging == null) { board.Cursor = editMode && HitTest(e.Location) != null ? Cursors.Hand : Cursors.Default; return; }
            dragging.X = Math.Max(0, (int)Math.Round((dragOx + e.X - dragStart.X) / (double)Grid) * Grid);
            dragging.Y = Math.Max(0, (int)Math.Round((dragOy + e.Y - dragStart.Y) / (double)Grid) * Grid);
            board.Invalidate();
        }

        void BoardUp(object sender, MouseEventArgs e)
        {
            if (dragging == null) return;
            var c = dragging; dragging = null; board.Cursor = Cursors.Default;
            if (c.X != dragOx || c.Y != dragOy) { eng.Log("akcja: przesunięto " + KeyLabel(c.Key) + " na " + c.X + "," + c.Y); SaveDoc(); }
        }
    }
}
