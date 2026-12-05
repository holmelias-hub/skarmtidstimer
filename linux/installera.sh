#!/bin/sh
# Installerar Skärmtidstimer på Linux Mint 22 (Ubuntu 24.04) och lägger till paketförrådet,
# så att nya versioner installeras automatiskt. Kör i en terminal från ditt eget konto:
#
#   wget -qO- https://holmelias-hub.github.io/skarmtidstimer/linux.sh | sudo sh
#
set -eu
BAS="https://holmelias-hub.github.io/skarmtidstimer/apt"
if [ "$(id -u)" != 0 ]; then
    echo "Kör med sudo:  wget -qO- https://holmelias-hub.github.io/skarmtidstimer/linux.sh | sudo sh"
    exit 1
fi
. /etc/os-release
if [ "${UBUNTU_CODENAME:-${VERSION_CODENAME:-}}" != "noble" ]; then
    echo "Obs: Skärmtidstimer är gjort för Linux Mint 22 / Ubuntu 24.04. Det här är ${PRETTY_NAME:-okänt system}."
fi

echo "Lägger till Skärmtidstimers paketförråd …"
# Samma filer som paketet själv installerar, så att de inte krockar.
wget -qO /usr/share/keyrings/skarmtidstimer.gpg "$BAS/skarmtidstimer.gpg"
wget -qO /etc/apt/sources.list.d/skarmtidstimer.sources "$BAS/skarmtidstimer.sources"

echo "Installerar …"
apt-get update -q || echo "Obs: alla paketkällor kunde inte uppdateras. Fortsätter."
DEBIAN_FRONTEND=noninteractive apt-get install -y -q skarmtidstimer

echo ""
skarmtidstimer --installera < /dev/tty
