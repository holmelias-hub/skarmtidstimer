"""Fönstren (GTK 3): mini-timern för barnet och föräldrafönstret.

Fönstren visar bara vad tjänsten säger. Tiden räknas och låsningen sker i tjänsten,
så att stänga eller döda ett fönster ändrar ingenting.
"""
import getpass
import math
import os
import shutil
import subprocess
import tempfile
import threading
import time

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, GLib, Gtk  # noqa: E402

from . import gemensam as g  # noqa: E402

ROD = (0xE0 / 255, 0x48 / 255, 0x3E / 255)
KANT = (0x4A / 255, 0x4A / 255, 0x4A / 255)

CSS = b"""
window.skt { background-color: #F7F4EF; color: #2F2F2F; }
.skt label { color: #2F2F2F; }
.skt .rubrik { font-size: 22pt; font-weight: 600; }
.skt .stor { font-size: 18pt; }
.skt .dampad { color: #6E6A64; }
.skt .kort { background-color: #FFFFFF; border-radius: 22px; padding: 14px; }
.skt button { border-radius: 999px; padding: 10px 16px; min-height: 40px; font-size: 13pt;
              background-image: none; background-color: #FFFFFF; border: 1px solid #E4DED4; box-shadow: none; }
.skt button.vald { background-color: #E0483E; color: #FFFFFF; border-color: #E0483E; }
.skt button.primar { background-color: #3E9B6B; color: #FFFFFF; border-color: #3E9B6B; font-weight: 600; }
.skt button.rod { background-color: #E0483E; color: #FFFFFF; border-color: #E0483E; font-weight: 600; }
.skt button label { text-shadow: none; }
.skt button.vald label, .skt button.primar label, .skt button.rod label { color: #FFFFFF; }
.skt .fel { color: #8A1F17; }
window.skt.toa { background-color: #E8EEF6; }
window.skt.blink { background-color: #E0483E; }
window.skt.blink label { color: #FFFFFF; }
.skt .varning { font-size: 26pt; font-weight: 600; }
"""


def anvand_css():
    p = Gtk.CssProvider()
    p.load_from_data(CSS)
    Gtk.StyleContext.add_provider_for_screen(Gdk.Screen.get_default(), p, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)


def rita_urtavla(cr, storlek, andel, siffror=False):
    """Röd sektor från kl. 12 som krymper medurs mot noll. Hela varvet = 60 minuter."""
    c = storlek / 2
    r = storlek / 2 - storlek * 0.06
    cr.set_source_rgb(1, 1, 1)
    cr.arc(c, c, r, 0, 2 * math.pi)
    cr.fill()
    andel = max(0.0, min(1.0, andel))
    if andel > 0:
        cr.set_source_rgb(*ROD)
        cr.move_to(c, c)
        start = -math.pi / 2
        cr.arc_negative(c, c, r, start, start - andel * 2 * math.pi) if andel < 0.999 else cr.arc(c, c, r, 0, 2 * math.pi)
        cr.close_path()
        cr.fill()
    cr.set_source_rgb(*KANT)
    for i in range(60):
        v = i / 60 * 2 * math.pi
        lang = i % 5 == 0
        r1 = r * (0.84 if lang else 0.92)
        cr.set_line_width(max(1.0, storlek * (0.016 if lang else 0.007)))
        cr.move_to(c + r1 * math.sin(v), c - r1 * math.cos(v))
        cr.line_to(c + r * 0.98 * math.sin(v), c - r * 0.98 * math.cos(v))
        cr.stroke()
    if siffror:
        cr.select_font_face("Sans")
        cr.set_font_size(storlek * 0.06)
        for i in range(0, 60, 5):
            v = -i / 60 * 2 * math.pi  # moturs från kl. 12
            text = str(i)
            ext = cr.text_extents(text)
            x = c + r * 0.70 * math.sin(v) - ext.width / 2 - ext.x_bearing
            y = c - r * 0.70 * math.cos(v) - ext.height / 2 - ext.y_bearing
            cr.move_to(x, y)
            cr.show_text(text)
        cr.new_path()
    cr.set_line_width(storlek * 0.045)
    cr.arc(c, c, r, 0, 2 * math.pi)
    cr.stroke()
    cr.arc(c, c, storlek * 0.025, 0, 2 * math.pi)
    cr.fill()


class Urtavla(Gtk.DrawingArea):
    def __init__(self, storlek, siffror=False):
        super().__init__()
        self.andel = 0.0
        self.siffror = siffror
        self.set_size_request(storlek, storlek)
        self.connect("draw", self._rita)

    def satt(self, andel):
        if abs(andel - self.andel) > 0.0005:
            self.andel = andel
            self.queue_draw()

    def _rita(self, w, cr):
        s = min(w.get_allocated_width(), w.get_allocated_height())
        cr.translate((w.get_allocated_width() - s) / 2, (w.get_allocated_height() - s) / 2)
        rita_urtavla(cr, s, self.andel, self.siffror)


def andel(status):
    return 1.0 if status.get("fritt") else max(0.0, status["kvar_s"]) / (60 * status.get("enhet_s", 60))


# ---------------------------------------------------------------- mini-timern


def spela_brum():
    """Spelar den korta brumsignalen i barnets ljud (PipeWire/PulseAudio, annars ALSA)."""
    try:
        mapp = os.environ.get("XDG_RUNTIME_DIR") or tempfile.gettempdir()
        fil = os.path.join(mapp, "skarmtidstimer-brum.wav")
        if not os.path.exists(fil):
            with open(fil, "wb") as f:
                f.write(g.brum_wav())
        for prog in (["paplay", fil], ["pw-play", fil], ["aplay", "-q", fil]):
            if shutil.which(prog[0]):
                subprocess.Popen(prog, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                return True
    except OSError:
        pass
    return False


def minitimer():
    anvandare = getpass.getuser()
    if not g.ar_barn(anvandare):
        return 0  # startas för alla via autostart, men visas bara för barnen
    anvand_css()
    w = Gtk.Window(title="Skärmtidstimer")
    w.get_style_context().add_class("skt")
    w.set_decorated(False)
    w.set_keep_above(True)
    w.set_skip_taskbar_hint(True)
    w.set_skip_pager_hint(True)
    w.set_type_hint(Gdk.WindowTypeHint.UTILITY)
    w.stick()
    w.set_default_size(150, 175)
    w.set_icon_name("skarmtidstimer")
    w.connect("delete-event", lambda *_: True)  # går inte att stänga

    box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4, margin=10)
    tavla = Urtavla(120)
    text = Gtk.Label()
    text.get_style_context().add_class("stor")
    box.pack_start(tavla, True, True, 0)
    box.pack_start(text, False, False, 0)
    ram = Gtk.EventBox()
    ram.add(box)
    w.add(ram)

    # Ett klick öppnar toabesöket, dra flyttar och dubbelklick öppnar föräldrafönstret.
    klick = {"tryck": None, "dubbel": False, "vantar": None}
    ram.add_events(Gdk.EventMask.BUTTON_MOTION_MASK | Gdk.EventMask.BUTTON_RELEASE_MASK)
    dubbelklick_ms = Gtk.Settings.get_default().get_property("gtk-double-click-time") or 400

    def avbryt_vantan():
        if klick["vantar"]:
            GLib.source_remove(klick["vantar"])
            klick["vantar"] = None

    def tryck(_, ev):
        if ev.type == Gdk.EventType._2BUTTON_PRESS:
            avbryt_vantan()
            klick["tryck"], klick["dubbel"] = None, True
            subprocess.Popen(["skarmtidstimer"], start_new_session=True)
        elif ev.type == Gdk.EventType.BUTTON_PRESS and ev.button == 1:
            klick["tryck"] = (ev.x_root, ev.y_root)
        return True

    def rorelse(_, ev):
        if klick["tryck"] and abs(ev.x_root - klick["tryck"][0]) + abs(ev.y_root - klick["tryck"][1]) > 4:
            klick["tryck"] = None
            avbryt_vantan()
            w.begin_move_drag(1, int(ev.x_root), int(ev.y_root), ev.time)
        return True

    def slapp(_, ev):
        if ev.button != 1:
            return True
        if klick["dubbel"]:
            klick["dubbel"] = False
        elif klick["tryck"]:
            avbryt_vantan()
            klick["vantar"] = GLib.timeout_add(dubbelklick_ms + 50, lambda: (visa_toa(), False)[1])
        klick["tryck"] = None
        return True

    ram.connect("button-press-event", tryck)
    ram.connect("motion-notify-event", rorelse)
    ram.connect("button-release-event", slapp)

    def visa_toa():
        """Rutan för toabesök: pausar dagens tid i högst 5 minuter, två gånger per dag."""
        klick["vantar"] = None
        s = g.las_status() or {}
        if not s.get("kopplad") or s.get("slut"):
            return
        if tillstand["toa"]:
            tillstand["toa"].destroy()
        p = Gtk.Window(title="Toabesök")
        p.get_style_context().add_class("skt")
        p.set_decorated(False)
        p.set_keep_above(True)
        p.set_skip_taskbar_hint(True)
        p.set_transient_for(w)
        p.set_default_size(320, -1)
        tillstand["toa"] = p
        p.connect("destroy", lambda *_: tillstand.update(toa=None))
        b = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin=18)
        rubrik = Gtk.Label(label="Toabesök", xalign=0)
        rubrik.get_style_context().add_class("rubrik")
        b.pack_start(rubrik, False, False, 0)

        def etikett(text, klass=None):
            l = Gtk.Label(label=text, xalign=0, wrap=True, max_width_chars=34)
            if klass:
                l.get_style_context().add_class(klass)
            b.pack_start(l, False, False, 0)
            return l

        def knapp(text, klass, gor):
            k = Gtk.Button(label=text)
            if klass:
                k.get_style_context().add_class(klass)
            k.connect("clicked", lambda *_: gor())
            b.pack_start(k, False, False, 0)
            return k

        hinder = s.get("toa_hinder")
        if hinder:
            etikett(hinder)
            knapp("Stäng", None, p.destroy)
        else:
            flera, en = ("sekunder", "sekund") if g.TESTLAGE else ("minuter", "minut")
            etikett(f"Tiden pausas i 5 {flera}. Efter 1 {en} startar den igen när du rör musen eller tangentbordet.")
            antal = s.get("toa_antal_kvar", 0)
            etikett("Det här är sista toabesöket i dag." if antal == 1 else f"Du har {antal} toabesök kvar i dag.", "dampad")
            fel = etikett("", "fel")

            def starta():
                try:
                    r = g.fraga_tjansten({"cmd": "toa"}, timeout=5)
                except (OSError, ValueError):
                    r = {"ok": False, "fel": "Tjänsten svarar inte."}
                if r.get("ok"):
                    p.destroy()
                    uppdatera()
                else:
                    fel.set_text(r.get("fel", "Det gick inte."))

            knapp("Pausa för toabesök", "primar", starta)
            knapp("Avbryt", None, p.destroy)
        p.add(b)
        p.connect("key-press-event", lambda _, ev: (p.destroy(), True)[1] if ev.keyval == Gdk.KEY_Escape else False)
        p.connect("focus-out-event", lambda *_: (p.destroy(), False)[1])
        p.show_all()
        # Bredvid mini-timern, ovanför om det får plats.
        x, y = w.get_position()
        bredd, hojd = p.get_size()
        p.move(max(0, x + 150 - bredd), y - hojd - 8 if y - hojd - 8 >= 0 else y + 180)
        p.present()

    def placera():
        geo = Gdk.Display.get_default().get_primary_monitor() or Gdk.Display.get_default().get_monitor(0)
        a = geo.get_workarea()
        w.move(a.x + a.width - 150 - 12, a.y + a.height - 175 - 12)

    tillstand = {"varning": None, "sista": None, "slut": False, "stor": None, "blink_till": 0.0, "toa": None}

    def blinka(sekunder):
        """Mini-timern växlar mellan rött och vitt i angiven tid."""
        borjar = tillstand["blink_till"] <= time.monotonic()
        tillstand["blink_till"] = time.monotonic() + sekunder
        if not borjar:
            return
        ctx = w.get_style_context()

        def steg():
            if time.monotonic() >= tillstand["blink_till"]:
                ctx.remove_class("blink")
                return False
            (ctx.remove_class if ctx.has_class("blink") else ctx.add_class)("blink")
            return True

        steg()
        GLib.timeout_add(350, steg)

    def stort_meddelande(rubrik, sek):
        if tillstand["stor"]:
            tillstand["stor"].destroy()
        m = Gtk.Window(title="Skärmtidstimer")
        m.get_style_context().add_class("skt")
        m.set_keep_above(True)
        m.set_decorated(False)
        m.set_position(Gtk.WindowPosition.CENTER)
        b = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=16, margin=36)
        t = Urtavla(180)
        t.satt(andel(g.las_status() or {"kvar_s": 0}))
        l = Gtk.Label(label=rubrik)
        l.get_style_context().add_class("varning")
        b.pack_start(t, False, False, 0)
        b.pack_start(l, False, False, 0)
        m.add(b)
        m.show_all()
        m.present()
        tillstand["stor"] = m
        GLib.timeout_add_seconds(sek, lambda: (m.destroy(), False)[1])

    def uppdatera():
        s = g.las_status()
        if not s or not s.get("kopplad"):
            w.hide()
            return True
        tavla.satt(andel(s))
        toa = bool(s.get("toa_aktiv")) and not s["slut"]
        text.set_text("Toa " + g.min_sek(s.get("toa_kvar_s", 0)) if toa
                      else "Paus" if s["pausad"] else "Fritt" if s["fritt"] else "Slut" if s["slut"] else g.text_kvar(s["kvar_s"]))
        (w.get_style_context().add_class if toa else w.get_style_context().remove_class)("toa")
        if s["slut"] and tillstand["toa"]:
            tillstand["toa"].destroy()
        if not w.get_visible():
            w.show_all()
            placera()
        if tillstand["varning"] is None:
            tillstand["varning"] = s["varning_nr"]
        elif s["varning_nr"] != tillstand["varning"]:
            tillstand["varning"] = s["varning_nr"]
            spela_brum()
            blinka(10)
            stort_meddelande("5 minuter kvar – dags att avsluta och spara!", 10)
        sista = s.get("sista_varning_nr", 0)
        if tillstand["sista"] is None:
            tillstand["sista"] = sista
        elif sista != tillstand["sista"]:
            tillstand["sista"] = sista
            spela_brum()
            blinka(max(1, s["kvar_s"]))
        if s["slut"] and not tillstand["slut"]:
            stort_meddelande("Nu är tiden slut", 8)
        tillstand["slut"] = s["slut"]
        w.set_keep_above(True)
        return True

    uppdatera()
    GLib.timeout_add(1000, uppdatera)
    Gtk.main()
    return 0


# ---------------------------------------------------------------- föräldrafönstret


class Foraldrafonster(Gtk.ApplicationWindow):
    def __init__(self, app):
        super().__init__(application=app, title="Skärmtidstimer")
        self.get_style_context().add_class("skt")
        self.set_default_size(520, 760)
        self.set_icon_name("skarmtidstimer")
        self.mangd = 15

        rot = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin=22)
        rubrik = Gtk.Label(label="Skärmtidstimer")
        rubrik.get_style_context().add_class("rubrik")
        rot.pack_start(rubrik, False, False, 0)
        if g.TESTLAGE:
            t = Gtk.Label(label="TESTLÄGE – tiden räknas i sekunder")
            rot.pack_start(t, False, False, 0)

        kort = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        kort.get_style_context().add_class("kort")
        self.tavla = Urtavla(260, siffror=True)
        self.status = Gtk.Label(wrap=True, justify=Gtk.Justification.CENTER)
        self.status.get_style_context().add_class("stor")
        self.synk = Gtk.Label(wrap=True, justify=Gtk.Justification.CENTER)
        self.synk.get_style_context().add_class("dampad")
        kort.pack_start(self.tavla, True, True, 0)
        kort.pack_start(self.status, False, False, 0)
        kort.pack_start(self.synk, False, False, 0)
        rot.pack_start(kort, True, True, 0)

        self.fel = Gtk.Label(wrap=True)
        self.fel.get_style_context().add_class("fel")
        rot.pack_start(self.fel, False, False, 0)

        l = Gtk.Label(label=f"Ge extra tid idag ({'sekunder' if g.TESTLAGE else 'minuter'})")
        l.get_style_context().add_class("dampad")
        rot.pack_start(l, False, False, 0)
        snabb = Gtk.Box(spacing=8, homogeneous=True)
        self.snabbknappar = []
        for m in (15, 30, 45, 60):
            b = Gtk.Button(label=str(m))
            b.connect("clicked", self._valj, m)
            snabb.pack_start(b, True, True, 0)
            self.snabbknappar.append((m, b))
        rot.pack_start(snabb, False, False, 0)

        self.ge = Gtk.Button(label="Ge extra tid")
        self.ge.get_style_context().add_class("primar")
        self.ge.connect("clicked", lambda *_: self._atgard(f"Ge {self.mangd} {g.ENHET_KORT} extra idag",
                                                           {"cmd": "foralder", "minuter": self.mangd}))
        rot.pack_start(self.ge, False, False, 0)
        rad = Gtk.Box(spacing=8, homogeneous=True)
        self.paus = Gtk.Button(label="Pausa räkningen")
        self.paus.connect("clicked", self._paus)
        self.lasknapp = Gtk.Button(label="Lås nu")
        self.lasknapp.get_style_context().add_class("rod")
        self.lasknapp.connect("clicked", lambda *_: self._atgard("Låsa datorn nu", {"cmd": "las_nu"}))
        rad.pack_start(self.paus, True, True, 0)
        rad.pack_start(self.lasknapp, True, True, 0)
        rot.pack_start(rad, False, False, 0)
        info = Gtk.Label(label="Alla knappar kräver föräldralösenordet.")
        info.get_style_context().add_class("dampad")
        rot.pack_start(info, False, False, 0)

        self.add(rot)
        self._valj(None, 15)
        self.uppdatera()
        GLib.timeout_add(1000, self.uppdatera)

    def _valj(self, _, m):
        self.mangd = m
        for mm, b in self.snabbknappar:
            ctx = b.get_style_context()
            (ctx.add_class if mm == m else ctx.remove_class)("vald")

    def _paus(self, *_):
        s = g.las_status() or {}
        pausad = s.get("pausad", False)
        self._atgard("Fortsätta räkna tiden" if pausad else "Pausa räkningen (t.ex. för skolarbete)",
                     {"cmd": "paus", "paus": not pausad})

    def uppdatera(self):
        s = g.las_status()
        if not s:
            self.status.set_text("Tjänsten körs inte")
            self.synk.set_text("Kontrollera med: systemctl status skarmtidstimer")
            return True
        if not s["kopplad"]:
            self.tavla.satt(0)
            self.status.set_text("Inte kopplad till telefonappen")
            self.synk.set_text("Koppla med: sudo skarmtidstimer --koppla")
            for b in (self.ge, self.paus, self.lasknapp):
                b.set_sensitive(False)
            return True
        self.tavla.satt(andel(s))
        namn = s["barn"] or "Barnet"
        self.status.set_text(
            f"{namn}: fritt resten av dagen" if s["fritt"] and not s["slut"]
            else f"{namn}: tiden är slut för idag" if s["slut"]
            else f"{namn}: pausad – {g.text_kvar(s['kvar_s'])} kvar idag" if s["pausad"]
            else f"{namn}: {g.text_kvar(s['kvar_s'])} kvar idag")
        if s.get("ej_kopplad"):
            self.synk.set_text("Datorn är borttagen i telefonappen. Koppla den igen.")
        elif s["synkfel"] or not s["senaste_synk"]:
            self.synk.set_text("Ingen kontakt med telefonappen – senaste reglerna gäller.")
        else:
            t = g.tolka_utc(s["senaste_synk"]).astimezone()
            self.synk.set_text(f"Styrs från telefonappen · senaste kontakt {t:%H:%M}")
        self.paus.set_label("Fortsätt räkna" if s["pausad"] else "Pausa räkningen")
        self.paus.set_sensitive(not s["slut"])
        self.lasknapp.set_sensitive(not s["slut"])
        self.ge.set_sensitive(True)
        return True

    def _atgard(self, beskrivning, begaran):
        d = Gtk.Dialog(title="Föräldralösenord", transient_for=self, modal=True)
        d.get_style_context().add_class("skt")
        d.add_buttons("Avbryt", Gtk.ResponseType.CANCEL, "OK", Gtk.ResponseType.OK)
        d.set_default_response(Gtk.ResponseType.OK)
        yta = d.get_content_area()
        yta.set_spacing(10)
        yta.set_margin_top(16)
        yta.set_margin_start(18)
        yta.set_margin_end(18)
        yta.add(Gtk.Label(label=beskrivning, wrap=True))
        falt = Gtk.Entry(visibility=False, activates_default=True)
        yta.add(falt)
        d.show_all()
        svar = d.run()
        losen = falt.get_text()
        d.destroy()
        if svar != Gtk.ResponseType.OK or not losen:
            return
        self.fel.set_text("Kontrollerar …")
        b = dict(begaran, pw=losen)

        def jobb():
            try:
                r = g.fraga_tjansten(b, timeout=20)
            except OSError as e:
                r = {"ok": False, "fel": f"Ingen kontakt med tjänsten ({e})."}
            GLib.idle_add(lambda: (self.fel.set_text("" if r.get("ok") else r.get("fel", "Något gick fel.")),
                                   self.uppdatera(), False)[2])

        threading.Thread(target=jobb, daemon=True).start()


def foraldrafonster():
    anvand_css()
    app = Gtk.Application(application_id="se.skarmtidstimer.foralder")

    def aktivera(a):
        fonster = a.get_windows()
        (fonster[0] if fonster else Foraldrafonster(a)).show_all()
        a.get_windows()[0].present()

    app.connect("activate", aktivera)
    return app.run([])
