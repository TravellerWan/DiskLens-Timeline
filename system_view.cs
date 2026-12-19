using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Threading;
namespace DiskLens {
    internal sealed class SystemView:Form {
        readonly SystemTrace trace;
        readonly ListView grid=new ListView();
        readonly Label title=new Label(), detail=new Label(), health=new Label(), totals=new Label(), note=new Label();
        readonly ComboBox mode=new ComboBox();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=10000};
        static readonly Color Ink=Color.FromArgb(27,47,74), Teal=Color.FromArgb(10,119,99), Blue=Color.FromArgb(24,93,185);
        readonly Font bold=new Font("Microsoft YaHei UI",10,FontStyle.Bold);
        List<Reading> rows=new List<Reading>();
        List<NtfsWindow> windows=new List<NtfsWindow>();
        int version;
        bool loading;
        DateTime lastHistory=DateTime.MinValue;
        public SystemView(SystemTrace source) {
            trace=source; Text="系统变化   ·   DiskLens 2.5.0"; ClientSize=new Size(1080,644);
            MinimumSize=new Size(1040,560); StartPosition=FormStartPosition.CenterScreen;
            Font=new Font("Microsoft YaHei UI",9.5f); ForeColor=Ink; BackColor=Color.FromArgb(242,246,251);
            title.Text="系统变化"; title.Font=new Font(Font.FontFamily,16,FontStyle.Bold);
            Place(title,20,14,156,41);
            mode.DropDownStyle=ComboBoxStyle.DropDownList;
            mode.Items.AddRange(new[]{"近 24 小时  ·  采样记录","近 7 天  ·  系统变化事件","近 7 天  ·  Windows 历史区间"});
            mode.SelectedIndex=0;
            Place(mode,190,19,288,36);
            var refresh=new Button{Text="刷新",FlatStyle=FlatStyle.Flat,BackColor=Color.White};
            var export=new Button{Text="导出 CSV",FlatStyle=FlatStyle.Flat,ForeColor=Color.White,BackColor=Blue};
            Place(refresh,849,15,90,35); refresh.Anchor=AnchorStyles.Right|AnchorStyles.Top;
            Place(export,952,15,106,35); export.Anchor=refresh.Anchor; saver=export;
            refresh.Click+=(s,e)=>Reload(true); export.Click+=(s,e)=>Export();
            mode.SelectedIndexChanged+=(s,e)=>{ version++; loading=false; detail.Text=""; Reload(true); };
            totals.BackColor=Color.White; totals.Font=bold; totals.TextAlign=ContentAlignment.MiddleLeft;
            Place(totals,20,64,1040,50,true);
            health.BackColor=Color.White; health.TextAlign=ContentAlignment.MiddleLeft;
            Place(health,20,114,1040,36,true);
            grid.FullRowSelect=true; grid.MultiSelect=false; grid.HideSelection=false; grid.View=View.Details;
            grid.BorderStyle=BorderStyle.None; grid.ForeColor=Ink;
            grid.SmallImageList=new ImageList{ImageSize=new Size(1,29)};
            grid.SelectedIndexChanged+=(s,e)=>Describe();
            Place(grid,20,164,1040,296,true); grid.Anchor|=AnchorStyles.Bottom;
            detail.BackColor=Color.White; detail.Padding=new Padding(10,7,8,4);
            Place(detail,20,473,1040,112,true); detail.Anchor=AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
            note.ForeColor=Color.FromArgb(76,96,121); Place(note,22,597,1036,44,true); note.Anchor=detail.Anchor;
            timer.Tick+=(s,e)=>Reload(false);
            Shown+=(s,e)=>{ Reload(true); timer.Start(); };
            FormClosed+=(s,e)=>{timer.Dispose();version++;};
        }
        void Place(Control c,int x,int y,int w,int h,bool wide=false) {
            c.SetBounds(x,y,w,h); if(wide)c.Anchor|=AnchorStyles.Right; Controls.Add(c);
        }
        void Reload(bool requested) {
            if(loading)return;
            int view=mode.SelectedIndex;
            bool history=view==2;
            if(history && !requested && (DateTime.Now-lastHistory).TotalMinutes<5)return;
            int id=++version; loading=true;
            EnableExport(false);
            ThreadPool.QueueUserWorkItem(o=>{
                try {
                    var now=DateTime.Now;
                    var v=SystemTrace.Measure(now,new DriveInfo(@"C:\").TotalFreeSpace);
                    trace.Status(v);
                    var data=new List<Reading>();
                    var past=new List<NtfsWindow>();
                    if(history)past=NtfsWindow.Read();
                    else {
                        var file=Path.Combine(Units.Home,"system.tsv");
                        if(requested || !File.Exists(file) || File.GetLastWriteTime(file)>lastHistory)
                            data=SystemTrace.Load(Units.Home,now.AddDays(view==0?-1:-7),now).Reverse().ToList();
                        else data=null;
                    }
                    Dispatch(id,()=>{
                        totals.Text="    C 盘可用   "+Reading.Show(v.free)+"       分页文件   "+Reading.Show(v.page)+"       休眠文件   "+Reading.Show(v.hiber)+"       NTFS 保留   "+Reading.Show(v.reserve)+"       物理内存   "+Reading.Show(v.ram)+" / "+Reading.Show(v.physical);
                        health.Text="     已提交   "+Reading.Show(v.commit)+" / "+Reading.Show(v.limit)+"       保留中含存储预留   "+Reading.Show(v.storage)+"       C 盘卷影存储   "+v.shadow+"       还原点   "+v.restore;
                        if(data==null)return;
                        lastHistory=now;
                        rows=data; windows=past;
                        DrawTable(view);
                    });
                } catch(Exception e) { Dispatch(id,()=>{grid.Items.Clear();note.Text="读取失败  "+e.Message; detail.Text="无法读取该时段的系统数据";}); }
            });
        }
        Button saver;
        void EnableExport(bool enabled) {

            saver.Enabled=enabled;
        }
        void Dispatch(int id,Action a) {
            try {
                if(IsHandleCreated)BeginInvoke(new Action(()=>{
                    if(version!=id || IsDisposed)return;
                    loading=false; a(); EnableExport(grid.Items.Count>0);
                }));
            } catch(InvalidOperationException) {}
        }
        void DrawTable(int view) {
            string prev=grid.SelectedIndices.Count>0 && grid.SelectedIndices[0]>0?grid.SelectedItems[0].Text:"";
            grid.BeginUpdate(); grid.Items.Clear(); grid.Columns.Clear();
            if(view==2) {
                Columns(new[]{"开始时间","结束时间","可用下限","可用上限","分页文件","保留下限","保留上限"},new[]{172,172,124,124,120,118,118});
                foreach(var w in windows) {
                    Add(new[]{w.start.ToString("MM-dd HH:mm:ss"),w.end.ToString("MM-dd HH:mm:ss"),Units.Size(w.min),Units.Size(w.max),Units.Size(w.page),Units.Size(w.rmin),Units.Size(w.rmax)},w);
                }
                note.Text="来源为 Windows NTFS 事件 142。每行是一个区间内的极值，不能推断先后顺序或精确变化时间。\r\n分页文件为事件中的记录值。保留空间包含存储预留，两者不可相加。";
            } else {
                Columns(new[]{"采样时间","可用空间","分页文件","休眠文件","NTFS 保留","已用内存","已提交","分页池","非分页池","原因"},new[]{131,94,90,89,90,89,90,90,90,128});
                for(int i=0;i<rows.Count;i++) {
                    var r=rows[i]; if(view==1 && r.reason=="定时")continue;
                    Add(new[]{r.when.ToString("MM-dd HH:mm:ss"),Reading.Show(r.free),Reading.Show(r.page),Reading.Show(r.hiber),Reading.Show(r.reserve),Reading.Show(r.ram),Reading.Show(r.commit),Reading.Show(r.paged),Reading.Show(r.nonpaged),r.reason},i);
                }
                note.Text="分页池与非分页池是内核内存，持续上升只提供线索。进程排名只能说明同时段的内存占用，不能证明谁写入了磁盘。\r\n顶部为当前读数。卷影存储与还原点每 30 分钟尝试读取一次，查询失败时不按零计算。";
            }
            grid.EndUpdate();
            if(grid.Items.Count==0) { detail.Text="暂无记录。Windows 历史区间可回看本机已有的 NTFS 日志。";return; }
            ListViewItem chosen=prev==""?null:grid.FindItemWithText(prev);
            if(chosen==null)chosen=grid.Items[0];
            chosen.Selected=true; chosen.EnsureVisible(); Describe();
        }
        void Columns(string[] names,int[] widths) {
            for(int i=0;i<names.Length;i++)grid.Columns.Add(names[i],widths[i]);
        }
        void Add(string[] cells,object tag) {
            var item=new ListViewItem(cells){Tag=tag};
            if(grid.Items.Count%2==1)item.BackColor=Color.FromArgb(247,250,253);
            if(tag is int && rows[(int)tag].reason!="定时")item.ForeColor=Teal;
            grid.Items.Add(item);
        }
        void Describe() {
            if(grid.SelectedItems.Count==0)return;
            var tag=grid.SelectedItems[0].Tag;
            var w=tag as NtfsWindow;
            if(w!=null) {
                detail.Text="Windows 区间记录    "+w.start.ToString("yyyy-MM-dd HH:mm:ss")+"  至  "+w.end.ToString("yyyy-MM-dd HH:mm:ss")+
                    "\r\n可用空间波动幅度   "+Units.Size(w.max-w.min)+"       NTFS 保留空间波动幅度   "+Units.Size(w.rmax-w.rmin)+
                    "\r\n此日志未记录进程、休眠文件或物理内存情况。";return;
            }
            int i=(int)tag;
            if(i>=rows.Count)return;
            var v=rows[i];
            string diff="没有更早的相邻采样。";
            if(i+1<rows.Count) {
                var a=rows[i+1];
                diff="较 "+a.when.ToString("MM-dd HH:mm:ss")+"    已用空间 "+Reading.Change(v.free,a.free)+"     分页 "+Reading.Change(a.page,v.page)+"     休眠 "+Reading.Change(a.hiber,v.hiber)+"     保留 "+Reading.Change(a.reserve,v.reserve);
            }
            detail.Text=diff+"\r\n已提交 "+Reading.Show(v.commit)+" / "+Reading.Show(v.limit)+"      内核分页池 "+Reading.Show(v.paged)+"      非分页池 "+Reading.Show(v.nonpaged)+
                "\r\n进程私有内存前五    "+(v.top==""?"未取得":v.top.Replace("|","      "));
        }
        void Export() {
            using(var d=new SaveFileDialog{Filter="CSV|*.csv",InitialDirectory=Units.Home,FileName="system_"+Units.Stamp(DateTime.Now)+".csv"}) {
                if(d.ShowDialog()!=DialogResult.OK)return;
                try {
                    using(var output=new StreamWriter(d.FileName,false,Encoding.UTF8)) {
                        bool history=mode.SelectedIndex==2;
                        output.WriteLine(history?"开始时间,结束时间,可用最小字节,可用最大字节,分页字节,保留最小字节,保留最大字节":"本地时间,可用字节,分页字节,休眠字节,保留字节,存储预留字节,已用物理内存字节,物理内存字节,已提交字节,提交上限字节,原因,进程私有内存前五,卷影存储,还原点,内核分页池字节,内核非分页池字节");
                        foreach(ListViewItem item in grid.Items) {
                            var w=item.Tag as NtfsWindow;
                            if(w!=null) output.WriteLine("{0:s},{1:s},{2},{3},{4},{5},{6}",w.start,w.end,w.min,w.max,w.page,w.rmin,w.rmax);
                            else output.WriteLine(String.Join(",",rows[(int)item.Tag].Encode().Split('\t').Select(x=>x=="-1"?"":Units.Csv(x))));
                        }
                    }
                } catch(Exception ex) { MessageBox.Show(ex.Message); }
            }
        }
    }
}
