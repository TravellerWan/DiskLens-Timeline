using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using System.Collections.Generic;

using System.Threading;
using System.Runtime.InteropServices;
using System.Globalization;

namespace DiskLens {
    internal static class Units {
        public const long MB = 1048576, GB = 1024 * MB;
        public static string Size(long n) {
            double d = Math.Abs((double)n);
            string[] suffix = {"B","KiB","MiB","GiB","TiB"};
            int i = 0;
            while (d >= 1024 && i < 4) { d /= 1024; i++; }
            return (n < 0 ? "−" : "") + d.ToString(i == 0 ? "0" : "0.##") + " " + suffix[i];
        }
        public static string Delta(long n) { return (n > 0 ? "+" : "") + Size(n); }
        public static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
        public static readonly string Home = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
        public static bool Due(DateTime now,DateTime last,DateTime attempt,bool manual) {
            return !manual && now-last>=TimeSpan.FromDays(1) && now-attempt>=TimeSpan.FromDays(1);
        }
        public static string Parent(string path) {
            int i = path.LastIndexOf('\\');
            return i <= 2 ? path.Substring(0, Math.Min(3,path.Length)) : path.Substring(0,i);
        }
        public static string Name(string path) { return path.Substring(path.LastIndexOf('\\') + 1); }
        public static string Stamp(DateTime when) { return when.ToString("yyyyMMdd_HHmmss_fff",CultureInfo.InvariantCulture); }
        public static DateTime When(string f) {
            return DateTime.ParseExact(Path.GetFileNameWithoutExtension(f),"yyyyMMdd_HHmmss_fff",CultureInfo.InvariantCulture);
        }
        public static string Csv(string value) {
            if(value.Length > 0 && "=+-@\t\r".IndexOf(value[0])>=0) value = "'" + value;
            return "\"" + value.Replace("\"","\"\"") + "\"";
        }
        public static void Error(Exception e) {
            try {
                string f=Path.Combine(Home,"errors.log");
                if (File.Exists(f) && new FileInfo(f).Length>1048576) File.Delete(f);
                File.AppendAllText(f,DateTime.Now.ToString("s")+" "+e.Message+Environment.NewLine);
            } catch { }
        }
    }
    // 单独保存阈值基准。每日扫描、手动扫描和重启都不清零未满阈值的增量。
    internal sealed class SpaceTrigger {
        public const long Limit=3*Units.GB;
        readonly string log;
        long? anchor;
        public DateTime since=DateTime.MinValue;
        public bool pending;
        public SpaceTrigger(string home,long? baseline,DateTime lastSnapshot) {
            log=Path.Combine(home,"space_events.csv");
            anchor=baseline;
            if(!File.Exists(log)) return;
            foreach(var line in File.ReadLines(log).Reverse()) {
                var fields=line.Split(',');
                long n; DateTime stamp;
                if(fields.Length!=5 || !long.TryParse(fields[2],out n) || !DateTime.TryParse(fields[0],out stamp)) continue;
                anchor=n; since=stamp;
                pending=fields[4]=="threshold" && stamp>lastSnapshot;
                break;
            }
        }
        public long Sample(DateTime time,long used,long total) {
            long delta=used-anchor.GetValueOrDefault(used);
            if(anchor.HasValue && Math.Abs(delta)<Limit) return 0;
            if(File.Exists(log) && new FileInfo(log).Length>=2*Units.MB) {
                string old=Path.Combine(Path.GetDirectoryName(log),"space_events_old.csv");
                if(File.Exists(old)) File.Replace(log,old,null); else File.Move(log,old);
            }
            bool header=!File.Exists(log);
            using(var stream=new StreamWriter(log,true,Encoding.UTF8)) {
                if(header) stream.WriteLine("local_time,delta_bytes,used_bytes,free_bytes,event");
                stream.WriteLine("{0:yyyy-MM-ddTHH:mm:ss.fff},{1},{2},{3},{4}",time,delta,used,total-used,anchor.HasValue?"threshold":"baseline");
            }
            anchor=used; since=time;
            if(delta!=0) pending=true;
            return delta;
        }
        public bool Take(bool scanning) {
            if(scanning || !pending) return false;
            pending=false;
            return true;
        }
    }
    internal class Snapshot {
        public DateTime time;
        public long used, total;
        public int skipped, links, count;
        public Dictionary<string,long> sizes = new Dictionary<string,long>(Units.CI);
        public HashSet<string> files = new HashSet<string>(Units.CI);
        public void Save(string dir) {
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir,Units.Stamp(time)+".snap");
            using (var stream = File.Create(f+".tmp"))
            using (var zip = new GZipStream(stream, CompressionLevel.Fastest))
            using (var w = new BinaryWriter(zip,Encoding.UTF8)) {
                w.Write(0x444c5301); w.Write(time.ToBinary()); w.Write(used); w.Write(total);
                w.Write(skipped); w.Write(links); w.Write(count); w.Write(sizes.Count);
                foreach(var kv in sizes) {
                    w.Write(kv.Key); w.Write(kv.Value); w.Write(files.Contains(kv.Key));
                }
                w.Write(0x454e4401);
            }
            File.Move(f+".tmp",f);
        }
        public static Snapshot Read(string f,bool small=false,bool rootOnly=false) {
            var s=new Snapshot();
            using (var stream=File.OpenRead(f))
            using (var zip=new GZipStream(stream,CompressionMode.Decompress))
            using (var r=new BinaryReader(zip,Encoding.UTF8)) {
                if(r.ReadInt32()!=0x444c5301) throw new InvalidDataException("快照版本不匹配");
                s.time=DateTime.FromBinary(r.ReadInt64()); s.used=r.ReadInt64(); s.total=r.ReadInt64();
                s.skipped=r.ReadInt32(); s.links=r.ReadInt32(); s.count=r.ReadInt32();
                int n=r.ReadInt32();
                for(int i=0;i<n;i++) {
                    string p=r.ReadString(); long length=r.ReadInt64(); bool file=r.ReadBoolean();
                    if(rootOnly && p.LastIndexOf('\\')!=2)continue;
                    if(!small || file) s.sizes.Add(p,length);
                    if(file) s.files.Add(p);
                }
                if(r.ReadInt32()!=0x454e4401) throw new InvalidDataException("快照不完整");
            }
            return s;
        }
        // 目录按其直接包含的文件合计，避免同一份增长在多级目录重复上榜。
        public Dictionary<string,long> Direct() {
            var d=new Dictionary<string,long>(Units.CI);
            foreach(var kv in sizes) if(!files.Contains(kv.Key)) d[kv.Key]=kv.Value;
            foreach(var kv in sizes) {
                if(kv.Key.Length<=3 || files.Contains(kv.Key)) continue;
                string parent=Units.Parent(kv.Key);
                if(d.ContainsKey(parent)) d[parent]-=kv.Value;
            }
            return d;
        }
        public static string[] List(string dir) {
            return Directory.GetFiles(dir,"*.snap").Where(f=>{
                DateTime t;
                return DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f),"yyyyMMdd_HHmmss_fff",
                    CultureInfo.InvariantCulture,DateTimeStyles.None,out t);
            }).OrderByDescending(f=>f,StringComparer.Ordinal).ToArray();
        }
        // 保留最近 24 小时的密集采样，之后每天保留一份，另设总量上限。
        public static void Trim(string dir) {
            long bytes=0;
            var days=new HashSet<DateTime>();
            int keep=0;
            foreach(string f in List(dir)) {
                DateTime t=Units.When(f);
                long size=new FileInfo(f).Length;
                bool first=days.Add(t.Date);
                if(keep>=2 && (t<DateTime.Now.AddDays(-30) || (t<DateTime.Now.AddDays(-1) && !first)
                    || bytes+size>(Reports.Budget(dir)*4/5-50)*Units.MB || keep>=100)) File.Delete(f);
                else { bytes+=size; keep++; }
            }
        }
    }
    internal class Scanner {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Entry {
            public uint attr,ct1,ct2,at1,at2,wt1,wt2,hi,lo,res1,res2;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)] public string alt;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr FindFirstFileExW(string path,int level,out Entry entry,int op,IntPtr filter,int flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool FindNextFileW(IntPtr handle,out Entry entry);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr handle);
        // 精查只枚举所选目录中的普通文件，不进入子目录。
        public static Dictionary<string,long> Inspect(string dir) {
            var items=new Dictionary<string,long>(Units.CI);
            string prefix=dir.TrimEnd('\\')+"\\";
            Entry item;
            IntPtr h=FindFirstFileExW(@"\\?\"+prefix+"*",1,out item,0,IntPtr.Zero,2);
            if(h==new IntPtr(-1)) {
                int err=Marshal.GetLastWin32Error();
                if(err==2) return items;
                throw new System.ComponentModel.Win32Exception(err);
            }
            try {
                do {
                    if((item.attr & (0x400|16))==0)
                        items[prefix+item.name]=((long)item.hi<<32)+item.lo;
                } while(FindNextFileW(h,out item));
                int err=Marshal.GetLastWin32Error();
                if(err!=18) throw new System.ComponentModel.Win32Exception(err);
            } finally { FindClose(h); }
            return items;
        }
        readonly Snapshot result = new Snapshot();
        public volatile bool stop=false;
        public volatile int progress;
        public Snapshot Run(string root) {
            var drive=new DriveInfo(root.Substring(0,3));
            Visit(root,0);
            if(stop) throw new OperationCanceledException();
            if(result.count==0 && result.skipped>0) throw new IOException("无法枚举监控目录");
            result.time=DateTime.Now; result.total=drive.TotalSize;
            result.used=result.total-drive.TotalFreeSpace;
            return result;
        }
        long Visit(string dir,int depth) {
            if(stop) return 0;
            if(depth>256) { result.skipped++; return 0; }
            string prefix=dir.EndsWith("\\")?dir:dir+"\\";
            Entry entry;
            IntPtr h=FindFirstFileExW(@"\\?\"+prefix+"*",1,out entry,0,IntPtr.Zero,2);
            long sum=0;
            if(h==new IntPtr(-1)) {
                if(Marshal.GetLastWin32Error()!=2) result.skipped++;
                return 0;
            }
            try {
                do {
                    if(stop) return 0;
                    if(entry.name=="." || entry.name=="..") continue;
                    if((entry.attr&0x400)!=0) { result.links++; continue; }
                    if((entry.attr&16)!=0) sum+=Visit(prefix+entry.name,depth+1);
                    else {
                        long bytes=((long)entry.hi<<32)+entry.lo;
                        sum+=bytes;
                        result.count++;
                        if((result.count&4095)==0) progress=result.count;
                        if(bytes>=8*Units.MB) {
                            string path=prefix+entry.name;
                            result.sizes[path]=bytes;
                            result.files.Add(path);
                        }
                    }
                } while(FindNextFileW(h,out entry));
                if(Marshal.GetLastWin32Error()!=18) result.skipped++;
            } finally { FindClose(h); }
            // 同一目录中未达单文件阈值的小文件仍然全部计入。
            result.sizes[dir]=sum;
            return sum;
        }
    }
    internal class Change {
        public DateTime time;
        public string path,kind;
        public long delta, size;
    }
    internal class Journal : IDisposable {
        readonly object gate=new object();
        readonly Dictionary<string,bool> pending=new Dictionary<string,bool>(Units.CI);
        readonly Dictionary<string,long> known=new Dictionary<string,long>(Units.CI);
        readonly string folder,root;
        FileSystemWatcher watcher,dirs;
        readonly Dictionary<string,bool> trees=new Dictionary<string,bool>(Units.CI);
        readonly Dictionary<string,Dictionary<string,long>> small=new Dictionary<string,Dictionary<string,long>>(Units.CI);
        readonly Dictionary<string,int> pendingLosses=new Dictionary<string,int>(StringComparer.Ordinal);
        readonly Dictionary<string,int> totalLosses=new Dictionary<string,int>(StringComparer.Ordinal);
        internal sealed class LossSummary {
            public DateTime first,last;
            public int count;
            public string reasons;
        }
        internal void MarkLoss(string reason) {
            lock(gate) {
                int count;
                pendingLosses.TryGetValue(reason,out count);
                pendingLosses[reason]=count==Int32.MaxValue?count:count+1;
                totalLosses.TryGetValue(reason,out count);
                totalLosses[reason]=count==Int32.MaxValue?count:count+1;
                if(firstLoss==DateTime.MinValue)firstLoss=DateTime.Now;
                lastLoss=DateTime.Now;
            }
        }
        DateTime firstLoss=DateTime.MinValue,lastLoss=DateTime.MinValue;
        public bool HasLoss { get { lock(gate) return pendingLosses.Count!=0; } }
        public LossSummary DrainLoss() {
            lock(gate) {
                if(pendingLosses.Count==0)return null;
                int count=0;
                foreach(int n in pendingLosses.Values) count=Int32.MaxValue-count<n?Int32.MaxValue:count+n;
                var summary=new LossSummary{first=firstLoss,last=lastLoss,count=count,
                    reasons=String.Join(", ",pendingLosses.OrderBy(p=>p.Key).Select(p=>p.Key+"×"+p.Value))};
                pendingLosses.Clear(); firstLoss=lastLoss=DateTime.MinValue;
                return summary;
            }
        }
        internal int LossCount(string reason) {
            lock(gate) { int count; return totalLosses.TryGetValue(reason,out count)?count:0; }
        }
        internal static bool Managed(string path) {
            return Units.CI.Equals(path,@"C:\pagefile.sys") || Units.CI.Equals(path,@"C:\hiberfil.sys");
        }
        bool Ignored(string path) {
            return Managed(path) || Units.CI.Equals(path,folder) ||
                path.StartsWith(folder.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        }
        void QueueTree(string path,bool added) {
            lock(gate) {
                if(Ignored(path))return;
                if(trees.Count>=512) { MarkLoss("目录事件队列溢出"); return; }
                trees[path]=added;
            }
        }
        // 只查看新目录，按批限制遍历工作量。目录移出时只查内存中的基准。
        void Expand(Dictionary<string,bool> batch,Dictionary<string,bool> changes) {
            if(changes.Count==0)return;
            var removed=new HashSet<string>(changes.Where(p=>!p.Value).Select(p=>p.Key),Units.CI);
            if(removed.Count!=0)foreach(var path in known.Keys) {
                if(removed.Count<=3) {
                    bool match=false;
                    foreach(string dir in removed)if(path.Length>dir.Length && path[dir.Length]=='\\' &&
                        path.StartsWith(dir,StringComparison.OrdinalIgnoreCase)){match=true;break;}
                    if(!match)continue;
                }
                for(string parent=Units.Parent(path);parent.Length>3;parent=Units.Parent(parent)) {
                    if(!removed.Contains(parent))continue;
                    if(batch.Count>=16000){MarkLoss("事件批次达到上限");return;}
                    batch[path]=false;break;
                }
            }
            var todo=new Queue<string>(changes.Where(p=>p.Value).Select(p=>p.Key));
            var visited=new HashSet<string>(Units.CI);
            int budget=4096;
            while(todo.Count>0) {
                string dir=todo.Dequeue();
                if(Ignored(dir) || !visited.Add(dir))continue;
                try {
                    if(--budget<0){MarkLoss("新目录枚举达到上限");return;}
                    if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)continue;
                    foreach(string name in Directory.EnumerateFileSystemEntries(dir)) {
                        if(--budget<0 || batch.Count>=16000){MarkLoss("新目录枚举达到上限");return;}
                        if(Ignored(name))continue;
                        var attr=File.GetAttributes(name);
                        if((attr&FileAttributes.ReparsePoint)!=0)continue;
                        if((attr&FileAttributes.Directory)!=0)todo.Enqueue(name);
                        else batch[name]=true;
                    }
                } catch(DirectoryNotFoundException) { }
                catch(FileNotFoundException) { }
                catch(IOException) { MarkLoss("新目录读取失败"); }
                catch(UnauthorizedAccessException) { MarkLoss("新目录访问被拒"); }
                catch(ArgumentException) { MarkLoss("新目录路径异常"); }
            }
        }
        public Journal(string rootPath,string dataPath) { root=rootPath; folder=dataPath; }
        public void Start() {
            Dispose();
            watcher=new FileSystemWatcher(root);
            watcher.IncludeSubdirectories=true;
            watcher.InternalBufferSize=65536;
            watcher.NotifyFilter=NotifyFilters.FileName|NotifyFilters.Size;
            watcher.Created+=(s,e)=>Queue(e.FullPath,true);
            watcher.Changed+=(s,e)=>Queue(e.FullPath,false);
            watcher.Deleted+=(s,e)=>Queue(e.FullPath,false);
            watcher.Renamed+=(s,e)=>{ Queue(e.OldFullPath,false); Queue(e.FullPath,true); };
            watcher.Error+=(s,e)=>{ MarkLoss("文件通知缓冲区异常"); Units.Error(e.GetException()); };
            dirs=new FileSystemWatcher(root);
            dirs.IncludeSubdirectories=true;
            dirs.InternalBufferSize=32768;
            dirs.NotifyFilter=NotifyFilters.DirectoryName;
            dirs.Created+=(s,e)=>QueueTree(e.FullPath,true);
            dirs.Deleted+=(s,e)=>QueueTree(e.FullPath,false);
            dirs.Renamed+=(s,e)=>{QueueTree(e.OldFullPath,false);QueueTree(e.FullPath,true);};
            dirs.Error+=(s,e)=>{MarkLoss("目录通知缓冲区异常");Units.Error(e.GetException());};
            dirs.EnableRaisingEvents=true;
            watcher.EnableRaisingEvents=true;
        }
        void Queue(string path,bool created) {
            lock(gate) {
                if(Ignored(path))return;
                if(pending.Count>=12000) { MarkLoss("文件事件队列溢出"); return; }
                if(created || !pending.ContainsKey(path))pending[path]=created;
            }
        }
        public void Seed(Snapshot s) {
            known.Clear(); small.Clear();
            foreach(string p in s.files)if(!Ignored(p))known[p]=s.sizes[p];
        }
        // 仅由一个后台线程刷新。短时间多次写入合并为一次净变化。
        public List<Change> Flush() {
            Dictionary<string,bool> batch,changes;
            lock(gate) {
                batch=new Dictionary<string,bool>(pending,Units.CI); pending.Clear();
                changes=new Dictionary<string,bool>(trees,Units.CI); trees.Clear();
            }
            Expand(batch,changes);
            var touched=new HashSet<string>(Units.CI);
            var list=new List<Change>();
            if(known.Count>80000) { known.Clear(); small.Clear(); MarkLoss("文件基准超过内存保护上限"); }
            foreach(var kv in batch) {
                string path=kv.Key;
                long before,now=0;
                bool seen=known.TryGetValue(path,out before);
                try {
                    var file=new FileInfo(path);
                    if(file.Exists && (file.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0) continue;
                    now=file.Length;
                    if(!seen || Math.Abs(now-before)>=Units.MB) known[path]=now;
                } catch(FileNotFoundException) { known.Remove(path); }
                catch(DirectoryNotFoundException) { known.Remove(path); }
                catch(UnauthorizedAccessException) { continue; }
                catch(IOException) { continue; }
                catch(ArgumentException) { continue; }
                catch(NotSupportedException) { continue; }
                bool unknown=!seen && !kv.Value;
                long diff=unknown?0:now-before;
                string parent=Units.Parent(path);
                Dictionary<string,long> parts;
                if(small.TryGetValue(parent,out parts)) {
                    parts.Remove(path);
                    if(parts.Count==0)small.Remove(parent);
                }
                if((unknown?now:Math.Abs(diff))<Units.MB) {
                    if(!seen && kv.Value && now!=0)known[path]=0;
                    if(diff!=0) {
                        if(!small.TryGetValue(parent,out parts))small[parent]=parts=new Dictionary<string,long>(Units.CI);
                        parts[path]=diff; touched.Add(parent);
                        // 删除也要保留原始大小，直到本组过账或同名文件重建。
                        known[path]=before;
                    }
                    continue;
                }
                list.Add(new Change {time=DateTime.Now,path=path,delta=diff,size=now,
                    kind=unknown?"首次观测":now==0?"移除或清空":!seen?"新增或移入":diff>0?"增长":"缩小"});
            }
            // 同目录按尚未入账的差值合并。过账后同步基准，后续增长只记差额。
            foreach(string dir in touched) {
                Dictionary<string,long> parts;
                if(!small.TryGetValue(dir,out parts))continue;
                long net=parts.Values.Sum();
                if(Math.Abs(net)<Units.MB)continue;
                foreach(var p in parts) {
                    known[p.Key]+=p.Value;
                    if(known[p.Key]==0)known.Remove(p.Key);
                }
                small.Remove(dir);
                list.Add(new Change{time=DateTime.Now,path=dir,kind="目录小额合计",delta=net,size=0});
            }
            if(list.Count>0) {
                string f=Path.Combine(folder,"activity.tsv");
                if(File.Exists(f) && new FileInfo(f).Length>8*Units.MB) {
                    string old=Path.Combine(folder,"activity_old.tsv");
                    if(File.Exists(old)) File.Delete(old);
                    File.Move(f,old);
                }
                using(var w=new StreamWriter(f,true,Encoding.UTF8))
                    foreach(var c in list) w.WriteLine("{0:yyyy-MM-ddTHH:mm:ss.fff}\t{1}\t{2}\t{3}\t{4}",c.time,c.kind,c.delta,c.size,c.path);
            }
            return list;
        }
        public IEnumerable<Change> History() {
            var q=new Queue<Change>();
            foreach(string name in new[]{"activity_old.tsv","activity.tsv"}) {
                string f=Path.Combine(folder,name);
                if(!File.Exists(f)) continue;
                foreach(string line in File.ReadLines(f)) {
                    string[] a=line.Split('\t'); long delta,size; DateTime t;
                    if(a.Length!=5 || !DateTime.TryParse(a[0],out t) || !long.TryParse(a[2],out delta) || !long.TryParse(a[3],out size)) continue;
                    if(Managed(a[4]))continue;
                    q.Enqueue(new Change {time=t,kind=a[1],delta=delta,size=size,path=a[4]});
                    if(q.Count>2000) q.Dequeue();
                }
            }
            return q.Reverse();
        }
        public void Dispose() { if(dirs!=null){dirs.Dispose();dirs=null;} if(watcher!=null) { watcher.Dispose(); watcher=null; } }
    }
}
