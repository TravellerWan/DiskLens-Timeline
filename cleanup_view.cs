using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DiskLens {
    internal sealed class CleanupView:Form {
        readonly string home;
        readonly Action<string> explore;
        readonly Cleanup engine=new Cleanup();
        readonly TabControl tabs=new TabControl();
        readonly ListView growth=Grid(),temp=Grid(),files=Grid();
        readonly ComboBox from=Picker(),to=Picker();
        readonly Label summary=Caption(),scope=Caption(),selected=Caption();
        readonly Button compare=Btn("对比快照"),refresh=Btn("更新列表"),scan=Btn("检查候选"),review=Btn("核对清单");
        string[] snapshots;
        bool busy;
        volatile bool closed;
        public bool Executing {get;private set;}
        static readonly Color blue=Color.FromArgb(35,94,209),ink=Color.FromArgb(17,40,62),warn=Color.FromArgb(163,57,22);
        static ComboBox Picker() {return new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=190,Margin=new Padding(0,7,10,0)};}
        static Label Caption() {return new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false};}
        static Button Btn(string label) {return new Button{Text=label,Width=112,Height=34,FlatStyle=FlatStyle.Flat,
            BackColor=blue,ForeColor=Color.White,Margin=new Padding(0,2,10,2)};}
        static ListView Grid() {
            return new ListView{View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=false,
                BorderStyle=BorderStyle.FixedSingle,ShowItemToolTips=true,Dock=DockStyle.Fill,HeaderStyle=ColumnHeaderStyle.Nonclickable};
        }
        static void Columns(ListView list,string[] titles,int[] widths) {
            for(int i=0;i<titles.Length;i++)list.Columns.Add(titles[i],widths[i]);
            list.Resize+=(s,e)=>list.Columns[titles.Length-1].Width=Math.Max(335,list.ClientSize.Width-widths.Take(widths.Length-1).Sum()-24);
        }
        TableLayoutPanel Page(string title,Control[] tools,Label label,ListView grid,Control bottom) {
            var tab=new TabPage(title){BackColor=Color.White,Padding=new Padding(14)};
            tabs.TabPages.Add(tab);
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int h in new[]{44,58,0,54})layout.RowStyles.Add(new RowStyle(h==0?SizeType.Percent:SizeType.Absolute,h==0?100:h));
            var line=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
            line.Controls.AddRange(tools);
            layout.Controls.Add(line,0,0); layout.Controls.Add(label,0,1); layout.Controls.Add(grid,0,2);layout.Controls.Add(bottom,0,3);
            tab.Controls.Add(layout);
            grid.DoubleClick+=(s,e)=>{
                if(grid==files || grid.SelectedItems.Count==0)return;
                string path=grid.SelectedItems[0].ToolTipText;
                if(path.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase) && path.IndexOf('"')<0) explore(path);
            };
            return layout;
        }
        public CleanupView(string folder,Action<string> locate) {
            home=folder;explore=locate;
            Text="分析与清理   ·   DiskLens 2.5.0";
            Font=new Font("Microsoft YaHei UI",10);ForeColor=ink;BackColor=Color.FromArgb(240,244,248);
            StartPosition=FormStartPosition.CenterScreen;MinimumSize=new Size(930,590);ClientSize=new Size(1080,680);
            Padding=new Padding(16);tabs.Dock=DockStyle.Fill;tabs.ItemSize=new Size(160,36);tabs.SizeMode=TabSizeMode.Fixed;
            Controls.Add(tabs);
            Columns(growth,new[]{"净变化","结束时大小","类别","完整路径  ·  双击定位"},new[]{135,135,145,400});
            Columns(temp,new[]{"目录大小","建议","完整路径  ·  双击定位"},new[]{135,215,400});
            var foot=Caption();foot.Text="按净增长排序，负值表示减少。目录只计直属文件，系统文件单列。逻辑大小与实际占用可能不同。";
            var arrow=new Label{Text="至",Width=32,Height=34,TextAlign=ContentAlignment.MiddleLeft};
            Page("同期增减",new Control[]{from,arrow,to,compare,refresh},summary,growth,foot);
            var note=Caption();note.Text="结束快照中的用户 Temp 一级目录（≥10 MiB，含子目录）。可能含安装程序、自动保存或恢复数据。";
            var endNote=Caption();endNote.Text="这里只能定位。检查清理候选时也不会递归删除这些目录。";
            var locateBtn=Btn("定位目录");
            locateBtn.Click+=(s,e)=>{if(temp.SelectedItems.Count>0 && temp.SelectedItems[0].ToolTipText.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase) && !temp.SelectedItems[0].ToolTipText.Contains("\""))explore(temp.SelectedItems[0].ToolTipText);};
            Page("临时大目录",new Control[]{locateBtn},note,temp,endNote);
            files.CheckBoxes=true;
            Columns(files,new[]{"类别与最低天数","已分配","最后修改","完整路径"},new[]{185,110,158,400});
            scope.Text="仅检查当前用户的旧 .tmp、转储、EDA 调试日志、着色器和浏览器缓存。检查不会删除文件。";
            var open=Btn("定位文件");open.Click+=(s,e)=>{if(files.SelectedItems.Count>0)explore(((CleanupItem)files.SelectedItems[0].Tag).path);};
            var clear=Btn("取消勾选");
            clear.Click+=(s,e)=>{foreach(var item in files.CheckedItems.Cast<ListViewItem>().ToArray())item.Checked=false;};
            var bottom=new Panel{Dock=DockStyle.Fill,Padding=new Padding(0,6,0,4)};
            review.Dock=DockStyle.Right;review.Enabled=false;
            bottom.Controls.Add(selected);bottom.Controls.Add(review);
            Page("手动清理",new Control[]{scan,open,clear},scope,files,bottom);
            selected.Text="默认不勾选。删除将跳过回收站，需另行确认。";
            files.SelectedIndexChanged+=(s,e)=>{
                if(!busy && files.SelectedItems.Count>0)
                    scope.Text="选中文件   ·   "+((CleanupItem)files.SelectedItems[0].Tag).path+"\r\n勾选后才会加入清单。请先关闭相关程序，确认不再需要日志和转储。";
            };
            files.ItemChecked+=(s,e)=>UpdateSelected();
            scan.Click+=(s,e)=>StartScan();
            review.Click+=(s,e)=>Review();
            refresh.Click+=(s,e)=>Reload();
            compare.Click+=(s,e)=>Compare();
            from.SelectedIndexChanged+=(s,e)=>ResetResults();
            to.SelectedIndexChanged+=(s,e)=>ResetResults();
            Shown+=(s,e)=>Reload();
            FormClosing+=(s,e)=>{if(Executing && e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
            FormClosed+=(s,e)=>closed=true;
        }
        void ResetResults() {
            growth.Items.Clear();temp.Items.Clear();summary.Text="点击「对比快照」核对选定时间段。";
        }
        void Lock(bool value) {
            busy=value;
            scan.Enabled=compare.Enabled=refresh.Enabled=from.Enabled=to.Enabled=files.Enabled=!busy;
            UpdateSelected();
        }
        void Run(Action work,Action done,Label message) {
            Lock(true);
            ThreadPool.QueueUserWorkItem(o=>{
                string error=null;
                try {work();} catch(Exception ex){error=ex.Message;}
                try {
                    BeginInvoke((Action)delegate {
                        if(closed)return;
                        try {if(error==null)done();else message.Text="操作未完成  ·  "+error;}
                        catch(Exception ex){message.Text="显示失败  ·  "+ex.Message;}
                        finally {Executing=false;Lock(false);}
                    });
                } catch(InvalidOperationException) {}
            });
        }
        void Reload() {
            try {
                ResetResults();from.Items.Clear();to.Items.Clear();
                snapshots=Snapshot.List(home);
                foreach(string path in snapshots) {
                    string stamp=Units.When(path).ToString("yyyy-MM-dd HH:mm:ss");
                    from.Items.Add(stamp);to.Items.Add(stamp);
                }
                if(snapshots.Length>0) {to.SelectedIndex=0;from.SelectedIndex=snapshots.Length-1;}
                Compare();
            } catch(Exception ex){summary.Text=ex.Message;}
        }
        void Compare() {
            if(busy)return;
            ResetResults();
            if(to.SelectedIndex<0){summary.Text="等待首份快照。手动清理可独立使用。";return;}
            var first=snapshots[from.SelectedIndex];var last=snapshots[to.SelectedIndex];
            SpaceLedger ledger=null;
            var folders=new List<ActivityRow>();
            summary.Text="正在读取本地快照…";
            Run(()=>{
                var b=Snapshot.Read(last);
                string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp");
                foreach(var kv in b.sizes)
                    if(kv.Value>=10*Units.MB && !b.files.Contains(kv.Key) && Units.CI.Equals(Units.Parent(kv.Key),root))
                        folders.Add(new ActivityRow{path=kv.Key,latest=kv.Value});
                if(first!=last)ledger=SpaceLedger.Compare(Snapshot.Read(first),b);
            },()=>{
                foreach(var f in folders.OrderByDescending(x=>x.latest))
                    temp.Items.Add(new ListViewItem(new[]{Units.Size(f.latest),"仅定位 · 请先核实用途",f.path}){ToolTipText=f.path});
                if(folders.Count==0)temp.Items.Add("无 ≥10 MiB 目录");
                if(ledger==null){summary.Text="需要两份不同的快照才能比较。仍可查看临时目录和手动检查文件。";return;}
                summary.Text="整盘占用  "+Units.Delta(ledger.used)+"      已记录逻辑净变化  "+Units.Delta(ledger.known)+
                    "      未解释差额  "+Units.Delta(ledger.used-ledger.known)+"\r\n"+
                    ledger.start.ToString("MM-dd HH:mm:ss")+" → "+ledger.end.ToString("MM-dd HH:mm:ss")+
                    "    ·    两次共跳过 "+ledger.missed+" 项    ·    仅列变化最大的 500 项及系统文件";
                growth.BeginUpdate();
                try {
                    var top=ledger.rows.OrderByDescending(x=>Math.Abs(x.net)).Take(500).Union(ledger.rows.Where(x=>x.path.LastIndexOf('\\')==2 && x.path.EndsWith(".sys")));
                    foreach(var r in top.OrderByDescending(x=>x.net))
                        growth.Items.Add(new ListViewItem(new[]{Units.Delta(r.net),Units.Size(r.latest),r.category,r.path}){
                            ToolTipText=r.path,ForeColor=r.net>0?warn:r.net<0?Color.Teal:ink});
                } finally {growth.EndUpdate();}
            },summary);
        }
        CleanupItem[] Selection() {
            return files.CheckedItems.Cast<ListViewItem>().Select(x=>(CleanupItem)x.Tag).ToArray();
        }
        void UpdateSelected() {
            if(busy){review.Enabled=false;return;}
            var items=Selection();
            review.Enabled=!busy && items.Length>0;
            selected.Text="已选 "+items.Length+" 项  ·  预计最多释放 "+Units.Size(items.Sum(x=>x.allocated))+"    永久删除，跳过回收站";
        }
        internal void StartScan() {
            if(busy)return;
            files.Items.Clear();scope.Text="仅检查指定目录的直属文件，关闭窗口可取消…";
            List<CleanupItem> candidates=null;
            Run(()=>candidates=engine.Scan(()=>closed),()=>{
                files.BeginUpdate();
                try {
                    files.Items.AddRange(candidates.Select(c=>new ListViewItem(new[]{c.kind,Units.Size(c.allocated),
                        c.written.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),c.path}){Tag=c,ToolTipText=c.path}).ToArray());
                } finally {files.EndUpdate();}
                scope.Text="候选 "+candidates.Count+" 项  ·  合计 "+Units.Size(candidates.Sum(c=>c.allocated))+"  ·  受保护或读取失败 "+engine.skipped+
                    (engine.truncated?"  ·  已达检查上限，结果不完整":"")+"\r\n请先关闭相关程序。删除转储或日志会丢失排错证据，着色器重建可能导致游戏短时卡顿。";
            },scope);
        }
        internal static string Confirm(IWin32Window owner,CleanupItem[] items) {
            using(var dialog=new Form{Text="最后核对  ·  永久删除",StartPosition=FormStartPosition.CenterParent,
                Font=new Font("Microsoft YaHei UI",10),ClientSize=new Size(810,455),MinimumSize=new Size(760,420),Padding=new Padding(16),BackColor=Color.White}) {
                var title=Caption();title.Dock=DockStyle.Top;title.Height=88;title.ForeColor=warn;
                title.Text="将永久删除 "+items.Length+" 个文件，已分配 "+Units.Size(items.Sum(x=>x.allocated))+"。不进回收站，无法撤销。\r\n"+
                    "临时文件可能用于恢复，转储和日志可用于排错，缓存重建可能使首次启动变慢。\r\n请逐项核对下方路径，确认后输入“清理”并点击永久删除。";
                var detail=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,Dock=DockStyle.Fill,WordWrap=false,
                    Text=String.Join("\r\n",items.Select(i=>i.path+"    "+Units.Size(i.allocated)+"    "+i.kind))};
                var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=54,Padding=new Padding(0,12,0,0)};
                var input=new TextBox{Width=165,MaxLength=8,AccessibleName="输入清理以确认"};
                var cancel=Btn("返回检查");cancel.DialogResult=DialogResult.Cancel;
                var yes=Btn("永久删除");yes.Enabled=false;yes.BackColor=warn;yes.DialogResult=DialogResult.OK;
                input.TextChanged+=(s,e)=>yes.Enabled=Cleanup.Approved(input.Text,items.Length);
                bar.Controls.AddRange(new Control[]{input,cancel,yes});
                dialog.Controls.Add(detail);dialog.Controls.Add(title);dialog.Controls.Add(bar);
                dialog.AcceptButton=cancel;dialog.CancelButton=cancel;dialog.ActiveControl=input;
                return dialog.ShowDialog(owner)==DialogResult.OK?input.Text:null;
            }
        }
        void Review() {
            if(busy)return;
            var items=Selection();
            if(items.Length==0)return;
            string answer=Confirm(this,items);
            if(!Cleanup.Approved(answer,items.Length))return;
            Executing=true;scope.Text="正在逐项复核并处理已确认文件…";
            int count=0;long bytes=0;
            var errors=new List<string>();
            Run(()=>{
                foreach(var item in items) {
                    string why=engine.Remove(item,answer);
                    if(why!=null)errors.Add(why+"    "+item.path);
                    else {count++;bytes+=item.allocated;}
                }
            },()=>{
                files.Items.Clear();
                scope.Text="已删除 "+count+" 项，原分配 "+Units.Size(bytes)+"，跳过 "+errors.Count+" 项。实际空间以整盘可用量为准。\r\n再次操作需重新检查和确认。";
                if(errors.Count>0)using(var result=new Form{Text="已跳过的文件及原因",ClientSize=new Size(800,420),StartPosition=FormStartPosition.CenterParent}) {
                    result.Controls.Add(new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,Dock=DockStyle.Fill,WordWrap=false,Lines=errors.ToArray()});
                    result.ShowDialog(this);
                }
            },scope);
        }
    }
}
