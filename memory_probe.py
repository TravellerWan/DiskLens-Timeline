"""DiskLens 本地诊断，读取 Windows 计数器、错误报告摘要和已有文件变动日志。"""
import csv
import ctypes as ct
import json
import os
import re
import sqlite3
import time
import winreg
import zlib
from collections import defaultdict
from ctypes import wintypes as wt
from datetime import datetime
from pathlib import Path
from xml.etree import ElementTree

import psutil

HOME = Path(__file__).resolve().parent / "data"
LOG = HOME / "memory"
MIB = 1024 ** 2
GIB = 1024 ** 3
DRIVE = Path("C:/")
KERNEL = ct.WinDLL("kernel32", use_last_error=True)
USER = ct.WinDLL("user32", use_last_error=True)
PSAPI = ct.WinDLL("psapi", use_last_error=True)
EVENT = ct.WinDLL("wevtapi", use_last_error=True)


def api(library, name, result, *args):
    fn = getattr(library, name)
    fn.restype, fn.argtypes = result, args
    return fn


open_process = api(KERNEL, "OpenProcess", wt.HANDLE, wt.DWORD, wt.BOOL, wt.DWORD)
close_handle = api(KERNEL, "CloseHandle", wt.BOOL, wt.HANDLE)
gui_count = api(USER, "GetGuiResources", wt.DWORD, wt.HANDLE, wt.DWORD)
evt_query = api(EVENT, "EvtQuery", wt.HANDLE, wt.HANDLE, wt.LPCWSTR, wt.LPCWSTR, wt.DWORD)
evt_next = api(EVENT, "EvtNext", wt.BOOL, wt.HANDLE, wt.DWORD, ct.POINTER(wt.HANDLE),
               wt.DWORD, wt.DWORD, ct.POINTER(wt.DWORD))
evt_render = api(EVENT, "EvtRender", wt.BOOL, wt.HANDLE, wt.HANDLE, wt.DWORD, wt.DWORD,
                 ct.c_void_p, ct.POINTER(wt.DWORD), ct.POINTER(wt.DWORD))
evt_close = api(EVENT, "EvtClose", wt.BOOL, wt.HANDLE)


class Performance(ct.Structure):
    _fields_ = [("size", wt.DWORD)] + [
        (key, ct.c_size_t) for key in
        "commit limit peak physical available cache kernel paged nonpaged page_size".split()
    ] + [(key, wt.DWORD) for key in ("handles", "processes", "threads")]


class DiskInfo(ct.Structure):
    _fields_ = [(key, ct.c_ulonglong) for key in
                "total free pool user_total user_free pool_free used reserved storage committed other".split()]
    _fields_ += [("sectors", wt.DWORD), ("bytes", wt.DWORD)]


get_perf = api(PSAPI, "GetPerformanceInfo", wt.BOOL, ct.POINTER(Performance), wt.DWORD)
get_disk = api(KERNEL, "GetDiskSpaceInformationW", ct.c_long, wt.LPCWSTR, ct.POINTER(DiskInfo))


def read_quota():
    key = r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows"
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as handle:
            return int(winreg.QueryValueEx(handle, "GDIProcessHandleQuota")[0])
    except OSError:
        return None


def gui(pid):
    # 仅查询进程资源计数；没有权限时跳过。
    handle = open_process(0x0400, False, pid)
    if not handle:
        return None, None, None
    try:
        counts = []
        for flag in (0, 1, 2):
            ct.set_last_error(0)
            n = gui_count(handle, flag)
            counts.append(None if n == 0 and ct.get_last_error() else n)
        return tuple(counts)
    finally:
        close_handle(handle)


def read_system():
    p = Performance()
    if not get_perf(ct.byref(p), ct.sizeof(p)):
        raise ct.WinError(ct.get_last_error())
    data = {k: int(getattr(p, k) * p.page_size) for k in
            ("commit", "limit", "physical", "available", "paged", "nonpaged")}
    data["free"] = psutil.disk_usage(str(DRIVE)).free
    data["handles"] = p.handles
    data["boot"] = int(psutil.boot_time())
    try:
        data["page"] = (DRIVE / "pagefile.sys").stat().st_size
    except OSError:
        data["page"] = None
    disk = DiskInfo()
    data["reserved"] = disk.reserved * disk.sectors * disk.bytes if get_disk(str(DRIVE), ct.byref(disk)) == 0 else None
    return data


def classify_java(name, arguments):
    if name.casefold() in ("minecraft.windows.exe", "minecraft.exe"):
        return "Minecraft"
    if name.casefold() not in ("java.exe", "javaw.exe", "java", "javaw"):
        return ""
    # 仅检查明确的游戏入口类，参数与账号、令牌等内容均不落盘。
    entries = ("net.minecraft.client.main.main", "net.minecraft.client.minecraft",
               "net.fabricmc.loader.impl.launch.knot.knotclient", "org.prismlauncher.entrypoint",
               "org.multimc.entrypoint", "net.minecraft.launchwrapper.launch",
               "net.neoforged.devlaunch.main", "forgeclient", "neoforgeclient")
    for arg in arguments:
        if arg.casefold() in entries:
            return "Minecraft"
    return "Java"


def processes():
    result = []
    for proc in psutil.process_iter(["pid", "name", "create_time", "memory_info", "num_handles"], ad_value=None):
        row = proc.info
        name = row["name"]
        mem = row["memory_info"]
        if not row["pid"] or not name or row["create_time"] is None or not mem:
            continue
        gdi, user, peak = gui(proc.pid)
        label = classify_java(name, ())
        if label == "Java":
            try:
                label = classify_java(name, proc.cmdline())
            except (psutil.Error, OSError):
                pass
        result.append(dict(pid=proc.pid, start=round(row["create_time"], 3), name=name,
                           private=mem.private, rss=mem.rss, gdi=gdi, user=user,
                           peak=peak, handles=row["num_handles"], label=label))
    return sorted(result, key=lambda r: -r["private"])


def read_wer(days=7, limit=1000):
    query = ("*[System[Provider[@Name='Windows Error Reporting'] and EventID=1001 "
             f"and TimeCreated[timediff(@SystemTime) <= {int(days * 86400000)}]]]")
    h = evt_query(None, "Application", query, 0x201)
    if not h:
        raise ct.WinError(ct.get_last_error())
    reports = {}
    try:
        for _ in range(limit):
            event, count = wt.HANDLE(), wt.DWORD()
            if not evt_next(h, 1, ct.byref(event), 1500, 0, ct.byref(count)):
                if ct.get_last_error() == 259:
                    break
                raise ct.WinError(ct.get_last_error())
            try:
                size, props = wt.DWORD(), wt.DWORD()
                evt_render(None, event, 1, 0, None, ct.byref(size), ct.byref(props))
                if not 0 < size.value <= 2 * MIB:
                    continue
                buffer = ct.create_unicode_buffer(size.value // 2 + 1)
                if not evt_render(None, event, 1, size.value, buffer, ct.byref(size), ct.byref(props)):
                    continue
                root = ElementTree.fromstring(buffer.value)
                fields = {x.get("Name"): x.text or "" for x in root.findall(".//{*}EventData/{*}Data")}
                kind = fields.get("EventName", "")
                if not any(s in kind.casefold() for s in ("leak", "appcrash", "apphang", "livekernelevent")):
                    continue
                utc = root.find("./{*}System/{*}TimeCreated").get("SystemTime")
                when = int(datetime.fromisoformat(utc.replace("Z", "+00:00")).timestamp())
                guid = fields.get("ReportId", "").strip("{}").lower()
                if not guid or guid == "00000000-0000-0000-0000-000000000000":
                    continue
                item = reports.setdefault(guid, dict(time=when, first=when, app=fields.get("P1", ""),
                                                     kind=kind, guid=guid, count=0))
                item["first"] = min(item["first"], when)
                item["count"] += 1
            finally:
                evt_close(event)
    finally:
        evt_close(h)
    return list(reports.values())


def match_dumps(reports, home=HOME):
    # 只用报告编号关联，避免把同一时间段内的其他程序误算进来。
    lookup = {r["guid"]: r for r in reports}
    seen = {}
    for file in (home / "activity_old.tsv", home / "activity.tsv"):
        if not file.exists():
            continue
        with file.open(encoding="utf-8-sig", errors="replace") as stream:
            for line in stream:
                fields = line.rstrip("\r\n").split("\t", 4)
                if len(fields) != 5:
                    continue
                stamp, _, _, n, path = fields
                if not path.lower().endswith((".hdmp", ".mdmp", ".dmp", ".hprof")):
                    continue
                if not n.isdigit():
                    continue
                m = re.search(r"_([a-fA-F0-9-]{36})\\[^\\]+$", path)
                if not m or m[1].lower() not in lookup:
                    continue
                key = m[1].lower()
                if not path.lower().endswith("memory.hdmp"):
                    continue
                hit = seen.setdefault(key, dict(peak=0, latest=None, stamp="", path=path))
                if int(n) > hit["peak"]:
                    hit.update(peak=int(n), stamp=stamp)
                hit.update(latest=int(n), end=stamp)
    return [dict(r, **seen.get(r["guid"], {})) for r in reports]


def trend(samples, threshold, seconds=1800):
    # 以分段低点判断是否持续抬升，排除单次跳变、回收与采样中断。
    if len(samples) < 12 or samples[-1][0] - samples[0][0] < seconds:
        return False
    if any(b[0] - a[0] > 150 for a, b in zip(samples, samples[1:])):
        return False
    start, stop = samples[0][0], samples[-1][0]
    floors = [None] * 6
    for stamp, val in samples:
        k = min(5, int(6 * (stamp - start) / (stop - start)))
        if floors[k] is None or val < floors[k]:
            floors[k] = val
    if None in floors:
        return False
    return (floors[-1] - floors[0] >= threshold and
            sum(b - a >= threshold / 20 for a, b in zip(floors, floors[1:])) >= 4 and
            samples[-1][1] >= floors[0] + threshold)


class Store:
    def __init__(self, folder=LOG):
        folder.mkdir(parents=True, exist_ok=True)
        self.db = sqlite3.connect(folder / "history.sqlite3", timeout=5)
        self.db.execute("PRAGMA synchronous=NORMAL")
        self.db.execute("PRAGMA temp_store=MEMORY")
        self.db.execute("CREATE TABLE IF NOT EXISTS sample(t INTEGER PRIMARY KEY, metrics TEXT, processes BLOB)")
        self.pruned = 0

    def add(self, now, metrics, rows=None):
        block = zlib.compress(json.dumps(rows, separators=(",", ":")).encode(), 1) if rows is not None else None
        with self.db:
            self.db.execute("INSERT OR REPLACE INTO sample VALUES (?,?,?)", (now, json.dumps(metrics), block))
            if now - self.pruned >= 1800:
                self.db.execute("DELETE FROM sample WHERE t < ?", (now - 7 * 86400,))
                self.db.execute("DELETE FROM sample WHERE t IN (SELECT t FROM sample WHERE processes IS NOT NULL "
                                "ORDER BY t DESC LIMIT -1 OFFSET 4320)")
                self.pruned = now

    def series(self, since):
        return [(t, json.loads(s)) for t, s in self.db.execute("SELECT t,metrics FROM sample WHERE t>=? ORDER BY t", (since,))]

    def ranks(self, since):
        groups = defaultdict(list)
        newest = None
        for ts, block in self.db.execute("SELECT t,processes FROM sample WHERE t>=? AND processes IS NOT NULL ORDER BY t", (since,)):
            newest = ts
            for p in json.loads(zlib.decompress(block)):
                groups[(p["pid"], p["start"])].append((ts, p))
        result = []
        for values in groups.values():
            head, tail = values[0][1], values[-1][1]
            if values[-1][0] != newest and not tail["label"]:
                continue
            r = dict(tail, active=values[-1][0] == newest, minutes=(values[-1][0] - values[0][0]) // 60)
            for key, limit in (("private", 512 * MIB), ("gdi", 500), ("handles", 2000)):
                seq = [(t, p[key]) for t, p in values if p[key] is not None]
                r[key + "_delta"] = tail[key] - head[key] if None not in (head[key], tail[key]) else None
                r[key + "_rising"] = trend(seq, limit)
            result.append(r)
        return result

    def game_sessions(self, since):
        # 记录首次看到前一份采样、运行期低点、退出五分钟后的净差；缺少采样时保持空白。
        sql = "SELECT t,metrics,processes FROM sample WHERE t>=? ORDER BY t"
        runs = {}
        previous = None
        seen = set()
        for t, raw, data in self.db.execute(sql, (since,)):
            metric = json.loads(raw)
            if data is not None:
                active = set()
                for p in json.loads(zlib.decompress(data)):
                    if not p["label"]:
                        continue
                    key = (p["pid"],p["start"])
                    active.add(key)
                    if key not in runs:
                        base = previous if previous and 0 <= p["start"] - previous[0] <= 90 else None
                        runs[key] = dict(app=p["label"],pid=p["pid"],start=t,base=base[1]["free"] if base else None,
                                         low=metric["free"],peak=0,end=None,after=None)
                    r = runs[key]
                    r.update(end=None,after=None,peak=max(r["peak"],p["private"]))
                for key in seen - active:
                    runs[key]["end"] = t
                seen = active
                previous = (t,metric)
            for key in seen:
                r = runs[key]
                r["low"] = min(r["low"],metric["free"])
            for r in runs.values():
                if r["end"] and 300 <= t-r["end"] < 340 and r["after"] is None:
                    r["after"] = metric["free"]
        return list(runs.values())

    def close(self):
        self.db.close()


def diagnostic(rows, quota):
    signals = []
    for r in rows:
        if not r["active"]:
            continue
        if quota and (r["gdi"] or 0) >= .8 * quota:
            signals.append(f'{r["name"]}  PID {r["pid"]} 的 GDI 对象已达 {r["gdi"]:,} / {quota:,}，请先保存工作。')
        for key, desc in (("gdi", "GDI 对象"), ("private", "私有内存"), ("handles", "句柄")):
            if r[key + "_rising"]:
                signals.append(f'{r["name"]}  PID {r["pid"]} 的{desc}持续增长，需要结合负载复核。')
    return signals


if __name__ == "__main__":
    print(read_system())
    print("GDI quota", read_quota())
    print([p for p in processes() if p["name"].lower() == "sldworks.exe"])
    reports = match_dumps(read_wer())
    print("reports", len(reports))
    for row in reports:
        if "peak" in row:
            print(row["kind"], row["app"], row["stamp"], row["peak"], row["latest"])
