"""Anropas av PAM (pam_exec) när ett barnkonto loggar in eller låser upp.

  pam-hjalp tid-kvar   exit 0 = barnet har tid kvar (vanlig inloggning med barnets lösenord)
  pam-hjalp foralder   lösenordet på stdin; exit 0 = föräldralösenordet stämmer (ger 15 min extra)

PAM-regeln (/usr/share/pam-configs/skarmtidstimer) anropar bara hjälparen för konton i
gruppen skarmtid. Allt som går fel här ger "nej" – men bara för barnen (fail-closed).
"""
import os
import sys

from . import gemensam as g

EXTRA_VID_UPPLASNING = 15


def main(argv):
    lage = argv[1] if len(argv) > 1 else ""
    anvandare = os.environ.get("PAM_USER", "")
    try:
        if lage == "tid-kvar":
            svar = g.fraga_tjansten({"cmd": "pam_tid", "user": anvandare}, timeout=10)
            return 0 if svar.get("ok") and svar.get("tid_kvar") else 1
        if lage == "foralder":
            losen = sys.stdin.buffer.read(4096).split(b"\0", 1)[0].decode("utf-8", "replace").rstrip("\r\n")
            if not losen:
                return 1
            svar = g.fraga_tjansten({"cmd": "foralder", "pw": losen, "user": anvandare, "kalla": "inloggning",
                                     "minuter": EXTRA_VID_UPPLASNING}, timeout=20)
            return 0 if svar.get("ok") else 1
    except Exception:
        return 1
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv))
