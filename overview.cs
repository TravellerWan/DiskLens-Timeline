using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DiskLens {
    // 只聚合本地历史。显示总览时不触发扫描，不额外订阅文件变动。
    internal sealed class OverviewData {
        public long total,free,residual;
        public DateTime time,scan;
        public List<TrendPoint> points;
        public List<ActivityRow> usage=new List<ActivityRow>(),growth=new List<ActivityRow>(),bursts=new List<ActivityRow>();
        public Reading metrics;
        public int missed;
        public string source;
        public static readonly int[] Hours={1,24,48,168,720};
        public static List<TrendPoint> Reduce(List<TrendPoint> input,int bins) {
            if(input.Count<=bins*2 || bins<2)return input;
            var result=new List<TrendPoint>{input.First()};
            double duration=Math.Max(1,(input.Last().time-input.First().time).TotalSeconds);
            foreach(var group in input.GroupBy(p=>(int)((p.time-input[0].time).TotalSeconds*bins/duration))) {
                var lo=group.First(); var hi=lo;
                foreach(var item in group){ if(item.used<lo.used)lo=item; if(item.used>hi.used)hi=item; }
                if(lo!=hi)result.Add(lo.time<hi.time?lo:hi);
                result.Add(lo.time<hi.time?hi:lo);
            }
            result.Add(input.Last());return result.Distinct().ToList();
        }
        public static OverviewData Fetch(Reports repo,int period,OverviewData old) {
            var d=new OverviewData();
            var disk=new DriveInfo(@"C:\");
            d.time=DateTime.Now;d.total=disk.TotalSize; d.free=disk.TotalFreeSpace;
            var start=d.time.AddHours(-Hours[period]);
            var pts=repo.Series(start,d.time);
            pts.Add(new TrendPoint(d.time,d.total-d.free));
            d.points=Reduce(pts,700);
            d.metrics=SystemTrace.Measure(d.time,d.free);
            var analysis=repo.Analyze(pts[0].time,d.time,d.time,d.total-d.free-pts[0].used,d.metrics);
            d.residual=analysis.delta-analysis.known;
            d.growth=analysis.folders.Where(x=>x.net>0).Take(6).ToList();
            d.bursts=analysis.Incidents(pts);
            d.source=Snapshot.List(repo.home).FirstOrDefault();
            if(d.source!=null && old!=null && old.source==d.source) {
                d.usage=old.usage;d.scan=old.scan;d.missed=old.missed;
            } else if(d.source!=null) {
                var snap=Snapshot.Read(d.source,false,true);
                d.usage=snap.sizes.Where(x=>x.Key.Length>3).OrderByDescending(x=>x.Value)
                    .Take(6).Select(x=>new ActivityRow{path=x.Key,net=x.Value,category=snap.files.Contains(x.Key)?"文件":"目录"}).ToList();
                d.scan=snap.time;d.missed=snap.skipped;
            }
            return d;
        }
    }
    internal sealed partial class Overview:Form {
        readonly Reports repo=new Reports(Units.Home);
        readonly Action details,systems;
        readonly Action<int> cleanup;
        readonly System.Windows.Forms.Timer motion=new System.Windows.Forms.Timer{Interval=20};
        readonly System.Diagnostics.Stopwatch elapsed=new System.Diagnostics.Stopwatch();
        double reveal=1;
        bool animateNext=true;
        void Animate() {
            motion.Stop();reveal=1;
            if(test || !SystemInformation.IsMenuAnimationEnabled || SystemInformation.HighContrast ||
               SystemInformation.TerminalServerSession || WindowState==FormWindowState.Minimized)return;
            elapsed.Restart(); reveal=0;motion.Start();
        }
        void Frame(object sender,EventArgs e) {
            double t=Math.Min(1,elapsed.Elapsed.TotalMilliseconds/260);
            reveal=1-Math.Pow(1-t,3);
            if(t>=1 || !Visible || WindowState==FormWindowState.Minimized) {motion.Stop();reveal=1;}
            Invalidate(new Rectangle(20,76,ClientSize.Width-40,230));
        }
        readonly Action<string> explore;
        readonly bool test;
        readonly System.Windows.Forms.Timer pulse=new System.Windows.Forms.Timer{Interval=2000};
        readonly ToolTip tip=new ToolTip{InitialDelay=350,ReshowDelay=100,AutoPopDelay=7000};
        static readonly Color Ink=C(0x11283E),Muted=C(0x576F85),Blue=C(0x235CC9),Green=C(0x007D6B),Amber=C(0xBC5219),
            Bg=C(0xEFF4FA),Edge=C(0xE0E8F0),Ice=C(0xEAF1FF),White=Color.White;
        static Color C(int rgb) { return Color.FromArgb(255,rgb>>16,(rgb>>8)&255,rgb&255); }
        readonly Font normal=F(13),small=F(12),medium=F(14,true),heading=F(17,true),wordmark=F(23,true,true),
            digits=F(38,true,true),number=F(18,true,true),numeric=F(14,true,true);
        static Font F(float n,bool bold=false,bool latin=false) { return new Font(latin?"Segoe UI":"Microsoft YaHei UI",n,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel); }
        sealed class Hot {
            public Rectangle box; public string label; public Action go;
        }
        readonly List<Hot> hits=new List<Hot>();
        Point mouse=new Point(-10,-10);
        Rectangle chart;
        int period=1,focus=-1,version;
        bool growth,loading;
        OverviewData data;
        string error="",lastTip="";
        DateTime lastReload=DateTime.MinValue;
        long free,total;
        Reading current;
        Graphics canvas;
        ReportView report;
        public Overview(Action open,Action system,Action<string> location,bool checking=false,Action<int> clean=null) {
            cleanup=clean??delegate {};motion.Tick+=Frame;
            details=open;systems=system;explore=location;test=checking;
            Text="DiskLens  ·  C 盘空间总览"; BackColor=Bg;
            AutoScaleMode=AutoScaleMode.None; DoubleBuffered=true; ResizeRedraw=true; KeyPreview=true;
            StartPosition=FormStartPosition.CenterScreen;
            MinimumSize=new Size(922,664);
            var bounds=Screen.PrimaryScreen.WorkingArea;
            ClientSize=new Size(Math.Min(1140,bounds.Width-36),Math.Min(780,bounds.Height-60));
            Shown+=(s,e)=>{ if(!test){Reload();pulse.Start();} };
            pulse.Tick+=(s,e)=>{
                if(WindowState==FormWindowState.Minimized)return;
                try {
                    var disk=new DriveInfo(@"C:\");total=disk.TotalSize;free=disk.TotalFreeSpace;
                    current=SystemTrace.Measure(DateTime.Now,free);
                    bool changed=data!=null && Math.Abs(data.free-free)>=100*Units.MB;
                    if(!loading && (DateTime.Now-lastReload).TotalSeconds>=(changed?5:30))Reload();
                    else Invalidate();
                } catch(Exception ex) { error=ex.Message; Invalidate(); }
            };
            FormClosed+=(s,e)=>{
                version++;motion.Dispose();pulse.Dispose();tip.Dispose();
                foreach(var font in new[]{normal,small,medium,heading,wordmark,digits,number,numeric})font.Dispose();
            };
            MouseLeave+=(s,e)=>{mouse=new Point(-10,-10);Invalidate();};
            MouseMove+=(s,e)=>{
                var hit=hits.LastOrDefault(h=>h.box.Contains(e.Location));
                mouse=e.Location;
                Cursor=hit==null?Cursors.Default:Cursors.Hand;
                string msg=hit==null?"":hit.label;
                if(msg!=lastTip){tip.SetToolTip(this,msg);lastTip=msg;}
                if(focus>=0)focus=-1;
                Invalidate();
            };
            MouseClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left)return;
                var hit=hits.LastOrDefault(h=>h.box.Contains(e.Location));
                if(hit!=null){mouse=e.Location;hit.go();Invalidate();}
            };
        }
        protected override bool ProcessCmdKey(ref Message m,Keys key) {
            if(key==Keys.F5){Reload();return true;}
            if(key==Keys.Escape){Close();return true;}
            if(key==Keys.Tab || key==(Keys.Tab|Keys.Shift)) {
                if(hits.Count>0){focus=(focus+(key==Keys.Tab?1:hits.Count-1))%hits.Count;Invalidate();}return true;
            }
            if(key==Keys.Enter && focus>=0 && focus<hits.Count){hits[focus].go();return true;}
            return base.ProcessCmdKey(ref m,key);
        }
        void Apply(OverviewData d) {
            if(animateNext){Animate();animateNext=false;}
            data=d;free=d.free;total=d.total;current=d.metrics;error="";loading=false;Invalidate();
        }
        void Reload() {
            int id=++version,range=period;
            lastReload=DateTime.Now;loading=true;
            var old=data;
            Invalidate();
            ThreadPool.QueueUserWorkItem(o=>{
                OverviewData result=null;string failed=null;
                try {result=OverviewData.Fetch(repo,range,old);}
                catch(Exception ex){failed=ex.Message; Units.Error(ex);}
                try {
                    if(IsHandleCreated)BeginInvoke(new Action(()=>{
                        if(id!=version || IsDisposed)return;
                        if(result!=null)Apply(result);
                        else {error=failed;loading=false;Invalidate();}
                    }));
                } catch(InvalidOperationException) {}
            });
        }
        void Analyze(int mode,DateTime? time=null) {
            if(report==null || report.IsDisposed)report=new ReportView(repo,explore);
            report.SelectRange(period,mode,time);
            report.Show(); report.WindowState=FormWindowState.Normal; report.Activate();
        }
        void Hit(Rectangle rect,Action action,string label="") { hits.Add(new Hot{box=rect,go=action,label=label}); }
        static GraphicsPath PathFor(Rectangle r,int radius) {
            var path=new GraphicsPath();int n=2*radius;
            path.AddArc(r.Left,r.Top,n,n,180,90);path.AddArc(r.Right-n,r.Top,n,n,270,90);
            path.AddArc(r.Right-n,r.Bottom-n,n,n,0,90);path.AddArc(r.Left,r.Bottom-n,n,n,90,90);
            path.CloseFigure();return path;
        }
        void Box(Rectangle r,Color color,int radius=10) {
            if(r.Width<=0 || r.Height<=0)return;
            using(var b=new SolidBrush(color)){
                if(r.Width<2*radius || r.Height<2*radius)canvas.FillRectangle(b,r);
                else using(var path=PathFor(r,radius))canvas.FillPath(b,path);
            }
        }
        void Line(Color color,int x,int y,int x2,int y2,float thickness=1) {
            using(var p=new Pen(color,thickness))canvas.DrawLine(p,x,y,x2,y2);
        }
        void Dot(Color color,int x,int y,int r) {
            using(var b=new SolidBrush(color))canvas.FillEllipse(b,x-r,y-r,r*2,r*2);
        }
        void Txt(string s,Font font,Color color,int x,int y,int w,int h,int align=0) {
            if(w<=0)return;
            var flags=TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
            if(align==1)flags|=TextFormatFlags.HorizontalCenter;
            if(align==2)flags|=TextFormatFlags.Right;
            TextRenderer.DrawText(canvas,s,font,new Rectangle(x,y,w,h),color,flags);
        }
        void ButtonArea(string t,Rectangle r,Action action,bool active=false,string label="") {
            bool over=r.Contains(mouse);
            if(active || over)Box(r,active?Blue:Ice,7);
            Txt(t,normal,active?White:over?Blue:Ink,r.X,r.Y,r.Width,r.Height,1);
            Hit(r,action,label);
        }
        void Header(int w) {
            Box(new Rectangle(0,0,w,68),White,0+1);
            Line(Edge,0,67,w,67);
            Box(new Rectangle(25,16,36,36),Blue,11);
            using(var p=new Pen(White,3.5f)){
                p.StartCap=LineCap.Round;p.EndCap=LineCap.Round;
                canvas.DrawArc(p,33,24,20,20,40,280);
            }
            Dot(C(0x65F0CA),52,34,4);
            Txt("DiskLens",wordmark,Ink,72,9,132,47);
            Line(Edge,195,21,195,47);
            Txt("我的 C 盘",heading,Ink,218,11,120,46);
            ButtonArea("文件和设置",new Rectangle(341,15,99,38),details,false,"打开文件排行、扫描与开机启动设置");
            ButtonArea("历史报告",new Rectangle(444,15,89,38),()=>Analyze(0));
            ButtonArea("系统和内存",new Rectangle(537,15,100,38),systems);
            Dot(error!=""?Amber:Green,w-202,34,4);
            Txt(error!=""?"更新失败":loading?"正在更新":"监控中",normal,error!=""?Amber:Green,w-188,14,80,39);
            ButtonArea("刷新",new Rectangle(w-100,15,74,38),Reload,false,"刷新历史记录  F5");
        }
        void Capacity(Rectangle r) {
            int x=r.X+23,y=r.Y,w=r.Width-46;
            using(var path=PathFor(r,17))
            using(var fill=new LinearGradientBrush(r,C(0x112C52),C(0x154F80),35f))canvas.FillPath(fill,path);
            Color light=C(0xC7DBF1),accent=free<15*Units.GB?C(0xFFCE87):C(0x67E7C4);
            Txt("C 盘还剩多少？",heading,White,x,y+14,w-83,33);
            Txt(total==0?"正在读取":free<15*Units.GB?"空间偏少":"可用空间",small,accent,x+w-83,y+15,83,32,2);
            Txt(total==0?"—":Units.Size(free),digits,White,x-1,y+44,w,55);
            double used=total>0?Math.Max(0,Math.Min(1,1-free/(double)total)):0;
            Box(new Rectangle(x,y+110,w,10),C(0x38587C),5);
            Box(new Rectangle(x,y+110,(int)(used*w*reveal),10),accent,5);
            Txt("已用 "+used.ToString("P1"),normal,light,x,y+126,w/2,26);
            Txt("共 "+Units.Size(total),normal,light,x+w/2,y+126,w-w/2,26,2);
            Line(C(0x456689),x,y+164,x+w,y+164);
            long delta=data==null?0:free-(total-data.points[0].used);
            string label=data==null || data.points.Count<2?"正在积累记录":delta==0?"空间没有变化":
                (delta<0?"可用减少 ":"可用增加 ")+Units.Size(Math.Abs(delta));
            Txt(label,medium,delta<0?C(0xFFD298):accent,x,y+171,w-50,38);
            Txt("明细 ›",normal,White,x+w-53,y+171,53,38,2);
            Hit(r,details,"查看文件大小与开机启动设置");
        }
        void Chart(Rectangle r) {
            Box(r,White,15);
            int x=r.X+21,y=r.Y,w=r.Width-42;
            Txt("剩余空间走势",heading,Ink,x,y+12,162,34);
            string[] tags={"1 小时","24 小时","48 小时","7 天","30 天"};
            int bw=w<570?56:64;
            for(int i=0;i<tags.Length;i++){
                int index=i;
                ButtonArea(tags[i],new Rectangle(x+w-(tags.Length-i)*(bw+3),y+13,bw,31),()=>{
                    if(period!=index){period=index;animateNext=true;Reload();}
                },period==i);
            }
            if(data==null || data.points.Count<2){
                chart=Rectangle.Empty;
                Txt(error!=""?error:loading?"正在读取容量记录…":"正在积累数据，首次采样后显示趋势。",normal,Muted,x,y+80,w,40,1);return;
            }
            var pts=data.points;
            long lo=total-pts.Max(p=>p.used),hi=total-pts.Min(p=>p.used);
            var low=pts.First(p=>p.used==total-lo);
            double seconds=Math.Max(1,(pts.Last().time-pts.First().time).TotalSeconds);
            double span=Math.Max(64*Units.MB,hi-lo);
            chart=new Rectangle(x+66,y+66,w-77,101);
            Func<TrendPoint,PointF> point=t=>new PointF(chart.X+(float)((t.time-pts[0].time).TotalSeconds/seconds*chart.Width),
                chart.Y+(float)((hi-(total-t.used))/span*chart.Height));
            for(int i=0;i<3;i++) {
                int gy=chart.Y+i*chart.Height/2;
                Line(Edge,chart.X,gy,chart.Right,gy);
                Txt(((hi-span*i/2)/Units.GB).ToString(span<Units.GB?"0.00":"0.0")+" GiB",small,Muted,x,gy-11,62,22);
            }
            var clip=canvas.Save();
            if(reveal<1)canvas.SetClip(new Rectangle(chart.X-3,chart.Y-5,(int)(chart.Width*reveal)+4,chart.Height+10),CombineMode.Intersect);
            var line=pts.Select(point).ToArray();
            using(var path=new GraphicsPath()) {
                path.AddLines(line);path.AddLine(line.Last(),new PointF(chart.Right,chart.Bottom));
                path.AddLine(chart.Right,chart.Bottom,chart.Left,chart.Bottom);path.CloseFigure();
                using(var fill=new LinearGradientBrush(chart,Color.FromArgb(55,Blue),Color.FromArgb(3,Blue),90f))canvas.FillPath(fill,path);
            }
            using(var pen=new Pen(Blue,2.4f)){pen.LineJoin=LineJoin.Round;canvas.DrawLines(pen,line);}
            var end=line.Last();Dot(White,(int)end.X,(int)end.Y,6);Dot(Blue,(int)end.X,(int)end.Y,4);
            canvas.Restore(clip);
            var over=chart.Contains(mouse);
            var mark=over?Nearest():low;
            var pos=point(mark);int mx=(int)pos.X,my=(int)pos.Y;
            if(over)Line(C(0x88A6CE),mx,chart.Y,mx,chart.Bottom);
            if(reveal>=1 && (hi-lo>=64*Units.MB || over)) {
                Dot(White,mx,my,6); Dot(over?Blue:Amber,mx,my,4);
                int width=over?192:160;
                int tx=mx+10+width<=chart.Right?mx+10:mx-width-10;
                int ty=Math.Max(chart.Top,Math.Min(chart.Bottom-28,my-22));
                Box(new Rectangle(tx,ty,width,27),over?Ink:C(0xFFF1E4),6);
                Txt((over?mark.time.ToString("MM-dd HH:mm:ss"):"最低 "+mark.time.ToString("HH:mm"))+"   "+Units.Size(total-mark.used),small,over?White:Amber,tx,ty,width,27,1);
            }
            for(int i=0;i<=4;i++){
                int px=chart.Left+chart.Width*i/4;
                string format=seconds>86400?"MM-dd HH:mm":"HH:mm";
                Txt(pts[0].time.AddSeconds(seconds*i/4).ToString(format),small,Muted,px-(i==4?91:i==0?0:47),chart.Bottom+5,94,21,i==4?2:i==0?0:1);
            }
            Txt("曲线往下代表空间变少。点击低点，查看当时的文件变化。",small,Muted,x,y+191,w,21);
            Hit(chart,()=>Analyze(2,Nearest().time));
        }
        TrendPoint Nearest() {
            var a=data.points;
            var target=a[0].time.AddSeconds((a.Last().time-a[0].time).TotalSeconds*(mouse.X-chart.Left)/Math.Max(1,chart.Width));
            var chosen=a[0];
            foreach(var p in a) if(Math.Abs((p.time-target).TotalSeconds)<Math.Abs((chosen.time-target).TotalSeconds))chosen=p;
            return chosen;
        }
        void Ranking(Rectangle r) {
            Box(r,White,15);
            int x=r.X+21,y=r.Y,w=r.Width-42;
            Txt(growth?"哪些文件夹变大了":"谁占的空间最多",heading,Ink,x,y+11,w-177,34);
            ButtonArea("当前占用",new Rectangle(x+w-163,y+12,80,31),()=>{growth=false;Invalidate();},!growth);
            ButtonArea("最近增长",new Rectangle(x+w-80,y+12,80,31),()=>{growth=true;Invalidate();},growth);
            if(data==null)return;
            var list=growth?data.growth:data.usage;
            string label=growth?"只算本层文件  ·  尚未对上 "+Units.Delta(data.residual):"快照 "+(data.scan==DateTime.MinValue?"尚未建立":data.scan.ToString("MM-dd HH:mm:ss")+"  ·  点击一行查看位置");
            Txt(label,small,Muted,x,y+47,w,21);
            if(list.Count==0)Txt(growth?"这段时间没有已知净增长。":"等待首次目录扫描完成。",normal,Muted,x,y+103,w,31,1);
            int shown=Math.Min(list.Count,Math.Max(1,(r.Height-112)/24));
            int step=Math.Min(49,(r.Height-112)/Math.Max(1,shown));
            for(int i=0;i<shown;i++) {
                var row=list[i];int rowY=y+76+i*step;
                Rectangle box=new Rectangle(x-8,rowY,w+16,step);
                if(box.Contains(mouse)) Box(box,Bg,6);
                int labelW=Math.Min(210,(int)(w*.42));
                string path=row.path;
                string name=path.Length<=3?path:Units.Name(path);
                if(!growth) {
                    switch(name.ToLowerInvariant()) {
                        case "users": name="用户文件";break;
                        case "windows":name="Windows 系统";break;
                        case "program files":name="已安装软件";break;
                        case "program files (x86)":name="32 位软件";break;
                        case "programdata":name="软件共享数据";break;
                        case "pagefile.sys":name="虚拟内存";break;
                        case "hiberfil.sys":name="休眠文件";break;
                    }
                }
                if(growth && path.Length>3)name=Units.Name(Units.Parent(path))+"\\"+name;
                if(name.Length>27)name="…"+name.Substring(name.Length-25);
                Color bar=growth?C(0xF39650):new[]{Blue,C(0x447FDE),C(0x4199AD),C(0x5798DC),C(0x75A8DE),C(0x8AABC9)}[i%6];
                Dot(bar,x+5,rowY+step/2,4);
                Txt(name,normal,Ink,x+18,rowY,labelW-20,step);
                int bw=w-labelW-113;
                Box(new Rectangle(x+labelW+4,rowY+step/2-4,bw,8),C(0xEBF0F6),4);
                Box(new Rectangle(x+labelW+4,rowY+step/2-4,Math.Max(3,(int)(bw*row.net/(double)Math.Max(1,list[0].net))),8),bar,4);
                Txt(growth?Units.Delta(row.net):Units.Size(row.net),numeric,growth?Amber:Ink,x+w-108,rowY,108,step,2);
                Hit(box,()=>explore(path),path+"\r\n点击在资源管理器中定位");
            }
            var link=new Rectangle(x,r.Bottom-37,w,30);
            Txt(growth?"按快照核对增长  ›":"逐层查看目录和文件  ›",normal,Blue,link.X,link.Y,w,link.Height);
            Hit(link,()=>{if(growth)Analyze(11);else details();});
        }
        void ShortFiles(Rectangle r) {
            Box(r,White,15);
            int x=r.X+21,y=r.Y,w=r.Width-42;
            Txt("哪些占用又消失了？",heading,Ink,x,y+11,w-112,34);
            var all=new Rectangle(x+w-103,y+12,103,33);
            Txt("查看全部  ›",normal,Blue,all.X,all.Y,all.Width,all.Height,2);
            Hit(all,()=>Analyze(9));
            if(data==null)return;
            var items=data.bursts;
            Txt("曾占用至少 100 MiB，10 分钟内又变小的文件",small,Muted,x,y+47,w,21);
            if(items.Count==0){
                Txt("这段时间没有发现短时大文件。",normal,Muted,x,y+104,w,43,1);
                Txt("试试上方的「7 天」或「30 天」。",small,Muted,x,y+148,w,29,1);return;
            }
            var largest=items[0];
            var high=new Rectangle(x,y+78,w,77);
            Box(high,high.Contains(mouse)?C(0xDFEBFF):C(0xEFF5FF),10);
            Txt(largest.category+"  ·  "+largest.events+" 个文件",medium,Ink,x+14,y+85,w-133,29);
            Txt("同时占用约",small,Muted,x+w-116,y+85,101,26,2);
            Txt(largest.first.ToString("HH:mm:ss")+" – "+largest.last.ToString("HH:mm:ss")+
                (largest.latest==0?"   已移除或清空":"   占用已回落"),small,Green,x+14,y+117,w-130,24);
            Txt(Units.Size(largest.peak),number,Blue,x+w-123,y+111,108,33,2);
            Hit(high,()=>Analyze(8,largest.peakTime),"查看附近文件。"+largest.context);
            int count=Math.Min(4,Math.Max(0,(r.Height-202)/37));
            int step=Math.Min(54,(r.Height-197)/Math.Max(1,count));
            for(int i=0;i<Math.Min(count,items.Count);i++) {
                var a=items[i];int ry=y+164+i*step;
                var bounds=new Rectangle(x-6,ry,w+12,step);
                if(bounds.Contains(mouse))Box(bounds,Bg,6);
                Txt(a.peakTime.ToString("HH:mm:ss"),small,Muted,x,ry,66,step);
                Txt(a.category+" × "+a.events,normal,Ink,x+73,ry,w-232,step);
                Txt(Units.Size(a.peak),numeric,Ink,x+w-160,ry,86,step,2);
                Txt(a.latest==0?"已清空*":"已回落",small,Green,x+w-68,ry,68,step,2);
                Hit(bounds,()=>Analyze(8,a.peakTime),a.context+"\r\n"+a.peakTime.ToString("MM-dd HH:mm:ss")+" 时峰值 "+Units.Size(a.peak)+"    回落至 "+Units.Size(a.latest));
            }
            Txt("* 含移除与移出。同时占用约不计入净增长。",small,Muted,x,r.Bottom-36,w,29);
        }
        // 三个常用操作与时段筛选分开，点击后只导航，不启动清理。
        void Guide(Rectangle r,int index,string title,string subtitle,Color color) {
            bool over=r.Contains(mouse);
            Box(r,over?C(0xF9FCFF):White,14);
            int x=r.X+18,y=r.Y+r.Height/2;
            Box(new Rectangle(x,y-20,40,40),Color.FromArgb(24,color),12);
            using(var pen=new Pen(color,2.2f)) {
                pen.StartCap=pen.EndCap=LineCap.Round;pen.LineJoin=LineJoin.Round;
                if(index==0) {
                    canvas.DrawEllipse(pen,x+10,y-10,15,15);canvas.DrawLine(pen,x+23,y+3,x+30,y+10);
                } else if(index==1) {
                    canvas.DrawLines(pen,new[]{new Point(x+9,y+8),new Point(x+9,y-8),new Point(x+17,y-8),new Point(x+20,y-5),new Point(x+31,y-5),new Point(x+31,y+8),new Point(x+9,y+8)});
                } else {
                    canvas.DrawLines(pen,new[]{new Point(x+9,y),new Point(x+17,y+8),new Point(x+30,y-8)});

                }
            }
            Txt(title,heading,color,x+54,y-26,r.Width-104,28);
            Txt(subtitle,small,Muted,x+54,y+1,r.Width-96,24);
            Txt("›",wordmark,color,r.Right-32,y-21,21,40,1);
            Hit(r,()=>cleanup(index),title+"  ·  "+subtitle);
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);canvas=e.Graphics;
            canvas.SmoothingMode=SmoothingMode.AntiAlias;
            hits.Clear();int w=ClientSize.Width,h=ClientSize.Height;
            int gap=16,outer=24,inner=w-2*outer;
            int cap=Math.Max(305,(int)(inner*.309));
            Header(w);
            Capacity(new Rectangle(outer,86,cap,218));
            Chart(new Rectangle(outer+cap+gap,86,inner-cap-gap,218));
            int lw=(inner-gap)*52/100;
            int third=(inner-2*gap)/3;
            Guide(new Rectangle(outer,320,third,76),0,"空间去哪了？","对比两次记录，找出增长项",Blue);
            Guide(new Rectangle(outer+third+gap,320,third,76),1,"查看大文件夹","查看临时目录和安装残留",C(0x7254C7));
            Guide(new Rectangle(outer+2*(third+gap),320,inner-2*(third+gap),76),2,"哪些能清理？","先看清单，确认后才删除",Green);
            Ranking(new Rectangle(outer,412,lw,h-456));
            ShortFiles(new Rectangle(outer+lw+gap,412,inner-lw-gap,h-456));

            string footer=error!=""?error:data==null?"正在读取本地记录…":
                "实际记录   "+data.points[0].time.ToString("MM-dd HH:mm:ss")+"  至  "+data.time.ToString("MM-dd HH:mm:ss")+
                "      ·      扫描时跳过 "+data.missed+" 个不可读项";
            Txt(footer,small,error!=""?Amber:Muted,outer+3,h-40,w-170,34);
            Txt("DiskLens  2.6.0",small,Muted,w-154,h-40,128,34,2);
            if(focus>=0 && focus<hits.Count)ControlPaint.DrawFocusRectangle(canvas,hits[focus].box,Blue,White);
        }
        public void Verify(string directory) {
            Opacity=0;ShowInTaskbar=false;Show();Application.DoEvents();
            Apply(OverviewData.Fetch(repo,period,null));
            if(data.total==0 || data.usage.Count==0)throw new InvalidDataException("总览快照不可用");
            foreach(var id in new[]{"overview","compact","growth"}) {
                ClientSize=id=="compact"?new Size(932,645):new Size(1140,780);
                growth=id=="growth";
                if(growth)mouse=new Point(765,208);
                Refresh(); Application.DoEvents();
                using(var bmp=new Bitmap(Width,Height)) {
                    DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));
                    bmp.Save(Path.Combine(directory,id+".png"));
                }
            }
            if(hits.Count<10 || (data.points.Count>=2 && chart.Width<1))throw new InvalidDataException("总览缺少控件");
            Close();
        }
    }
}
