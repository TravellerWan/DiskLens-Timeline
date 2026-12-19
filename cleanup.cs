using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.RegularExpressions;

namespace DiskLens {
    // 同期快照对账。目录只计直属文件，系统文件从根目录扣回，避免重复。
    internal sealed class SpaceLedger {
        public long used,known;
        public int missed;
        public DateTime start,end;
        public readonly List<ActivityRow> rows=new List<ActivityRow>();
        public static SpaceLedger Compare(Snapshot a,Snapshot b) {
            if(a.time>=b.time || a.total!=b.total) throw new InvalidDataException("请选择同一容量下时间先后的两份快照");
            var result=new SpaceLedger{start=a.time,end=b.time,used=b.used-a.used,missed=a.skipped+b.skipped};
            var x=a.Direct(); var y=b.Direct();
            const string root=@"C:\";
            foreach(string name in new[]{"pagefile.sys","hiberfil.sys","swapfile.sys"}) {
                var path=root+name;
                if(!a.files.Contains(path) || !b.files.Contains(path) || !x.ContainsKey(root) || !y.ContainsKey(root)) continue;
                x[root]-=a.sizes[path]; y[root]-=b.sizes[path];
                result.Add(path,"系统文件",a.sizes[path],b.sizes[path]);
            }
            foreach(string dir in x.Keys.Union(y.Keys,Units.CI)) {
                long old,now; x.TryGetValue(dir,out old); y.TryGetValue(dir,out now);
                if(old!=now) result.Add(dir,Analysis.Classify(dir.TrimEnd('\\')+"\\"),old,now);
            }
            return result;
        }
        void Add(string path,string category,long before,long after) {
            known+=after-before;
            rows.Add(new ActivityRow{path=path,category=category,latest=after,net=after-before});
        }
    }

    internal sealed class CleanupItem {
        public string path,kind;
        public long length,allocated;
        public DateTime written;
        public uint volume;
        public ulong id,created;
        public bool Matches(CleanupItem other) {
            return other!=null && other.path==path && kind==other.kind && length==other.length &&
                written==other.written && volume==other.volume && id==other.id && created==other.created &&
                allocated==other.allocated;
        }
    }

    internal sealed class Cleanup {
        // 规则只作用于固定目录的直属文件。禁止从历史记录、外部路径或自定义脚本生成删除请求。
        sealed class Rule {
            public string folder,kind;
            public Regex pattern;
            public int days;
        }
        readonly List<Rule> rules=new List<Rule>();
        readonly string app=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\')+"\\";
        readonly HashSet<CleanupItem> offered=new HashSet<CleanupItem>();
        public int skipped;
        public bool truncated;
        public Cleanup():this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),false) {}
        internal Cleanup(string local,bool fixture) {
            if(String.IsNullOrWhiteSpace(local) || (!fixture && !local.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase))) return;
            local=Path.GetFullPath(local);
            if(!fixture && Units.CI.Equals(app,@"C:\")) app=Units.Home+"\\";
            if(fixture) {
                if(!local.StartsWith(app,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("测试目录必须位于构建目录内");
                app=Path.Combine(local,"protected")+"\\";
            }
            Action<string,string,string,int> add=(folder,kind,pattern,days)=>rules.Add(new Rule{
                folder=Path.Combine(local,folder),kind=kind,days=days,
                pattern=new Regex(pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)});
            add("Temp","临时文件 · 14 天",@"^.+\.tmp\z",14);
            add("CrashDumps","故障转储 · 14 天",@"^.+\.exe\.[0-9]+\.dmp\z",14);
            add("D3DSCache","着色器缓存 · 7 天",@"^.+\.(bin|idx)\z",7);
            add(@"NVIDIA\DXCache","NVIDIA 缓存 · 5 天",@"^[a-f0-9]{16}\.nvph\z",5);
            add(@"Steam\htmlcache\Default\Cache\Cache_Data","Steam 缓存 · 7 天",@"^f_[a-f0-9]{6,8}\z",7);
            if(!fixture) {
                string docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if(docs.StartsWith(@"C:\",StringComparison.OrdinalIgnoreCase))
                    add(Path.Combine(docs,@"LCEDA-Pro\logs\debug"),"EDA 日志 · 7 天",@"^20[0-9]{6}\.log\z",7);
            }
            foreach(var pair in new[]{new[]{"Chrome",@"Google\Chrome"},new[]{"Edge",@"Microsoft\Edge"},new[]{"夸克","Quark"}})
                add(pair[1]+@"\User Data\Default\Cache\Cache_Data",pair[0]+" 缓存 · 7 天",@"^f_[a-f0-9]{6,8}\z",7);
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Info {
            public uint attrs,creationLow,creationHigh,accessLow,accessHigh,writeLow,writeHigh,volume,high,low,links,idHigh,idLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info data);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h,int type,ref byte data,uint size);
        static ulong Join(uint high,uint low) {return ((ulong)high<<32)|low;}
        // 从卷根逐级固定目录，禁止重解析点和父目录在复核期间被替换。
        sealed class Pinned:IDisposable {
            readonly List<SafeFileHandle> dirs=new List<SafeFileHandle>();
            public void Open(string folder) {
                string path=Path.GetPathRoot(folder);
                foreach(string part in folder.Substring(path.Length).Split('\\')) {
                    path=Path.Combine(path,part);
                    var h=CreateFileW(path,128,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                    dirs.Add(h);
                    Info info;
                    if(h.IsInvalid || !GetFileInformationByHandle(h,out info) || (info.attrs & 0x410)!=16)
                        throw new IOException("目录不可访问或为链接");
                }
            }
            public void Dispose() { foreach(var h in dirs) h.Dispose(); }
        }
        static bool Valid(Rule rule,string path) {
            return path.Length<260 && path==Path.GetFullPath(path) && Path.GetDirectoryName(path)==rule.folder &&
                Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars())<0 && rule.pattern.IsMatch(Path.GetFileName(path));
        }
        CleanupItem Inspect(Rule rule,string path,SafeFileHandle h,long allocation) {
            Info i;
            if(h.IsInvalid || !GetFileInformationByHandle(h,out i) || i.links!=1 ||
               (i.attrs & (uint)(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.ReadOnly|
               FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline|FileAttributes.Encrypted))!=0 ||
               path.StartsWith(app,StringComparison.OrdinalIgnoreCase)) return null;
            var time=DateTime.FromFileTimeUtc((long)Join(i.writeHigh,i.writeLow));
            var created=Join(i.creationHigh,i.creationLow);
            var cutoff=DateTime.UtcNow.AddDays(-rule.days);
            if(time>cutoff || DateTime.FromFileTimeUtc((long)created)>cutoff || allocation<=0) return null;
            return new CleanupItem{path=path,kind=rule.kind,length=(long)Join(i.high,i.low),allocated=allocation,
                written=time,volume=i.volume,id=Join(i.idHigh,i.idLow),created=created};
        }
        public List<CleanupItem> Scan(Func<bool> cancel) {
            offered.Clear(); var result=new List<CleanupItem>(); skipped=0; truncated=false;
            foreach(var rule in rules) {
                if(!Directory.Exists(rule.folder))continue;
                try {
                    using(var dirs=new Pinned()) {
                        dirs.Open(rule.folder);
                        int count=0;
                        foreach(var file in new DirectoryInfo(rule.folder).EnumerateFiles()) {
                            if(cancel())return new List<CleanupItem>();
                            if(++count>20000 || result.Count>=3000){truncated=true;break;}
                            try {
                                var path=file.FullName;
                                if(!Valid(rule,path) || file.Length==0 || file.LastWriteTimeUtc>DateTime.UtcNow.AddDays(-rule.days))continue;
                                using(var h=CreateFileW(path,128,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero)) {
                                    var item=Inspect(rule,path,h,Allocation.Get(path)??0);
                                    if(item!=null)result.Add(item); else skipped++;
                                }
                            } catch(Exception) {skipped++;}
                        }
                    }
                } catch(Exception) {skipped++;}
            }
            offered.UnionWith(result);
            return result.OrderByDescending(x=>x.allocated).ToList();
        }
        // 仅允许本次扫描对象。审核后用同一独占句柄核对身份并标记删除，失败不回退到按路径删除。
        public static bool Approved(string text,int count) { return count>0 && text=="清理"; }
        public string Remove(CleanupItem item,string confirmation) {
            if(!Approved(confirmation,1))return "未确认";
            if(!offered.Remove(item))return "请重新检查";
            try {
                var rule=rules.FirstOrDefault(r=>Valid(r,item.path));
                if(rule==null)return "不在范围内";
                using(var dirs=new Pinned()) {
                    dirs.Open(rule.folder);
                    long bytes=Allocation.Get(item.path)??0;
                    using(var h=CreateFileW(item.path,0x10000|0x80|1,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero)) {
                        if(h.IsInvalid)return "文件占用、无权限或已移除";
                        if(!item.Matches(Inspect(rule,item.path,h,bytes)))return "文件已变化或受保护";
                        byte remove=1;
                        if(!SetFileInformationByHandle(h,4,ref remove,1))return "系统拒绝删除";
                    }
                }
                return null;
            } catch(Exception ex) {return ex.Message;}
        }
    }
}
