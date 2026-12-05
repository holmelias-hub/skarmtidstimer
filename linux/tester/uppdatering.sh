#!/bin/sh
# Provar de automatiska uppdateringarna mot ett lokalt, signerat paketförråd:
#   version A installerad → uppdatering till B → trasig C ger återgång till B → fel signatur avvisas.
# Kräver root och en engångsmaskin (CI eller virtuell maskin).
#   sudo sh tester/uppdatering.sh
set -u
cd "$(dirname "$0")/.."
FEL=0
ok()  { echo "OK   $*"; }
fel() { echo "FEL  $*"; FEL=$((FEL + 1)); }
kolla() { if eval "$2"; then ok "$1"; else fel "$1"; fi; }
version() { dpkg-query -W -f='${Version}' skarmtidstimer 2>/dev/null; }

T="$(mktemp -d)"
chmod 755 "$T"
export DEBIAN_FRONTEND=noninteractive
command -v apt-ftparchive >/dev/null || apt-get install -y -q apt-utils >/dev/null
./bygg-deb.sh 0.9.1 >/dev/null && ./bygg-deb.sh 0.9.2 >/dev/null
# C: samma kod men med ett syntaxfel i tjänsten
mkdir "$T/c" && cp -r bygg-deb.sh README.md paket skarmtidstimer "$T/c/"
echo "def trasig(:" >> "$T/c/skarmtidstimer/tjanst.py"
(cd "$T/c" && ./bygg-deb.sh 0.9.3 >/dev/null)

export GNUPGHOME="$(mktemp -d /tmp/gXXXX)"
gpg --batch --passphrase '' --quick-gen-key "Skarmtidstimer test" ed25519 sign never >/dev/null 2>&1
gpg --export > "$T/nyckel.gpg"
chmod 644 "$T/nyckel.gpg"
forrad() {  # bygger förrådet av de .deb som ligger i $T/repo och signerar det
    (cd "$T/repo" && apt-ftparchive packages . > Packages && apt-ftparchive release . > Release \
        && gpg --batch --yes --clearsign -o InRelease Release) >/dev/null 2>&1
}
mkdir "$T/repo" "$T/kallor"
cp dist/skarmtidstimer_0.9.1_all.deb dist/skarmtidstimer_0.9.2_all.deb "$T/repo/"
forrad
printf 'Types: deb\nURIs: http://127.0.0.1:8979/\nSuites: ./\nSigned-By: %s/nyckel.gpg\n' "$T" > "$T/kallor/test.sources"
python3 -m http.server --directory "$T/repo" 8979 >/dev/null 2>&1 &
SERVER=$!
sleep 1
export SKARMTIDSTIMER_APT_KALLOR="$T/kallor"

apt-get install -y -q pamtester ./dist/skarmtidstimer_0.9.1_all.deb >/dev/null 2>&1
kolla "version 0.9.1 installerad" "[ \"\$(version)\" = 0.9.1 ]"
kolla "uppdateringstimern finns" "[ -f /lib/systemd/system/skarmtidstimer-uppdatering.timer ]"
kolla "paketförrådet är inlagt" "grep -q 'holmelias-hub.github.io/skarmtidstimer/apt' /etc/apt/sources.list.d/skarmtidstimer.sources"
kolla "nyckeln för förrådet är inlagd" "[ -s /usr/share/keyrings/skarmtidstimer.gpg ]"
if [ -d /run/systemd/system ]; then
    kolla "uppdateringstimern är aktiv" "systemctl is-active -q skarmtidstimer-uppdatering.timer"
fi

/usr/lib/skarmtidstimer/uppdatera > "$T/ut.txt" 2>&1
kolla "uppdaterad till 0.9.2"  "[ \"\$(version)\" = 0.9.2 ]"
/usr/lib/skarmtidstimer/uppdatera > "$T/ut.txt" 2>&1
kolla "ingen ny version: inget händer" "grep -q 'Senaste versionen (0.9.2)' $T/ut.txt"

cp "$T/c/dist/skarmtidstimer_0.9.3_all.deb" "$T/repo/"
forrad
/usr/lib/skarmtidstimer/uppdatera > "$T/ut.txt" 2>&1
kolla "trasig version upptäcks" "grep -q 'fungerar inte' $T/ut.txt"
kolla "tillbaka på 0.9.2 efter trasig version" "[ \"\$(version)\" = 0.9.2 ]"
kolla "tjänsten fungerar efter återgången" "/usr/lib/skarmtidstimer/skarmtidstimerd --kontroll"

# Någon byter paketet på servern utan att kunna signera: apt vägrar.
rm "$T/repo/skarmtidstimer_0.9.3_all.deb"
cp dist/skarmtidstimer_0.9.2_all.deb "$T/x.deb"
mkdir "$T/x" && dpkg-deb -R "$T/x.deb" "$T/x" && sed -i 's/^Version: .*/Version: 0.9.9/' "$T/x/DEBIAN/control"
dpkg-deb --root-owner-group -b "$T/x" "$T/repo/skarmtidstimer_0.9.9_all.deb" >/dev/null
(cd "$T/repo" && apt-ftparchive packages . > Packages && apt-ftparchive release . > Release)  # InRelease är kvar = fel signatur
/usr/lib/skarmtidstimer/uppdatera > "$T/ut.txt" 2>&1
kolla "paket utan giltig signatur avvisas" "[ \"\$(version)\" = 0.9.2 ] && ! grep -q '0.9.9' $T/ut.txt"

kill "$SERVER" 2>/dev/null
apt-get purge -y -q skarmtidstimer >/dev/null 2>&1
kolla "avinstallation tar bort förrådet och timern" "[ ! -e /etc/apt/sources.list.d/skarmtidstimer.sources ] && [ ! -e /lib/systemd/system/skarmtidstimer-uppdatering.timer ]"
gpgconf --kill gpg-agent 2>/dev/null
rm -rf "$T" "$GNUPGHOME" dist/skarmtidstimer_0.9.*_all.deb
echo "$FEL fel."
[ "$FEL" = 0 ]
