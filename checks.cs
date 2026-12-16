using System;
using System.IO;
using System.Threading;
using System.Linq;
namespace DiskLens {
    class Checks {
        static void Check(bool value,string name) { if(!value) throw new Exception(name); Console.WriteLine("PASS "+name); }
        static void Main(string[] args) {
            var test=Directory.CreateDirectory(Path.Combine(Directory.GetCurrentDirectory(),"build",Guid.NewGuid().ToString("N")));
            try {
                string root=test.CreateSubdirectory("fixture").FullName;
                string sub=Directory.CreateDirectory(Path.Combine(root,"中文")).FullName;
                string file=Path.Combine(sub,"demo.bin");
                File.WriteAllText(Path.Combine(root,"a.txt"),"123");
                using(var f=File.Create(file)) f.SetLength(10*Units.MB);
                var now=DateTime.Now;
                Check(!Units.Due(now,now.AddHours(-23),DateTime.MinValue,false) &&
                      Units.Due(now,now.AddDays(-1),DateTime.MinValue,false) &&
                      !Units.Due(now,now.AddDays(-2),DateTime.MinValue,true),"daily and manual schedule");
                var trigger=new SpaceTrigger(test.FullName,20*Units.GB,now.AddDays(-1));
                long gb=Units.GB;
                Check(trigger.Sample(now,21*gb,50*gb)==0 && trigger.Sample(now,23*gb-1,50*gb)==0 && !trigger.Take(false),"below 3 GiB");
                Check(trigger.Sample(now,23*gb,50*gb)==3*gb && trigger.Take(false) && !trigger.Take(false),"at 3 GiB and no duplicates");
                Check(trigger.Sample(now,23*gb,50*gb)==0 && trigger.Sample(now,19*gb,50*gb)==-4*gb,"decrease");
                Check(!trigger.Take(true) && trigger.Sample(now,22*gb,50*gb)==3*gb && trigger.Take(false) && !trigger.Take(false),"merge scans but log every event");
                var resumed=new SpaceTrigger(test.FullName,21*gb,now.AddSeconds(1));
                Check(!resumed.pending && resumed.Sample(now,24*gb,50*gb)==0 && resumed.Sample(now,25*gb,50*gb)==3*gb,"restart anchor");
                Check(File.ReadAllLines(Path.Combine(test.FullName,"space_events.csv")).Length==5,"CSV events persisted");
                Check(new SpaceTrigger(test.FullName,21*gb,now.AddHours(-1)).Take(false),"restore pending scan");
                var burst=new Burst();
                Check(burst.Sample(now,gb)==null && burst.Sample(now.AddSeconds(45),gb+499*Units.MB)==null &&
                      burst.Sample(now.AddSeconds(46),gb+500*Units.MB)!=null && burst.Sample(now.AddMinutes(1),gb*3)==null,"burst and cooldown");
                var rows=new[]{new Change{time=now,kind="增长",path=@"C:\env\pip\cache\a",delta=3*gb,size=3*gb},
                               new Change{time=now,kind="缩小",path=@"C:\Users\demo\.codex\b",delta=-100*Units.MB}};
                var a=Analysis.Build(rows,now.AddHours(-1),now,3*gb);
                Check(a.known==3*gb-100*Units.MB && a.freed==100*Units.MB && a.groups.Count==2 && a.groups[0].path=="Python","report totals and categories");
                Check(!a.NeedsScan(false) && a.NeedsScan(true) && Analysis.Build(rows,now.AddDays(-1),now,6*gb).NeedsScan(false),"adaptive scan");
                var reports=new Reports(test.FullName);
                var reportFile=reports.Save(a,"3GiB",false);
                Check(Reports.Read(reportFile).known==a.known && reports.List().Length==1,"archived report");
                Check(Allocation.Get(file).HasValue,"allocated bytes");
                var trace=new SystemTrace(test.FullName);
                var measured=trace.Tick(now,new DriveInfo(@"C:\").TotalFreeSpace,false);
                Console.WriteLine("page {0} hiber {1} reserve {2} storage {3} RAM {4}/{5} commit {6}/{7}",measured.page,measured.hiber,measured.reserve,measured.storage,measured.ram,measured.physical,measured.commit,measured.limit);
                Check(measured.physical>measured.ram && measured.ram>0 && measured.limit>0 && measured.commit>0 && measured.top.Length>0,"live memory and process sampling");
                Check(Reading.Decode("partial")==null && Reading.Decode(measured.Encode()).top==measured.top,"read back sample and skip incomplete lines");
                var earlier=new Reading{when=now.AddMinutes(-2),page=10*gb,hiber=12*gb,reserve=4*gb};
                var later=new Reading{when=now.AddMinutes(-1),page=15*gb,hiber=11*gb,reserve=3*gb};
                Check(SystemTrace.Reason(earlier,later,false)=="系统文件变化","detect paging resize");
                var doubleEvent=new[]{new Change{time=later.when,path=@"C:\pagefile.sys",delta=5*gb,size=15*gb}};
                var adjusted=Analysis.Build(SystemTrace.Merge(doubleEvent,earlier,later,later.when),earlier.when,later.when,3*gb);
                Check(adjusted.known==3*gb && adjusted.files.Count==3 && !adjusted.NeedsScan(false),"do not double count pagefile, hiber or reservation");
                Check(SystemTrace.Merge(doubleEvent,null,later,later.when).Count()==1 && !Reading.Diff(-1,0).HasValue,"no false zero for inaccessible or incomplete data");
                trace.Save(earlier); trace.Save(later);
                Check(reports.Analyze(earlier.when,later.when,later.when,3*gb,later).known==3*gb,"system boundary integration");
                Check(SystemTrace.Near(test.FullName,now.AddHours(-1))==null,"ignore distant samples");
                var logs=NtfsWindow.Read();
                Console.WriteLine("C drive history rows: "+logs.Count);
                Check(logs.All(x=>x.min<=x.max && x.rmin<=x.rmax && x.start<=x.end),"NTFS ranges");
                var dump=@"C:\ProgramData\Microsoft\Windows\WER\ReportQueue\NonCritical_SLDWORKS.exe_abc\memory.hdmp";
                var spikes=Analysis.Build(new[]{new Change{path=dump,time=now,delta=4*gb,size=4*gb},new Change{path=dump,time=now.AddSeconds(8),delta=-4*gb,size=0}},now.AddSeconds(-1),now.AddSeconds(10),0);
                Check(spikes.known==0 && spikes.files[0].Transient && spikes.files[0].category=="SolidWorks 转储","transient dump with zero net size");
                var spikeLog=reports.Save(spikes,"500MiB",false);
                Check(Reports.Read(spikeLog).files.Single().Transient,"preserve short-lived peak in archive");
                var direct=Scanner.Inspect(root);
                Check(direct.Count==1 && direct.Values.First()==3 && Scanner.Inspect(sub)[file]==10*Units.MB,"inspect only current level");
                var s=new Scanner().Run(root);
                Check(s.sizes[root]==10*Units.MB+3 && s.files.Contains(file) && s.Direct()[root]==3,"folder totals");
                s.Save(test.FullName);
                var prev=Snapshot.Read(Snapshot.List(test.FullName)[0]);
                Check(prev.sizes[file]==10*Units.MB && prev.count==2 && prev.files.Contains(file),"snapshot roundtrip");
                using(var j=new Journal(root,test.CreateSubdirectory("history").FullName)) {
                    j.Seed(prev); j.Start();
                    using(var f=File.OpenWrite(file)) f.SetLength(14*Units.MB);
                    Thread.Sleep(1200);
                    Check(j.Flush().Any(c=>c.delta==4*Units.MB),"watch growth");
                    var cur=new Scanner().Run(root);
                    Check(cur.Direct()[sub]-prev.Direct()[sub]==4*Units.MB,"direct delta");
                    File.Delete(file);
                    Thread.Sleep(1200);
                    Check(j.Flush().Any(c=>c.delta==-14*Units.MB),"watch removal");
                    Check(j.History().Count()==2,"history reload");
                    using(var f=File.Create(file)) f.SetLength(600000);
                    Thread.Sleep(700); j.Flush();
                    using(var f=File.OpenWrite(file)) f.SetLength(1200000);
                    Thread.Sleep(700); Check(j.Flush().Any(c=>c.delta==1200000),"accumulated small writes");
                }
            } finally { test.Delete(true); }
        }
    }
}
