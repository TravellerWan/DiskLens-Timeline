"""DiskLens 资源诊断。前台独立窗口，最小化继续记录，关闭即停止。"""
import csv
import os
import queue
import threading
import time
import tkinter as tk
from datetime import datetime
from tkinter import ttk

from memory_probe import (HOME, LOG, GIB, MIB, Store, diagnostic, match_dumps,
                          read_wer, processes, read_quota, read_system, trend)

BLUE = "#2059bf"
TEAL = "#087562"
RED = "#ad3d18"
INK = "#142c49"
MUTED = "#51677f"
BG = "#eef3f8"
WHITE = "#ffffff"


def display(n, signed=False):
    if n is None:
        return "—"
    size = GIB if abs(n) >= GIB else MIB
    prefix = "+" if signed and n > 0 else ""
    return f"{prefix}{n / size:.2f} " + ("GiB" if size == GIB else "MiB")


def num(n):
    return "—" if n is None else f"{n:,}"


def fmt_time(t):
    return datetime.fromtimestamp(t).strftime("%m-%d %H:%M:%S")


def safe(value):
    if isinstance(value, str) and value.startswith(("=", "+", "-", "@", "\t", "\r")):
        return "'" + value
    return value


def export(rows, target, labels):
    temp = target.with_suffix(".tmp")
    with temp.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(labels.values())
        for row in rows:
            writer.writerow(safe(row.get(x, "")) for x in labels)
    temp.replace(target)


def read_samples(stop, output, request):
    store = Store()
    quota = read_quota()
    last_full = last_log = 0
    reports, ranking = [], []
    total = 0
    try:
        while not stop.is_set():
            try:
                now = int(time.time())
                force = request.is_set()
                request.clear()
                s = read_system()
                full = force or now - last_full >= 60
                data = processes() if full else None
                if full:
                    last_full = now
                    total = len(data)
                if force or now - last_log >= 120:
                    try:
                        reports = match_dumps(read_wer())
                        export([dict(row, when=fmt_time(row["time"])) for row in reports],
                               LOG / "reports.csv",
                               dict(when="最后报告时间", app="程序", kind="事件", guid="报告编号",
                                    count="同编号事件数", peak="hdmp峰值字节", latest="最后观测字节",
                                    stamp="观测峰值时间", end="最后观测时间", path="文件路径"))
                        last_log = now
                    except (OSError, ValueError) as exc:
                        output.put(("error", "报告读取失败 " + str(exc)))
                        last_log = now
                store.add(now, s, data)
                series = store.series(now - 3600)
                if full:
                    ranking = store.ranks(now - 3600)
                    games = store.game_sessions(now-3600)
                    for run in games:
                        run["began"] = fmt_time(run["start"])
                        run["ended"] = fmt_time(run["end"]) if run["end"] else ""
                    export(games, LOG / "game_hour.csv", dict(app="运行环境",pid="PID",began="首次采样",
                           ended="首次未采到",base="前一采样C盘可用字节",low="期间最低可用字节",
                           after="未采到五分钟后可用字节",peak="进程私有内存峰值字节"))
                    for r in ranking:
                        r["started"] = fmt_time(r["start"])
                    export(ranking, LOG / "processes.csv",
                           dict(name="进程", pid="PID", started="启动时间", active="最近采样在运行", minutes="观测分钟",
                                private="私有内存字节", private_delta="私有内存净变化字节", rss="工作集字节",
                                gdi="GDI对象", peak="GDI历史峰值", gdi_delta="GDI净变化", user="USER对象",
                                handles="句柄", handles_delta="句柄净变化", label="运行环境"))
                    export([dict(v, time=fmt_time(t)) for t, v in series], LOG / "system_hour.csv",
                           dict(time="时间", free="C盘可用字节", page="C盘分页文件字节", reserved="NTFS保留字节",
                                available="物理内存可用字节", commit="系统提交字节", limit="提交上限字节",
                                paged="分页池字节", nonpaged="非分页池字节", handles="系统句柄总数"))
                output.put(("data", (now, series, ranking, reports, quota, total)))
            except Exception as exc:
                output.put(("error", "采样失败 " + str(exc)))
            for _ in range(15):
                if stop.wait(1) or request.is_set():
                    break
    finally:
        store.close()


class Window:
    def __init__(self, window):
        self.root = window
        self.stop = threading.Event()
        self.request = threading.Event()
        self.output = queue.SimpleQueue()
        self.current = None
        self.order = "风险优先"
        self.root.title("DiskLens   ·   内存与驱动诊断")
        self.root.geometry("1130x732")
        self.root.minsize(980, 660)
        self.root.configure(background=BG)
        self.root.option_add("*Font", ("Microsoft YaHei UI", 10))
        self.style = ttk.Style()
        self.style.theme_use("clam")
        self.style.configure("Treeview", background=WHITE, fieldbackground=WHITE, rowheight=28,
                             foreground=INK, font=("Microsoft YaHei UI", 9), borderwidth=0)
        self.style.configure("Treeview.Heading", background="#e7eef9", foreground=MUTED,
                             font=("Microsoft YaHei UI", 9), padding=5, relief="flat")
        self.style.map("Treeview", background=[("selected", "#d6e8ff")], foreground=[("selected", INK)])
        self.style.configure("TNotebook.Tab", padding=(15, 7), font=("Microsoft YaHei UI", 10))
        self.style.map("TNotebook.Tab", background=[("selected", BLUE)], foreground=[("selected", WHITE)])
        self.style.configure("TNotebook", background=BG, borderwidth=0)
        header = tk.Frame(window, bg=WHITE, height=62)
        header.pack(fill="x")
        self.label(header, "内存与驱动诊断", 16, INK, True).pack(side="left", padx=21, pady=13)
        self.clock = self.label(header, "正在采样…", 9, MUTED)
        self.clock.pack(side="left", padx=12)
        for text, cmd in [("刷新", self.request.set), ("打开记录", self.open_folder)]:
            tk.Button(header, text=text, command=cmd, bg=BLUE if text=="刷新" else "#e9f1ff",
                      fg=WHITE if text=="刷新" else BLUE, relief="flat", padx=16, pady=5,
                      cursor="hand2").pack(side="right", padx=10)
        body = tk.Frame(window, bg=BG)
        body.pack(fill="both", expand=True, padx=20, pady=12)
        self.warning = tk.Label(body, text="正在核对系统资源和 Windows 错误报告…", anchor="w", bg="#fff0df",
                                fg=RED, font=("Microsoft YaHei UI", 10, "bold"), padx=13, pady=8)
        self.warning.pack(fill="x")
        metrics = tk.Frame(body, bg=BG)
        metrics.pack(fill="x", pady=10)
        self.kpis = []
        for i, name in enumerate(("C 盘可用", "分页文件", "系统提交率", "非分页池", "分页池")):
            metrics.columnconfigure(i, weight=1, uniform="m")
            box = tk.Frame(metrics, bg=WHITE)
            box.grid(column=i, row=0, padx=(0 if i==0 else 5, 0 if i==4 else 5), sticky="ew")
            self.label(box,name,9,MUTED).pack(anchor="w", padx=13, pady=(6,0))
            value=self.label(box,"—",14,INK,True)
            value.pack(anchor="w", padx=13,pady=(0,5))
            self.kpis.append(value)
        self.chart = tk.Canvas(body, height=122, highlightthickness=0, bg=WHITE)
        self.chart.pack(fill="x")
        self.chart.bind("<Configure>", lambda e:self.plot())
        self.status = self.label(body,"",9,MUTED,bg=BG)
        self.status.pack(anchor="w", pady=5)
        self.pages = ttk.Notebook(body)
        self.pages.pack(fill="both",expand=True)
        self.tables=[]
        cols = [
            ("进程与图形对象", [("进程",180),("PID",68),("私有内存",110),("净变化",104),("GDI",73),("峰值",68),
                           ("USER",76),("句柄",81),("分钟",57),("观察结果",123)]),
            ("Windows 错误报告", [("时间",154),("应用",196),("错误类型",204),("转储峰值",110),("最后状态",125),("报告编号",200)]),
            ("内核内存池", [("时间",155),("非分页池",116),("分页池",117),("物理可用",118),("已提交",118),
                       ("提交上限",122),("NTFS 保留",118),("系统句柄",105)]),
            ("Java / MC", [("进程",158),("PID",86),("识别结果",134),("私有内存",117),("净变化",119),("工作集",108),
                         ("分钟",79),("状态",132)])]
        for index,(name, headings) in enumerate(cols):
            panel = tk.Frame(self.pages,bg=WHITE)
            self.pages.add(panel,text=name)
            if index==0:
                tools=tk.Frame(panel,bg=WHITE)
                tools.pack(fill="x",pady=4)
                pick = ttk.Combobox(tools,state="readonly",width=14,values=("风险优先","私有内存","内存净增长","GDI 对象","句柄数"))
                pick.current(0)
                pick.pack(side="left",padx=10)
                def sort_rows(e):
                    self.order=pick.get()
                    self.render()
                pick.bind("<<ComboboxSelected>>",sort_rows)
                self.hint=self.label(tools,"",9,MUTED)
                self.hint.pack(side="left",padx=5)
            tree = ttk.Treeview(panel,columns=list(range(len(headings))),show="headings",selectmode="browse")
            scroll=ttk.Scrollbar(panel,orient="vertical",command=tree.yview)
            tree.configure(yscrollcommand=scroll.set)
            scroll.pack(side="right",fill="y")
            tree.pack(side="left",fill="both",expand=True)
            for j,(key,width) in enumerate(headings):
                tree.heading(j,text=key,anchor="w")
                tree.column(j,width=width,minwidth=46,anchor="w")
            tree.tag_configure("hot",background="#fff1e7",foreground=RED)
            tree.tag_configure("even",background="#f6f9fd")
            self.tables.append(tree)
        self.footer = self.label(body, "最小化后继续记录，关闭本窗口停止附加诊断。原有 C 盘监控独立运行。",9,MUTED,bg=BG)
        self.footer.pack(anchor="w",pady=(7,0))
        self.root.protocol("WM_DELETE_WINDOW",self.quit)
        threading.Thread(target=read_samples,args=(self.stop,self.output,self.request),daemon=True).start()
        self.root.after(250,self.poll)

    @staticmethod
    def label(parent, text, n, color, bold=False, bg=WHITE):
        return tk.Label(parent,text=text,bg=bg,fg=color,anchor="w",font=("Microsoft YaHei UI",n,"bold" if bold else "normal"))

    @staticmethod
    def open_folder():
        os.startfile(LOG)

    def quit(self):
        self.stop.set()
        self.root.destroy()

    def poll(self):
        while not self.output.empty():
            kind,item=self.output.get()
            if kind=="error":
                self.footer.config(text=item,fg=RED)
            else:
                self.current=item
                self.render()
        self.root.after(500,self.poll)

    def plot(self):
        if not self.current:
            return
        rows=self.current[1]
        self.chart.delete("all")
        width=self.chart.winfo_width()//3
        for i,(title,key,color) in enumerate([("C 盘可用","free",BLUE),("非分页池","nonpaged",TEAL),("分页池","paged","#7953b3")]):
            x=width*i+15
            series=[(t,s[key]) for t,s in rows if s[key] is not None]
            if not series:
                continue
            values=[v for _,v in series]
            delta=display(values[-1]-values[0],True)
            self.chart.create_text(x,17,text=title,anchor="w",fill=INK,font=("Microsoft YaHei UI",9,"bold"))
            self.chart.create_text(x+width-30,17,text="净变化  "+delta,anchor="e",fill=color,font=("Microsoft YaHei UI",9))
            self.chart.create_line(x,90,x+width-32,90,fill=BG)
            duration=max(1,series[-1][0]-series[0][0])
            span=max(32*MIB,max(values)-min(values))
            bottom=min(values)
            coords=[(x+(t-series[0][0])*(width-33)/duration,88-(v-bottom)*51/span) for t,v in series]
            if len(coords)>1:
                self.chart.create_line(*coords,width=2,fill=color)
            xx,yy=coords[-1]
            self.chart.create_oval(xx-3,yy-3,xx+3,yy+3,fill=color,outline=color)
            self.chart.create_text(x,106,text=fmt_time(series[0][0])[-8:],fill=MUTED,anchor="w",font=("Segoe UI",9))
            self.chart.create_text(x+width-30,106,text=fmt_time(series[-1][0])[-8:],fill=MUTED,anchor="e",font=("Segoe UI",9))
            if i:
                self.chart.create_line(x-15,14,x-15,108,fill=BG)

    def fill(self, idx, lines):
        table=self.tables[idx]
        top=table.yview()[0] if table.get_children() else 0
        table.delete(*table.get_children())
        for i,(cells,risk) in enumerate(lines):
            table.insert("", "end",values=cells,tags=("hot" if risk else "even" if i%2==0 else "normal",))
        table.yview_moveto(top)

    def render(self):
        if not self.current:
            return
        now,series,ranks,events,quota,count=self.current
        s=series[-1][1]
        ratio=s["commit"]/s["limit"]
        self.clock.config(text=f'{fmt_time(now)}    ·    近 1 小时    ·    系统约 15 秒 / 进程约 60 秒')
        for label,val in zip(self.kpis,(display(s["free"]),display(s["page"]),f"{ratio:.1%}",display(s["nonpaged"]),display(s["paged"]))):
            label.config(text=val)
        self.kpis[2].config(fg=RED if ratio>=.9 else INK)
        alerts=diagnostic(ranks,quota)
        pools=[]
        for key,name in [("nonpaged","非分页池"),("paged","分页池")]:
            seq=[(t,r[key]) for t,r in series if r["boot"]==s["boot"]]
            if trend(seq,256*MIB):
                pools.append(name+"持续增长，建议复查驱动及系统组件")
        if alerts or pools:
            text=(alerts+pools)[0]
            self.warning.config(text=text,fg=RED,bg="#fff0df")
        elif ratio>=.9:
            self.warning.config(text="系统提交量达到 90% 以上，建议先保存工作。提交量高不能单独证实泄漏。",fg=RED,bg="#fff0df")
        else:
            self.warning.config(text="暂未触发增长预警。持续增长检测至少需要 30 分钟的连续采样。",fg=TEAL,bg="#e0f6ed")
        self.status.config(text=("  ·  ".join(pools) if pools else
                               ("内核池观测不足 30 分钟，暂不判断。" if now-series[0][0]<1800 else "当前窗口内核池未触发持续增长规则。"))+
                            "   物理内存可用 "+display(s["available"])+"    ·    已提交 "+display(s["commit"])+" / "+display(s["limit"]))
        self.hint.config(text=f"已采集 {count} 个进程    ·    每进程 GDI 配额 {num(quota)}    ·    净变化按 PID 和启动时间计算")
        self.plot()
        def status(r):
            if quota and (r["gdi"] or 0)>=quota*.8:
                return "GDI 接近上限"
            for k,n in (("gdi","GDI"),("private","内存"),("handles","句柄")):
                if r[k+"_rising"]:
                    return n+"持续增长"
            return ""
        keys={"私有内存":"private","内存净增长":"private_delta","GDI 对象":"gdi","句柄数":"handles"}
        key=keys.get(self.order)
        current=[r for r in ranks if r["active"]]
        if key:
            current.sort(key=lambda p:p[key] if p[key] is not None else -10**18,reverse=True)
        else:
            current.sort(key=lambda p:(bool(status(p)),p["gdi"] if status(p) and p["gdi"] else 0,p["private"]),reverse=True)
        self.fill(0,[((p["name"],p["pid"],display(p["private"]),display(p["private_delta"],True),
                        num(p["gdi"]),num(p["peak"]),num(p["user"]),num(p["handles"]),p["minutes"],status(p)),bool(status(p))) for p in current])
        self.fill(1,[((fmt_time(v["time"]),v["app"],v["kind"],display(v.get("peak")),
                       "已移除或清空" if v.get("latest")==0 else "有记录" if v.get("latest") else "无关联记录",v["guid"]),bool(v.get("peak"))) for v in events])
        self.fill(2,[((fmt_time(t),display(v["nonpaged"]),display(v["paged"]),display(v["available"]),
                        display(v["commit"]),display(v["limit"]),display(v["reserved"]),num(v["handles"])),False) for t,v in reversed(series)])
        game=[((p["name"],p["pid"],p["label"],display(p["private"]),display(p["private_delta"],True),
               display(p["rss"]),p["minutes"],"运行中" if p["active"] else "已退出或不可读"),bool(status(p))) for p in ranks if p["label"]]
        self.fill(3,game or [(("近一小时未采到 Java",),False)])


if __name__ == "__main__":
    app=tk.Tk()
    ui=Window(app)
    app.mainloop()
