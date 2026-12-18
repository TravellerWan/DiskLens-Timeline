using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml;

namespace DiskLens {
    internal class Reading {
        public DateTime when;
        public long paged=-1,nonpaged=-1;
        public long free=-1, page=-1, hiber=-1, reserve=-1, storage=-1, ram=-1, physical=-1, commit=-1, limit=-1;
        public string reason="", top="", shadow="", restore="";
        public static string Show(long value) { return value<0?"不可用":Units.Size(value); }
        public static long? Diff(long old,long now) { return old<0 || now<0?(long?)null:now-old; }
        public static string Change(long old,long now) {
            long? d=Diff(old,now); return d.HasValue?Units.Delta(d.Value):"—";
        }
        public string Encode() {
            return String.Join("\t",new object[]{when.ToString("O"),free,page,hiber,reserve,storage,ram,physical,commit,limit,reason,top,shadow,restore,paged,nonpaged});
        }
        public static Reading Decode(string line) {
            var a=line.Split('\t'); DateTime t;
            if((a.Length!=14 && a.Length!=16) || !DateTime.TryParse(a[0],out t)) return null;
            long[] n=new long[10];
            for(int i=1;i<=9;i++) if(!long.TryParse(a[i],out n[i])) return null;
            long paged=-1,nonpaged=-1;
            if(a.Length==16 && (!long.TryParse(a[14],out paged) || !long.TryParse(a[15],out nonpaged)))return null;
            return new Reading{when=t,paged=paged,nonpaged=nonpaged,free=n[1],page=n[2],hiber=n[3],reserve=n[4],storage=n[5],ram=n[6],
                physical=n[7],commit=n[8],limit=n[9],reason=a[10],top=a[11],shadow=a[12],restore=a[13]};
        }
    }
    internal sealed class SystemTrace {
        [StructLayout(LayoutKind.Sequential)]
        struct DiskInfo {
            public long total,available,pool,callerTotal,callerFree,callerPool,used,reserved,storage,committed,poolAvailable;
            public uint sectors,bytes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Perf {
            public uint size;
            public UIntPtr total,limit,peak,ram,avail,cache,kernel,paged,nonpaged,pageSize;
            public uint handles,processes,threads;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetDiskSpaceInformationW(string path,out DiskInfo info);
        [DllImport("psapi.dll")] static extern bool GetPerformanceInfo(out Perf info,uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool GetVolumeNameForVolumeMountPointW(string path,StringBuilder name,int size);
        readonly string home;
        readonly object gate=new object();
        Reading last;
        DateTime nextSlow=DateTime.MinValue;
        string shadow="查询中",restore="查询中";
        bool slow;
        static bool unsupported;
        public SystemTrace(string data) { home=data; }
        static long FileSize(string path) {
            try { return new FileInfo(path).Length; }
            catch(FileNotFoundException) { return 0; }
            catch(Exception) { return -1; }
        }
        public static Reading Measure(DateTime when,long free) {
            var v=new Reading{when=when,free=free,page=FileSize(@"C:\pagefile.sys"),hiber=FileSize(@"C:\hiberfil.sys")};
            if(!unsupported) {
                try {
                    DiskInfo d;
                    if(GetDiskSpaceInformationW(@"C:\",out d)==0) {
                        long cluster=(long)d.sectors*d.bytes;
                        v.reserve=d.reserved*cluster; v.storage=d.storage*cluster;
                    }
                } catch(EntryPointNotFoundException) { unsupported=true; }
            }
            Perf p;
            if(GetPerformanceInfo(out p,(uint)Marshal.SizeOf(typeof(Perf)))) {
                long unit=(long)p.pageSize.ToUInt64();
                v.physical=unit*(long)p.ram.ToUInt64(); v.ram=v.physical-unit*(long)p.avail.ToUInt64();
                v.paged=unit*(long)p.paged.ToUInt64(); v.nonpaged=unit*(long)p.nonpaged.ToUInt64();
                v.commit=unit*(long)p.total.ToUInt64(); v.limit=unit*(long)p.limit.ToUInt64();
            }
            return v;
        }
        static string Top() {
            var rows=new List<KeyValuePair<string,long>>();
            foreach(var p in Process.GetProcesses()) {
                using(p) {
                    try {
                        long n=p.PrivateMemorySize64;
                        if(n>0) rows.Add(new KeyValuePair<string,long>(p.ProcessName.Replace('|','_').Replace('\t',' ')+" ("+p.Id+")",n));
                    } catch(Exception) { }
                }
            }
            return String.Join("|",rows.OrderByDescending(kv=>kv.Value).Take(5).Select(kv=>kv.Key+"   "+Units.Size(kv.Value)));
        }
        static string Problem(Exception e) {
            var w=e as ManagementException;
            return e is UnauthorizedAccessException || (w!=null && w.ErrorCode==ManagementStatus.AccessDenied)?"权限不足":"查询失败";
        }
        static string Shadows() {
            var id=new StringBuilder(260);
            if(!GetVolumeNameForVolumeMountPointW(@"C:\",id,id.Capacity))return "卷标识不可用";
            string guid=id.ToString().Split('{').Last().Split('}')[0];
            long used=0; int count=0;
            using(var q=new ManagementObjectSearcher(@"root\cimv2","SELECT DiffVolume,UsedSpace FROM Win32_ShadowStorage"))
            using(var entries=q.Get()) {
                foreach(ManagementObject row in entries) using(row) {
                    if(Convert.ToString(row["DiffVolume"]).IndexOf(guid,StringComparison.OrdinalIgnoreCase)<0)continue;
                    if(row["UsedSpace"]==null) return "无容量数据";
                    used+=Convert.ToInt64(row["UsedSpace"]); count++;
                }
            }
            return count==0?"无记录":Units.Size(used);
        }
        static string Restore() {
            int count=0; DateTime latest=DateTime.MinValue;
            using(var q=new ManagementObjectSearcher(@"root\default","SELECT SequenceNumber,CreationTime FROM SystemRestore"))
            using(var entries=q.Get()) {
                foreach(ManagementObject row in entries) using(row) {
                    count++;
                    if(row["CreationTime"]==null)continue;
                    var stamp=ManagementDateTimeConverter.ToDateTime(row["CreationTime"].ToString());
                    if(stamp>latest) latest=stamp;
                }
            }
            return count==0?"无记录":count+" 个"+(latest==DateTime.MinValue?"":" · 最近 "+latest.ToString("MM-dd HH:mm"));
        }
        public void RefreshSlow() {
            if(DateTime.Now<nextSlow || slow)return;
            slow=true; nextSlow=DateTime.Now.AddMinutes(30);
            ThreadPool.QueueUserWorkItem(o=>{
                string a,b;
                try { a=Shadows(); } catch(Exception e) { a=Problem(e); }
                try { b=Restore(); } catch(Exception e) { b=Problem(e); }
                lock(gate) { shadow=a; restore=b; slow=false; }
            });
        }
        public void Status(Reading r) { lock(gate) { r.shadow=shadow; r.restore=restore; } }
        public static string Reason(Reading a,Reading b,bool force) {
            if(a==null)return "启动";
            if(a.page!=b.page || a.hiber!=b.hiber) return "系统文件变化";
            if(Math.Abs(a.reserve-b.reserve)>=64*Units.MB) return "保留空间变化";
            if((a.paged>=0 && b.paged>=0 && Math.Abs(a.paged-b.paged)>=128*Units.MB) ||
               (a.nonpaged>=0 && b.nonpaged>=0 && Math.Abs(a.nonpaged-b.nonpaged)>=128*Units.MB))return "内核池变化";
            if(force)return "容量事件";
            if(a.limit>0 && b.limit>0 && a.commit*1.0/a.limit<0.9 && b.commit*1.0/b.limit>=0.9)return "提交量达 90%";
            if(b.when-a.when>=TimeSpan.FromMinutes(1))return "定时";
            return "";
        }
        public Reading Tick(DateTime now,long free,bool force) {
            RefreshSlow();
            var v=Measure(now,free);
            Status(v);
            v.reason=Reason(last,v,force);
            if(v.reason=="")return v;
            try { v.top=Top(); } catch(Exception e) { Units.Error(e); }
            Save(v); last=v;
            return v;
        }
        public void Save(Reading v) {
            string file=Path.Combine(home,"system.tsv");
            string old=Path.Combine(home,"system_old.tsv");
            if(File.Exists(file) && new FileInfo(file).Length>=9*Units.MB) {
                if(File.Exists(old))File.Replace(file,old,null); else File.Move(file,old);
            }
            File.AppendAllText(file,v.Encode()+Environment.NewLine,Encoding.UTF8);
        }
        public static IEnumerable<Reading> Load(string data,DateTime from,DateTime to) {
            foreach(var name in new[]{"system_old.tsv","system.tsv"}) {
                foreach(string line in Reports.Lines(Path.Combine(data,name))) {
                    var v=Reading.Decode(line);
                    if(v!=null && v.when>=from && v.when<=to)yield return v;
                }
            }
        }
        public static Reading Near(string data,DateTime time) {
            Reading best=null; double distance=76;
            foreach(var v in Load(data,time.AddSeconds(-75),time.AddSeconds(75))) {
                double d=Math.Abs((time-v.when).TotalSeconds);
                if(d<distance) { best=v; distance=d; }
            }
            return best;
        }
        // 用区间端点覆盖同名文件通知，避免把系统变化计算两次。
        public static IEnumerable<Change> Merge(IEnumerable<Change> events,Reading start,Reading end,DateTime at) {
            if(start==null || end==null || end.when<=start.when) return events;
            var sizes=new Dictionary<string,long>(Units.CI);
            var delta=new Dictionary<string,long>(Units.CI);
            Action<string,long,long> add=(path,a,b)=>{
                if(a<0 || b<0)return;
                sizes[path]=b; delta[path]=b-a;
            };
            add(@"C:\pagefile.sys",start.page,end.page);
            add(@"C:\hiberfil.sys",start.hiber,end.hiber);
            add("NTFS 保留空间",start.reserve,end.reserve);
            return events.Where(c=>!sizes.ContainsKey(c.path)).Concat(delta.Where(k=>k.Value!=0)
                .Select(k=>new Change{time=at,kind="系统采样",path=k.Key,delta=k.Value,size=sizes[k.Key]}));
        }
    }
    internal class NtfsWindow {
        public DateTime start,end;
        public long min,max,rmin,rmax,page;
        public static List<NtfsWindow> Read() {
            var result=new List<NtfsWindow>();
            var query=new EventLogQuery("Microsoft-Windows-Ntfs/Operational",PathType.LogName,
                "*[System[(EventID=142) and TimeCreated[timediff(@SystemTime) <= 604800000]]] and *[EventData[Data[@Name='VolumeName']='C:']]");
            query.ReverseDirection=true;
            using(var reader=new EventLogReader(query)) {
                while(result.Count<200) {
                    using(var evt=reader.ReadEvent()) {
                        if(evt==null)break;
                        var xml=new XmlDocument(); xml.XmlResolver=null; xml.LoadXml(evt.ToXml());
                        var d=new Dictionary<string,long>();
                        foreach(XmlElement node in xml.GetElementsByTagName("Data")) {
                            long n; if(long.TryParse(node.InnerText,out n))d[node.GetAttribute("Name")]=n;
                        }
                        if(!evt.TimeCreated.HasValue || !new[]{"ElapsedSeconds","AvailableClustersMin","AvailableClustersMax","ClusterSize","ReservedClustersMin","ReservedClustersMax","PageFileSizeInBytes"}.All(d.ContainsKey))continue;
                        long unit=d["ClusterSize"]; var t=evt.TimeCreated.Value;
                        result.Add(new NtfsWindow{end=t,start=t.AddSeconds(-d["ElapsedSeconds"]),min=d["AvailableClustersMin"]*unit,
                            max=d["AvailableClustersMax"]*unit,rmin=d["ReservedClustersMin"]*unit,rmax=d["ReservedClustersMax"]*unit,page=d["PageFileSizeInBytes"]});
                    }
                }
            }
            return result;
        }
    }
}
