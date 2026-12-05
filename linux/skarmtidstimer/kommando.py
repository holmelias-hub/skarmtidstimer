"""Kommandot skarmtidstimer.

  skarmtidstimer                         föräldrafönstret (ge extra tid, pausa, lås nu)
  sudo skarmtidstimer --installera       guide: lösenord, kod från telefonen och barnens konton
  sudo skarmtidstimer --uppdatera        hämta en ny version nu (sker annars automatiskt varje dag)
  sudo skarmtidstimer --set-password     välj föräldralösenord
  sudo skarmtidstimer --koppla [KOD]     koppla datorn till telefonappen
  sudo skarmtidstimer --avkoppla         ta bort kopplingen
  sudo skarmtidstimer --lagg-till-barn NAMN
  sudo skarmtidstimer --ta-bort-barn NAMN
  skarmtidstimer --status                visa dagens tid
  skarmtidstimer --mini                  mini-timern (startas automatiskt för barnen)
"""
import getpass
import grp
import json
import os
import pwd
import socket
import subprocess
import sys

from . import gemensam as g

ADMINGRUPPER = ("sudo", "admin", "wheel", "root")


def krav_root():
    if os.geteuid() != 0:
        print("Det här kräver administratör. Kör med sudo, t.ex.: sudo skarmtidstimer " + " ".join(sys.argv[1:]))
        sys.exit(1)


def set_password():
    krav_root()
    print("Välj föräldralösenord (minst 6 tecken). Det sparas som en saltad hash i " + g.CONFIG)
    while True:
        a = getpass.getpass("Nytt lösenord: ")
        if len(a) < 6:
            print("Lösenordet måste ha minst 6 tecken.")
            continue
        if a != getpass.getpass("Skriv det igen: "):
            print("Lösenorden är inte lika. Försök igen.")
            continue
        break
    g.skriv_json(g.CONFIG, g.skapa_hash(a), lage=0o600)
    print("Lösenordet är sparat.")
    return 0


def koppla(kod, tips=True):
    krav_root()
    from .tjanst import ApiFel, anropa

    if not kod:
        print("Öppna telefonappen, välj barnet → Inställningar → Koppla en dator.")
        kod = input("Skriv koden som visas: ").strip()
    if not kod:
        return 1
    try:
        gammal = g.las_json(g.ENHET)
    except (OSError, ValueError):
        gammal = {}
    url = gammal.get("url") or os.environ.get("SKARMTIDSTIMER_API_URL") or g.STANDARD_URL
    nyckel = gammal.get("key") or g.STANDARD_NYCKEL
    try:
        r = anropa(url, nyckel, "device_pair", {"p_code": kod, "p_name": socket.gethostname()})
    except ApiFel as e:
        print("Kopplingen misslyckades: " + ("koden är fel eller har gått ut. Skapa en ny kod i telefonen." if "Koden" in str(e) else str(e)))
        return 1
    except OSError as e:
        print(f"Ingen kontakt med servern. Kontrollera internet. ({e})")
        return 1
    enhet = {"version": 1, "device_id": r["device_id"], "token": r["token"], "child_name": r["child_name"]}
    if url != g.STANDARD_URL:
        enhet["url"] = url
    g.skriv_json(g.ENHET, enhet, lage=0o600)
    print(f"Klart! Datorn är kopplad till {r['child_name']}.")
    starta_om_tjansten()
    barn = [m for m in grp.getgrnam(g.GRUPP).gr_mem] if finns_grupp() else []
    if tips and not barn:
        print("Lägg till barnets konto: sudo skarmtidstimer --lagg-till-barn NAMN")
    return 0


def avkoppla():
    krav_root()
    try:
        os.unlink(g.ENHET)
        print("Kopplingen är borttagen. Ta även bort datorn i telefonappen.")
    except FileNotFoundError:
        print("Datorn var inte kopplad.")
    starta_om_tjansten()
    return 0


def finns_grupp():
    try:
        grp.getgrnam(g.GRUPP)
        return True
    except KeyError:
        return False


def ar_admin(namn):
    if namn == "root":
        return True
    for grupp in ADMINGRUPPER:
        try:
            gr = grp.getgrnam(grupp)
        except KeyError:
            continue
        if namn in gr.gr_mem or pwd.getpwnam(namn).pw_gid == gr.gr_gid:
            return True
    return False


def lagg_till_barn(namn):
    krav_root()
    try:
        pwd.getpwnam(namn)
    except KeyError:
        print(f"Kontot '{namn}' finns inte.")
        return 1
    if ar_admin(namn):
        print(f"'{namn}' är administratör (sudo). Administratörer kan aldrig vara barnkonton – det skulle kunna låsa ute dig.")
        return 1
    if not finns_grupp():
        subprocess.run(["groupadd", "--system", g.GRUPP], check=True)
    subprocess.run(["gpasswd", "-a", namn, g.GRUPP], check=True, capture_output=True)
    print(f"'{namn}' räknas nu som barn. Barnet behöver logga ut och in igen.")
    return 0


def ta_bort_barn(namn):
    krav_root()
    r = subprocess.run(["gpasswd", "-d", namn, g.GRUPP], capture_output=True, text=True)
    print(f"'{namn}' räknas inte längre som barn." if r.returncode == 0 else r.stderr.strip())
    return r.returncode


def starta_om_tjansten():
    subprocess.run(["systemctl", "restart", "skarmtidstimer.service"], capture_output=True)


def kandidater():
    """Vanliga personkonton (uid 1000+ med inloggningsskal) utan administratörsrätt."""
    ut = []
    for p in sorted(pwd.getpwall(), key=lambda p: p.pw_uid):
        if 1000 <= p.pw_uid < 60000 and not p.pw_shell.endswith(("nologin", "false")) and not ar_admin(p.pw_name):
            ut.append(p.pw_name)
    return ut


def installera():
    """Guide efter installationen. Kan köras igen för att ändra något."""
    krav_root()
    print("Skärmtidstimer – inställningar\n")

    print("1. Föräldralösenord")
    if g.las_config()[0] is None:
        set_password()
    else:
        print("   Finns redan. (Byt med: sudo skarmtidstimer --set-password)")

    print("\n2. Koppla till telefonappen")
    try:
        enhet = g.las_json(g.ENHET)
    except (OSError, ValueError):
        enhet = None
    if enhet:
        print(f"   Datorn är kopplad till {enhet.get('child_name', '?')}.")
        kod = input("   Skriv en ny kod för att koppla om, eller tryck Enter för att behålla: ").strip()
    else:
        print("   Öppna appen i telefonen, välj barnet → Inställningar → Koppla en dator.")
        kod = input("   Skriv koden som visas (Enter = hoppa över): ").strip()
    if kod:
        koppla(kod, tips=False)

    print("\n3. Barnens konton")
    namn = kandidater()
    if not namn:
        print("   Hittade inga vanliga konton utan administratörsrätt. Skapa barnets konto först")
        print("   (Meny → Användare och grupper) och kör sedan: sudo skarmtidstimer --installera")
    else:
        for i, n in enumerate(namn, 1):
            print(f"   {i}) {n}{'   (barn nu)' if g.ar_barn(n) else ''}")
        svar = input("   Skriv numren för barnens konton, t.ex. 1 eller 1,2 (Enter = behåll som det är): ").strip()
        if svar:
            valda = set()
            for bit in svar.replace(",", " ").split():
                if bit.isdigit() and 1 <= int(bit) <= len(namn):
                    valda.add(namn[int(bit) - 1])
                else:
                    print(f"   Hoppar över ogiltigt val: {bit}")
            for n in namn:
                if n in valda and not g.ar_barn(n):
                    lagg_till_barn(n)
                elif n not in valda and g.ar_barn(n):
                    ta_bort_barn(n)

    print("\nKlart. Så här ser det ut nu:")
    status()
    print("\nBarn som är inloggade behöver logga ut och in igen. Nya versioner installeras automatiskt varje dag.")
    return 0


def uppdatera():
    krav_root()
    return subprocess.run(["/usr/lib/skarmtidstimer/uppdatera"]).returncode


def status():
    s = g.las_status()
    if not s:
        print("Tjänsten körs inte (systemctl status skarmtidstimer).")
        return 1
    if not s["kopplad"]:
        print("Datorn är inte kopplad till telefonappen. Kör: sudo skarmtidstimer --koppla")
        return 0
    print(f"Barn: {s['barn']}")
    print("Kvar idag: " + ("fritt resten av dagen" if s["fritt"] else "slut" if s["slut"] else g.text_kvar(s["kvar_s"])))
    print(f"Räknar just nu: {'ja' if s['raknar'] else 'nej'}{' (pausad)' if s['pausad'] else ''}")
    print(f"Senaste synk: {s['senaste_synk'] or 'aldrig'}" + (f" – fel: {s['synkfel']}" if s["synkfel"] else ""))
    barn = grp.getgrnam(g.GRUPP).gr_mem if finns_grupp() else []
    print(f"Barnkonton: {', '.join(barn) or 'inga (lägg till med --lagg-till-barn)'}")
    return 0


def main(argv):
    if not argv:
        from .fonster import foraldrafonster
        return foraldrafonster()
    a = argv[0]
    arg = argv[1] if len(argv) > 1 else ""
    if a == "--installera":
        return installera()
    if a == "--uppdatera":
        return uppdatera()
    if a == "--set-password":
        return set_password()
    if a == "--koppla":
        return koppla(arg)
    if a == "--avkoppla":
        return avkoppla()
    if a == "--lagg-till-barn" and arg:
        return lagg_till_barn(arg)
    if a == "--ta-bort-barn" and arg:
        return ta_bort_barn(arg)
    if a == "--status":
        return status()
    if a == "--mini":
        from .fonster import minitimer
        return minitimer()
    print(__doc__)
    return 0 if a in ("-h", "--help") else 2
