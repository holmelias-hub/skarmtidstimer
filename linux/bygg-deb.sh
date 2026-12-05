#!/bin/sh
# Bygger Linux Mint-paketet.
#   ./bygg-deb.sh [VERSION]          release (dist/skarmtidstimer_VERSION_all.deb)
#   ./bygg-deb.sh --test [VERSION]   testläge: sekunder i stället för minuter, låsning hävs efter 2 min
set -eu
cd "$(dirname "$0")"
TEST=0
if [ "${1:-}" = "--test" ]; then TEST=1; shift; fi
VERSION="${1:-1.0.0}"
NAMN="skarmtidstimer_${VERSION}_all"
[ "$TEST" = 1 ] && NAMN="skarmtidstimer-TESTLAGE_${VERSION}_all"
B="$(mktemp -d)"
trap 'rm -rf "$B"' EXIT
chmod 755 "$B"

install -d "$B/DEBIAN" "$B/usr/lib/skarmtidstimer/skarmtidstimer" "$B/usr/bin" "$B/lib/systemd/system" \
    "$B/usr/share/pam-configs" "$B/usr/share/applications" "$B/etc/xdg/autostart" "$B/usr/share/icons/hicolor/scalable/apps" \
    "$B/usr/share/doc/skarmtidstimer"
for s in 32 48 64 128 256; do
    install -d "$B/usr/share/icons/hicolor/${s}x${s}/apps"
    install -m 644 "paket/ikoner/skarmtidstimer-$s.png" "$B/usr/share/icons/hicolor/${s}x${s}/apps/skarmtidstimer.png"
done
install -m 644 paket/ikoner/skarmtidstimer.svg "$B/usr/share/icons/hicolor/scalable/apps/"
install -m 644 skarmtidstimer/*.py "$B/usr/lib/skarmtidstimer/skarmtidstimer/"
if [ "$TEST" = 1 ]; then
    printf '# Testpaket – installera inte på barnets dator.\nTESTLAGE = True\n' > "$B/usr/lib/skarmtidstimer/skarmtidstimer/testlage.py"
fi
install -m 755 paket/bin/skarmtidstimerd paket/bin/pam-hjalp "$B/usr/lib/skarmtidstimer/"
install -m 755 paket/bin/skarmtidstimer "$B/usr/bin/"
install -m 644 paket/systemd/skarmtidstimer.service "$B/lib/systemd/system/"
install -m 644 paket/pam/skarmtidstimer "$B/usr/share/pam-configs/"
install -m 644 paket/desktop/skarmtidstimer.desktop "$B/usr/share/applications/"
install -m 644 paket/desktop/skarmtidstimer-mini.desktop "$B/etc/xdg/autostart/"
install -m 644 README.md "$B/usr/share/doc/skarmtidstimer/"
install -m 755 paket/debian/postinst paket/debian/prerm paket/debian/postrm "$B/DEBIAN/"
TESTTEXT=""
[ "$TEST" = 1 ] && TESTTEXT="
 .
 TESTLÄGE: tiden räknas i sekunder och en låsning hävs efter 2 minuter."
sed -e "s/@VERSION@/$VERSION/" paket/debian/control | awk -v t="$TESTTEXT" '{gsub(/@TESTLAGE@/, t); print}' > "$B/DEBIAN/control"
echo "/etc/xdg/autostart/skarmtidstimer-mini.desktop" > "$B/DEBIAN/conffiles"
if [ "$TEST" = 0 ]; then
    # Automatiska uppdateringar från paketförrådet på GitHub Pages (inte i testpaketet).
    install -d "$B/usr/share/keyrings" "$B/usr/share/skarmtidstimer/apt" "$B/etc/apt/sources.list.d"
    install -m 644 paket/apt/skarmtidstimer.gpg "$B/usr/share/keyrings/"
    install -m 644 paket/apt/skarmtidstimer.sources "$B/usr/share/skarmtidstimer/apt/"
    install -m 644 paket/apt/skarmtidstimer.sources "$B/etc/apt/sources.list.d/"
    install -m 755 paket/bin/uppdatera "$B/usr/lib/skarmtidstimer/"
    install -m 644 paket/systemd/skarmtidstimer-uppdatering.service paket/systemd/skarmtidstimer-uppdatering.timer "$B/lib/systemd/system/"
    echo "/etc/apt/sources.list.d/skarmtidstimer.sources" >> "$B/DEBIAN/conffiles"
fi
find "$B" -name __pycache__ -prune -exec rm -rf {} +
mkdir -p dist
dpkg-deb --root-owner-group --build "$B" "dist/$NAMN.deb" >/dev/null
echo "dist/$NAMN.deb"
