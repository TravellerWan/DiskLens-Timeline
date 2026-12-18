using System;

using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Globalization;

namespace DiskLens {
    // 仅查询属性，不打开文件正文，不跟随重解析点。
    internal static class Allocation {
        [StructLayout(LayoutKind.Sequential)]
        struct Standard { public long reserved,length; public uint links; public byte pending,directory; }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int cls,out Standard result,uint size);
        public static long? Get(string path) {
            using(var h=CreateFileW(@"\\?\"+path,0x80,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero)) {
                Standard s;
                if(!h.IsInvalid && GetFileInformationByHandleEx(h,1,out s,(uint)Marshal.SizeOf(typeof(Standard)))) return s.reserved;
                return null;
            }
        }
    }
    internal sealed class ActivityRow {
        public string path, category,context="";
        public long net, latest, peak;
        public DateTime peakTime,first;
        public bool Transient {
            get { return peak>=100*Units.MB && latest<peak && peakTime!=DateTime.MinValue && last>=peakTime && last-peakTime<=TimeSpan.FromMinutes(10); }
        }
        public int rises, events;
        public bool added, unknown;
        public DateTime last;
    }
    internal sealed class Analysis {
        public DateTime start,end;
        public long delta,known,freed;
        public bool unknownDisk=false;
        public int unknown;
        public List<ActivityRow> files=new List<ActivityRow>();
        public List<ActivityRow> folders=new List<ActivityRow>();
        public List<ActivityRow> groups=new List<ActivityRow>();
        static readonly string[][] rules={
            new[]{ "夸克 AI", @"\quark-agent\" },
            new[]{ "夸克浏览器", @"\quark\" },
            new[]{ "嘉立创 EDA", @"\lceda-pro\" },
            new[]{ "360", @"\360unpacktmp", @"\360safe\", @"\360se6\", @"\360gameinst_", @"\360chrome\" },
            new[]{ "Steam", @"\steam\" },
            new[]{ "AI 工具", @"\.codex\", @"\codex\", @"\.claude\", @"\claude\", @"\.ollama\", @"\.lmstudio\", @"\lm studio\", @"\huggingface\", @"\openai\", @"\cursor\" },
            new[]{ "Python", @"\pip\", @"\pip-cache\", @"\.conda\", @"\anaconda", @"\miniconda", @"\site-packages\", @"\.venv\", @"\venv\", @"\python", @"\uv\cache\" },
            new[]{ "嵌入式", @"\.platformio\", @"\platformio\", @"\espressif\", @"\.espressif\", @"\esp-idf\", @"\modustoolbox\", @"\infineon\", @"\stm32", @"\keil" },
            new[]{ "开发工具", @"\.vscode\", @"\code\", @"\.gradle\", @"\gradle\", @"\.nuget\", @"\nuget\", @"\npm", @"\node_modules\", @"\jetbrains\", @"\visualstudio\" },
            new[]{ "虚拟环境", @"\wsl\", @"\docker", @"\virtualbox", @"\vmware", ".vhdx", ".vmdk", ".vdi" },
            new[]{ "聊天与浏览器", @"\tencent\", @"\wechat", @"\weixin", @"\xwechat", @"\qq\", @"\chrome\", @"\firefox\", @"\edge\" },
            new[]{ "临时与转储", @"\temp\", @"\tmp\", @"\crashdumps\", ".dmp", ".tmp", @"\windows\installer\" },
            new[]{ "系统文件", @"\windows\", @"\system volume information\", @"\$recycle.bin\", @"\pagefile.sys", @"\hiberfil.sys", @"\swapfile.sys" }
        };
        public static string Classify(string path) {
            if(path=="NTFS 保留空间")return "系统保留";
            if(path.IndexOf(@"\Windows\WER\",StringComparison.OrdinalIgnoreCase)>=0) {
                if(path.IndexOf("SLDWORKS.exe",StringComparison.OrdinalIgnoreCase)>=0)return "SolidWorks 转储";
                return "Windows 错误报告";
            }
            if(path.EndsWith(".hdmp",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mdmp",StringComparison.OrdinalIgnoreCase))return "临时与转储";
            string lower=path.ToLowerInvariant();
            foreach(var rule in rules) for(int i=1;i<rule.Length;i++) if(lower.IndexOf(rule[i],StringComparison.Ordinal)>=0) return rule[0];
            return "其他路径";
        }
        static ActivityRow Add(Dictionary<string,ActivityRow> map,string path,string category,Change c) {
            ActivityRow r;
            if(!map.TryGetValue(path,out r)) { r=new ActivityRow{path=path,category=category}; map.Add(path,r); }
            if(r.category!=category) r.category="多类文件";
            r.net+=c.delta; r.events++;
            if(r.first==DateTime.MinValue || c.time<r.first)r.first=c.time;
            if(c.size>r.peak) { r.peak=c.size; r.peakTime=c.time; }
            if(c.delta>0) r.rises++;
            if(c.time>=r.last) { r.last=c.time; r.latest=c.size; }
            if(c.kind=="新增或移入") r.added=true;
            if(c.kind=="首次观测") r.unknown=true;
            return r;
        }
        public static Analysis Build(IEnumerable<Change> source,DateTime from,DateTime to,long change) {
            var a=new Analysis{start=from,end=to,delta=change};
            var f=new Dictionary<string,ActivityRow>(Units.CI);
            var d=new Dictionary<string,ActivityRow>(Units.CI);
            var g=new Dictionary<string,ActivityRow>(Units.CI);
            foreach(var c in source) {
                if(c.time<=from || c.time>to || c.path.Length<3) continue;
                bool subtotal=c.kind=="目录小额合计";
                string category=Classify(c.path+(subtotal?"\\":""));
                if(!subtotal)Add(f,c.path,category,c);
                if(c.path!="NTFS 保留空间") Add(d,subtotal?c.path:Units.Parent(c.path),category,c);
                Add(g,category,category,c);
                if(c.kind=="首次观测") a.unknown++;
                if(c.delta<0) a.freed-=c.delta;
                a.known+=c.delta;
            }
            a.files=f.Values.OrderByDescending(x=>Math.Abs(x.net)).ToList();
            a.folders=d.Values.OrderByDescending(x=>x.net).ToList();
            a.groups=g.Values.OrderByDescending(x=>Math.Abs(x.net)).ToList();
            return a;
        }
        // 仅合并时间相近的同类文件，按实际观测到的存续区间计算同时峰值。
        public List<ActivityRow> Incidents(IEnumerable<TrendPoint> series) {
            var output=new List<ActivityRow>();
            var timeline=series.OrderBy(x=>x.time).ToList();
            foreach(var group in files.Where(x=>x.Transient).GroupBy(x=>x.category,Units.CI)) {
                var batch=new List<ActivityRow>();
                DateTime endTime=DateTime.MinValue;
                foreach(var r in group.OrderBy(x=>x.peakTime).Concat(new ActivityRow[]{null})) {
                    if(batch.Count>0 && (r==null || (r.peakTime-endTime).TotalSeconds>60)) {
                        var first=batch[0];
                        var startTime=first.peakTime;
                        var before=timeline.LastOrDefault(p=>p.time<=startTime.AddSeconds(-60) && p.time>=startTime.AddMinutes(-3));
                        if(before==null)before=timeline.FirstOrDefault(p=>p.time>=startTime.AddSeconds(-60) && p.time<=startTime);
                        var after=timeline.FirstOrDefault(p=>p.time>=endTime && p.time<=endTime.AddSeconds(75));
                        long peak=0,live=0;
                        foreach(var tick in batch.SelectMany(x=>new[]{new TrendPoint(x.peakTime,x.peak),new TrendPoint(x.last,-x.peak)})
                            .OrderBy(x=>x.time).ThenBy(x=>x.used)) {
                            live+=tick.used; peak=Math.Max(peak,live);
                        }
                        var row=new ActivityRow{category=group.Key,path=first.path,events=batch.Count,first=startTime,
                            peakTime=startTime,last=endTime,peak=peak,latest=batch.Sum(x=>x.latest),net=batch.Sum(x=>x.net)};
                        if(before!=null && after!=null) {
                            long max=timeline.Where(p=>p.time>=before.time && p.time<=after.time).Max(p=>p.used);
                            row.context="同期整盘占用上升 "+Units.Size(max-before.used)+"，随后回落 "+Units.Size(max-after.used);
                        }
                        output.Add(row);
                        batch.Clear();
                    }
                    if(r==null)break;
                    if(batch.Count==0 || endTime<r.last)endTime=r.last;
                    batch.Add(r);
                }
            }
            return output.OrderByDescending(x=>x.peak).ToList();
        }
        public bool NeedsScan(bool lost) {
            return lost || Math.Abs(delta-known)>Math.Max(256*Units.MB,Math.Abs(delta)/5);
        }
    }
    internal class TrendPoint {
        public DateTime time;
        public long used;
        public TrendPoint(DateTime t,long u) { time=t; used=u; }
    }
    // 每次落盘一起写入区间极值及末值，突变时提前切段，保持旧版三列格式。
    internal sealed class CapacityLog {
        TrendPoint low,high,last;
        readonly string path;
        long total;
        public CapacityLog(string file) { path=file; }
        public void Observe(DateTime time,long used,long size) {
            last=new TrendPoint(time,used); total=size;
            if(low==null || used<low.used)low=last;
            if(high==null || used>high.used)high=last;
        }
        public List<TrendPoint> Flush() {
            if(last==null)return new List<TrendPoint>();
            var rows=new[]{low,high,last}.Distinct().OrderBy(p=>p.time).ToList();
            bool header=!File.Exists(path);
            using(var w=new StreamWriter(path,true,Encoding.UTF8)) {
                if(header)w.WriteLine("local_time,used_bytes,free_bytes");
                foreach(var p in rows)w.WriteLine("{0:yyyy-MM-ddTHH:mm:ss.fff},{1},{2}",p.time,p.used,total-p.used);
            }
            low=high=last=null;
            if(new FileInfo(path).Length>9*Units.MB) {
                var lines=Reports.Lines(path).Where(l=>l.StartsWith("local_time") || String.CompareOrdinal(l.Substring(0,Math.Min(10,l.Length)),DateTime.Now.AddDays(-30).ToString("yyyy-MM-dd"))>=0);
                File.WriteAllLines(path+".tmp",lines,Encoding.UTF8);
                File.Replace(path+".tmp",path,null);
            }
            return rows;
        }
    }
    internal sealed class Burst {
        readonly LinkedList<TrendPoint> lows=new LinkedList<TrendPoint>();
        DateTime last=DateTime.MinValue;
        public TrendPoint Sample(DateTime now,long used) {
            while(lows.Count>0 && lows.First.Value.time<now.AddMinutes(-5)) lows.RemoveFirst();
            while(lows.Count>0 && lows.Last.Value.used>=used) lows.RemoveLast();
            lows.AddLast(new TrendPoint(now,used));
            if(now-last<TimeSpan.FromMinutes(5) || used-lows.First.Value.used<500*Units.MB) return null;
            var start=lows.First.Value; last=now; lows.Clear(); return start;
        }
    }
    internal sealed class Reports {
        public readonly string home;
        public readonly string folder;
        public Reports(string data) { home=data; folder=Path.Combine(data,"reports"); Directory.CreateDirectory(folder); }
        public static int Budget(string dir) {
            int n; string f=Path.Combine(dir,"history_mib.txt");
            return File.Exists(f) && int.TryParse(File.ReadAllText(f).Trim(),out n)?Math.Max(100,Math.Min(2048,n)):300;
        }
        public static IEnumerable<string> Lines(string file) {
            if(!File.Exists(file)) yield break;
            using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var r=new StreamReader(f)) {
                string line; while((line=r.ReadLine())!=null) yield return line;
            }
        }
        public IEnumerable<Change> Events(DateTime from,DateTime to) {
            foreach(var name in new[]{"activity_old.tsv","activity.tsv"}) {
                foreach(var line in Lines(Path.Combine(home,name))) {
                    string[] x=line.Split('\t'); long delta,size; DateTime t;
                    if(x.Length!=5 || !DateTime.TryParse(x[0],out t) || t<=from || t>to ||
                       !long.TryParse(x[2],out delta) || !long.TryParse(x[3],out size)) continue;
                    yield return new Change{time=t,kind=x[1],delta=delta,size=size,path=x[4]};
                }
            }
        }
        public Analysis Analyze(DateTime from,DateTime to,DateTime cutoff,long change,Reading endReading) {
            var first=SystemTrace.Near(home,from);
            var last=endReading??SystemTrace.Near(home,to);
            // 旧流水中的系统文件可能以过期快照为基准，缺少端点时也不能当成已知增量。
            var regular=Events(from,cutoff).Where(c=>!Journal.Managed(c.path));
            var merged=SystemTrace.Merge(regular,first,last,to);
            var a=Analysis.Build(merged,from,cutoff,change);
            a.end=to;
            return a;
        }
        public List<TrendPoint> Series(DateTime from,DateTime to) {
            var result=new List<TrendPoint>();
            long size=0;
            foreach(var line in Lines(Path.Combine(home,"capacity.csv"))) {
                string[] x=line.Split(','); DateTime t; long n,free;
                if(x.Length!=3 || !DateTime.TryParse(x[0],out t) || t<from || t>to ||
                   !long.TryParse(x[1],out n) || !long.TryParse(x[2],out free) || free<0 || n<0)continue;
                if(size==0)size=n+free;
                else if(size!=n+free)size=-1;
                result.Add(new TrendPoint(t,n));
            }
            // 旧版系统日志可能有更密的异常采样。容量有变时不回推。
            if(size>0)foreach(var r in SystemTrace.Load(home,from,to))
                if(r.free>=0 && r.free<=size && r.reason!="定时")result.Add(new TrendPoint(r.when,size-r.free));
            return result.OrderBy(p=>p.time).ToList();
        }
        // 用可用的实际快照做独立对账，不与动态流水相加。
        public Analysis Compare(DateTime from,DateTime to) {
            var snaps=Snapshot.List(home).Where(p=>Units.When(p)<=to).ToArray();
            if(snaps.Length<2)return null;
            var newest=snaps[0];
            if(Units.When(newest)<from)return null;
            var oldest=snaps.LastOrDefault(p=>Units.When(p)>=from);
            // 每日扫描的完成时间会漂移。单日范围允许取前一份相邻快照，并显示真实区间。
            if(oldest==newest && (to-from).TotalHours>=24 && Units.When(snaps[1])>=from.AddDays(-1))oldest=snaps[1];
            if(oldest==null || oldest==newest)return null;
            var a=Snapshot.Read(oldest);var b=Snapshot.Read(newest);
            var old=a.Direct();var current=b.Direct();
            var diff=new Analysis{start=a.time,end=b.time,delta=b.used-a.used,unknown=a.skipped+b.skipped};
            var groups=new Dictionary<string,ActivityRow>(Units.CI);
            foreach(string dir in old.Keys.Union(current.Keys,Units.CI)) {
                long x,y;old.TryGetValue(dir,out x);current.TryGetValue(dir,out y);
                if(x==y)continue;
                string category=Analysis.Classify(dir+"\\");
                ActivityRow group;
                if(!groups.TryGetValue(category,out group))
                    groups[category]=group=new ActivityRow{category=category,path=category,first=a.time,last=b.time};
                group.net+=y-x;group.events++;
                diff.known+=y-x;
                if(y<x)diff.freed+=x-y;
                diff.folders.Add(new ActivityRow{path=dir,category=category,net=y-x,latest=y,first=a.time,last=b.time});
            }
            diff.groups=groups.Values.OrderByDescending(r=>r.net).ToList();
            diff.folders=diff.folders.OrderByDescending(r=>r.net).ToList();
            return diff;
        }
        public string Save(Analysis a,string kind,bool scan) {
            string file=Path.Combine(folder,Units.Stamp(a.end)+"_"+kind+".tsv");
            using(var w=new StreamWriter(file+".tmp",false,Encoding.UTF8)) {
                w.WriteLine("{0:O}\t{1:O}\t{2}\t{3}\t{4}\t{5}\t{6}",a.start,a.end,a.delta,a.known,a.freed,a.unknown,scan?1:0);
                foreach(var group in new[]{a.groups,a.folders,a.files}) {
                    var keep=group==a.files?group.OrderByDescending(x=>Math.Max(Math.Abs(x.net),x.Transient?x.peak:0)).Take(500):group.Take(500);
                    foreach(var r in keep) w.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}\t{5}\t{6}\t{7}\t{8}\t{9}\t{10}\t{11:O}\t{12:O}",
                        group==a.groups?"G":group==a.files?"F":"D",r.path,r.category,r.net,r.latest,r.events,r.rises,r.added?1:0,r.last.ToString("O"),r.unknown?1:0,r.peak,r.peakTime,r.first);
                }
            }
            File.Move(file+".tmp",file);
            var saved=List();
            long bytes=0;
            foreach(string f in saved) {
                bytes+=new FileInfo(f).Length;
                if(f!=file && (bytes>(Budget(home)/5)*Units.MB || File.GetLastWriteTime(f)<DateTime.Now.AddDays(-30))) File.Delete(f);
            }
            return file;
        }
        public string[] List() {
            return Directory.GetFiles(folder,"*.tsv").Where(f=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f),@"^\d{8}_\d{6}_\d{3}_(3GiB|500MiB)\.tsv$"))
                .OrderByDescending(f=>f,StringComparer.Ordinal).ToArray();
        }
        public static Analysis Read(string file) {
            using(var rd=new StreamReader(file)) {
                string[] h=rd.ReadLine().Split('\t');
                var a=new Analysis{start=DateTime.Parse(h[0]),end=DateTime.Parse(h[1]),delta=long.Parse(h[2]),known=long.Parse(h[3]),freed=long.Parse(h[4]),unknown=int.Parse(h[5])};
                string line;
                while((line=rd.ReadLine())!=null) {
                    var v=line.Split('\t');
                    var item=new ActivityRow{path=v[1],category=v[2],net=long.Parse(v[3]),latest=long.Parse(v[4]),events=int.Parse(v[5]),rises=int.Parse(v[6]),added=v[7]=="1",last=DateTime.Parse(v[8]),unknown=v[9]=="1"};
                    if(v.Length>=13) { item.peak=long.Parse(v[10]);item.peakTime=DateTime.Parse(v[11]);item.first=DateTime.Parse(v[12]); }
                    (v[0]=="G"?a.groups:v[0]=="D"?a.folders:a.files).Add(item);
                }
                return a;
            }
        }
    }
}
