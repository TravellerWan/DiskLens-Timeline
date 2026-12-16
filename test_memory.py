"""读取系统计数器，其余测试使用临时目录和模拟数据。"""
import os
import tempfile
import time
import unittest
from pathlib import Path
from memory_probe import GIB, MIB, Store, HOME, trend, match_dumps, classify_java, diagnostic, read_system


class ProbeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        (HOME.parent / "build").mkdir(exist_ok=True)

    def test_kernel_counters(self):
        s = read_system()
        self.assertTrue(0 < s["nonpaged"] < s["physical"])
        self.assertTrue(s["paged"] > 0 and s["limit"] > 0 and s["free"] > 0)

    def test_short_trace(self):
        self.assertFalse(trend([(60*i, i*100*MIB) for i in range(20)], 256*MIB))

    def test_stable_and_jump(self):
        self.assertFalse(trend([(60*i, GIB if i>10 else 0) for i in range(40)], 256*MIB))
        self.assertFalse(trend([(60*i, GIB if i%2 else 0) for i in range(40)], 256*MIB))

    def test_growth(self):
        self.assertTrue(trend([(60*i, i*20*MIB) for i in range(31)],256*MIB))

    def test_gap(self):
        self.assertFalse(trend([(60*i,i*30*MIB) for i in range(50) if i<20 or i>32],256*MIB))

    def test_java(self):
        self.assertEqual(classify_java("java.exe",["gradle"]), "Java")
        self.assertEqual(classify_java("javaw.exe",["net.minecraft.client.main.Main"]), "Minecraft")
        self.assertEqual(classify_java("notepad.exe",["minecraft"]), "")

    def test_reports(self):
        with tempfile.TemporaryDirectory(dir=HOME.parent/"build") as tmp:
            path=Path(tmp)
            guid="a1234567-1234-1234-1234-123456789012"
            f=r"C:\ReportQueue\Name_"+guid+r"\memory.hdmp"
            (path/"activity.tsv").write_text("t1\tadd\t200\t200\t"+f+"\nt2\tremove\t-200\t0\t"+f+"\n",encoding="utf-8")
            a,b=match_dumps([{"guid":guid},{"guid":"unknown"}],path)
            self.assertEqual((a["peak"],a["latest"]),(200,0))
            self.assertNotIn("peak", b)

    def test_game_recovery(self):
        with tempfile.TemporaryDirectory(dir=HOME.parent/"build") as tmp:
            db = Store(Path(tmp))
            try:
                now = int(time.time())
                game = dict(label="Minecraft",pid=9,start=now+10,private=7*GIB)
                db.add(now,{"free":40*GIB},[])
                db.add(now+60,{"free":37*GIB},[game])
                db.add(now+90,{"free":30*GIB})
                db.add(now+120,{"free":38*GIB},[])
                db.add(now+420,{"free":39*GIB},[])
                run = db.game_sessions(now)[0]
                self.assertEqual((run["base"],run["low"],run["after"]),(40*GIB,30*GIB,39*GIB))
            finally:
                db.close()

    def test_pid_reuse(self):
        with tempfile.TemporaryDirectory(dir=HOME.parent/"build") as tmp:
            db=Store(Path(tmp))
            try:
                t=int(time.time())
                row=dict(name="test",pid=101,start=t,private=GIB,gdi=200,handles=100,label="")
                db.add(t,{},[row])
                row.update(start=t+5,private=4*GIB,gdi=9900)
                db.add(t+60,{},[row])
                ranks=db.ranks(t)
                self.assertEqual(len(ranks),1)
                self.assertEqual(ranks[0]["private_delta"],0)
                self.assertTrue(diagnostic(ranks,10000))
            finally:
                db.close()


if __name__ == "__main__":
    unittest.main()
