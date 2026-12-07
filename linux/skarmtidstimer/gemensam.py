"""Gemensamma delar: sökvägar, föräldralösenord, dagsgränsens regler och kontakt med tjänsten.

Samma regler som Windows-versionen (windows/src/Core/Budget.cs) och telefonappen (app/app.js).
"""
import base64
import io
import math
import wave
import datetime as dt
import grp
import hashlib
import hmac
import json
import os
import pwd
import socket
import tempfile

from . import testlage

# Testerna flyttar alla filer med SKARMTIDSTIMER_ROT. Den installerade versionen bryr sig aldrig
# om variabeln, så ett barn kan inte peka PAM-hjälparen till egna filer.
ROT = "" if __file__.startswith("/usr/lib/") else os.environ.get("SKARMTIDSTIMER_ROT", "")
ETC = ROT + "/etc/skarmtidstimer"
VAR = ROT + "/var/lib/skarmtidstimer"
RUN = ROT + "/run/skarmtidstimer"
CONFIG = ETC + "/config.json"
ENHET = ETC + "/enhet.json"
USAGE = VAR + "/usage.json"
STATUS = RUN + "/status.json"
SOCKET = RUN + "/socket"
GRUPP = "skarmtid"

STANDARD_URL = "https://yotpgbwjaafuhplfyzjw.supabase.co"
STANDARD_NYCKEL = "sb_publishable_qLlyKIGKJU44VHrD9BaOWA_TeRd7Lpp"

TESTLAGE = testlage.TESTLAGE
# En "minut" är en sekund i testläget, så att allt går att prova snabbt.
ENHET_S = 1 if TESTLAGE else 60
ENHET_KORT = "s" if TESTLAGE else "min"
VARNING_S = 5 * ENHET_S
SISTA_VARNING_S = 2 if TESTLAGE else 30
INAKTIV_GRANS_S = 30 if TESTLAGE else 5 * 60
# Toabesök: barnet pausar själv tiden i högst 5 minuter, högst två gånger per dag. Efter första
# minuten avslutar mus eller tangentbord pausen.
TOA_PAUS_S = 5 * ENHET_S
TOA_GRANS_S = ENHET_S
TOA_PER_DAG = 2
SYNK_S = 20

# ---------------------------------------------------------------- filer


def las_json(sokvag):
    with open(sokvag, encoding="utf-8") as f:
        return json.load(f)


def skriv_json(sokvag, data, lage=0o600):
    """Skriver atomiskt (temporär fil + byt namn) med angivna rättigheter."""
    mapp = os.path.dirname(sokvag)
    os.makedirs(mapp, exist_ok=True)
    fd, tmp = tempfile.mkstemp(dir=mapp, prefix=".tmp-")
    try:
        os.fchmod(fd, lage)
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False, indent=2)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, sokvag)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


# ---------------------------------------------------------------- föräldralösenord (samma format som Windows)

ITERATIONER = 600_000


def skapa_hash(losen):
    salt = os.urandom(16)
    h = hashlib.pbkdf2_hmac("sha256", losen.encode("utf-8"), salt, ITERATIONER, 32)
    return {
        "version": 1,
        "algorithm": "PBKDF2-SHA256",
        "iterations": ITERATIONER,
        "salt": base64.b64encode(salt).decode(),
        "hash": base64.b64encode(h).decode(),
    }


def las_config():
    """Returnerar (config, None) eller (None, felmeddelande)."""
    try:
        c = las_json(CONFIG)
    except FileNotFoundError:
        return None, f"Föräldralösenord saknas. Kör: sudo skarmtidstimer --set-password"
    except (OSError, ValueError) as e:
        return None, f"{CONFIG} kan inte läsas ({e}). Kör: sudo skarmtidstimer --set-password"
    try:
        if c.get("algorithm") != "PBKDF2-SHA256" or int(c.get("iterations", 0)) < 100_000:
            raise ValueError("okänd algoritm")
        if len(base64.b64decode(c["salt"])) < 16 or len(base64.b64decode(c["hash"])) != 32:
            raise ValueError("fel längd")
    except (KeyError, ValueError, TypeError) as e:
        return None, f"{CONFIG} är trasig ({e}). Kör: sudo skarmtidstimer --set-password"
    return c, None


def verifiera(config, losen):
    salt = base64.b64decode(config["salt"])
    vantat = base64.b64decode(config["hash"])
    h = hashlib.pbkdf2_hmac("sha256", losen.encode("utf-8"), salt, int(config["iterations"]), len(vantat))
    return hmac.compare_digest(h, vantat)


class Sparr:
    """Väntetid efter felaktiga föräldralösenord: 3 fel (grans) ger 30 s, sedan dubbelt så länge (max 5 min)."""

    def __init__(self, klocka, grans=3):
        self._klocka = klocka
        self.grans = grans
        self.fel = 0
        self.till = 0.0

    def kvar(self):
        return max(0.0, self.till - self._klocka())

    def misslyckat(self):
        self.fel += 1
        if self.fel >= self.grans:
            self.till = self._klocka() + min(300, 30 * 2 ** min(8, self.fel - self.grans))

    def lyckat(self):
        self.fel = 0
        self.till = 0.0


# ---------------------------------------------------------------- barnkonton


def ar_barn(anvandare):
    """Medlem i gruppen skarmtid (som extra- eller primärgrupp)."""
    try:
        g = grp.getgrnam(GRUPP)
    except KeyError:
        return False
    if anvandare in g.gr_mem:
        return True
    try:
        return pwd.getpwnam(anvandare).pw_gid == g.gr_gid
    except KeyError:
        return False


# ---------------------------------------------------------------- dagsgränsen

FALT = {
    "day": "", "my_ms": 0, "others_seconds": 0, "weekday_minutes": 60, "weekend_minutes": 120,
    "server_extra_minutes": 0, "server_locked": False, "server_changed_utc": "",
    "local_extra_minutes": 0, "local_unlimited": False, "local_locked": False, "local_changed_utc": "",
    "paused": False, "child_name": "", "last_sync_utc": "", "toa_antal": 0,
}


def idag():
    return dt.date.today().isoformat()


def ny_dag(dag, tidigare=None):
    d = dict(FALT)
    d["day"] = dag
    if tidigare:
        for k in ("weekday_minutes", "weekend_minutes", "child_name", "last_sync_utc"):
            d[k] = tidigare.get(k, d[k])
    return d


def normalisera(d):
    ut = dict(FALT)
    ut.update({k: d[k] for k in FALT if k in d})
    dt.date.fromisoformat(ut["day"])  # kastar vid ogiltigt datum
    return ut


def ar_helg(dag):
    return dt.date.fromisoformat(dag).weekday() >= 5


def bas_minuter(d):
    return d["weekend_minutes"] if ar_helg(d["day"]) else d["weekday_minutes"]


def tillatet_s(d):
    return max(0, bas_minuter(d) + d["server_extra_minutes"] + d["local_extra_minutes"]) * ENHET_S


def anvant_s(d):
    return d["my_ms"] / 1000 + d["others_seconds"]


def tolka_utc(s):
    if not s:
        return None
    t = dt.datetime.fromisoformat(s.replace("Z", "+00:00"))
    return t if t.tzinfo else t.replace(tzinfo=dt.timezone.utc)


def nu_utc():
    return dt.datetime.now(dt.timezone.utc).isoformat()


def last(d):
    """Senaste föräldraåtgärden avgör: lås/upplåsning i telefonen eller vid datorn."""
    server, lokal = tolka_utc(d["server_changed_utc"]), tolka_utc(d["local_changed_utc"])
    if server is None and lokal is None:
        return False
    if lokal is None or (server is not None and server > lokal):
        return bool(d["server_locked"])
    return bool(d["local_locked"])


def kvar_s(d):
    if last(d):
        return 0.0
    if d["local_unlimited"]:
        return 24 * 3600.0
    return max(0.0, tillatet_s(d) - anvant_s(d))


def ge_extra(d, minuter):
    """Föräldern ger extra tid vid datorn. minuter < 0 = fritt resten av dagen."""
    if minuter < 0:
        d["local_unlimited"] = True
    else:
        d["local_extra_minutes"] += minuter
        saknas = minuter * ENHET_S - (tillatet_s(d) - anvant_s(d))
        if saknas > 0:  # mer tid använd på andra datorer – se till att just så mycket blir kvar
            d["local_extra_minutes"] += -(-int(saknas) // ENHET_S)
    d["local_locked"] = False
    d["local_changed_utc"] = nu_utc()
    d["paused"] = False


def las_nu(d):
    d["local_locked"] = True
    d["local_unlimited"] = False
    d["local_changed_utc"] = nu_utc()


def text_kvar(sekunder):
    if TESTLAGE:
        return f"{int(-(-sekunder // 1))} s"
    if sekunder >= 60:
        m = int(-(-sekunder // 60))
        return f"{m // 60} h {m % 60} min" if m >= 120 else f"{m} min"
    return f"0:{int(-(-sekunder // 1)):02d}"


# ---------------------------------------------------------------- ljudsignalen


def brum_wav(sekunder=0.6, frekvens=150.0, takt=22050):
    """Kort brummande signal som WAV: mjukt klippt sinus som pulserar 30 gånger i sekunden."""
    ut = io.BytesIO()
    n = int(sekunder * takt)
    ramp = int(0.02 * takt)
    data = bytearray()
    for i in range(n):
        t = i / takt
        ton = math.tanh(3 * math.sin(2 * math.pi * frekvens * t)) / math.tanh(3)
        puls = 0.65 + 0.35 * math.sin(2 * math.pi * 30 * t)
        kant = min(1.0, i / ramp, (n - 1 - i) / ramp)
        data += int(0.45 * 32767 * ton * puls * kant).to_bytes(2, "little", signed=True)
    with wave.open(ut, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(takt)
        w.writeframes(bytes(data))
    return ut.getvalue()


# ---------------------------------------------------------------- kontakt med tjänsten (Unix-socket)


def fraga_tjansten(begaran, timeout=15.0):
    s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    s.settimeout(timeout)
    try:
        s.connect(SOCKET)
        s.sendall(json.dumps(begaran).encode("utf-8") + b"\n")
        data = b""
        while not data.endswith(b"\n"):
            bit = s.recv(4096)
            if not bit:
                break
            data += bit
        return json.loads(data.decode("utf-8"))
    finally:
        s.close()


def min_sek(sek):
    """'4:59' – minuter och sekunder, avrundat uppåt."""
    s = max(0, math.ceil(sek))
    return f"{s // 60}:{s % 60:02d}"


def las_status():
    try:
        return las_json(STATUS)
    except (OSError, ValueError):
        return None
