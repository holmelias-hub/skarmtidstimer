"""skarmtidstimerd – tjänsten som körs som root (systemd).

Räknar barnets aktiva tid, synkar med telefonappen, låser barnets sessioner när
tiden är slut och svarar PAM-hjälparen och fönstren via en Unix-socket.
"""
import glob
import json
import os
import select
import signal
import socketserver
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request

from . import gemensam as g


def logg(text):
    print(text, flush=True)  # hamnar i journalen: journalctl -u skarmtidstimer


# ---------------------------------------------------------------- aktivitet


class Aktivitet:
    """Inmatning (tangentbord, mus, handkontroll) via /dev/input och ljud via ALSA."""

    def __init__(self, inmatning_glob="/dev/input/event*", ljud_glob="/proc/asound/card*/pcm*p/sub*/status"):
        self._inmatning_glob = inmatning_glob
        self._ljud_glob = ljud_glob
        self._fds = {}
        self._nasta_skanning = 0.0
        self.senaste_inmatning = time.monotonic()
        self.senaste_ljud = -1e9
        self.orsak = ""

    def _skanna(self):
        finns = set(glob.glob(self._inmatning_glob))
        for sokvag in list(self._fds):
            if sokvag not in finns:
                os.close(self._fds.pop(sokvag))
        for sokvag in finns - set(self._fds):
            try:
                self._fds[sokvag] = os.open(sokvag, os.O_RDONLY | os.O_NONBLOCK)
            except OSError:
                pass

    def _las_inmatning(self):
        if not self._fds:
            return False
        try:
            redo, _, _ = select.select(list(self._fds.values()), [], [], 0)
        except (OSError, ValueError):
            self._nasta_skanning = 0
            return False
        nagot = False
        for fd in redo:
            try:
                while os.read(fd, 4096):
                    nagot = True
            except BlockingIOError:
                pass
            except OSError:
                self._nasta_skanning = 0  # enheten försvann
        return nagot

    def ljud_spelas(self):
        for fil in glob.glob(self._ljud_glob):
            try:
                with open(fil) as f:
                    if "RUNNING" in f.read():
                        return True
            except OSError:
                pass
        return False

    def aktiv(self):
        nu = time.monotonic()
        if nu >= self._nasta_skanning:
            self._skanna()
            self._nasta_skanning = nu + 10
        if self._las_inmatning():
            self.senaste_inmatning = nu
        if self.ljud_spelas():
            self.senaste_ljud = nu
        if nu - self.senaste_inmatning < g.INAKTIV_GRANS_S:
            self.orsak = "inmatning"
            return True
        if nu - self.senaste_ljud < g.INAKTIV_GRANS_S:
            self.orsak = "ljud"
            return True
        self.orsak = "inaktiv"
        return False


# ---------------------------------------------------------------- sessioner (systemd-logind)


def kor(cmd, timeout=10, **kw):
    return subprocess.run(cmd, capture_output=True, text=True, timeout=timeout, **kw)


def som_anvandare(anvandare, uid, cmd, timeout=10):
    """Kör ett kommando i barnets grafiska session (för låsskärm och aviseringar)."""
    miljo = ["env", f"DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/{uid}/bus", f"XDG_RUNTIME_DIR=/run/user/{uid}",
             "DISPLAY=:0", "LANG=C.UTF-8", "LC_MESSAGES=C"]
    return kor(["runuser", "-u", anvandare, "--"] + miljo + cmd, timeout=timeout)


class Session:
    def __init__(self, sid, egenskaper):
        self.id = sid
        self.anvandare = egenskaper.get("Name", "")
        self.uid = int(egenskaper.get("User", "0") or 0)
        self.aktiv = egenskaper.get("Active") == "yes" and egenskaper.get("State") == "active"
        self.last_hint = egenskaper.get("LockedHint") == "yes"
        self.typ = egenskaper.get("Type", "")
        self.klass = egenskaper.get("Class", "")


def barnsessioner():
    try:
        r = kor(["loginctl", "list-sessions", "--no-legend", "--no-pager"])
    except (OSError, subprocess.SubprocessError):
        return []
    ut = []
    for rad in r.stdout.splitlines():
        delar = rad.split()
        if len(delar) < 3 or not g.ar_barn(delar[2]):
            continue
        try:
            s = kor(["loginctl", "show-session", delar[0], "--no-pager",
                     "-p", "Name", "-p", "User", "-p", "Active", "-p", "State", "-p", "LockedHint", "-p", "Type", "-p", "Class"])
        except (OSError, subprocess.SubprocessError):
            continue
        egen = dict(x.split("=", 1) for x in s.stdout.splitlines() if "=" in x)
        sess = Session(delar[0], egen)
        if sess.klass.startswith("user") and g.ar_barn(sess.anvandare):
            ut.append(sess)
    return ut


class Lasare:
    """Låser barnets sessioner med Cinnamons låsskärm och kontrollerar att det lyckades."""

    LAS_IGEN_S = 10
    AVSLUTA_EFTER_S = 45

    def __init__(self):
        self._forsok = {}       # session-id -> första låsförsöket (monotonic)
        self._senast = {}       # session-id -> senaste låsförsöket
        self._skarmsl = {}      # session-id -> (tid, låst) cache för skärmsläckarens svar

    def ar_last(self, s):
        if s.last_hint:
            return True
        if s.typ not in ("x11", "wayland"):
            return False
        nu = time.monotonic()
        t, svar = self._skarmsl.get(s.id, (0.0, False))
        if nu - t > 5:
            try:
                r = som_anvandare(s.anvandare, s.uid, ["cinnamon-screensaver-command", "--query"], timeout=5)
                text = r.stdout.lower()
                svar = r.returncode == 0 and "is active" in text
            except (OSError, subprocess.SubprocessError):
                svar = False
            self._skarmsl[s.id] = (nu, svar)
        return svar

    def glom(self, s):
        self._skarmsl.pop(s.id, None)

    def upprätthall(self, sessioner):
        """Körs medan tiden är slut. Låser olåsta barnsessioner; avslutar dem som inte går att låsa."""
        nu = time.monotonic()
        for s in sessioner:
            if not s.aktiv or self.ar_last(s):
                self._forsok.pop(s.id, None)
                continue
            forst = self._forsok.setdefault(s.id, nu)
            if nu - self._senast.get(s.id, 0) >= self.LAS_IGEN_S:
                self._senast[s.id] = nu
                self._las(s)
            elif nu - forst > self.AVSLUTA_EFTER_S:
                logg(f"Session {s.id} ({s.anvandare}) gick inte att låsa – avslutas.")
                kor(["loginctl", "terminate-session", s.id])
                self._forsok.pop(s.id, None)

    def _las(self, s):
        logg(f"Låser session {s.id} ({s.anvandare}, {s.typ}).")
        self.glom(s)
        if s.typ in ("x11", "wayland"):
            try:
                r = som_anvandare(s.anvandare, s.uid, ["cinnamon-screensaver-command", "--lock", "--away-message", "Nu är tiden slut"])
                if r.returncode != 0:
                    som_anvandare(s.anvandare, s.uid, ["cinnamon-screensaver-command", "--lock"])
            except (OSError, subprocess.SubprocessError) as e:
                logg(f"cinnamon-screensaver-command: {e}")
        try:
            kor(["loginctl", "lock-session", s.id])
        except (OSError, subprocess.SubprocessError) as e:
            logg(f"loginctl lock-session: {e}")

    def avisera(self, sessioner, rubrik, text):
        for s in sessioner:
            if s.typ in ("x11", "wayland"):
                try:
                    som_anvandare(s.anvandare, s.uid, ["notify-send", "-u", "critical", "-a", "Skärmtidstimer",
                                                      "-i", "skarmtidstimer", rubrik, text], timeout=5)
                except (OSError, subprocess.SubprocessError):
                    pass


# ---------------------------------------------------------------- telefonappen (Supabase)


class ApiFel(Exception):
    def __init__(self, text, ej_kopplad=False):
        super().__init__(text)
        self.ej_kopplad = ej_kopplad


def anropa(url, nyckel, funktion, data, timeout=15):
    req = urllib.request.Request(
        f"{url.rstrip('/')}/rest/v1/rpc/{funktion}",
        data=json.dumps(data).encode("utf-8"),
        headers={"apikey": nyckel, "Content-Type": "application/json", "Accept": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as svar:
            return json.loads(svar.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        text = e.read().decode("utf-8", "replace")
        try:
            text = json.loads(text).get("message", text)
        except ValueError:
            pass
        raise ApiFel(f"{e.code}: {text}", "inte kopplad" in text) from None


# ---------------------------------------------------------------- tjänsten


class Tjanst:
    def __init__(self, aktivitet=None, sessionskalla=barnsessioner, lasare=None, klocka=time.monotonic):
        self.las = threading.RLock()
        self.aktivitet = aktivitet or Aktivitet()
        self.sessionskalla = sessionskalla
        self.lasare = lasare or Lasare()
        self.klocka = klocka
        self.sparr = g.Sparr(klocka)
        # Vid låst skärm provas även barnets eget lösenord som föräldralösenord. Därför tål
        # inloggningsrutan fler fel innan väntetiden börjar, och den påverkar inte föräldrafönstret.
        self.sparr_inloggning = g.Sparr(klocka, grans=10)
        self.enhet = self._las_enhet()
        self.data = self._las_usage()
        self.raknar = False
        self.synkfel = None
        self.ej_kopplad = False
        self.varning_nr = 0
        self.sista_varning_nr = 0
        self._forra_kvar = g.kvar_s(self.data)
        self._forra_tick = klocka()
        self._nasta_synk = 0.0
        self._synkar = False
        self._sparad = 0.0
        self._andrad = False
        self._slut_sedan = None
        self._sessioner = []
        self._toa_start = None  # klockans tid när toabesöket började

    # -- filer

    def _las_enhet(self):
        try:
            e = g.las_json(g.ENHET)
            return e if e.get("token") else None
        except (OSError, ValueError):
            return None

    def _las_usage(self):
        try:
            d = g.normalisera(g.las_json(g.USAGE))
            if d["day"] == g.idag():
                return d
            return g.ny_dag(g.idag(), d)
        except (OSError, ValueError, KeyError, TypeError):
            return g.ny_dag(g.idag())

    def spara(self):
        with self.las:
            try:
                g.skriv_json(g.USAGE, self.data)
                self._andrad = False
            except OSError as e:
                logg(f"usage.json kunde inte sparas: {e}")
            self._sparad = self.klocka()

    # -- räkning

    @property
    def aktiv(self):
        return self.enhet is not None

    def kvar(self):
        return g.kvar_s(self.data) if self.aktiv else 24 * 3600.0

    def tick(self):
        nu = self.klocka()
        delta = min(max(nu - self._forra_tick, 0.0), 2.0)  # viloläge räknas inte
        self._forra_tick = nu
        sessioner = self.sessionskalla()
        self._sessioner = sessioner
        # Låsläget kan kräva ett anrop till skärmsläckaren – gör det innan tjänstens lås tas.
        i_bruk = [s for s in sessioner if s.aktiv and not self.lasare.ar_last(s)] if self.aktiv else []
        aktivitet = bool(i_bruk) and self.aktivitet.aktiv()
        aviseringar = []
        upprätthall = False

        with self.las:
            if not self.aktiv:
                self.raknar = False
                self.skriv_status()
                return
            dag = g.idag()
            if self.data["day"] != dag:
                logg(f"Ny dag {dag} – dagens tid nollställs.")
                self.data = g.ny_dag(dag, self.data)
                self._andrad = True
                self._nasta_synk = 0
                self._toa_start = None

            if self._toa_start is not None:
                self._kolla_toa(nu)

            slut = self.kvar() <= 0
            self.raknar = aktivitet and not slut and not self.data["paused"] and self._toa_start is None
            if self.raknar:
                self.data["my_ms"] += int(delta * 1000)
                self._andrad = True

            kvar = self.kvar()
            if self._forra_kvar > g.VARNING_S >= kvar > 0 and g.tillatet_s(self.data) > g.VARNING_S:
                self.varning_nr += 1
                logg("Förvarning: 5 minuter kvar.")
                aviseringar.append(("5 minuter kvar", "Dags att avsluta och spara!"))
            if self._forra_kvar > g.SISTA_VARNING_S >= kvar > 0 and g.tillatet_s(self.data) > g.SISTA_VARNING_S:
                self.sista_varning_nr += 1
                logg("Sista varningen: 30 sekunder kvar.")
                aviseringar.append(("30 sekunder kvar", "Spara nu – datorn låses snart."))
            self._forra_kvar = kvar

            if kvar <= 0:
                if self._slut_sedan is None:
                    self._slut_sedan = nu
                    logg("Tiden är slut.")
                    aviseringar.append(("Nu är tiden slut", "Datorn låses om några sekunder."))
                upprätthall = nu - self._slut_sedan >= 5  # visa meddelandet först
                if g.TESTLAGE and nu - self._slut_sedan > 120:
                    logg("Testläge: låsningen hävs automatiskt efter 2 minuter.")
                    saknas = max(0, int(g.anvant_s(self.data) - g.tillatet_s(self.data)))
                    self.data["local_extra_minutes"] += -(-saknas // g.ENHET_S) + 5
                    g.las_upp(self.data)
                    self._andrad = True
            elif self._slut_sedan is not None:
                self._slut_sedan = None
                logg("Tid finns igen.")

            if not self._synkar and nu >= self._nasta_synk:
                self._starta_synk()
            if self._andrad and nu - self._sparad > 5:
                self.spara()
            self.skriv_status()

        for rubrik, text in aviseringar:
            self.lasare.avisera(sessioner, rubrik, text)
        if upprätthall:
            self.lasare.upprätthall(sessioner)

    # -- toabesök

    def toa_hinder(self):
        """Varför ett toabesök inte går att starta, eller None om det går."""
        d = self.data
        if not self.aktiv:
            return "Datorn är inte kopplad till telefonappen."
        if self.kvar() <= 0:
            return "Tiden är slut för i dag."
        if d["paused"]:
            return "Timern är redan pausad."
        if self._toa_start is not None:
            return "Toabesöket pågår redan."
        if d["toa_antal"] >= g.TOA_PER_DAG:
            return f"Du har använt dina {g.TOA_PER_DAG} toabesök i dag."
        return None

    def toa_kvar_s(self):
        if self._toa_start is None:
            return 0.0
        return max(0.0, self._toa_start + g.TOA_PAUS_S - self.klocka())

    def _starta_toa(self):
        with self.las:
            hinder = self.toa_hinder()
            if hinder:
                logg(f"Toabesök nekat: {hinder}")
                return {"ok": False, "fel": hinder}
            self.data["toa_antal"] += 1
            self._toa_start = self.klocka()
            self.raknar = False
            logg(f"Toabesök {self.data['toa_antal']} av {g.TOA_PER_DAG}: tiden pausas i högst {g.TOA_PAUS_S} s.")
            self.spara()
            self.skriv_status()
        return {"ok": True}

    def _kolla_toa(self, nu):
        gatt = nu - self._toa_start
        orsak = None
        if gatt < 0 or gatt >= g.TOA_PAUS_S:
            orsak = "pausen är slut"
        elif gatt >= g.TOA_GRANS_S and self.aktivitet.senaste_inmatning > self._toa_start + g.TOA_GRANS_S:
            orsak = "mus eller tangentbord användes"
        if orsak:
            self._toa_start = None
            logg(f"Toabesök slut ({orsak}) efter {g.min_sek(gatt)}.")

    # -- synk

    def _starta_synk(self):
        self._synkar = True
        self._nasta_synk = self.klocka() + g.SYNK_S
        dag, sek = self.data["day"], int(self.data["my_ms"] // 1000)
        threading.Thread(target=self._synka, args=(dag, sek), daemon=True).start()

    def _synka(self, dag, sek):
        e = self.enhet
        try:
            r = anropa(e.get("url") or g.STANDARD_URL, e.get("key") or g.STANDARD_NYCKEL, "device_sync",
                       {"p_token": e["token"], "p_day": dag, "p_seconds": sek})
        except (ApiFel, OSError, ValueError) as fel:
            with self.las:
                self.ej_kopplad = isinstance(fel, ApiFel) and fel.ej_kopplad
                if str(fel) != self.synkfel:
                    logg(f"Synk misslyckades: {fel}")
                self.synkfel = str(fel)
                self._synkar = False
            return
        with self.las:
            self._synkar = False
            self.synkfel = None
            self.ej_kopplad = False
            d = self.data
            d["child_name"] = r.get("child_name", d["child_name"])
            d["weekday_minutes"] = int(r["weekday_minutes"])
            d["weekend_minutes"] = int(r["weekend_minutes"])
            d["last_sync_utc"] = g.nu_utc()
            if r.get("day") == d["day"] == dag:
                mine = int(r["my_seconds"])
                if mine * 1000 > d["my_ms"]:
                    d["my_ms"] = mine * 1000  # redan rapporterad tid går inte att bli av med
                d["others_seconds"] = max(0, int(r["used_seconds"]) - mine)
                d["server_extra_minutes"] = int(r["extra_minutes"])
                d["server_locked"] = bool(r["locked"])
                d["server_changed_utc"] = r.get("changed_at") or ""
            self._andrad = True

    def synka_snart(self):
        self._nasta_synk = 0

    # -- status till fönstren

    def skriv_status(self):
        d = self.data
        kvar = self.kvar()
        s = {
            "kopplad": self.aktiv,
            "barn": d["child_name"] or (self.enhet or {}).get("child_name", ""),
            "kvar_s": round(kvar, 1),
            "tillatet_s": g.tillatet_s(d) if self.aktiv else 0,
            "slut": self.aktiv and kvar <= 0,
            "pausad": d["paused"],
            "last": g.last(d),
            "raknar": self.raknar,
            "toa_aktiv": self._toa_start is not None,
            "toa_kvar_s": round(self.toa_kvar_s(), 1),
            "toa_antal_kvar": max(0, g.TOA_PER_DAG - d["toa_antal"]),
            "toa_hinder": self.toa_hinder(),
            "varning_nr": self.varning_nr,
            "sista_varning_nr": self.sista_varning_nr,
            "senaste_synk": d["last_sync_utc"],
            "synkfel": self.synkfel,
            "ej_kopplad": self.ej_kopplad,
            "enhet_s": g.ENHET_S,
            "testlage": g.TESTLAGE,
            "uppdaterad": g.nu_utc(),
        }
        try:
            g.skriv_json(g.STATUS, s, lage=0o644)
        except OSError:
            pass
        return s

    # -- begäranden från PAM-hjälparen och fönstren

    def hantera(self, b):
        cmd = b.get("cmd")
        if cmd == "status":
            with self.las:
                return {"ok": True, "status": self.skriv_status()}
        if cmd == "pam_tid":
            with self.las:
                barn = g.ar_barn(str(b.get("user", "")))
                return {"ok": True, "tid_kvar": (not barn) or (not self.aktiv) or self.kvar() > 0}
        if cmd == "toa":
            return self._starta_toa()  # barnet själv, inget lösenord
        if cmd in ("las_upp", "las_nu", "paus"):
            return self._foralderatgard(cmd, b)
        return {"ok": False, "fel": "Okänt kommando"}

    def _foralderatgard(self, cmd, b):
        config, fel = g.las_config()
        if fel:
            return {"ok": False, "fel": fel}
        sparr = self.sparr_inloggning if b.get("kalla") == "inloggning" else self.sparr
        with self.las:
            vanta = sparr.kvar()
        if vanta > 0:
            return {"ok": False, "fel": f"För många felaktiga försök. Vänta {int(vanta) + 1} sekunder.", "vanta_s": vanta}
        if not g.verifiera(config, str(b.get("pw", ""))):
            with self.las:
                sparr.misslyckat()
                logg(f"Fel föräldralösenord{' vid inloggningen' if sparr is self.sparr_inloggning else ''} ({sparr.fel} i rad).")
            return {"ok": False, "fel": "Fel lösenord."}
        with self.las:
            sparr.lyckat()
            if not self.aktiv:
                return {"ok": False, "fel": "Datorn är inte kopplad till telefonappen. Kör: sudo skarmtidstimer --koppla"}
            if cmd == "las_upp":
                if g.dagens_tid_slut(self.data):
                    return {"ok": False, "fel": "Dagens tid är slut. Extra tid kan inte ges."}
                if not g.last(self.data):
                    return {"ok": True}  # inget att låsa upp
                g.las_upp(self.data)
                logg("Förälder: låste upp.")
            elif cmd == "las_nu":
                g.las_nu(self.data)
                logg("Förälder: lås nu.")
            else:
                self.data["paused"] = bool(b.get("paus"))
                logg("Förälder: räkningen pausad." if self.data["paused"] else "Förälder: räkningen fortsätter.")
            self._forra_kvar = self.kvar()
            self.spara()
            self.skriv_status()
        return {"ok": True}


# ---------------------------------------------------------------- socket och huvudloop


def starta_socket(tjanst):
    class Hanterare(socketserver.StreamRequestHandler):
        def handle(self):
            try:
                rad = self.rfile.readline(8192)
                svar = tjanst.hantera(json.loads(rad.decode("utf-8")))
            except Exception as e:  # svara alltid, krascha aldrig tjänsten
                svar = {"ok": False, "fel": f"Fel: {e}"}
            self.wfile.write(json.dumps(svar, ensure_ascii=False).encode("utf-8") + b"\n")

    class Server(socketserver.ThreadingMixIn, socketserver.UnixStreamServer):
        daemon_threads = True

    os.makedirs(g.RUN, exist_ok=True)
    os.chmod(g.RUN, 0o755)
    try:
        os.unlink(g.SOCKET)
    except FileNotFoundError:
        pass
    server = Server(g.SOCKET, Hanterare)
    os.chmod(g.SOCKET, 0o666)  # alla får fråga; föräldraåtgärder kräver lösenordet
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server


def kontroll():
    """Hälsokontroll efter en uppdatering: alla delar går att läsa in."""
    from . import kommando, pamhjalp  # noqa: F401
    g.brum_wav(0.01)
    return 0


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if "--kontroll" in argv:
        return kontroll()
    tjanst = Tjanst()
    logg(f"Skärmtidstimer startar. Kopplad: {tjanst.aktiv}, testläge: {g.TESTLAGE}.")
    _, fel = g.las_config()
    if fel:
        logg(fel)
    server = starta_socket(tjanst)
    stopp = threading.Event()

    def avsluta(*_):
        stopp.set()

    signal.signal(signal.SIGTERM, avsluta)
    signal.signal(signal.SIGINT, avsluta)
    while not stopp.is_set():
        try:
            tjanst.tick()
        except Exception as e:  # en enstaka miss får inte stoppa tjänsten
            logg(f"Fel i tick: {e!r}")
        stopp.wait(1.0)
    tjanst.spara()
    server.shutdown()
    logg("Skärmtidstimer avslutas.")


if __name__ == "__main__":
    sys.exit(main())
