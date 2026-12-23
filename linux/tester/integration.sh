#!/bin/sh
# Installerar paketet på riktigt och provar inloggningen med pamtester. Kräver root och en
# engångsmaskin (CI eller virtuell maskin) – skapar kontona sktbarn och sktforalder.
#   sudo sh tester/integration.sh dist/skarmtidstimer_X_all.deb
set -u
DEB="$1"
HAR="$(cd "$(dirname "$0")" && pwd)"
FEL=0
ok()  { echo "OK   $*"; }
fel() { echo "FEL  $*"; FEL=$((FEL + 1)); }
kolla() { if eval "$2"; then ok "$1"; else fel "$1"; fi; }

export DEBIAN_FRONTEND=noninteractive
apt-get update -qq >/dev/null || true
apt-get install -y pamtester ./"$DEB" >/dev/null || { echo "Installationen misslyckades"; exit 1; }
kolla "PAM-regeln finns i common-auth" "grep -q pam-hjalp /etc/pam.d/common-auth"
kolla "release-paketet har inte testläget" "grep -q 'TESTLAGE = False' /usr/lib/skarmtidstimer/skarmtidstimer/testlage.py"

id sktforalder >/dev/null 2>&1 || useradd -m -G sudo sktforalder
id sktbarn >/dev/null 2>&1 || useradd -m sktbarn
echo 'sktforalder:Admin!123' | chpasswd
echo 'sktbarn:Barn!123' | chpasswd
printf 'auth include common-auth\naccount include common-account\n' > /etc/pam.d/skttest
kolla "administratör vägras som barn" "! skarmtidstimer --lagg-till-barn sktforalder >/dev/null"
skarmtidstimer --lagg-till-barn sktbarn >/dev/null

python3 "$HAR/falsk_server.py" 8978 &
SERVER=$!
sleep 1
/usr/bin/python3 -I -c "import sys; sys.path.insert(0, '/usr/lib/skarmtidstimer'); from skarmtidstimer import gemensam as g; g.skriv_json(g.CONFIG, g.skapa_hash('Foralder123'))"
kolla "koppla med kod" "SKARMTIDSTIMER_API_URL=http://127.0.0.1:8978 skarmtidstimer --koppla ABCD-EFGH | grep -q Klart"
if ! systemctl is-active -q skarmtidstimer 2>/dev/null; then
    /usr/lib/skarmtidstimer/skarmtidstimerd > /tmp/skarmtidstimerd.log 2>&1 &
    DAEMON=$!
fi
styr() { curl -s -m 5 -XPOST http://127.0.0.1:8978/rest/v1/rpc/styr --data-binary "$1" >/dev/null; }
vanta_synk() { i=0; f="$(grep -o '"senaste_synk": "[^"]*"' /run/skarmtidstimer/status.json)"
    while [ $i -lt 40 ] && [ "$(grep -o '"senaste_synk": "[^"]*"' /run/skarmtidstimer/status.json 2>/dev/null)" = "$f" ]; do sleep 1; i=$((i + 1)); done; }
logga() { printf '%s\n' "$3" | pamtester skttest "$1" authenticate >/dev/null 2>&1 && r=JA || r=NEJ
    if [ "$r" = "$2" ]; then ok "inloggning $1 '$3' → $r"; else fel "inloggning $1 '$3' → $r (väntat $2)"; fi; }

sleep 3
kolla "status visar barnet" "skarmtidstimer --status | grep -q 'Barn: Testbarn'"
kolla "statusfilen är läsbar för alla" "[ \"\$(stat -c %a /run/skarmtidstimer/status.json)\" = 644 ]"
kolla "lösenordsfilen bara för root" "[ \"\$(stat -c %a /etc/skarmtidstimer/config.json)\" = 600 ]"
logga sktbarn JA 'Barn!123'
logga sktbarn NEJ 'fel'
logga sktforalder JA 'Admin!123'

styr "{\"locked\": true, \"changed\": \"$(date -u +%FT%TZ)\"}"
vanta_synk; vanta_synk
kolla "låst från telefonen" "skarmtidstimer --status | grep -q 'Kvar idag: slut'"
logga sktbarn NEJ 'Barn!123'
logga sktforalder JA 'Admin!123'
logga sktbarn JA 'Foralder123'
kolla "föräldralösenordet häver låset utan extra tid" "skarmtidstimer --status | grep -q 'Kvar idag: 60 min'"
toa() { su sktbarn -s /bin/sh -c "/usr/bin/python3 -I -c \"import sys, json; sys.path.insert(0, '/usr/lib/skarmtidstimer'); from skarmtidstimer import gemensam as g; print(json.dumps(g.fraga_tjansten({'cmd': 'toa'})))\""; }
kolla "barnet kan starta ett toabesök utan lösenord" "toa | grep -q '\"ok\": true'"
kolla "toabesöket syns i statusfilen" "grep -q '\"toa_aktiv\": true' /run/skarmtidstimer/status.json"
kolla "ett andra toabesök samtidigt nekas" "toa | grep -q 'redan'"
logga sktbarn JA 'Barn!123'

styr '{"min": 0}'
vanta_synk; vanta_synk
kolla "dagens tid slut" "skarmtidstimer --status | grep -q 'Kvar idag: slut'"
logga sktbarn NEJ 'Foralder123'
kolla "föräldralösenordet ger ingen extra tid" "skarmtidstimer --status | grep -q 'Kvar idag: slut'"

if [ -n "${DAEMON:-}" ]; then kill "$DAEMON"; else systemctl stop skarmtidstimer; fi
sleep 2
logga sktbarn NEJ 'Barn!123'
logga sktforalder JA 'Admin!123'

apt-get remove -y skarmtidstimer >/dev/null
kolla "PAM-regeln borta efter avinstallation" "! grep -q pam-hjalp /etc/pam.d/common-auth"
logga sktbarn JA 'Barn!123'
apt-get purge -y skarmtidstimer >/dev/null
kolla "purge tar bort inställningarna" "[ ! -e /etc/skarmtidstimer ] && ! getent group skarmtid >/dev/null"
kill "$SERVER" 2>/dev/null
echo "$FEL fel."
[ "$FEL" = 0 ]
