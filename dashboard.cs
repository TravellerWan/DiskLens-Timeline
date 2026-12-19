using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;

[assembly: System.Reflection.AssemblyTitle("DiskLens")]
[assembly: System.Reflection.AssemblyProduct("DiskLens Timeline")]
[assembly: System.Reflection.AssemblyVersion("2.6.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.6.0.0")]

namespace DiskLens {
    internal static class Program {
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Key="DiskLens_CDrive";
        static string Command { get { return "\""+Application.ExecutablePath+"\" --tray"; } }
        public static bool Enabled {
            get { return (string)Registry.GetValue(@"HKEY_CURRENT_USER\"+RunKey,Key,"")==Command; }
            set {
                using(var k=Registry.CurrentUser.CreateSubKey(RunKey)) {
                    if(value) {
                        if(Command.Length>=260) throw new IOException("请将程序放在较短的路径后开启自启动");
                        k.SetValue(Key,Command,RegistryValueKind.String);
                    }
                    else k.DeleteValue(Key,false);
                }
                if(Enabled!=value) throw new IOException("未能保存开机启动设置");
                string flag=Path.Combine(Units.Home,"startup.enabled");
                if(value) File.WriteAllText(flag,"1"); else if(File.Exists(flag)) File.Delete(flag);
            }
        }
        [STAThread]
        static void Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try {
                Directory.CreateDirectory(Units.Home);
                if(args.Contains("--install")) Enabled=true;
                if(args.Contains("--disable")) { Enabled=false; return; }
                bool verify=args.Contains("--verify");
                bool first;
                using(var mutex=new Mutex(true,@"Local\DiskLens_CDrive_v1"+(verify?"_verify":""),out first))
                using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DiskLens_CDrive_Show_v1")) {
                    if(!first) {
                        if(!args.Contains("--tray") && !verify) signal.Set();
                        return;
                    }
                    // 用户搬迁整个目录后，从新位置启动时同步原有的登录启动设置。
                    if(!verify && !args.Contains("--tray") && !Enabled && File.Exists(Path.Combine(Units.Home,"startup.enabled"))) {
                        try { Enabled=true; } catch(Exception e) { Units.Error(e); }
                    }
                    using(var form=new Dashboard(signal,verify)) {
                        form.Begin(args.Contains("--tray"));
                        Application.Run();
                    }
                }
            } catch(Exception ex) {
                Units.Error(ex);
                if(!args.Contains("--tray") && !args.Contains("--verify")) MessageBox.Show(ex.Message,"C 盘监控");
                Environment.ExitCode=1;
            }
        }
    }
    internal class Row {
        public string path,label;
        public bool file,unknown;
        public long size,change;
    }
    internal class PanelCanvas:Panel {
        public PanelCanvas() { DoubleBuffered=true; ResizeRedraw=true; }
    }
    internal class Dashboard:Form {
        Form exitPrompt;

        void RequestExit() {
            if(closing || IsDisposed) return;
            if(cleanup!=null && !cleanup.IsDisposed && cleanup.Executing) {
                cleanup.Activate(); return;
            }
            if(exitPrompt!=null) {
                exitPrompt.Activate();
                return;
            }
            using(var prompt=new Form {
                Text="DiskLens · 退出监控", FormBorderStyle=FormBorderStyle.FixedDialog,
                StartPosition=FormStartPosition.CenterScreen, MaximizeBox=false, MinimizeBox=false,
                ShowInTaskbar=!Visible, Font=Font, AutoScaleMode=AutoScaleMode.Dpi,
                AutoScaleDimensions=new SizeF(96,96), ClientSize=new Size(396,156)
            }) {
                var message=new Label {
                    Text="确定要退出 C 盘监控吗？\r\n退出后将停止记录空间变化，已有历史会保留。",
                    Location=new Point(20,14), Size=new Size(360,76), TextAlign=ContentAlignment.MiddleLeft
                };
                var keep=new Button {
                    Text="继续监控", DialogResult=DialogResult.Cancel, TabIndex=0,
                    Location=new Point(154,102), Size=new Size(106,36), UseVisualStyleBackColor=true
                };
                var quit=new Button {
                    Text="确认退出", DialogResult=DialogResult.OK, TabIndex=1,
                    Location=new Point(270,102), Size=new Size(106,36), UseVisualStyleBackColor=true
                };
                prompt.Controls.AddRange(new Control[]{message,keep,quit});
                prompt.AcceptButton=keep;
                prompt.CancelButton=keep;
                prompt.ActiveControl=keep;
                exitPrompt=prompt;
                try {
                    if(prompt.ShowDialog(Visible ? this : null)!=DialogResult.OK) return;
                } finally {
                    exitPrompt=null;
                }
            }
            if(!closing && !IsDisposed) {
                closing=true;
                Close();
            }
        }

        const string Root=@"C:\";
        static readonly Color Ink=Color.FromArgb(24,43,66), Muted=Color.FromArgb(88,108,130),
            Accent=Color.FromArgb(24,93,185), Teal=Color.FromArgb(10,127,107),
            Orange=Color.FromArgb(189,75,24),Bg=Color.FromArgb(242,246,251);
        readonly EventWaitHandle signal;
        readonly bool verify;
        readonly NotifyIcon tray=new NotifyIcon();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=2000};
        readonly DriveInfo drive=new DriveInfo(Root);
        readonly Journal journal=new Journal(Root,Units.Home);
        readonly PanelCanvas chart=new PanelCanvas();
        readonly CheckBox startup=new CheckBox();
        readonly ComboBox compare=new ComboBox();
        readonly TextBox search=new TextBox();
        readonly Label status=new Label(),hint=new Label(),location=new Label();
        readonly ListView grid=new ListView();
        readonly List<Button> tabs=new List<Button>();
        readonly List<Change> feed=new List<Change>();
        readonly List<KeyValuePair<DateTime,long>> points=new List<KeyValuePair<DateTime,long>>();
        SpaceTrigger trigger;
        readonly Reports repo=new Reports(Units.Home);
        Overview overview;
        void ShowHome() {
            if(overview==null || overview.IsDisposed)overview=new Overview(Reveal,OpenSystems,Explore,false,ShowGuide){Icon=Icon};
            overview.Show();overview.WindowState=FormWindowState.Normal;overview.Activate();
        }
        readonly Burst burst=new Burst();
        DateTime lastExtra=DateTime.MinValue;
        bool lostEvents;
        ReportView report;
        readonly SystemTrace trace=new SystemTrace(Units.Home);
        SystemView systems;
        CleanupView cleanup;
        void OpenCleanup() { ShowGuide(0); }
        void ShowGuide(int page) {
            if(cleanup==null || cleanup.IsDisposed) cleanup=new CleanupView(Units.Home,Explore){Icon=Icon};
            cleanup.OpenPage(page); cleanup.Show(); cleanup.WindowState=FormWindowState.Normal; cleanup.Activate();
        }
        void OpenSystems() {
            if(systems==null || systems.IsDisposed) systems=new SystemView(trace);
            systems.Show(); systems.WindowState=FormWindowState.Normal; systems.Activate();
        }
        void OpenReports() {
            if(report==null || report.IsDisposed) report=new ReportView(repo,Explore);
            report.Show(); report.WindowState=FormWindowState.Normal; report.Activate();
        }
        void MakeReport(DateTime begin,DateTime end,long change,bool major,Reading sample) {
            bool missed=lostEvents || !watching;
            if(major) lostEvents=false;
            ThreadPool.QueueUserWorkItem(o=>{
                try {
                    // 等待通知队列合并。文件事件以处理时间记录，边界收至本次刷新结束。
                    List<Change> batch;
                    lock(journalLock) batch=journal.Flush();
                    DateTime cutoff=DateTime.Now;
                    var a=repo.Analyze(begin,end,cutoff,change,sample);
                    bool rescan=major && a.NeedsScan(missed);
                    lock(repo) repo.Save(a,major?"3GiB":"500MiB",rescan);
                    Post(()=>{
                        if(batch.Count!=0) Receive(batch);
                        if(rescan) trigger.pending=true;
                        notice=(major?"3 GiB 变化报告":"5 分钟增长报告")+" 已保存  ·  "+Units.Delta(change);
                        lastNotice=DateTime.Now; UpdateStatus();
                    });
                } catch(Exception ex) { Post(()=>{if(major) trigger.pending=true; Warn(ex);}); }
            });
        }
        void Receive(List<Change> batch) {
            if(batch.Count==0) return;
            batch.Reverse(); feed.InsertRange(0,batch);
            if(feed.Count>2000) feed.RemoveRange(2000,feed.Count-2000);
            if(tab==3) { if(Visible) BuildRows(); else dirty=true; }
        }
        DateTime retryAfter=DateTime.MinValue;
        readonly CapacityLog capacity=new CapacityLog(Path.Combine(Units.Home,"capacity.csv"));
        Button up,scan,open;
        Snapshot current,previous;
        Scanner scanner;
        string[] snapshots=new string[0];
        string dir=Root,notice="",lastBaseline="";
        List<Row> rows=new List<Row>();
        List<Row> visible=new List<Row>();
        DateTime lastSample=DateTime.MinValue,lastAttempt=DateTime.MinValue,lastNotice=DateTime.MinValue;
        int tab,sort=2;
        bool desc=true,closing,busy,loading,watching,flushBusy,dirty;
        readonly string manualFlag=Path.Combine(Units.Home,"manual_only");
        readonly CheckBox daily=new CheckBox();
        Dictionary<string,long> inspected;
        string inspectDir="";
        readonly Dictionary<string,string> allocated=new Dictionary<string,string>(Units.CI);
        string Allocated(string path) {
            string value;
            if(!allocated.TryGetValue(path,out value)) {
                var n=Allocation.Get(path); value=n.HasValue?Units.Size(n.Value):"无法读取"; allocated[path]=value;
            }
            return value;
        }
        long total,used;
        readonly object journalLock=new object();
        readonly Font small=new Font("Microsoft YaHei UI",9f);
        readonly Font strong=new Font("Microsoft YaHei UI",10f,FontStyle.Bold);
        readonly Font big=new Font("Segoe UI",20f,FontStyle.Bold);
        readonly Font metric=new Font("Segoe UI",14f,FontStyle.Bold);
        public Dashboard(EventWaitHandle wake,bool test) {
            signal=wake; verify=test;
            Text="C 盘监控   ·   DiskLens 2.6.0";
            AutoScaleMode=AutoScaleMode.None;
            Font=new Font("Microsoft YaHei UI",9.5f);
            Icon=MakeIcon(); BackColor=Bg; ForeColor=Ink;
            StartPosition=FormStartPosition.CenterScreen;
            MinimumSize=new Size(1030,590);
            ClientSize=new Size(1060,Math.Min(720,Math.Max(560,Screen.PrimaryScreen.WorkingArea.Height-72)));
            LayoutControls();
            if(!verify) {
                var menu=new ContextMenuStrip();
                menu.Items.Add("打开空间总览",null,(s,e)=>ShowHome());
                menu.Items.Add("目录明细与设置",null,(s,e)=>Reveal());
                menu.Items.Add("系统变化与内存",null,(s,e)=>OpenSystems());
                menu.Items.Add("空间分析与报告",null,(s,e)=>OpenReports());
                menu.Items.Add("空间去哪了",null,(s,e)=>OpenCleanup());
                menu.Items.Add("查看可清理文件",null,(s,e)=>ShowGuide(2));
                menu.Items.Add("立即扫描",null,(s,e)=>Scan());
                menu.Items.Add("查看 3 GiB 变化记录",null,(s,e)=>{
                    string log=Path.Combine(Units.Home,"space_events.csv");
                    if(File.Exists(log) && File.ReadLines(log).Skip(2).Any()) Process.Start("notepad.exe","\""+log+"\"");
                    else MessageBox.Show("还没有达到 3 GiB 的变化。");
                });
                menu.Items.Add("打开数据目录",null,(s,e)=>Explore(Units.Home));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("退出监控",null,(s,e)=>RequestExit());
                tray.Icon=Icon; tray.Text="C 盘监控"; tray.ContextMenuStrip=menu;
                tray.DoubleClick+=(s,e)=>ShowHome();
                tray.Visible=true;
            }
            FormClosing+=(s,e)=>{
                if(!closing && e.CloseReason==CloseReason.UserClosing) { e.Cancel=true; Hide(); Compact(); }
            };
            FormClosed+=(s,e)=>{
                closing=true; timer.Stop();
                try { capacity.Flush(); } catch(Exception ex) { Units.Error(ex); }
                if(scanner!=null) scanner.stop=true;
                journal.Dispose(); tray.Visible=false; tray.Dispose();
                Application.ExitThread();
            };
            Resize+=(s,e)=>{ if(WindowState==FormWindowState.Minimized) { Hide(); Compact(); } };
            timer.Tick+=(s,e)=>TickNow();
        }
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        Icon MakeIcon() {
            using(var b=new Bitmap(32,32)) using(var g=Graphics.FromImage(b)) {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using(var bg=new SolidBrush(Accent)) g.FillEllipse(bg,1,1,30,30);
                using(var p=new Pen(Color.White,4)) g.DrawArc(p,7,7,18,18,36,282);
                g.FillEllipse(Brushes.Aquamarine,21,13,7,7);
                IntPtr h=b.GetHicon();
                try { return (Icon)Icon.FromHandle(h).Clone(); } finally { DestroyIcon(h); }
            }
        }
        void Place(Control c,int x,int y,int w,int h,AnchorStyles anchors=AnchorStyles.Top|AnchorStyles.Left) {
            c.SetBounds(x,y,w,h); c.Anchor=anchors; Controls.Add(c);
        }
        Button Btn(string label,int x,int y,int w,Action click,bool right=false) {
            var b=new Button {Text=label,FlatStyle=FlatStyle.Flat,BackColor=Color.White,Cursor=Cursors.Hand,ForeColor=Ink};
            b.FlatAppearance.BorderSize=0; b.Click+=(s,e)=>click();
            Place(b,x,y,w,34,AnchorStyles.Top|(right?AnchorStyles.Right:AnchorStyles.Left));
            return b;
        }
        void LayoutControls() {
            var both=AnchorStyles.Left|AnchorStyles.Right;
            var title=new Label{Text="C 盘监控",Font=new Font(Font.FontFamily,15,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft};
            title.Text="‹  空间总览";title.Cursor=Cursors.Hand;
            title.Click+=(s,e)=>ShowHome();
            Place(title,22,12,135,38);
            status.TextAlign=ContentAlignment.MiddleLeft; status.ForeColor=Muted; status.AutoEllipsis=true;
            Place(status,149,15,307,34,AnchorStyles.Top|both);
            startup.Text="开机启动"; startup.Checked=Program.Enabled;
            startup.Click+=(s,e)=>{
                try { Program.Enabled=startup.Checked; }
                catch(Exception ex) { MessageBox.Show(ex.Message); startup.Checked=Program.Enabled; }
            };
            Place(startup,695,16,108,32,AnchorStyles.Top|AnchorStyles.Right);
            var reportBtn=Btn("空间分析",464,15,105,OpenReports,true);
            reportBtn.ForeColor=Teal;
            daily.Text="每日扫描"; daily.Checked=!File.Exists(manualFlag);
            daily.Click+=(s,e)=>{
                try {
                    if(daily.Checked) File.Delete(manualFlag); else File.WriteAllText(manualFlag,"1");
                } catch(Exception ex) { daily.Checked=!File.Exists(manualFlag); MessageBox.Show(ex.Message); }
            };
            Place(daily,582,16,108,32,AnchorStyles.Top|AnchorStyles.Right);
            Btn("导出 CSV",815,15,100,Export,true);
            scan=Btn("立即扫描",925,15,113,Scan,true); scan.BackColor=Accent; scan.ForeColor=Color.White;
            chart.BackColor=Color.White; chart.Paint+=PaintChart;
            Place(chart,22,62,1016,138,AnchorStyles.Top|both);
            string[] names={"目录占用","增长排行","大文件","文件动态","精查本层"};
            for(int i=0;i<names.Length;i++) {
                int n=i;
                tabs.Add(Btn(names[i],22+i*106,214,100,()=>{ if(n==4) InspectFolder(); else SelectTab(n); }));
            }
            var systemBtn=Btn("系统变化",552,214,100,OpenSystems);
            systemBtn.ForeColor=Color.White; systemBtn.BackColor=Teal;
            Place(new Label{Text="对比基准",TextAlign=ContentAlignment.MiddleRight,ForeColor=Muted},692,213,88,34,AnchorStyles.Top|AnchorStyles.Right);
            compare.DropDownStyle=ComboBoxStyle.DropDownList;
            compare.SelectedIndexChanged+=(s,e)=>{ if(!loading) LoadBaseline(); };
            Place(compare,790,218,248,32,AnchorStyles.Top|AnchorStyles.Right);
            up=Btn("上一级",22,259,82,()=>{ if(dir!=Root){dir=Units.Parent(dir); search.Clear(); BuildRows();} });
            location.TextAlign=ContentAlignment.MiddleLeft; location.AutoEllipsis=true;
            Place(location,115,260,478,32,AnchorStyles.Top|both);
            Place(new Label{Text="筛选路径",TextAlign=ContentAlignment.MiddleRight,ForeColor=Muted},593,260,82,32,AnchorStyles.Top|AnchorStyles.Right);
            Place(search,685,264,230,28,AnchorStyles.Top|AnchorStyles.Right);
            search.TextChanged+=(s,e)=>Filter();
            open=Btn("打开位置",925,259,113,OpenRow,true);
            grid.View=View.Details; grid.FullRowSelect=true; grid.MultiSelect=false;
            grid.HideSelection=false; grid.ShowItemToolTips=true; grid.VirtualMode=true;
            grid.BorderStyle=BorderStyle.None; grid.ForeColor=Ink;
            grid.Columns.Add("名称 / 路径",590); grid.Columns.Add("大小",134,HorizontalAlignment.Right);
            grid.Columns.Add("变化",138,HorizontalAlignment.Right); grid.Columns.Add("类别",123,HorizontalAlignment.Center);
            var heights=new ImageList(); heights.ImageSize=new Size(1,29); grid.SmallImageList=heights;
            grid.Resize+=(s,e)=>grid.Columns[0].Width=Math.Max(230,grid.ClientSize.Width-grid.Columns[3].Width-298);
            grid.RetrieveVirtualItem+=(s,e)=>{
                if(e.ItemIndex>=visible.Count) { e.Item=new ListViewItem(""); return; }
                var r=visible[e.ItemIndex];
                string path=((tab==0 || tab==4) && search.TextLength==0)?Units.Name(r.path):r.path;
                var item=new ListViewItem(new[]{path,Units.Size(r.size),r.unknown?"—":Units.Delta(r.change),tab==4?Allocated(r.path):r.label});
                item.UseItemStyleForSubItems=false; item.ToolTipText=r.path;
                item.SubItems[2].ForeColor=r.change>0?Orange:r.change<0?Teal:Muted;
                item.SubItems[3].ForeColor=Muted;
                if((e.ItemIndex&1)==1) item.BackColor=Color.FromArgb(248,250,253);
                e.Item=item;
            };
            grid.ColumnClick+=(s,e)=>{
                if(sort==e.Column) desc=!desc; else { sort=e.Column; desc=sort==1 || sort==2; }
                Filter();
            };
            grid.DoubleClick+=(s,e)=>EnterRow();
            grid.KeyDown+=(s,e)=>{
                if(e.KeyCode==Keys.Enter) EnterRow();
                if(e.KeyCode==Keys.Back && up.Enabled) up.PerformClick();
                if(e.Control && e.KeyCode==Keys.C) CopyPath();
            };
            var menu=new ContextMenuStrip();
            menu.Items.Add("打开所在位置",null,(s,e)=>OpenRow());
            menu.Items.Add("精查此目录的直属文件",null,(s,e)=>InspectFolder());
            menu.Items.Add("复制完整路径",null,(s,e)=>CopyPath());
            grid.ContextMenuStrip=menu;
            Place(grid,22,304,1016,ClientSize.Height-350,AnchorStyles.Top|AnchorStyles.Bottom|both);
            hint.TextAlign=ContentAlignment.MiddleLeft; hint.AutoEllipsis=true; hint.ForeColor=Muted;
            Place(hint,22,ClientSize.Height-42,1016,37,AnchorStyles.Bottom|both);
            SelectTab(0);
        }
        void PaintChart(object sender,PaintEventArgs e) {
            var g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
            long free=total-used;
            double ratio=total>0?(double)used/total:0;
            Color color=free<15*Units.GB?Orange:Accent;
            Action<string,Font,Color,int,int> draw=(t,f,c,px,py)=>TextRenderer.DrawText(g,t,f,new Point(px,py),c,TextFormatFlags.NoPadding);
            using(var p=new Pen(Bg,10)) g.DrawEllipse(p,24,24,90,90);
            using(var p=new Pen(color,10)) { p.StartCap=p.EndCap=LineCap.Round; g.DrawArc(p,24,24,90,90,-90,(float)(360*ratio)); }
            TextRenderer.DrawText(g,ratio.ToString("P1"),metric,new Rectangle(14,13,110,111),Ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
            draw("可用空间",small,Muted,146,17);
            draw(Units.Size(free),big,Ink,144,40);
            draw("已用 "+Units.Size(used)+"  /  "+Units.Size(total),small,Muted,146,95);
            long diff=previous==null?0:used-previous.used;
            draw("自对比基准起已用变化",small,Muted,380,17);
            draw(previous==null?"—":Units.Delta(diff),metric,diff>0?Orange:Teal,380,49);
            draw(previous==null?"等待第二次扫描":previous.time.ToString("MM-dd HH:mm:ss"),small,Muted,380,95);
            int x=590,w=chart.Width-x-28;
            draw("已用空间趋势  ·  近 24 小时",strong,Ink,x,15);
            var a=points.Where(p=>p.Key>DateTime.Now.AddDays(-1)).ToList();
            a.Add(new KeyValuePair<DateTime,long>(DateTime.Now,used));
            if(a.Count<2 || (a.Last().Key-a.First().Key).TotalSeconds<5) {draw("正在积累容量记录",small,Muted,x,75);return;}
            long lo=a.Min(v=>v.Value),hi=a.Max(v=>v.Value);
            double range=Math.Max(Units.MB,hi-lo);
            double duration=Math.Max(1,(a.Last().Key-a.First().Key).TotalSeconds);
            PointF[] pts=a.Select(v=>new PointF(x+(float)(w*(v.Key-a.First().Key).TotalSeconds/duration),90-(float)(43*(v.Value-lo)/range))).ToArray();
            using(var line=new Pen(Accent,2)) g.DrawLines(line,pts);
            draw(a.First().Key.ToString("HH:mm"),small,Muted,x,100);
            draw("波动 "+Units.Size(hi-lo),small,Muted,x+Math.Max(60,w/2-54),100);
            draw("现在",small,Muted,x+w-30,100);
        }
        bool compact;
        void Compact() {
            if(Visible || verify || current==null || compact) return;
            compact=true; inspected=null; if(tab==4) SelectTab(0);
            current.sizes=new Dictionary<string,long>(Units.CI); current.files.Clear();
            previous=null; rows.Clear(); visible.Clear(); grid.VirtualListSize=0;
            ThreadPool.QueueUserWorkItem(o=>GC.Collect(2,GCCollectionMode.Forced));
        }
        void Reveal() {
            if(compact && current!=null) {
                try {
                    current=Snapshot.Read(Path.Combine(Units.Home,Units.Stamp(current.time)+".snap"));
                    compact=false; UpdateComparison();
                } catch(Exception ex) { Warn(ex); Scan(); }
            }
            Show(); WindowState=FormWindowState.Normal; Activate();
            if(dirty) BuildRows();
            chart.Invalidate();
        }
        public void Begin(bool silent) {
            var handle=Handle;
            try {
                foreach(var p in repo.Series(DateTime.Now.AddDays(-1),DateTime.Now))
                    points.Add(new KeyValuePair<DateTime,long>(p.time,p.used));
                feed.AddRange(journal.History());
                foreach(string f in Snapshot.List(Units.Home)) {
                    try { current=Snapshot.Read(f,!verify); break; } catch(Exception ex) { Units.Error(ex); }
                }
                if(current!=null) journal.Seed(current);
                if(verify) {
                    Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build"));
                    UpdateComparison();
                }
            } catch(Exception ex) { Warn(ex); }
            if(!verify) {
                trigger=new SpaceTrigger(Units.Home,null,current==null?DateTime.MinValue:current.time);
                if(current!=null && !File.Exists(Path.Combine(Units.Home,"space_events.csv")))
                    trigger.Sample(current.time,current.used,current.total);
                if(trigger.pending && repo.List().Any(f=>Path.GetFileName(f)==Units.Stamp(trigger.since)+"_3GiB.tsv")) trigger.pending=false;
                StartWatch();
                TickNow(); timer.Start();
                Compact(); if(!silent)ShowHome();

            } else {
                used=drive.TotalSize-drive.TotalFreeSpace; total=drive.TotalSize;
                if(current==null || current.count==0) throw new Exception("没有可用快照");
                UpdateStatus();
                inspected=Scanner.Inspect(Root); inspectDir=Root;
                foreach(int i in new[]{1,2,3,4,0}) { SelectTab(i); if((i==0 || i==2) && visible.Count==0) throw new Exception("列表为空"); }
                ShowInTaskbar=false; Opacity=0; Show(); PerformLayout(); Refresh(); Application.DoEvents();
                using(var bmp=new Bitmap(Width,Height)) {
                    DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));
                    bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","preview.png"));
                }
                using(var v=new ReportView(repo,Explore)) {
                    v.ShowInTaskbar=false; v.Opacity=0; v.Show(); v.PerformLayout();
                    v.Controls.OfType<ComboBox>().First(x=>x.Items.Contains("短时大文件")).SelectedIndex=8;
                    for(int i=0;i<30;i++) { Application.DoEvents(); Thread.Sleep(35); }
                    using(var bmp=new Bitmap(v.Width,v.Height)) {
                        v.DrawToBitmap(bmp,new Rectangle(0,0,v.Width,v.Height));
                        bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","analysis.png"));
                    }
                    foreach(int mode in new[]{9,10,11}) {
                        v.SelectRange(2,mode,null);
                        var until=DateTime.Now.AddSeconds(8);
                        while(DateTime.Now<until && v.Controls.OfType<Label>().Any(l=>l.Text.StartsWith("读取本地记录"))) {
                            Application.DoEvents(); Thread.Sleep(40);
                        }
                        if(v.Controls.OfType<Label>().Any(l=>l.Text.StartsWith("无法读取") || l.Text.StartsWith("读取本地记录")))throw new IOException("分析页加载失败");
                        using(var bmp=new Bitmap(v.Width,v.Height)) {
                            v.DrawToBitmap(bmp,new Rectangle(0,0,v.Width,v.Height));
                            bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","mode"+mode+".png"));
                        }
                    }
                    v.Close();
                }
                trace.RefreshSlow();
                using(var v=new SystemView(trace)) {
                    v.ShowInTaskbar=false; v.Opacity=0; v.Show();
                    v.Controls.OfType<ComboBox>().First().SelectedIndex=2;
                    for(int i=0;i<35;i++) { Application.DoEvents(); Thread.Sleep(40); }
                    using(var bmp=new Bitmap(v.Width,v.Height)) {
                        v.DrawToBitmap(bmp,new Rectangle(0,0,v.Width,v.Height));
                        bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","ntfs.png"));
                    }
                    v.Controls.OfType<ComboBox>().First().SelectedIndex=0;
                    for(int i=0;i<20;i++) { Application.DoEvents(); Thread.Sleep(35); }
                    using(var bmp=new Bitmap(v.Width,v.Height)) {
                        v.DrawToBitmap(bmp,new Rectangle(0,0,v.Width,v.Height));
                        bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","system.png"));
                    }
                    v.Close();
                }
                using(var v=new Overview(Reveal,OpenSystems,Explore,true){Icon=Icon})
                    v.Verify(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build"));
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"build","verified.txt"),"OK "+current.count+" files, "+visible.Count+" root rows");
                BeginInvoke(new Action(()=>{closing=true; Close();}));
            }
        }
        void StartWatch() {
            try { journal.Start(); watching=true; }
            catch(Exception ex) { watching=false; Warn(ex); }
        }
        void RecordLoss(Journal.LossSummary loss) {
            try {
                string file=Path.Combine(Units.Home,"watch_health.tsv");
                if(File.Exists(file) && new FileInfo(file).Length>1024*1024) {
                    string old=Path.Combine(Units.Home,"watch_health_old.tsv");
                    if(File.Exists(old))File.Replace(file,old,null); else File.Move(file,old);
                }
                bool header=!File.Exists(file);
                using(var w=new StreamWriter(file,true,Encoding.UTF8)) {
                    if(header)w.WriteLine("first_local\tlast_local\tevent_count\treasons");
                    w.WriteLine("{0:O}\t{1:O}\t{2}\t{3}",loss.first,loss.last,loss.count,loss.reasons.Replace("\t"," ").Replace("\r"," ").Replace("\n"," "));
                }
            } catch(Exception ex) { Units.Error(ex); }
        }
        void Warn(Exception ex) { notice=ex.Message; lastNotice=DateTime.Now; Units.Error(ex); }
        void UpdateStatus() {
            status.Text=busy?"正在扫描  ·  已读取 "+scanner.progress.ToString("N0")+" 个文件":
                (watching?"监控中  ±3 GiB":"仅容量监控")+"  ·  "+(current==null?"尚无快照":"扫描 "+current.time.ToString("MM-dd HH:mm"));
            if(DateTime.Now-lastNotice<TimeSpan.FromMinutes(2)) status.Text=notice;
            scan.Enabled=!busy;
        }
        void TickNow() {
            if(signal.WaitOne(0)) ShowHome();
            var now=DateTime.Now;
            try {
                total=drive.TotalSize; used=total-drive.TotalFreeSpace;
                tray.Text="C 盘可用 "+Units.Size(total-used)+"  ·  已用 "+((double)used/total).ToString("P1");
                if(total-used<15*Units.GB && !low) {
                    tray.ShowBalloonTip(8000,"C 盘剩余空间低于 15 GiB",tray.Text,ToolTipIcon.Warning); low=true;
                } else if(total-used>17*Units.GB) low=false;
                DateTime since=trigger.since;
                bool alreadyPending=trigger.pending;
                capacity.Observe(now,used,total);
                long jump=trigger.Sample(now,used,total);
                var recent=burst.Sample(now,used);
                Reading sample=null;
                try { sample=trace.Tick(now,total-used,jump!=0 || recent!=null); }
                catch(Exception traceError) { Warn(traceError); }
                if(jump!=0) {
                    trigger.pending=alreadyPending;
                    MakeReport(since,now,jump,true,sample);
                } else if(recent!=null) MakeReport(recent.time,now,used-recent.used,false,sample);
                if(jump!=0) {
                    notice="已记录空间变化 "+Units.Delta(jump)+"  ·  "+now.ToString("HH:mm:ss");
                    lastNotice=now;
                }
                if(jump!=0 || recent!=null || (now-lastSample).TotalMinutes>=1 || now.Minute!=lastSample.Minute) {
                    lastSample=now;
                    points.RemoveAll(p=>p.Key<=now.AddDays(-1));
                    foreach(var p in capacity.Flush())points.Add(new KeyValuePair<DateTime,long>(p.time,p.used));
                    if(!watching) StartWatch();
                }
                var loss=journal.DrainLoss();
                if(loss!=null) {
                    lostEvents=true;
                    trigger.pending=true;
                    RecordLoss(loss);
                    if(watching && loss.reasons.Contains("通知缓冲区异常"))StartWatch();
                    Warn(new IOException("文件事件可能遗漏（"+loss.reasons+"），已安排限频补扫"));
                }
                if(!flushBusy && watching) Flush();
                DateTime reference=current==null?DateTime.MinValue:current.time;
                if(now>=retryAfter && now-lastExtra>=TimeSpan.FromMinutes(30) && trigger.Take(busy)) {
                    lastExtra=now; Scan();
                }
                else if(!busy && Units.Due(now,reference,lastAttempt,!daily.Checked)) Scan();
                if(Visible) chart.Invalidate();
            } catch(Exception ex) { Warn(ex); }
            UpdateStatus();
        }
        bool low;
        void Post(Action a) {
            if(!closing && IsHandleCreated) {
                try { BeginInvoke(new Action(()=>{if(!closing) a();})); } catch(InvalidOperationException) {}
            }
        }
        void Flush() {
            flushBusy=true;
            ThreadPool.QueueUserWorkItem(o=>{
                try {
                    List<Change> batch;
                    lock(journalLock) batch=journal.Flush();
                    Post(()=>{
                        flushBusy=false;
                        Receive(batch);
                    });
                } catch(Exception ex) { Post(()=>{flushBusy=false; Warn(ex);}); }
            });
        }
        void Scan() {
            if(busy) return;
            busy=true; lastAttempt=DateTime.Now; trigger.pending=false;
            scanner=new Scanner(); UpdateStatus();
            var thread=new Thread(()=>{
                try {
                    var next=scanner.Run(Root);
                    if(closing) return;
                    next.Save(Units.Home);
                    lock(journalLock) journal.Seed(next);
                    try { Snapshot.Trim(Units.Home); } catch(Exception ex) { Units.Error(ex); }
                    Post(()=>{
                        busy=false; current=next; compact=false;
                        if(!Visible) { Compact(); UpdateStatus(); return; }
                        try { UpdateComparison(); } catch(Exception ex) { Warn(ex); }
                        UpdateStatus();
                    });
                } catch(Exception ex) { Post(()=>{busy=false; trigger.pending=true; retryAfter=DateTime.Now.AddMinutes(5); Warn(ex);UpdateStatus();}); }
            });
            thread.IsBackground=true; thread.Priority=ThreadPriority.BelowNormal; thread.Start();
        }
        void UpdateComparison() {
            loading=true;
            try {
                snapshots=Snapshot.List(Units.Home).Where(f=>current!=null && Units.When(f)<current.time.AddTicks(-(current.time.Ticks%TimeSpan.TicksPerMillisecond))).ToArray();
                compare.Items.Clear();
                compare.Items.Add(snapshots.Length==0?"等待下一份快照":"上次  ·  "+Units.When(snapshots[0]).ToString("MM-dd HH:mm:ss"));
                foreach(var f in snapshots) compare.Items.Add(Units.When(f).ToString("yyyy-MM-dd HH:mm:ss"));
                compare.Enabled=snapshots.Length>0;
                compare.SelectedIndex=Array.IndexOf(snapshots,lastBaseline)+1;
            } finally {loading=false;}
            LoadBaseline();
        }
        void LoadBaseline() {
            previous=null;
            lastBaseline=compare.SelectedIndex>0?snapshots[compare.SelectedIndex-1]:"";
            if(snapshots.Length>0) {
                try { previous=Snapshot.Read(lastBaseline==""?snapshots[0]:lastBaseline); }
                catch(Exception ex) { Warn(ex); }
            }
            chart.Invalidate(); BuildRows();
        }
        void InspectFolder() {
            var r=Selected();
            string folder=(tab==4)?inspectDir:dir;
            if(r!=null && r.label!="合计") folder=r.file?Units.Parent(r.path):r.path;
            if(!folder.StartsWith(Root,StringComparison.OrdinalIgnoreCase)) return;
            try {
                UseWaitCursor=true;
                allocated.Clear(); inspected=Scanner.Inspect(folder);
                inspectDir=folder; dir=folder;
                SelectTab(4);
            } catch(Exception e) { MessageBox.Show("无法精查 "+folder+Environment.NewLine+e.Message); }
            finally { UseWaitCursor=false; }
        }
        void SelectTab(int i) {
            tab=i; sort=tab==1?2:tab==3?-1:1; desc=true;
            for(int n=0;n<tabs.Count;n++) {
                tabs[n].BackColor=n==i?Ink:Color.White; tabs[n].ForeColor=n==i?Color.White:Ink;
            }
            search.Clear(); BuildRows();
        }
        void BuildRows() {
            dirty=false; rows.Clear();
            up.Enabled=tab==0 && dir!=Root;
            location.Text=tab==0?dir:tab==1?"按目录内直属文件的净变化排序":tab==2?"全部已扫描文件  ·  至少 8 MiB":"最近 2,000 条  ·  单次变化至少 1 MiB";
            if(tab==4 && inspected!=null) {
                location.Text="当前文件  ·  "+inspectDir;
                foreach(var kv in inspected) {
                    long old=0;
                    bool had=previous!=null && previous.files.Contains(kv.Key) && previous.sizes.TryGetValue(kv.Key,out old);
                    rows.Add(new Row{path=kv.Key,file=true,size=kv.Value,unknown=!had,change=had?kv.Value-old:0,label="实时精查"});
                }
            } else if(tab==3) {
                rows.AddRange(feed.Select(c=>new Row{path=c.path,file=c.kind!="目录小额合计",size=c.size,change=c.delta,unknown=c.kind=="首次观测",label=c.time.ToString("MM-dd HH:mm:ss")+" "+(c.delta>=100*Units.MB?"★":"")+c.kind}));
            } else if(current!=null && tab==1 && previous!=null) {
                var a=current.Direct(); var b=previous.Direct();
                foreach(var kv in a) {
                    long old; b.TryGetValue(kv.Key,out old); b.Remove(kv.Key);
                    if(kv.Value!=old) rows.Add(new Row{path=kv.Key,change=kv.Value-old,size=kv.Value,label="直属文件"});
                }
                foreach(var kv in b) if(kv.Value!=0) rows.Add(new Row{path=kv.Key,change=-kv.Value,label="已移除或不可读"});
            } else if(current!=null && tab!=1) {
                IEnumerable<string> keys=tab==2?(IEnumerable<string>)current.files:current.sizes.Keys;
                long all=0,shown=0;
                current.sizes.TryGetValue(dir,out all);
                foreach(string path in keys) {
                    if(tab==0 && (path==Root || !path.StartsWith(dir,StringComparison.OrdinalIgnoreCase) || !Units.CI.Equals(Units.Parent(path),dir))) continue;
                    long old=0;
                    bool file=current.files.Contains(path);
                    bool had=previous!=null && previous.sizes.TryGetValue(path,out old);
                    long size=current.sizes[path]; shown+=size;
                    rows.Add(new Row{path=path,size=size,change=had?size-old:0,unknown=!had,file=file,label=file?"文件":"文件夹"});
                }
                if(tab==0 && all>shown) rows.Add(new Row{path=dir.TrimEnd('\\')+@"\（其余小文件合计）",size=all-shown,unknown=true,label="合计"});
            }
            Filter();
        }
        void Filter() {
            string text=search.Text.Trim();
            IEnumerable<Row> list=rows.Where(r=>r.path.IndexOf(text,StringComparison.OrdinalIgnoreCase)>=0);
            if(sort==0) list=desc?list.OrderByDescending(r=>r.path,Units.CI):list.OrderBy(r=>r.path,Units.CI);
            if(sort==1) list=desc?list.OrderByDescending(r=>r.size):list.OrderBy(r=>r.size);
            if(sort==2) list=desc?list.OrderByDescending(r=>r.change):list.OrderBy(r=>r.change);
            if(sort==3 && tab!=4) list=desc?list.OrderByDescending(r=>r.label):list.OrderBy(r=>r.label);
            visible=list.ToList();
            grid.BeginUpdate();
            grid.SelectedIndices.Clear();
            grid.VirtualListSize=visible.Count;
            grid.Columns[0].Text=(tab==0 || tab==4)?"名称":"完整路径";
            grid.Columns[1].Text=tab==4?"逻辑大小":tab==1?"直属文件大小":"大小";
            grid.Columns[2].Text=tab==3?"本次变化":"较基准变化";
            grid.Columns[3].Text=tab==4?"已分配空间":tab==3?"时间与事件":"类型";
            grid.Columns[3].Width=tab==3?218:137;
            grid.Columns[0].Width=Math.Max(220,grid.ClientSize.Width-grid.Columns[3].Width-298);
            if(visible.Count>0) grid.EnsureVisible(0);
            grid.EndUpdate(); grid.Invalidate();
            string note=tab==4?"本层全部普通文件，含小文件。再次点击精查可刷新。基准中小于 8 MiB 的文件无历史大小。":tab==3?"首次观测的旧大小未知。移动或重命名也会产生事件。":
                tab==1 && previous==null?"首次扫描已建立基准。稍后再扫描一次即可比较。":
                tab==1?"正数表示增加，负数表示减少。双击查看目录，权限变化也可能影响结果。":
                "双击进入目录或定位文件。按逻辑大小统计，跳过 "+(current==null?"—":current.skipped+" 个不可读项、"+current.links+" 个重解析点。");
            hint.Text=visible.Count.ToString("N0")+" 项    ·    "+note;
        }
        Row Selected() { return grid.SelectedIndices.Count==0?null:visible[grid.SelectedIndices[0]]; }
        void EnterRow() {
            var r=Selected(); if(r==null) return; if(r.label=="合计") { InspectFolder(); return; }
            if(!r.file && current!=null && current.sizes.ContainsKey(r.path)) { dir=r.path; SelectTab(0); }
            else OpenRow();
        }
        void CopyPath() {
            var r=Selected();
            if(r!=null && r.label!="合计") try { Clipboard.SetText(r.path); } catch(Exception ex) { Warn(ex); }
        }
        void OpenRow() {
            var r=Selected();
            if(r==null) { if(tab==0) Explore(dir); else hint.Text="请先在列表中选择一行"; return; }
            Explore(r.label=="合计"?dir:r.path);
        }
        void Explore(string path) {
            try {
                if(File.Exists(path)) Process.Start("explorer.exe","/select,\""+path+"\"");
                else {
                    while(!Directory.Exists(path) && path.Length>3) path=Units.Parent(path);
                    Process.Start("explorer.exe","\""+path+"\"");
                }
            } catch(Exception ex) { Warn(ex); }
        }
        void Export() {
            using(var picker=new SaveFileDialog{InitialDirectory=Units.Home,Filter="CSV 文件|*.csv",FileName="disk_"+Units.Stamp(DateTime.Now)+".csv"}) {
                if(picker.ShowDialog()!=DialogResult.OK) return;
                try {
                    using(var w=new StreamWriter(picker.FileName,false,Encoding.UTF8)) {
                        w.WriteLine("路径,大小_字节,变化_字节,类型或事件,快照时间,基准时间");
                        foreach(var r in visible) w.WriteLine("{0},{1},{2},{3},{4},{5}",Units.Csv(r.path),r.size,
                            r.unknown?"":r.change.ToString(),Units.Csv(r.label),tab==3 || tab==4 || current==null?"":current.time.ToString("s"),
                            tab==3 || previous==null?"":previous.time.ToString("s"));
                    }
                    hint.Text="已导出 "+visible.Count+" 项到 "+picker.FileName;
                } catch(Exception ex) { MessageBox.Show(ex.Message); }
            }
        }
    }
}
