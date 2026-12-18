using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Text;
namespace DiskLens {
    internal sealed class ReportView:Form {
        readonly Reports repo;
        readonly Action<string> open;
        readonly ComboBox period=new ComboBox(), mode=new ComboBox(), archive=new ComboBox();
        readonly Label summary=new Label(), note=new Label();
        readonly PanelCanvas line=new PanelCanvas();
        readonly ListView list=new ListView();
        readonly List<ActivityRow> view=new List<ActivityRow>();
        List<TrendPoint> trend=new List<TrendPoint>();
        Analysis stats;
        string[] reports;
        bool loading;
        string subcategory="";
        int generation;
        DateTime? focusTime;
        public void SelectRange(int range,int kind,DateTime? time) {
            loading=true;
            try {
                period.SelectedIndex=range; mode.SelectedIndex=kind;focusTime=time;
                if(archive.Items.Count>0)archive.SelectedIndex=0;
            } finally {loading=false;}
            if(Visible)LoadData();
        }
        static readonly Color Blue=Color.FromArgb(24,93,185),Ink=Color.FromArgb(24,43,66);
        public ReportView(Reports reportsRepo,Action<string> explore) {
            repo=reportsRepo; open=explore;
            Text="空间分析   ·   DiskLens 2.3.0"; ClientSize=new Size(1010,640);
            MinimumSize=new Size(940,550); StartPosition=FormStartPosition.CenterScreen;
            Font=new Font("Microsoft YaHei UI",9.5f); BackColor=Color.FromArgb(242,246,251); ForeColor=Ink;
            var title=new Label{Text="空间分析",Font=new Font(Font.FontFamily,15,FontStyle.Bold)};
            Add(title,20,15,139,38);
            foreach(var c in new[]{period,mode,archive}) c.DropDownStyle=ComboBoxStyle.DropDownList;
            Add(period,167,19,123,30); period.Items.AddRange(new[]{"近 1 小时","近 24 小时","近 48 小时","近 7 天","近 30 天"}); period.SelectedIndex=1;
            Add(archive,301,19,286,30); Add(mode,599,19,173,30);
            mode.Items.AddRange(new[]{"增长目录 TOP 10","软件分类","全部文件变化","新增及移入的大文件","持续增长的目录","已释放空间","重点文件 ≥100 MiB","分页、休眠与保留","短时大文件","短时事件汇总","快照增长排行","快照软件净变化"}); mode.SelectedIndex=0;
            var reload=new Button{Text="刷新",FlatStyle=FlatStyle.Flat,BackColor=Color.White};
            var save=new Button{Text="导出 CSV",FlatStyle=FlatStyle.Flat,BackColor=Blue,ForeColor=Color.White};
            Add(reload,787,15,82,34); Add(save,881,15,108,34);
            reload.Click+=(s,e)=>LoadData(); save.Click+=(s,e)=>Export();
            summary.Font=new Font(Font.FontFamily,11,FontStyle.Bold); Add(summary,21,64,970,32,true);
            line.BackColor=Color.White; line.Paint+=Plot; Add(line,21,105,968,118,true);
            list.View=View.Details; list.FullRowSelect=true; list.MultiSelect=false; list.BorderStyle=BorderStyle.None;
            list.ShowItemToolTips=true; list.ForeColor=Ink;
            list.SmallImageList=new ImageList{ImageSize=new Size(1,28)};
            list.Columns.Add("目录或文件",461); list.Columns.Add("净变化",121,HorizontalAlignment.Right);
            list.Columns.Add("分类",130); list.Columns.Add("次数",64); list.Columns.Add("最后变动",152);
            Add(list,21,237,968,343,true); list.Anchor|=AnchorStyles.Bottom;
            list.Resize+=(s,e)=>list.Columns[0].Width=Math.Max(240,list.ClientSize.Width-490);
            list.DoubleClick+=(s,e)=>{
                if(view.Count==0 || list.SelectedIndices.Count==0) return;
                var row=view[list.SelectedIndices[0]];
                if(mode.SelectedIndex==11 && subcategory=="") {
                    ShowRows(stats.folders.Where(x=>x.category==row.category),row.category);
                }
                else if(mode.SelectedIndex==9) {
                    var members=stats.files.Where(x=>x.Transient && x.category==row.category && x.peakTime>=row.first && x.peakTime<=row.last).ToList();
                    mode.SelectedIndex=8;
                    ShowRows(members,row.category);
                }
                else if(mode.SelectedIndex==1 && !row.path.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase)) ShowRows(stats.files.Where(x=>x.category==row.category),row.category);
                else if(row.path.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase)) open(row.path);
            };
            var context=new ContextMenuStrip();
            context.Items.Add("复制路径",null,(s,e)=>{if(view.Count>0 && list.SelectedIndices.Count>0) Clipboard.SetText(view[list.SelectedIndices[0]].path);});
            context.Items.Add("打开位置",null,(s,e)=>{if(view.Count>0 && list.SelectedIndices.Count>0) {
                string path=view[list.SelectedIndices[0]].path;
                if(path.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase)) open(path);
            }});
            list.ContextMenuStrip=context;
            Add(note,21,593,968,45,true); note.Anchor=AnchorStyles.Left|AnchorStyles.Bottom|AnchorStyles.Right;
            period.SelectedIndexChanged+=(s,e)=>{ if(loading)return; focusTime=null; loading=true; archive.SelectedIndex=0; loading=false; LoadData(); };
            archive.SelectedIndexChanged+=(s,e)=>{if(!loading){focusTime=null;LoadData();}};
            mode.SelectedIndexChanged+=(s,e)=>{
                if(loading)return;
                if(mode.SelectedIndex>=10 || !archive.Enabled) {
                    focusTime=null; loading=true;archive.SelectedIndex=0;loading=false;
                    LoadData();
                } else Render();
            };
            Shown+=(s,e)=>LoadData();
        }
        void Add(Control c,int x,int y,int w,int h,bool stretch=false) {
            c.SetBounds(x,y,w,h); if(stretch) c.Anchor|=AnchorStyles.Right; Controls.Add(c);
        }
        void LoadData() {
            int id=++generation;
            bool compare=mode.SelectedIndex>=10;
            archive.Enabled=!compare;
            loading=true;
            string selected=archive.SelectedIndex>0?reports[archive.SelectedIndex-1]:null;
            try {
                reports=repo.List();
                archive.Items.Clear(); archive.Items.Add(focusTime.HasValue?focusTime.Value.ToString("MM-dd HH:mm:ss")+"  ·  前后 2 分钟":"当前时间段  ·  查看自动报告 ▾");
                foreach(var path in reports) {
                    string name=Path.GetFileNameWithoutExtension(path);
                    string stamp=name.Substring(0,8)+" "+name.Substring(9,2)+":"+name.Substring(11,2)+":"+name.Substring(13,2);
                    archive.Items.Add(stamp+(name.EndsWith("3GiB")?"  ±3 GiB":"  5 分钟增长"));
                }
                archive.SelectedIndex=Array.IndexOf(reports,selected)+1;
            } finally { loading=false; }
            string file=archive.SelectedIndex>0?reports[archive.SelectedIndex-1]:null;
            var to=DateTime.Now;
            var from=to.AddHours(-new[]{1,24,48,168,720}[period.SelectedIndex]);
            var at=focusTime;
            if(at.HasValue) { from=at.Value.AddMinutes(-2); if(at.Value.AddMinutes(2)<to)to=at.Value.AddMinutes(2); }
            summary.Text="读取本地记录…"; list.Items.Clear(); view.Clear(); stats=null;
            trend=new List<TrendPoint>();line.Invalidate();note.Text="";
            ThreadPool.QueueUserWorkItem(o=>{
                try {
                    var a=compare?repo.Compare(from,to):file==null?null:Reports.Read(file);
                    if(compare && a==null) {
                        Dispatch(()=>{ if(generation==id)summary.Text="此范围内不足两份快照。请选择更长时段，或等待下一次校准。"; });
                        return;
                    }
                    var pts=repo.Series(a==null?from:a.start,a==null?to:a.end);
                    if(a==null && at.HasValue) {
                        if(pts.Count<2) {
                            a=Analysis.Build(repo.Events(from,to),from,to,0);
                            a.unknownDisk=true;
                        } else {
                            a=repo.Analyze(pts.First().time,pts.Last().time,pts.Last().time,pts.Last().used-pts.First().used,null);
                        }
                    } else if(a==null) {
                        var drive=new DriveInfo(@"C:\");
                        long used=drive.TotalSize-drive.TotalFreeSpace;
                        pts.Add(new TrendPoint(to,used));
                        var first=pts.First();
                        a=repo.Analyze(first.time,to,to,used-first.used,SystemTrace.Measure(to,drive.TotalFreeSpace));
                    }
                    Dispatch(()=>{ if(generation==id){stats=a; trend=pts; Render(); line.Invalidate();} });
                } catch(Exception ex) { Dispatch(()=>{if(generation==id)summary.Text="无法读取记录  "+ex.Message;}); }
            });
        }
        void Dispatch(Action a) {
            try { if(IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch(InvalidOperationException) {}
        }
        void Plot(object sender,PaintEventArgs e) {
            var g=e.Graphics; int w=line.Width;
            if(trend.Count<2) { g.DrawString("该时段的容量采样不足",Font,Brushes.Gray,16,43); return; }
            long lo=trend.Min(p=>p.used), hi=trend.Max(p=>p.used);
            double seconds=Math.Max(1,(trend.Last().time-trend[0].time).TotalSeconds);
            var pts=trend.Select(p=>new PointF(18+(float)((w-36)*(p.time-trend[0].time).TotalSeconds/seconds),77-(float)(49.0*(p.used-lo)/Math.Max(1,hi-lo)))).ToArray();
            using(var pen=new Pen(Blue,1.8f)) g.DrawLines(pen,pts);
            g.DrawString("已用空间   "+Units.Size(lo)+"  –  "+Units.Size(hi),Font,Brushes.DimGray,15,3);
            g.DrawString(trend[0].time.ToString("MM-dd HH:mm:ss"),Font,Brushes.DimGray,15,88);
            g.DrawString(trend.Last().time.ToString("MM-dd HH:mm:ss"),Font,Brushes.DimGray,w-157,88);
        }
        void Render() {
            if(stats==null) return;
            summary.Text="整盘变化  "+(stats.unknownDisk?"采样不足":Units.Delta(stats.delta))+"      已统计变化  "+Units.Delta(stats.known)+"      未解释差额  "+(stats.unknownDisk?"—":Units.Delta(stats.delta-stats.known))+"      累计缩减量  "+Units.Size(stats.freed);
            IEnumerable<ActivityRow> rows=stats.files;
            switch(mode.SelectedIndex) {
                case 11: rows=stats.groups;break;
                case 10: rows=stats.folders.Where(r=>r.net>0);break;
                case 9: rows=stats.Incidents(trend);break;
                case 8: rows=rows.Where(x=>x.Transient).OrderByDescending(x=>x.peak);break;
                case 0: rows=stats.folders.Where(x=>x.net>0).Take(10); break;
                case 1: rows=stats.groups; break;
                case 3: rows=rows.Where(x=>x.added && x.latest>=8*Units.MB); break;
                case 4: rows=stats.folders.Where(x=>x.net>0 && x.rises>=3); break;
                case 5: rows=rows.Where(x=>x.net<0); break;
                case 6: rows=rows.Where(x=>x.net>=100*Units.MB); break;
                case 7: rows=rows.Where(x=>x.path=="NTFS 保留空间" || Units.CI.Equals(x.path,@"C:\pagefile.sys") || Units.CI.Equals(x.path,@"C:\hiberfil.sys")); break;
            }
            ShowRows(rows,"");
        }
        void ShowRows(IEnumerable<ActivityRow> rows,string sub) {
            subcategory=sub;
            view.Clear(); view.AddRange(rows);
            list.BeginUpdate(); list.Items.Clear();
            list.Columns[0].Text=sub!=""?sub+"  ·  文件路径":mode.SelectedIndex==1?"分类  ·  双击展开文件":"完整路径  ·  双击定位";
            bool spikes=mode.SelectedIndex==8;
            list.Columns[1].Text=spikes?"观测峰值":"净变化";
            list.Columns[2].Text=spikes?"峰值时间":"分类";
            list.Columns[3].Text=spikes?"秒数":"次数";
            list.Columns[4].Text=spikes?"回落时间":"最后变动";
            if(spikes)list.Columns[0].Text="类别与文件名  ·  悬停查看完整路径";
            bool grouped=mode.SelectedIndex==9,compare=mode.SelectedIndex>=10;
            bool apps=mode.SelectedIndex==11 && sub=="";
            if(grouped) {
                list.Columns[0].Text="事件与同期整盘变化 · 双击查看文件";
                list.Columns[1].Text="估计重叠峰值";list.Columns[2].Text="开始时间";
                list.Columns[3].Text="文件数";list.Columns[4].Text="回落时间";
            }
            if(compare) {
                list.Columns[0].Text=sub==""?"目录 · 按直属文件净增长排序":sub+" · 目录增减明细";
                list.Columns[3].Text="";list.Columns[4].Text="期末直属大小";
            }
            if(apps) {
                list.Columns[0].Text="软件或类别 · 双击展开目录";list.Columns[2].Text="变动目录数";list.Columns[4].Text="快照时间";
            }
            foreach(var r in view.Take(2000)) {
                var item=new ListViewItem(new[]{r.path,r.unknown && r.net==0?"未知":Units.Delta(r.net),r.category,r.events.ToString(),r.last.ToString("MM-dd HH:mm:ss")});
                if(spikes) {
                    item=new ListViewItem(new[]{r.category+"  ·  "+Units.Name(r.path),Units.Size(r.peak),r.peakTime.ToString("MM-dd HH:mm:ss"),(r.last-r.peakTime).TotalSeconds.ToString("0.0"),r.last.ToString("MM-dd HH:mm:ss")});
                }
                if(grouped)item=new ListViewItem(new[]{r.category+" · "+(r.context==""?"同期容量采样不足":r.context),
                    Units.Size(r.peak),r.first.ToString("MM-dd HH:mm:ss"),r.events.ToString(),r.last.ToString("MM-dd HH:mm:ss")});
                if(compare)item=new ListViewItem(new[]{r.path,Units.Delta(r.net),r.category,"",Units.Size(r.latest)});
                if(apps)item=new ListViewItem(new[]{r.category,Units.Delta(r.net),r.events.ToString(),"",r.last.ToString("MM-dd HH:mm:ss")});
                item.ToolTipText=r.path; item.UseItemStyleForSubItems=false;
                item.SubItems[1].ForeColor=r.net>0?Color.Sienna:Color.Teal;
                list.Items.Add(item);
            }
            list.EndUpdate();
            if(view.Count==0) {
                list.Items.Add(new ListViewItem("此时段没有匹配记录，可切换时段或查看其他事件。"){ForeColor=Color.DimGray});
            }
            note.Text=stats.start.ToString("MM-dd HH:mm:ss")+" 至 "+stats.end.ToString("MM-dd HH:mm:ss")+"   ·   "+view.Count+" 项，最多显示 2,000 项   ·   "+stats.unknown+" 次首次观测未计入净变化\r\n分类按路径估算。已统计变化含可核对的系统增减。区间缺少系统采样时仅统计事件。";
            if(focusTime.HasValue)note.Text="已定位到所选时刻前后两分钟。整盘变化取窗口内现有首尾采样，切换时间范围可返回整体趋势。\r\n"+note.Text.Split('\r')[0];
            if(compare)note.Text="实际快照区间  "+stats.start.ToString("yyyy-MM-dd HH:mm:ss")+" 至 "+stats.end.ToString("yyyy-MM-dd HH:mm:ss")+
                "    ·    两次合计跳过 "+stats.unknown+" 项    ·    "+(mode.SelectedIndex==10?"仅列增长目录":"同类目录增减相抵，按路径估算")+"\r\n对账取快照中的逻辑大小，含小文件。权限变化、链接、稀疏文件可能产生差额。";
            if(grouped)note.Text="同类短时文件间隔不超过 60 秒合并，按峰值到回落的区间估算重叠大小。同期整盘变化还可能受其他文件影响。\r\n双击查看文件明细。跨越多份报告时请切换到完整时间段。";
            if(spikes) note.Text="共 "+view.Count+" 个路径，观测峰值至少 100 MiB，10 分钟内缩小或移除。秒数为峰值至最后回落的间隔。\r\n峰值不等于净增长。按路径归类，右键可复制完整路径，已移除的文件只能打开仍存在的上级目录。";
        }
        void Export() {
            if(stats==null)return;
            using(var d=new SaveFileDialog{Filter="CSV|*.csv",InitialDirectory=repo.home,FileName="analysis_"+Units.Stamp(DateTime.Now)+".csv"}) {
                if(d.ShowDialog()!=DialogResult.OK)return;
                try {
                    using(var w=new StreamWriter(d.FileName,false,Encoding.UTF8)){
                        if(mode.SelectedIndex==11 && subcategory=="") {
                            w.WriteLine("分类,净变化字节,变动目录数,开始,结束");
                            foreach(var r in view)w.WriteLine("{0},{1},{2},{3:s},{4:s}",Units.Csv(r.path),r.net,r.events,r.first,r.last);
                            return;
                        }
                        if(mode.SelectedIndex>=10) {
                            w.WriteLine("目录,净变化字节,期末直属字节,开始,结束");
                            foreach(var r in view)w.WriteLine("{0},{1},{2},{3:s},{4:s}",Units.Csv(r.path),r.net,r.latest,r.first,r.last);
                            return;
                        }
                        if(mode.SelectedIndex==9) {
                            w.WriteLine("类别,文件数,估计重叠峰值字节,开始,回落,同期整盘变化");
                            foreach(var r in view)w.WriteLine("{0},{1},{2},{3:s},{4:s},{5}",Units.Csv(r.category),r.events,r.peak,r.first,r.last,Units.Csv(r.context));
                            return;
                        }
                        w.WriteLine("路径,分类,净变化字节,事件次数,最近变化,含未知基准,首次观测,峰值字节,峰值时间");
                        foreach(var r in view) w.WriteLine("{0},{1},{2},{3},{4:s},{5},{6},{7},{8}",Units.Csv(r.path),Units.Csv(r.category),r.net,r.events,r.last,r.unknown,r.first==DateTime.MinValue?"":r.first.ToString("s"),r.peakTime==DateTime.MinValue?"":r.peak.ToString(),r.peakTime==DateTime.MinValue?"":r.peakTime.ToString("s"));
                    }
                } catch(Exception ex) {MessageBox.Show(ex.Message);}
            }
        }
    }
}
