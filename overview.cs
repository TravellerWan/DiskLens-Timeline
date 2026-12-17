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
        public long total,free;
        public DateTime time,scan;
        public List<TrendPoint> points;
        public List<ActivityRow> usage=new List<ActivityRow>(),growth=new List<ActivityRow>(),bursts=new List<ActivityRow>();
        public Reading metrics;
        public int missed;
        public string source;
        public static readonly int[] Hours={1,24,168,720};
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
            d.growth=analysis.folders.Where(x=>x.net>0).Take(6).ToList();
            d.bursts=analysis.files.Where(x=>x.Transient).OrderByDescending(x=>x.peak).ThenBy(x=>x.peakTime).ToList();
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
        readonly Action<string> explore;
        readonly bool test;
        readonly System.Windows.Forms.Timer pulse=new System.Windows.Forms.Timer{Interval=2000};
        readonly ToolTip tip=new ToolTip{InitialDelay=350,ReshowDelay=100,AutoPopDelay=7000};
        static readonly Color Ink=C(0x11283E),Muted=C(0x576F85),Blue=C(0x235ED1),Green=C(0x007D6B),Amber=C(0xBC5219),
            Bg=C(0xF0F4F8),Edge=C(0xE0E8F0),Ice=C(0xEAF1FF),White=Color.White;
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
        public Overview(Action open,Action system,Action<string> location,bool checking=false) {
            details=open;systems=system;explore=location;test=checking;
            Text="DiskLens  ·  C 盘空间总览"; BackColor=Bg;
            AutoScaleMode=AutoScaleMode.None; DoubleBuffered=true; ResizeRedraw=true; KeyPreview=true;
            StartPosition=FormStartPosition.CenterScreen;
            MinimumSize=new Size(948,684);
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
                version++;pulse.Dispose();tip.Dispose();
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
            Line(Edge,201,22,201,46);
            Txt("空间总览",medium,Blue,224,12,83,44,1);
            Box(new Rectangle(237,64,57,3),Blue,1);
            ButtonArea("目录明细",new Rectangle(320,16,86,36),details,false,"查看目录、大文件、扫描与开机启动设置");
            ButtonArea("空间分析",new Rectangle(411,16,86,36),()=>Analyze(0));
            ButtonArea("系统变化",new Rectangle(502,16,86,36),systems);
            Dot(error!=""?Amber:Green,w-197,34,4);
            Txt(error!=""?"读取异常":loading?"正在更新":"实时更新",normal,error!=""?Amber:Green,w-185,15,80,37);
            ButtonArea("刷新",new Rectangle(w-99,16,74,35),Reload,false,"刷新历史数据  F5");
        }
        void Capacity(Rectangle r) {
            int x=r.X+23,y=r.Y,w=r.Width-46;
            using(var path=PathFor(r,15))
            using(var fill=new LinearGradientBrush(r,C(0x122C50),C(0x154A83),38f))canvas.FillPath(fill,path);
            Color light=C(0xBFD4EC),accent=free<15*Units.GB?C(0xFFD298):C(0x64E1CD);
            Txt("C 盘可用空间",medium,White,x,y+17,w-70,27);
            Txt(free<15*Units.GB?"空间偏低":"本地磁盘",small,free<15*Units.GB?accent:light,x+w-80,y+18,80,26,2);
            Txt(total==0?"—":Units.Size(free),digits,White,x-1,y+47,w,54);
            double used=total>0?1-free/(double)total:0;
            Box(new Rectangle(x,y+115,w,9),accent,4);
            Box(new Rectangle(x,y+115,(int)(used*w),9),C(0x669FFF),4);
            Txt("已用 "+used.ToString("P1"),normal,light,x,y+130,w/2,25);
            Txt("共 "+Units.Size(total),normal,light,x+w/2,y+130,w-w/2,25,2);
            Line(C(0x38618A),x,y+166,x+w,y+166);
            long delta=data==null?0:free-(total-data.points[0].used);
            Txt("时段内可用变化",small,light,x,y+173,114,37);
            Txt(data==null?"—":Units.Delta(delta),number,delta<0?C(0xFFD298):accent,x+111,y+173,w-111,37,2);
            Hit(r,details,"打开目录占用与扫描设置");
        }
        void Chart(Rectangle r) {
            Box(r,White,15);
            int x=r.X+21,y=r.Y,w=r.Width-42;
            Txt("可用空间趋势",heading,Ink,x,y+12,162,34);
            string[] tags={"1 小时","24 小时","7 天","30 天"};
            int bw=w<570?56:64;
            for(int i=0;i<4;i++){
                int index=i;
                ButtonArea(tags[i],new Rectangle(x+w-(4-i)*(bw+3),y+13,bw,31),()=>{
                    if(period!=index){period=index;Reload();}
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
            var line=pts.Select(point).ToArray();
            using(var path=new GraphicsPath()) {
                path.AddLines(line);path.AddLine(line.Last(),new PointF(chart.Right,chart.Bottom));
                path.AddLine(chart.Right,chart.Bottom,chart.Left,chart.Bottom);path.CloseFigure();
                using(var fill=new LinearGradientBrush(chart,Color.FromArgb(55,Blue),Color.FromArgb(3,Blue),90f))canvas.FillPath(fill,path);
            }
            using(var pen=new Pen(Blue,2.4f)){pen.LineJoin=LineJoin.Round;canvas.DrawLines(pen,line);}
            var end=line.Last();Dot(White,(int)end.X,(int)end.Y,6);Dot(Blue,(int)end.X,(int)end.Y,4);
            var over=chart.Contains(mouse);
            var mark=over?Nearest():low;
            var pos=point(mark);int mx=(int)pos.X,my=(int)pos.Y;
            if(over)Line(C(0x88A6CE),mx,chart.Y,mx,chart.Bottom);
            if(hi-lo>=64*Units.MB || over) {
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
            Txt("点击曲线，查看该时刻前后两分钟的文件变化",small,Muted,x,y+191,w,21);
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
            Txt(growth?"增长最多的目录":"C 盘占用排行",heading,Ink,x,y+11,w-177,34);
            ButtonArea("当前占用",new Rectangle(x+w-163,y+12,80,31),()=>{growth=false;Invalidate();},!growth);
            ButtonArea("最近增长",new Rectangle(x+w-80,y+12,80,31),()=>{growth=true;Invalidate();},growth);
            if(data==null)return;
            var list=growth?data.growth:data.usage;
            string label=growth?"仅统计有记录的直属文件净增长":"快照 "+(data.scan==DateTime.MinValue?"尚未建立":data.scan.ToString("MM-dd HH:mm:ss")+"  ·  文件逻辑大小");
            Txt(label,small,Muted,x,y+47,w,21);
            if(list.Count==0)Txt(growth?"这段时间没有已知净增长。":"等待首次目录扫描完成。",normal,Muted,x,y+103,w,31,1);
            int shown=Math.Min(list.Count,Math.Max(1,(r.Height-112)/24));
            int step=Math.Min(49,(r.Height-112)/Math.Max(1,shown));
            for(int i=0;i<shown;i++) {
                var row=list[i];int rowY=y+76+i*step;
                Rectangle box=new Rectangle(x-8,rowY,w+16,step);
                if(box.Contains(mouse)) Box(box,Bg,6);
                int labelW=Math.Min(210,(int)(w*.40));
                string path=row.path;
                string name=path.Length<=3?path:Units.Name(path);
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
            Txt(growth?"查看全部增长记录  ›":"逐层查看目录和文件  ›",normal,Blue,link.X,link.Y,w,link.Height);
            Hit(link,()=>{if(growth)Analyze(0);else details();});
        }
        void ShortFiles(Rectangle r) {
            Box(r,White,15);
            int x=r.X+21,y=r.Y,w=r.Width-42;
            Txt("短时大文件",heading,Ink,x,y+11,w-112,34);
            var all=new Rectangle(x+w-103,y+12,103,33);
            Txt("查看全部  ›",normal,Blue,all.X,all.Y,all.Width,all.Height,2);
            Hit(all,()=>Analyze(8));
            if(data==null)return;
            var items=data.bursts;
            Txt("峰值超过或等于 100 MiB，10 分钟内回落",small,Muted,x,y+47,w,21);
            if(items.Count==0){
                Txt("这段时间没有观察到短时大文件。",normal,Muted,x,y+104,w,43,1);
                Txt("可切换更长的时间范围查看。",small,Muted,x,y+148,w,29,1);return;
            }
            var largest=items[0];
            var same=items.Where(a=>a.category==largest.category && Units.Name(a.path)==Units.Name(largest.path)
                && Math.Abs((a.peakTime-largest.peakTime).TotalSeconds)<=60).ToList();
            var high=new Rectangle(x,y+78,w,77);
            Box(high,high.Contains(mouse)?C(0xDFEBFF):C(0xEFF5FF),10);
            Txt(largest.category+"  ·  "+same.Count+" 个文件",medium,Ink,x+14,y+85,w-133,29);
            Txt("峰值合计",small,Muted,x+w-116,y+85,101,26,2);
            Txt(same.Min(a=>a.peakTime).ToString("HH:mm:ss")+" – "+same.Max(a=>a.last).ToString("HH:mm:ss")+
                (same.All(a=>a.latest==0)?"   已移除或清空":"   占用已回落"),small,Green,x+14,y+117,w-130,24);
            Txt(Units.Size(same.Sum(a=>a.peak)),number,Blue,x+w-123,y+111,108,33,2);
            Hit(high,()=>Analyze(8,largest.peakTime),"逐个查看文件峰值。峰值合计不代表同一时刻的占用。");
            int count=Math.Min(4,Math.Max(0,(r.Height-202)/37));
            int step=Math.Min(54,(r.Height-197)/Math.Max(1,count));
            for(int i=0;i<Math.Min(count,items.Count);i++) {
                var a=items[i];int ry=y+164+i*step;
                var bounds=new Rectangle(x-6,ry,w+12,step);
                if(bounds.Contains(mouse))Box(bounds,Bg,6);
                Txt(a.peakTime.ToString("HH:mm:ss"),small,Muted,x,ry,66,step);
                Txt(Units.Name(a.path),normal,Ink,x+73,ry,w-232,step);
                Txt(Units.Size(a.peak),numeric,Ink,x+w-160,ry,86,step,2);
                Txt(a.latest==0?"已清空*":"已回落",small,Green,x+w-68,ry,68,step,2);
                Hit(bounds,()=>Analyze(8,a.peakTime),a.path+"\r\n"+a.peakTime.ToString("MM-dd HH:mm:ss")+" 时峰值 "+Units.Size(a.peak)+"    回落至 "+Units.Size(a.latest));
            }
            Txt("* 含移除与移出。峰值合计不计入净增长。",small,Muted,x,r.Bottom-36,w,29);
        }
        void Metrics(Rectangle r) {
            Box(r,r.Contains(mouse)?C(0xF9FCFF):White,13);
            int sw=(r.Width-151)/4;
            if(current==null)return;
            string[] names={"分页文件","休眠文件","NTFS 保留空间","物理内存使用率"};
            string[] values={Reading.Show(current.page),Reading.Show(current.hiber),Reading.Show(current.reserve),
                current.physical>0?(current.ram/(double)current.physical).ToString("P1"):"—"};
            for(int i=0;i<4;i++) {
                int x=r.X+22+sw*i;
                if(i>0)Line(Edge,x-18,r.Y+15,x-18,r.Bottom-15);
                Txt(names[i],small,Muted,x,r.Y+7,sw-21,24);
                Txt(values[i],number,Ink,x,r.Y+29,sw-21,30);
            }
            Txt("查看系统变化  ›",normal,Blue,r.Right-146,r.Y,124,r.Height,2);
            Hit(r,systems,"查看物理内存、保留空间与分页文件随时间的变化");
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
            Ranking(new Rectangle(outer,320,lw,h-448));
            ShortFiles(new Rectangle(outer+lw+gap,320,inner-lw-gap,h-448));
            Metrics(new Rectangle(outer,h-112,inner,68));
            string footer=error!=""?error:data==null?"正在读取本地记录…":
                "数据范围   "+data.points[0].time.ToString("MM-dd HH:mm:ss")+"  至  "+data.time.ToString("MM-dd HH:mm:ss")+
                "      ·      目录快照跳过 "+data.missed+" 个不可读项";
            Txt(footer,small,error!=""?Amber:Muted,outer+3,h-40,w-170,34);
            Txt("DiskLens  2.2.1",small,Muted,w-154,h-40,128,34,2);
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
