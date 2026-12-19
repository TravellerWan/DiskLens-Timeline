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
        readonly Label guide=Caption(),risk=Caption(),note=Caption();
        readonly Button clear=Btn("取消勾选"),open=Btn("定位文件"),recent=Btn("最近两次");
        readonly Panel accent=new Panel{Height=3,BackColor=blue};
        readonly System.Windows.Forms.Timer slide=new System.Windows.Forms.Timer{Interval=20};
        readonly System.Diagnostics.Stopwatch clock=new System.Diagnostics.Stopwatch();
        int origin,destination;
        bool initialized,loaded,scanned,clearing;
        readonly ImageList spacing=new ImageList{ImageSize=new Size(1,31)};
        internal void OpenPage(int page) {
            if(Executing)return;
            tabs.SelectedIndex=page;
            Navigate();
        }
        void Navigate() {
            int page=tabs.SelectedIndex;
            if(page<0)return;
            guide.Text=new[]{"比较两次磁盘记录，找出哪些文件夹变大了。","这些临时文件夹较大。先打开看看，里面可能有安装文件或未保存的工作。","第一步   检查文件      ›      第二步   自己勾选      ›      第三步   核对并确认"}[page];
            destination=page*254+12;origin=accent.Left;
            slide.Stop();
            if(initialized && Visible && SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast &&
               !SystemInformation.TerminalServerSession && destination!=origin) {clock.Restart();slide.Start();}
            else accent.Left=destination;
            if(initialized && !loaded && !busy && page!=2)Reload();
        }
        static string Friendly(string path) {
            switch(path.ToLowerInvariant()) {
                case @"c:\pagefile.sys":return "Windows 虚拟内存";
                case @"c:\hiberfil.sys":return "Windows 休眠文件";
                case @"c:\swapfile.sys":return "Windows 交换文件";
                case @"c:\":return "C 盘根目录";
            }
            if(path.EndsWith(@"\LCEDA-Pro\logs\debug",StringComparison.OrdinalIgnoreCase))return "嘉立创 EDA 调试日志";
            if(path.EndsWith(@"\NVIDIA\DXCache",StringComparison.OrdinalIgnoreCase))return "NVIDIA 图形缓存";
            if(path.EndsWith(@"\Temp\360UnPackTmp64",StringComparison.OrdinalIgnoreCase))return "360 临时解压文件";
            string leaf=Units.Name(path);
            string parent=Units.Name(Units.Parent(path));
            if(leaf.Length>28)leaf=leaf.Substring(0,12)+"…"+leaf.Substring(leaf.Length-10);
            if(parent.Length>20)parent=parent.Substring(0,15)+"…";
            return parent.Length==0?leaf:parent+"  /  "+leaf;
        }
        static string Impact(string kind) {
            if(kind.Contains("转储"))return "删除后无法用它排查程序崩溃";
            if(kind.Contains("日志"))return "删除后无法回查当天的运行记录";
            if(kind.Contains("临时"))return "可能用于恢复未保存的工作";
            if(kind.Contains("NVIDIA") || kind.Contains("着色"))return "重建时游戏可能短暂卡顿";
            return "下次打开网页可能稍慢";
        }
        static string Change(long delta) {
            return delta==0?"没有变化":(delta>0?"多占了 ":"腾出了 ")+Units.Size(Math.Abs(delta));
        }
        readonly ListView growth=Grid(),temp=Grid(),files=Grid();
        readonly ComboBox from=Picker(),to=Picker();
        readonly Label summary=Caption(),scope=Caption(),selected=Caption();
        readonly Button compare=Btn("查看变化"),refresh=Btn("全部记录"),scan=Btn("检查文件"),review=Btn("下一步 · 核对");
        string[] snapshots;
        bool busy;
        volatile bool closed;
        public bool Executing {get;private set;}
        static readonly Color blue=Color.FromArgb(35,94,209),ink=Color.FromArgb(17,40,62),warn=Color.FromArgb(163,57,22);
        static ComboBox Picker() {return new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=167,Margin=new Padding(0,7,10,0)};}
        static Label Caption() {return new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false};}
        static Button Btn(string label) {
            var button=new Button{Text=label,Width=104,Height=35,FlatStyle=FlatStyle.Flat,
            BackColor=blue,ForeColor=Color.White,Margin=new Padding(0,2,10,2)};
            button.FlatAppearance.BorderSize=0;
            button.EnabledChanged+=(s,e)=>button.BackColor=button.Enabled?(button.Text=="永久删除"?warn:blue):Color.FromArgb(228,234,242);
            return button;
        }
        static ListView Grid() {
            return new ListView{View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=false,
                BorderStyle=BorderStyle.FixedSingle,ShowItemToolTips=true,Dock=DockStyle.Fill,HeaderStyle=ColumnHeaderStyle.Nonclickable};
        }
        static void Columns(ListView list,string[] titles,int[] widths) {
            for(int i=0;i<titles.Length;i++)list.Columns.Add(titles[i],widths[i]);
            list.Resize+=(s,e)=>list.Columns[titles.Length-1].Width=Math.Max(230,list.ClientSize.Width-widths.Take(widths.Length-1).Sum()-24);
        }
        TableLayoutPanel Page(string title,Control[] tools,Label label,ListView grid,Control bottom) {
            grid.SmallImageList=spacing;
            var tab=new TabPage(title){BackColor=Color.White,Padding=new Padding(14)};
            tabs.TabPages.Add(tab);
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4};
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int h in new[]{46,70,0,58})layout.RowStyles.Add(new RowStyle(h==0?SizeType.Percent:SizeType.Absolute,h==0?100:h));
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
            Text="C 盘助手   ·   DiskLens 2.6.0";
            Font=new Font("Microsoft YaHei UI",10);ForeColor=ink;BackColor=Color.FromArgb(240,244,248);
            StartPosition=FormStartPosition.CenterScreen;MinimumSize=new Size(908,568);
            var screen=Screen.PrimaryScreen.WorkingArea;
            ClientSize=new Size(Math.Min(1130,screen.Width-30),Math.Min(708,screen.Height-60));
            Padding=new Padding(16);tabs.Dock=DockStyle.Fill;tabs.ItemSize=new Size(254,42);tabs.SizeMode=TabSizeMode.Fixed;
            var header=new Panel{Height=65,Dock=DockStyle.Top};
            guide.Dock=DockStyle.Top;guide.Height=55;guide.ForeColor=ink;guide.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
            accent.Width=226;accent.Top=60;accent.Left=12;
            header.Controls.Add(accent);header.Controls.Add(guide);
            Controls.Add(tabs);Controls.Add(header);
            slide.Tick+=(s,e)=>{
                double t=Math.Min(1,clock.Elapsed.TotalMilliseconds/180);
                accent.Left=destination+(int)((origin-destination)*Math.Pow(1-t,3));
                if(t>=1 || !Visible){slide.Stop();accent.Left=destination;}
            };
            Columns(growth,new[]{"占用变化","后来占用","文件或文件夹","所属类别","位置  ·  双击打开"},new[]{112,112,216,121,400});
            Columns(temp,new[]{"占用空间","文件夹名称","位置  ·  双击打开"},new[]{135,215,400});
            var foot=Caption();foot.Text="橙色表示多占空间，绿色表示释放空间。只统计文件夹本层，系统文件单列。双击一行查看位置。";
            from.AccessibleName="开始时间";to.AccessibleName="结束时间";
            var arrow=new Label{Text="至",Width=32,Height=34,TextAlign=ContentAlignment.MiddleLeft};
            Page("空间去哪了？",new Control[]{from,arrow,to,compare,recent,refresh},summary,growth,foot);
            note.Text="正在读取临时文件夹…";
            var endNote=Caption();endNote.Text="这里只能定位。检查清理候选时也不会递归删除这些目录。";
            var locateBtn=Btn("定位目录");
            locateBtn.Click+=(s,e)=>{if(temp.SelectedItems.Count>0 && temp.SelectedItems[0].ToolTipText.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase) && !temp.SelectedItems[0].ToolTipText.Contains("\""))explore(temp.SelectedItems[0].ToolTipText);};
            Page("查看大文件夹",new Control[]{locateBtn},note,temp,endNote);
            files.CheckBoxes=true;
            Columns(files,new[]{"勾选要清理的文件","占用空间","删除后的影响","最后修改","文件名"},new[]{180,100,238,123,320});
            scope.Text="点击「检查文件」查看旧缓存、临时文件、日志和转储。只检查指定位置，不会删除任何东西。";
            open.Click+=(s,e)=>{if(files.SelectedItems.Count>0)explore(((CleanupItem)files.SelectedItems[0].Tag).path);};
            open.Enabled=clear.Enabled=false;
            clear.Click+=(s,e)=>{
                clearing=true;
                try {foreach(var item in files.CheckedItems.Cast<ListViewItem>().ToArray())item.Checked=false;}
                finally {clearing=false;UpdateSelected();}
            };
            var bottom=new Panel{Dock=DockStyle.Fill,Padding=new Padding(0,6,0,4)};
            review.Dock=DockStyle.Right;review.Enabled=false;review.Width=158;
            selected.Height=27;selected.Dock=DockStyle.Top;
            risk.ForeColor=warn;risk.Text="不会自动勾选。确认删除后不进回收站。";
            var info=new Panel{Dock=DockStyle.Fill};
            info.Controls.Add(risk);info.Controls.Add(selected);
            risk.Dock=DockStyle.Bottom;risk.Height=21;
            selected.Height=21;
            bottom.Controls.Add(info);bottom.Controls.Add(review);
            Page("哪些能清理？",new Control[]{scan,open,clear},scope,files,bottom);
            selected.Text="默认不勾选。删除将跳过回收站，需另行确认。";
            files.SelectedIndexChanged+=(s,e)=>{
                open.Enabled=!busy && files.SelectedItems.Count>0;
                risk.Text=open.Enabled?"永久删除，不进回收站  ·  "+((CleanupItem)files.SelectedItems[0].Tag).path:"确认删除后不进回收站。";
            };
            files.ItemChecked+=(s,e)=>UpdateSelected();
            scan.Click+=(s,e)=>StartScan();
            review.Click+=(s,e)=>Review();
            refresh.Click+=(s,e)=>Reload();
            compare.Click+=(s,e)=>Compare();
            from.SelectedIndexChanged+=(s,e)=>ResetResults();
            to.SelectedIndexChanged+=(s,e)=>ResetResults();
            recent.Click+=(s,e)=>Reload(true);
            tabs.SelectedIndexChanged+=(s,e)=>Navigate();
            Shown+=(s,e)=>{initialized=true;Navigate();};
            FormClosing+=(s,e)=>{if(Executing && e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
            FormClosed+=(s,e)=>{closed=true;slide.Dispose();spacing.Dispose();};
        }
        void ResetResults() {
            growth.Items.Clear();temp.Items.Clear();summary.Text=note.Text="请在「空间去哪了？」中选好时间，再点击「查看变化」。";
        }
        void Lock(bool value) {
            busy=value;
            recent.Enabled=scan.Enabled=compare.Enabled=refresh.Enabled=from.Enabled=to.Enabled=files.Enabled=!busy;
            open.Enabled=!busy && files.SelectedItems.Count>0;
            clear.Enabled=!busy && files.CheckedItems.Count>0;
            if(!busy && !loaded && tabs.SelectedIndex!=2)Reload();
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
        void Reload(bool lastTwo=false) {
            loaded=true;
            try {
                ResetResults();from.Items.Clear();to.Items.Clear();
                snapshots=Snapshot.List(home);
                foreach(string path in snapshots) {
                    string stamp=Units.When(path).ToString("yyyy-MM-dd HH:mm:ss");
                    from.Items.Add(stamp);to.Items.Add(stamp);
                }
                if(snapshots.Length>0) {to.SelectedIndex=0;from.SelectedIndex=lastTwo?Math.Min(1,snapshots.Length-1):snapshots.Length-1;}
                Compare();
            } catch(Exception ex){summary.Text=ex.Message;}
        }
        void Compare() {
            if(busy)return;
            ResetResults();
            if(to.SelectedIndex<0 || from.SelectedIndex<0){summary.Text=note.Text="还没有磁盘记录。可先去「哪些能清理？」检查文件。";return;}
            if(from.SelectedIndex<to.SelectedIndex){summary.Text=note.Text="左边请选择较早的时间，或点击「最近两次」。";return;}
            var first=snapshots[from.SelectedIndex];var last=snapshots[to.SelectedIndex];
            SpaceLedger ledger=null;
            var folders=new List<ActivityRow>();
            summary.Text=note.Text="正在对比已有记录，不会重新扫描 C 盘…";
            Run(()=>{
                var b=Snapshot.Read(last);
                string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp");
                foreach(var kv in b.sizes)
                    if(kv.Value>=10*Units.MB && !b.files.Contains(kv.Key) && Units.CI.Equals(Units.Parent(kv.Key),root))
                        folders.Add(new ActivityRow{path=kv.Key,latest=kv.Value});
                if(first!=last)ledger=SpaceLedger.Compare(Snapshot.Read(first),b);
            },()=>{
                note.Text=Units.When(last).ToString("MM-dd HH:mm")+"   ·   临时目录下有 "+folders.Count+" 个文件夹达到 10 MiB，合计 "+
                    Units.Size(folders.Sum(x=>x.latest))+"（含子文件夹）。"+(folders.Count==0?" 没有需要查看的大目录。":"");
                foreach(var f in folders.OrderByDescending(x=>x.latest))
                    temp.Items.Add(new ListViewItem(new[]{Units.Size(f.latest),Units.Name(f.path),f.path}){ToolTipText=f.path});

                if(ledger==null){summary.Text="需要两份不同的快照才能比较。仍可查看临时目录和手动检查文件。";return;}
                var largest=ledger.rows.OrderByDescending(x=>x.net).FirstOrDefault(x=>x.net>0);
                string lead=largest==null?"没有记录到增长的文件夹或系统文件":
                    "增长最多的是 "+Friendly(largest.path)+"（"+Units.Delta(largest.net)+"）";
                summary.Text="C 盘"+Change(ledger.used)+"。"+lead+"。\r\n"+
                    ledger.start.ToString("MM-dd HH:mm")+" → "+ledger.end.ToString("MM-dd HH:mm")+
                    "   ·   文件变化合计 "+Units.Delta(ledger.known)+"   ·   未对上 "+Units.Delta(ledger.used-ledger.known)+
                    "   ·   跳过 "+ledger.missed+" 项   ·   最多显示 500 项及系统文件";
                growth.BeginUpdate();
                try {
                    var top=ledger.rows.OrderByDescending(x=>Math.Abs(x.net)).Take(500).Union(ledger.rows.Where(x=>x.path.LastIndexOf('\\')==2 && x.path.EndsWith(".sys")));
                    foreach(var r in top.OrderByDescending(x=>x.net))
                        {
                        var row=new ListViewItem(new[]{Units.Delta(r.net),Units.Size(r.latest),Friendly(r.path),r.category,r.path}){
                            ToolTipText=r.path,ForeColor=ink,UseItemStyleForSubItems=false};
                        row.SubItems[0].ForeColor=r.net>0?warn:r.net<0?Color.Teal:ink;
                        growth.Items.Add(row);
                    }
                } finally {growth.EndUpdate();}
            },summary);
        }
        CleanupItem[] Selection() {
            return files.CheckedItems.Cast<ListViewItem>().Select(x=>(CleanupItem)x.Tag).ToArray();
        }
        void UpdateSelected() {
            if(clearing)return;
            if(busy){review.Enabled=false;return;}
            var items=Selection();
            clear.Enabled=review.Enabled=!busy && items.Length>0;
            if(items.Length==0){selected.Text=scanned?"勾选左侧方框，再点击「下一步 · 核对」。":"先检查文件，再决定是否清理。";return;}
            selected.Text="已选 "+items.Length+" 项  ·  预计最多释放 "+Units.Size(items.Sum(x=>x.allocated))+"    永久删除，跳过回收站";
        }
        internal void StartScan() {
            if(busy)return;
            scanned=false;files.Items.Clear();risk.Text="确认删除后不进回收站。";scope.Text="仅检查指定目录的直属文件，关闭窗口可取消…";
            List<CleanupItem> candidates=null;
            Run(()=>candidates=engine.Scan(()=>closed),()=>{
                files.BeginUpdate();
                try {
                    files.Items.AddRange(candidates.Select(c=>new ListViewItem(new[]{c.kind,Units.Size(c.allocated),Impact(c.kind),
                        c.written.ToLocalTime().ToString("yyyy-MM-dd"),Units.Name(c.path)}){Tag=c,ToolTipText=c.path}).ToArray());
                } finally {files.EndUpdate();}
                scanned=candidates.Count>0;
                scan.Text="重新检查";
                if(!scanned){scope.Text="指定位置没有找到符合条件的旧文件。"+(engine.truncated?"已达检查上限。":"")+" 跳过 "+engine.skipped+" 项。";return;}
                var biggest=candidates.GroupBy(c=>c.kind).OrderByDescending(g=>g.Sum(c=>c.allocated)).First();
                scope.Text="找到 "+candidates.Count+" 项，最多可释放 "+Units.Size(candidates.Sum(c=>c.allocated))+"   ·   占用最多的是 "+biggest.Key.Split('·')[0]+Units.Size(biggest.Sum(c=>c.allocated))+"   ·   跳过 "+engine.skipped+
                    (engine.truncated?"  ·  已达检查上限，结果不完整":"")+"\r\n仅列出超过相应天数的文件。请先关闭相关软件，拿不准的文件保留不选。";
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
                scanned=false;files.Items.Clear();risk.Text="确认删除后不进回收站。";
                scope.Text="已删除 "+count+" 项，原分配 "+Units.Size(bytes)+"，跳过 "+errors.Count+" 项。实际空间以整盘可用量为准。\r\n再次操作需重新检查和确认。";
                if(errors.Count>0)using(var result=new Form{Text="已跳过的文件及原因",ClientSize=new Size(800,420),StartPosition=FormStartPosition.CenterParent}) {
                    result.Controls.Add(new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,Dock=DockStyle.Fill,WordWrap=false,Lines=errors.ToArray()});
                    result.ShowDialog(this);
                }
            },scope);
        }
    }
}
