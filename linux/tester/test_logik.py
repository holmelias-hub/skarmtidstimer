"""Tester av tidslogiken, lösenordshashen, väntetiden, tjänsten och PAM-hjälparens beslut.

Kör: cd linux && python3 -m unittest discover -s tester -v
"""
import base64
import datetime as dt
import hashlib
import http.server
import io
import json
import os
import sys
import tempfile
import threading
import unittest
from unittest import mock

ROT = tempfile.mkdtemp(prefix="skt-test-")
os.environ["SKARMTIDSTIMER_ROT"] = ROT
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from skarmtidstimer import gemensam as g  # noqa: E402
from skarmtidstimer import pamhjalp, tjanst  # noqa: E402


class Klocka:
    def __init__(self):
        self.t = 1000.0

    def __call__(self):
        return self.t


# ---------------------------------------------------------------- lösenord


class TestLosenord(unittest.TestCase):
    def test_format_som_windows(self):
        c = g.skapa_hash("Foralder123")
        self.assertEqual(c["algorithm"], "PBKDF2-SHA256")
        self.assertEqual(c["iterations"], 600000)
        self.assertEqual(len(base64.b64decode(c["salt"])), 16)
        self.assertEqual(len(base64.b64decode(c["hash"])), 32)
        self.assertTrue(g.verifiera(c, "Foralder123"))
        self.assertFalse(g.verifiera(c, "foralder123"))

    def test_kompatibel_med_kand_hash(self):
        # Samma beräkning som Windows-versionen (Rfc2898DeriveBytes, SHA256, UTF-8).
        salt = bytes(range(16))
        h = hashlib.pbkdf2_hmac("sha256", "Hemligt!åäö".encode("utf-8"), salt, 600000, 32)
        c = {"version": 1, "algorithm": "PBKDF2-SHA256", "iterations": 600000,
             "salt": base64.b64encode(salt).decode(), "hash": base64.b64encode(h).decode()}
        self.assertTrue(g.verifiera(c, "Hemligt!åäö"))

    def test_saknad_och_trasig_config(self):
        os.makedirs(g.ETC, exist_ok=True)
        if os.path.exists(g.CONFIG):
            os.unlink(g.CONFIG)
        c, fel = g.las_config()
        self.assertIsNone(c)
        self.assertIn("--set-password", fel)
        with open(g.CONFIG, "w") as f:
            f.write("{inte json")
        c, fel = g.las_config()
        self.assertIsNone(c)
        self.assertIn("kan inte läsas", fel)
        g.skriv_json(g.CONFIG, {"algorithm": "MD5", "iterations": 1, "salt": "", "hash": ""})
        self.assertIsNone(g.las_config()[0])
        g.skriv_json(g.CONFIG, g.skapa_hash("Foralder123"))
        c, fel = g.las_config()
        self.assertIsNotNone(c)
        self.assertIsNone(fel)
        self.assertEqual(os.stat(g.CONFIG).st_mode & 0o777, 0o600)

    def test_vantetid(self):
        k = Klocka()
        s = g.Sparr(k)
        s.misslyckat()
        s.misslyckat()
        self.assertEqual(s.kvar(), 0)
        s.misslyckat()
        self.assertEqual(s.kvar(), 30)
        k.t += 31
        self.assertEqual(s.kvar(), 0)
        s.misslyckat()
        self.assertEqual(s.kvar(), 60)
        for _ in range(10):
            s.misslyckat()
        self.assertEqual(s.kvar(), 300)
        s.lyckat()
        self.assertEqual(s.kvar(), 0)


# ---------------------------------------------------------------- tidslogik


def dag(veckodag):  # 0 = måndag
    d = dt.date(2026, 12, 7) + dt.timedelta(days=veckodag)
    return d.isoformat()


class TestTid(unittest.TestCase):
    def test_vardag_och_helg(self):
        d = g.ny_dag(dag(0))
        d["weekday_minutes"], d["weekend_minutes"] = 45, 90
        self.assertEqual(g.tillatet_s(d), 45 * g.ENHET_S)
        d["day"] = dag(5)
        self.assertEqual(g.tillatet_s(d), 90 * g.ENHET_S)
        d["day"] = dag(6)
        self.assertEqual(g.tillatet_s(d), 90 * g.ENHET_S)
        d["day"] = dag(4)
        self.assertEqual(g.tillatet_s(d), 45 * g.ENHET_S)

    def test_kvar_med_andra_datorer_och_extra(self):
        d = g.ny_dag(dag(0))
        d["weekday_minutes"] = 60
        d["my_ms"] = 20 * g.ENHET_S * 1000
        d["others_seconds"] = 30 * g.ENHET_S
        self.assertEqual(g.kvar_s(d), 10 * g.ENHET_S)
        d["server_extra_minutes"] = 15
        self.assertEqual(g.kvar_s(d), 25 * g.ENHET_S)
        d["others_seconds"] = 999 * g.ENHET_S
        self.assertEqual(g.kvar_s(d), 0)

    def test_lasning_senaste_atgard_vinner(self):
        d = g.ny_dag(dag(0))
        d["server_locked"], d["server_changed_utc"] = True, "2026-12-07T10:00:00+00:00"
        self.assertTrue(g.last(d))
        self.assertEqual(g.kvar_s(d), 0)
        d["local_locked"], d["local_changed_utc"] = False, "2026-12-07T10:05:00+00:00"
        self.assertFalse(g.last(d))
        d["server_changed_utc"] = "2026-12-07T10:10:00Z"
        self.assertTrue(g.last(d))
        d["server_locked"] = False
        self.assertFalse(g.last(d))

    def test_las_nu_och_las_upp_ger_ingen_extra_tid(self):
        d = g.ny_dag(dag(0))
        d["weekday_minutes"] = 30
        d["others_seconds"] = 10 * g.ENHET_S
        g.las_nu(d)
        self.assertEqual(g.kvar_s(d), 0)
        self.assertFalse(g.dagens_tid_slut(d))
        g.las_upp(d)
        self.assertEqual(g.kvar_s(d), 20 * g.ENHET_S)
        d["others_seconds"] = 50 * g.ENHET_S
        self.assertTrue(g.dagens_tid_slut(d))
        self.assertFalse(hasattr(g, "ge_extra"))

    def test_ny_dag_behaller_regler(self):
        d = g.ny_dag(dag(0))
        d["weekday_minutes"], d["my_ms"], d["local_extra_minutes"], d["child_name"] = 40, 5000, 30, "Alva"
        n = g.ny_dag(dag(1), d)
        self.assertEqual((n["weekday_minutes"], n["my_ms"], n["local_extra_minutes"], n["child_name"]), (40, 0, 0, "Alva"))


# ---------------------------------------------------------------- ljudsignalen


class TestBrum(unittest.TestCase):
    def test_giltig_kort_wav(self):
        import wave
        with wave.open(io.BytesIO(g.brum_wav()), "rb") as w:
            self.assertEqual((w.getnchannels(), w.getsampwidth()), (1, 2))
            langd = w.getnframes() / w.getframerate()
            ramar = w.readframes(w.getnframes())
        self.assertAlmostEqual(langd, 0.6, delta=0.01)
        prov = [int.from_bytes(ramar[i:i + 2], "little", signed=True) for i in range(0, len(ramar), 2)]
        self.assertGreater(max(prov), 8000)  # hörbar
        self.assertLess(max(abs(x) for x in prov), 32767)  # inte överstyrd
        self.assertLess(abs(prov[0]) + abs(prov[-1]), 2000)  # mjuk början och slut, inget klick


# ---------------------------------------------------------------- tjänsten


class FalskAktivitet:
    def __init__(self):
        self.varde = True
        self.senaste_inmatning = -1e9

    def aktiv(self):
        return self.varde


class FalskLasare:
    def __init__(self):
        self.last = set()
        self.upprätthallen = 0
        self.aviseringar = []

    def ar_last(self, s):
        return s.id in self.last

    def upprätthall(self, sessioner):
        self.upprätthallen += 1

    def avisera(self, sessioner, rubrik, text):
        self.aviseringar.append(rubrik)


class FalskServer(http.server.BaseHTTPRequestHandler):
    svar = {}
    anrop = []

    def do_POST(self):
        langd = int(self.headers["Content-Length"])
        kropp = json.loads(self.rfile.read(langd))
        FalskServer.anrop.append((self.path, kropp, self.headers.get("apikey")))
        if kropp.get("p_token") != "tok-1":
            self.send_response(400)
            ut = {"message": "Datorn är inte kopplad"}
        else:
            self.send_response(200)
            mine = max(FalskServer.svar.get("mine", 0), kropp["p_seconds"])
            FalskServer.svar["mine"] = mine
            ut = {"child_name": "Alva", "weekday_minutes": FalskServer.svar.get("min", 30),
                  "weekend_minutes": FalskServer.svar.get("min", 30), "day": kropp["p_day"],
                  "extra_minutes": FalskServer.svar.get("extra", 0), "locked": FalskServer.svar.get("locked", False),
                  "changed_at": FalskServer.svar.get("changed"), "used_seconds": mine + FalskServer.svar.get("andra", 0),
                  "my_seconds": mine}
        data = json.dumps(ut).encode()
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *a):
        pass


def sess(sid="2", aktiv=True):
    return tjanst.Session(sid, {"Name": "barn1", "User": "1001", "Active": "yes" if aktiv else "no",
                                "State": "active", "LockedHint": "no", "Type": "x11", "Class": "user"})


class TestTjanst(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), FalskServer)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()
        cls.url = f"http://127.0.0.1:{cls.server.server_port}"

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()

    def setUp(self):
        FalskServer.svar, FalskServer.anrop = {}, []
        for f in (g.USAGE, g.STATUS, g.ENHET):
            if os.path.exists(f):
                os.unlink(f)
        g.skriv_json(g.CONFIG, g.skapa_hash("Foralder123"))
        g.skriv_json(g.ENHET, {"device_id": "d1", "token": "tok-1", "child_name": "Alva", "url": self.url})
        self.klocka = Klocka()
        self.akt = FalskAktivitet()
        self.lasare = FalskLasare()
        self.sessioner = [sess()]
        self.barn = mock.patch.object(g, "ar_barn", side_effect=lambda u: u == "barn1")
        self.barn.start()
        self.t = tjanst.Tjanst(aktivitet=self.akt, sessionskalla=lambda: self.sessioner,
                               lasare=self.lasare, klocka=self.klocka)

    def tearDown(self):
        self.barn.stop()

    def ticka(self, sekunder, steg=1.0):
        for _ in range(int(sekunder / steg)):
            self.klocka.t += steg
            self.t.tick()

    def vanta_synk(self):
        for _ in range(100):
            if not self.t._synkar:
                return
            threading.Event().wait(0.02)

    def test_raknar_bara_aktiv_tid(self):
        self.ticka(10)
        self.assertAlmostEqual(self.t.data["my_ms"], 10000, delta=1)
        self.akt.varde = False
        self.ticka(10)
        self.assertAlmostEqual(self.t.data["my_ms"], 10000, delta=1)
        self.akt.varde = True
        self.lasare.last.add("2")
        self.ticka(10)
        self.assertAlmostEqual(self.t.data["my_ms"], 10000, delta=1)
        self.lasare.last.clear()
        self.sessioner = []
        self.ticka(10)
        self.assertAlmostEqual(self.t.data["my_ms"], 10000, delta=1)

    def test_viloläge_raknas_inte(self):
        self.ticka(2)
        self.klocka.t += 3600  # datorn sov en timme
        self.t.tick()
        self.assertLessEqual(self.t.data["my_ms"], 4001)

    def test_synk_och_andra_datorer(self):
        FalskServer.svar.update(min=45, andra=600, extra=15)
        self.ticka(3)
        self.vanta_synk()
        self.t.tick()
        d = self.t.data
        self.assertEqual((d["weekday_minutes"], d["others_seconds"], d["server_extra_minutes"], d["child_name"]), (45, 600, 15, "Alva"))
        path, kropp, nyckel = FalskServer.anrop[0]
        self.assertEqual(path, "/rest/v1/rpc/device_sync")
        self.assertEqual(kropp["p_token"], "tok-1")
        self.assertTrue(nyckel.startswith("sb_publishable_"))

    def test_raderad_tid_aterstalls_fran_servern(self):
        FalskServer.svar.update(mine=1234)
        self.t.tick()
        self.vanta_synk()
        self.t.tick()
        self.assertGreaterEqual(self.t.data["my_ms"], 1234000)

    def test_forvarning_och_lasning(self):
        FalskServer.svar.update(min=10, andra=10 * g.ENHET_S - g.VARNING_S - 3)
        self.t.tick()
        self.vanta_synk()
        self.ticka(5)
        self.assertIn("5 minuter kvar", self.lasare.aviseringar)
        self.assertEqual(self.t.skriv_status()["varning_nr"], 1)
        self.assertEqual(self.t.skriv_status()["sista_varning_nr"], 0)
        self.ticka(g.VARNING_S - g.SISTA_VARNING_S - 5)
        self.assertNotIn("30 sekunder kvar", self.lasare.aviseringar)
        self.ticka(5)
        self.assertIn("30 sekunder kvar", self.lasare.aviseringar)
        self.assertEqual(self.t.skriv_status()["sista_varning_nr"], 1)
        self.ticka(g.SISTA_VARNING_S + 2)
        self.assertTrue(self.t.skriv_status()["slut"])
        self.assertEqual(self.lasare.aviseringar.count("30 sekunder kvar"), 1)
        self.assertIn("Nu är tiden slut", self.lasare.aviseringar)
        n = self.lasare.upprätthallen
        self.ticka(6)
        self.assertGreater(self.lasare.upprätthallen, n)

    def test_ingen_forvarning_for_kort_dag(self):
        FalskServer.svar.update(min=4)
        self.t.tick()
        self.vanta_synk()
        self.ticka(4 * g.ENHET_S + 2)
        self.assertNotIn("5 minuter kvar", self.lasare.aviseringar)
        self.assertIn("30 sekunder kvar", self.lasare.aviseringar)

    def test_las_fran_telefonen(self):
        FalskServer.svar.update(locked=True, changed=g.nu_utc())
        self.t.tick()
        self.vanta_synk()
        self.t.tick()
        self.assertEqual(self.t.kvar(), 0)
        self.assertFalse(self.t.hantera({"cmd": "pam_tid", "user": "barn1"})["tid_kvar"])
        self.assertTrue(self.t.hantera({"cmd": "pam_tid", "user": "foralder1"})["tid_kvar"])

    def test_foraldralosen_haver_las_nu_och_vantetid(self):
        self.assertTrue(self.t.hantera({"cmd": "las_nu", "pw": "Foralder123"})["ok"])
        self.assertFalse(self.t.hantera({"cmd": "pam_tid", "user": "barn1"})["tid_kvar"])
        self.assertTrue(self.t.skriv_status()["last"])
        for _ in range(3):
            self.assertFalse(self.t.hantera({"cmd": "las_upp", "pw": "fel"})["ok"])
        r = self.t.hantera({"cmd": "las_upp", "pw": "Foralder123"})
        self.assertFalse(r["ok"])
        self.assertIn("Vänta", r["fel"])
        self.klocka.t += 31
        fore = g.tillatet_s(self.t.data)
        self.assertTrue(self.t.hantera({"cmd": "las_upp", "pw": "Foralder123"})["ok"])
        self.assertTrue(self.t.hantera({"cmd": "pam_tid", "user": "barn1"})["tid_kvar"])
        self.assertFalse(self.t.skriv_status()["last"])
        self.assertEqual(g.tillatet_s(self.t.data), fore)  # ingen extra tid

    def test_foraldralosen_ger_ingen_tid_nar_dagens_tid_ar_slut(self):
        self.t.data["others_seconds"] = 999999
        self.assertFalse(self.t.hantera({"cmd": "pam_tid", "user": "barn1"})["tid_kvar"])
        r = self.t.hantera({"cmd": "las_upp", "pw": "Foralder123", "kalla": "inloggning"})
        self.assertFalse(r["ok"])
        self.assertIn("slut", r["fel"])
        self.assertFalse(self.t.hantera({"cmd": "pam_tid", "user": "barn1"})["tid_kvar"])
        self.assertEqual(self.t.data["local_extra_minutes"], 0)
        self.assertEqual(self.t.hantera({"cmd": "foralder", "pw": "Foralder123", "minuter": 15})["fel"], "Okänt kommando")

    def test_inloggningsrutan_har_egen_sparr(self):
        for _ in range(9):
            self.assertFalse(self.t.hantera({"cmd": "las_upp", "pw": "Barn!123", "kalla": "inloggning"})["ok"])
        self.assertTrue(self.t.hantera({"cmd": "las_upp", "pw": "Foralder123", "kalla": "inloggning"})["ok"])
        self.assertTrue(self.t.hantera({"cmd": "paus", "pw": "Foralder123", "paus": False})["ok"])
        for _ in range(10):
            self.t.hantera({"cmd": "las_upp", "pw": "Barn!123", "kalla": "inloggning"})
        self.assertIn("Vänta", self.t.hantera({"cmd": "las_upp", "pw": "Foralder123", "kalla": "inloggning"})["fel"])
        self.assertTrue(self.t.hantera({"cmd": "las_nu", "pw": "Foralder123"})["ok"])

    def test_paus_och_las_nu(self):
        self.assertTrue(self.t.hantera({"cmd": "paus", "pw": "Foralder123", "paus": True})["ok"])
        self.ticka(5)
        self.assertEqual(self.t.data["my_ms"], 0)
        self.assertTrue(self.t.hantera({"cmd": "las_nu", "pw": "Foralder123"})["ok"])
        self.assertEqual(self.t.kvar(), 0)

    def test_toabesok_pausar_och_mus_efter_en_minut_avslutar(self):
        self.ticka(5)
        fore = self.t.data["my_ms"]
        self.assertTrue(self.t.hantera({"cmd": "toa"})["ok"])  # inget lösenord
        st = self.t.skriv_status()
        self.assertTrue(st["toa_aktiv"])
        self.assertEqual(st["toa_antal_kvar"], g.TOA_PER_DAG - 1)
        self.assertEqual(self.t.hantera({"cmd": "toa"})["fel"], "Toabesöket pågår redan.")
        # Musen under första minuten avslutar inte pausen.
        self.akt.senaste_inmatning = self.klocka.t + 30
        self.ticka(g.TOA_GRANS_S + 10)
        self.assertTrue(self.t.skriv_status()["toa_aktiv"])
        self.assertEqual(self.t.data["my_ms"], fore)
        # Musen efter första minuten gör det.
        self.akt.senaste_inmatning = self.klocka.t
        self.ticka(2)
        self.assertFalse(self.t.skriv_status()["toa_aktiv"])
        self.ticka(5)
        self.assertGreater(self.t.data["my_ms"], fore + 3000)

    def test_toabesok_slutar_efter_fem_minuter_och_bara_tva_per_dag(self):
        self.assertTrue(self.t.hantera({"cmd": "toa"})["ok"])
        self.ticka(g.TOA_PAUS_S - 5)
        self.assertTrue(self.t.skriv_status()["toa_aktiv"])
        self.assertEqual(self.t.data["my_ms"], 0)
        self.ticka(10)
        self.assertFalse(self.t.skriv_status()["toa_aktiv"])
        self.assertGreater(self.t.data["my_ms"], 0)
        self.assertTrue(self.t.hantera({"cmd": "toa"})["ok"])
        self.ticka(g.TOA_PAUS_S + 2)
        r = self.t.hantera({"cmd": "toa"})
        self.assertFalse(r["ok"])
        self.assertIn("använt dina 2", r["fel"])
        self.t.spara()
        self.assertEqual(g.las_json(g.USAGE)["toa_antal"], 2)
        # Nästa dag finns två nya.
        self.assertEqual(g.ny_dag("2030-01-01", self.t.data)["toa_antal"], 0)

    def test_toabesok_nekas_nar_tiden_ar_slut_eller_pausad(self):
        self.assertTrue(self.t.hantera({"cmd": "paus", "pw": "Foralder123", "paus": True})["ok"])
        self.assertEqual(self.t.hantera({"cmd": "toa"})["fel"], "Timern är redan pausad.")
        self.assertTrue(self.t.hantera({"cmd": "paus", "pw": "Foralder123", "paus": False})["ok"])
        self.assertTrue(self.t.hantera({"cmd": "las_nu", "pw": "Foralder123"})["ok"])
        self.assertIn("slut", self.t.hantera({"cmd": "toa"})["fel"])
        self.assertEqual(self.t.data["toa_antal"], 0)

    def test_utan_server_fortsatter(self):
        self.t.enhet["url"] = "http://127.0.0.1:9"  # ingen lyssnar
        self.ticka(3)
        self.vanta_synk()
        self.ticka(2)
        self.assertIsNotNone(self.t.synkfel)
        self.assertGreater(self.t.kvar(), 0)
        self.assertGreater(self.t.data["my_ms"], 0)

    def test_borttagen_i_appen(self):
        self.t.enhet["token"] = "fel"
        self.t.tick()
        self.vanta_synk()
        self.assertTrue(self.t.ej_kopplad)

    def test_inte_kopplad_begransar_inte(self):
        os.unlink(g.ENHET)
        t = tjanst.Tjanst(aktivitet=self.akt, sessionskalla=lambda: self.sessioner, lasare=self.lasare, klocka=self.klocka)
        t.tick()
        self.assertTrue(t.hantera({"cmd": "pam_tid", "user": "barn1"})["tid_kvar"])
        self.assertFalse(t.skriv_status()["kopplad"])

    def test_saknad_config_hindrar_foraldraatgard(self):
        os.unlink(g.CONFIG)
        r = self.t.hantera({"cmd": "las_upp", "pw": "x"})
        self.assertFalse(r["ok"])
        self.assertIn("--set-password", r["fel"])

    def test_status_ar_lasbar_for_alla(self):
        self.t.tick()
        self.assertEqual(os.stat(g.STATUS).st_mode & 0o777, 0o644)
        self.assertEqual(os.stat(g.USAGE).st_mode & 0o777, 0o600) if os.path.exists(g.USAGE) else None


# ---------------------------------------------------------------- PAM-hjälparen


class TestPamHjalp(unittest.TestCase):
    def kor(self, lage, svar=None, fel=None, stdin=b""):
        def fraga(begaran, timeout):
            self.begaran = begaran
            if fel:
                raise fel
            return svar
        with mock.patch.object(g, "fraga_tjansten", side_effect=fraga), \
                mock.patch.object(sys, "stdin", io.TextIOWrapper(io.BytesIO(stdin))), \
                mock.patch.dict(os.environ, {"PAM_USER": "barn1"}):
            return pamhjalp.main(["pam-hjalp", lage])

    def test_tid_kvar(self):
        self.assertEqual(self.kor("tid-kvar", {"ok": True, "tid_kvar": True}), 0)
        self.assertEqual(self.begaran, {"cmd": "pam_tid", "user": "barn1"})
        self.assertEqual(self.kor("tid-kvar", {"ok": True, "tid_kvar": False}), 1)

    def test_tjansten_svarar_inte_ger_nej(self):
        self.assertEqual(self.kor("tid-kvar", fel=ConnectionRefusedError()), 1)
        self.assertEqual(self.kor("foralder", fel=FileNotFoundError(), stdin=b"Foralder123\0"), 1)

    def test_foraldralosen(self):
        self.assertEqual(self.kor("foralder", {"ok": True}, stdin=b"Foralder123\0"), 0)
        self.assertEqual(self.begaran["pw"], "Foralder123")
        self.assertEqual(self.begaran["cmd"], "las_upp")
        self.assertNotIn("minuter", self.begaran)
        self.assertEqual(self.begaran["kalla"], "inloggning")
        self.assertEqual(self.kor("foralder", {"ok": False}, stdin=b"fel\0"), 1)
        self.assertEqual(self.kor("foralder", {"ok": True}, stdin=b""), 1)

    def test_okant_lage(self):
        self.assertEqual(self.kor("", {"ok": True, "tid_kvar": True}), 1)


if __name__ == "__main__":
    unittest.main()
