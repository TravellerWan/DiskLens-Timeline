using System;
using System.IO;
using System.Threading;
using System.Linq;
namespace DiskLens {
    class Checks {
        static void Check(bool value,string name) { if(!value) throw new Exception(name); Console.WriteLine("PASS "+name); }
        static void CleanupChecks(DirectoryInfo test) {
            var root=test.CreateSubdirectory("clean");
            string folder=root.CreateSubdirectory("Temp").FullName;
            string target=Path.Combine(folder,"示例.tmp");
            string busy=Path.Combine(folder,"busy.tmp"), changed=Path.Combine(folder,"changed.tmp");
            string replaced=Path.Combine(folder,"replaced.tmp");
            string install=Path.Combine(folder,"setup.exe");
            string sub=root.CreateSubdirectory(@"Temp\installer").FullName;
            string recent=Path.Combine(folder,"recent.tmp");
            string protect=Path.Combine(folder,"protect.tmp");
            DateTime past=DateTime.UtcNow.AddDays(-20);
            foreach(var name in new[]{target,busy,changed,replaced,install,Path.Combine(sub,"other.tmp"),protect}) {
                File.WriteAllText(name,new String('x',8192));
                File.SetCreationTimeUtc(name,past);File.SetLastWriteTimeUtc(name,past);
            }
            File.WriteAllText(recent,new String('x',8192));
            File.SetAttributes(protect,FileAttributes.ReadOnly);
            var nv=root.CreateSubdirectory(@"NVIDIA\DXCache").FullName;
            string shader=Path.Combine(nv,"0123456789abcdef.nvph");
            File.WriteAllText(shader,new String('x',8192));
            File.SetCreationTimeUtc(shader,past);File.SetLastWriteTimeUtc(shader,past);
            var engine=new Cleanup(root.FullName,true);
            try {
                var plan=engine.Scan(()=>false);
                Check(plan.Count==5 && plan.All(x=>new[]{target,busy,changed,replaced,shader}.Contains(x.path)),"scope, age, protected files, no recursion");
                var chosen=plan.Single(x=>x.path==target);
                Check(engine.Remove(chosen,null)!=null && engine.Remove(chosen,"是")!=null && File.Exists(target)
                    && !Cleanup.Approved("清理",0),"cancel, invalid confirmation or empty selection");
                using(var h=File.Open(busy,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    Check(engine.Remove(plan.Single(x=>x.path==busy),"清理")!=null,"in-use file skipped");
                File.AppendAllText(changed,"x");
                Check(engine.Remove(plan.Single(x=>x.path==changed),"清理")!=null && File.Exists(changed),"resized file skipped");
                File.Move(replaced,replaced+".old");
                File.WriteAllText(replaced,new String('y',8192));
                File.SetCreationTimeUtc(replaced,past);File.SetLastWriteTimeUtc(replaced,past);
                Check(engine.Remove(plan.Single(x=>x.path==replaced),"清理")!=null && File.Exists(replaced),"replaced file skipped even with same times and size");
                Check(engine.Remove(new CleanupItem{path=install},"清理")!=null,"outside plan blocked");
                string result=engine.Remove(chosen,"清理");
                Check(result==null && !File.Exists(target) && File.Exists(install) && File.Exists(shader) && File.Exists(busy) && File.Exists(recent),"only confirmed fixture removed "+result);
                Check(engine.Remove(chosen,"清理")!=null && engine.Scan(()=>true).Count==0,"no replay or cancelled plan");
            } finally { File.SetAttributes(protect,FileAttributes.Normal); }
            var a=new Snapshot{time=DateTime.Now,used=100,total=1024};
            var b=new Snapshot{time=a.time.AddMinutes(1),used=125,total=1024};
            foreach(var snap in new[]{a,b}) {
                snap.sizes[@"C:\"]=snap==a?90:110;
                snap.sizes[@"C:\folder"]=snap==a?30:38;
                snap.sizes[@"C:\pagefile.sys"]=snap==a?50:62;
                snap.files.Add(@"C:\pagefile.sys");
            }
            var diff=SpaceLedger.Compare(a,b);
            Check(diff.known==20 && diff.used==25 && diff.rows.Count==2 && diff.rows.Single(x=>x.path.EndsWith(".sys")).net==12,"same period ledger avoids double counting");
            try {SpaceLedger.Compare(b,a); throw new Exception("reversed");}catch(InvalidDataException){}
        }
        static void Main(string[] args) {
            var test=Directory.CreateDirectory(Path.Combine(Directory.GetCurrentDirectory(),"build",Guid.NewGuid().ToString("N")));
            try {
                CleanupChecks(test);
                string root=test.CreateSubdirectory("fixture").FullName;
                string sub=Directory.CreateDirectory(Path.Combine(root,"中文")).FullName;
                string file=Path.Combine(sub,"demo.bin");
                File.WriteAllText(Path.Combine(root,"a.txt"),"123");
                using(var f=File.Create(file)) f.SetLength(10*Units.MB);
                var now=DateTime.Now;
                Check(!Units.Due(now,now.AddHours(-23),DateTime.MinValue,false) &&
                      Units.Due(now,now.AddDays(-1),DateTime.MinValue,false) &&
                      !Units.Due(now,now.AddDays(-2),DateTime.MinValue,true),"daily and manual schedule");
                using(var journal=new Journal(root,test.FullName)) {
                    journal.MarkLoss("文件事件队列溢出"); journal.MarkLoss("文件事件队列溢出");
                    journal.MarkLoss("新目录读取失败");
                    var loss=journal.DrainLoss();
                    Check(loss!=null && loss.count==3 && loss.reasons.Contains("文件事件队列溢出×2") &&
                          loss.reasons.Contains("新目录读取失败×1") && journal.LossCount("文件事件队列溢出")==2 &&
                          journal.DrainLoss()==null,"loss reasons aggregate without losing lifetime counts");
                }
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
                Check(measured.paged>0 && measured.nonpaged>0 && Reading.Decode(measured.Encode()).nonpaged==measured.nonpaged,"live kernel pools and roundtrip");
                var legacy=Reading.Decode(String.Join("\t",measured.Encode().Split('\t').Take(14)));
                Check(legacy!=null && legacy.paged==-1 && legacy.nonpaged==-1,"old rows preserve missing pool metrics");
                var change=Reading.Decode(measured.Encode());change.paged+=128*Units.MB;
                Check(SystemTrace.Reason(measured,change,false)=="内核池变化","pool threshold");
                string area=test.CreateSubdirectory("replay").FullName;
                var repo=new Reports(area);
                File.WriteAllText(Path.Combine(area,"activity.tsv"),now.ToString("O")+"\t缩小\t-3221225472\t10737418240\tC:\\pagefile.sys\r\n");
                Check(repo.Analyze(now.AddMinutes(-1),now.AddMinutes(1),now.AddMinutes(1),0,null).known==0,"stale historical paging event excluded without endpoints");
                var left=new Reading{when=now.AddMinutes(-1),page=12*gb};
                var right=new Reading{when=now.AddMinutes(1),page=12*gb-4096};
                new SystemTrace(area).Save(left);
                Check(repo.Analyze(left.when,right.when,right.when,4096,right).known==-4096,"system endpoints override stale 3 GiB notification");
                var log=new CapacityLog(Path.Combine(area,"capacity.csv"));
                log.Observe(now,30*gb,80*gb);log.Observe(now.AddSeconds(2),27*gb,80*gb);
                log.Observe(now.AddSeconds(4),38*gb,80*gb);log.Observe(now.AddSeconds(6),30*gb,80*gb);
                Check(log.Flush().Select(x=>x.used).SequenceEqual(new[]{27*gb,38*gb,30*gb}) && log.Flush().Count==0,"retain both extrema and last in time order");
                var savedTrace=new SystemTrace(area);
                savedTrace.Save(new Reading{when=now.AddSeconds(5),reason="容量事件",free=40*gb});
                var timeline=repo.Series(now,now.AddSeconds(10));
                Check(timeline.Count==4 && timeline[2].used==40*gb,"recover historical system low");
                var burstRows=new[]{new Change{path=dump,time=now,delta=4*gb,size=4*gb},
                    new Change{path=dump+"2",time=now.AddSeconds(1),delta=3*gb,size=3*gb},
                    new Change{path=dump,time=now.AddSeconds(5),delta=-4*gb},
                    new Change{path=dump+"2",time=now.AddSeconds(6),delta=-3*gb},
                    new Change{path=dump+"3",time=now.AddSeconds(10),delta=2*gb,size=2*gb},
                    new Change{path=dump+"3",time=now.AddSeconds(15),delta=-2*gb}};
                var incidents=Analysis.Build(burstRows,now.AddSeconds(-1),now.AddMinutes(2),0).Incidents(timeline);
                Check(incidents.Count==1 && incidents[0].events==3 && incidents[0].peak==7*gb && incidents[0].net==0,"group related dumps without summing nonoverlapping peaks");
                Check(Analysis.Classify(@"C:\Temp\quark-agent\pip\file")=="夸克 AI" &&
                    Analysis.Classify(@"C:\Temp\360UnPackTmp64\a")=="360" && Analysis.Classify(@"C:\Documents\LCEDA-Pro\a")=="嘉立创 EDA","specific apps before generic temp");
                var seed=new Snapshot{time=now.AddHours(-20)};
                seed.files.Add(@"C:\pagefile.sys");seed.sizes[@"C:\pagefile.sys"]=15*gb;
                seed.sizes[root]=100;seed.sizes[sub]=100;seed.Save(area);
                var end=new Snapshot{time=now.AddHours(-1)};
                end.sizes[root]=200;end.sizes[sub]=200;end.Save(area);
                var rank=repo.Compare(now.AddDays(-1),now);
                Check(rank.folders.Single().path==sub && rank.known==100,"snapshot ranking counts a child once");
                Check(rank.groups.Sum(r=>r.net)==rank.known && rank.groups.Count==1,"signed application totals agree with folder changes");
                using(var j=new Journal(root,area)) {
                    j.Seed(seed);
                    var field=typeof(Journal).GetField("known",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
                    Check(!((System.Collections.IDictionary)field.GetValue(j)).Contains(@"C:\pagefile.sys"),"no obsolete page baseline");
                    j.Start();
                    string src=test.CreateSubdirectory("incoming").FullName;
                    var nested=Directory.CreateDirectory(Path.Combine(src,"nested")).FullName;
                    using(var z=File.Create(Path.Combine(nested,"big.dat")))z.SetLength(3*Units.MB);
                    for(int k=0;k<6;k++)using(var z=File.Create(Path.Combine(nested,k+".bin")))z.SetLength(200000);
                    string target=Path.Combine(root,"moved");
                    Directory.Move(src,target);Thread.Sleep(900);
                    var added=j.Flush();
                    Check(added.Any(c=>c.path.EndsWith("big.dat") && c.delta==3*Units.MB),"directory move finds nested file");
                    var aggregate=Analysis.Build(added,now.AddHours(-1),DateTime.Now.AddSeconds(1),0);
                    Check(aggregate.known==3*Units.MB+1200000 && aggregate.folders.Single().path==Path.Combine(target,"nested") && aggregate.files.Count==1,"batch small files once in correct folder");
                    Directory.Move(target,src);Thread.Sleep(900);
                    Check(j.Flush().Sum(x=>x.delta)==-aggregate.known,"move out reverses recorded subtree");
                }
            } finally { test.Delete(true); }
        }
    }
}
