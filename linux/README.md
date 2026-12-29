# Skärmtidstimer för Linux Mint

Samma dagsgräns som Windows-versionen, för Linux Mint 22 (Cinnamon). Datorn styrs från
**samma telefonapp**: dagens tid, lås nu och vardag/helg. Extra tid kan inte ges.

- Tiden räknas när barnet är inloggat och använder datorn (tangentbord, mus, handkontroll)
  eller när ljud spelas upp (t.ex. YouTube eller SVT Play). Låst skärm, viloläge och 5 minuter
  utan aktivitet räknas inte.
- Fem minuter före slutet visas en förvarning med en kort brummande ljudsignal och mini-timern
  blinkar. Vid 30 sekunder kvar kommer signalen igen och mini-timern blinkar tills tiden är slut.
- **Toabesök:** barnet klickar en gång på mini-timern och väljer *Pausa för toabesök*. Tiden står
  still i högst 5 minuter. Efter 1 minut startar den igen så fort musen eller tangentbordet används.
  Högst 2 gånger per dag.
- När tiden är slut låses skärmen och barnets lösenord fungerar inte längre förrän nästa dag.
  Extra tid går inte att ge, varken i telefonen eller vid datorn.
- Är datorn låst med **Lås nu** kan föräldern skriva **föräldralösenordet** i lösenordsrutan på den
  låsta skärmen. Då hävs låset, men bara om barnet har tid kvar idag.
- Utan internet fortsätter datorn med de senaste reglerna och synkar när nätet kommer tillbaka.
- Administratörskonton (de som får använda `sudo`) påverkas aldrig.

## Installera

Logga in på **ditt eget** konto (administratör), inte barnets.

1. Öppna en terminal (Ctrl+Alt+T) och kör:

   ```sh
   wget -qO- https://holmelias-hub.github.io/skarmtidstimer/linux.sh | sudo sh
   ```

   Det lägger till Skärmtidstimers paketförråd, installerar programmet och startar en guide som
   frågar efter föräldralösenord, koden från telefonappen (barnet → Inställningar → **Koppla en
   dator**) och vilket konto som är barnets. Guiden kan köras igen: `sudo skarmtidstimer --installera`.
2. Barnet loggar ut och in igen. Mini-timern syns då nere i hörnet.

Det går också att ladda ner `skarmtidstimer_X.Y.Z_all.deb` (utan `TESTLAGE` i namnet) från
[Releases](https://github.com/holmelias-hub/skarmtidstimer/releases), installera med
`sudo apt install ./skarmtidstimer_*_all.deb` och sedan köra `sudo skarmtidstimer --installera`.
Paketförrådet läggs då till automatiskt.

## Uppdateringar

Nya versioner installeras automatiskt: `skarmtidstimer-uppdatering.timer` söker varje dag och
15 minuter efter start. Paketförrådet är signerat (GPG-nyckeln i GitHub-secreten `APT_GPG_NYCKEL`),
och apt installerar bara paket med rätt signatur. Efter en uppdatering kontrolleras att tjänsten
fungerar; gör den inte det går datorn tillbaka till den förra versionen. Nya versioner syns också i
Uppdateringshanteraren.

```sh
sudo skarmtidstimer --uppdatera                  # sök och installera nu
journalctl -u skarmtidstimer-uppdatering         # vad som hänt
sudo systemctl disable --now skarmtidstimer-uppdatering.timer   # stäng av
```

Kontrollera med `skarmtidstimer --status`.

## Använda

| Vad | Hur |
|---|---|
| Pausa, lås nu, lås upp | Telefonappen (lås nu/lås upp), eller **Skärmtidstimer** i menyn (föräldralösenordet krävs) |
| Häva "Lås nu" vid den låsta skärmen (om det finns tid kvar) | Skriv föräldralösenordet i lösenordsrutan |
| Toabesök (barnet själv, 2 per dag) | Klicka en gång på mini-timern |
| Se dagens tid | `skarmtidstimer --status` |
| Byt föräldralösenord | `sudo skarmtidstimer --set-password` |
| Fler barnkonton på samma dator | `sudo skarmtidstimer --lagg-till-barn KONTO` (de delar samma dagstid) |
| Sluta begränsa ett konto | `sudo skarmtidstimer --ta-bort-barn KONTO` |
| Koppla om till ett annat barn | `sudo skarmtidstimer --avkoppla` och sedan `--koppla` |

## Avinstallera

```sh
sudo apt remove skarmtidstimer     # behåller lösenord och koppling
sudo apt purge skarmtidstimer      # tar bort allt
```

Ta också bort datorn i telefonappen (barnet → Inställningar).

## Om du blir utelåst

Skärmtidstimer ändrar inloggningen (PAM) men bara för konton i gruppen `skarmtid`.
Ditt administratörskonto påverkas inte, inte ens om tjänsten har kraschat.
Om något ändå går fel:

1. Logga in som administratör, eller tryck `Ctrl+Alt+F3` och logga in i textläge.
2. Kör `sudo pam-auth-update --remove skarmtidstimer` (stänger av spärren direkt) eller
   `sudo apt remove skarmtidstimer`.

Om ingen administratör kan logga in: starta om, håll `Shift` för GRUB-menyn → *Advanced options*
→ *recovery mode* → *root* och kör samma kommando.

## Prova i testläge

`skarmtidstimer-TESTLAGE_…deb` räknar **sekunder i stället för minuter** och häver en låsning
efter 2 minuter. Använd det bara i en virtuell maskin, aldrig på barnets dator.

## Begränsningar

Ett barn med god datorvana kan komma runt spärren på flera sätt. De vanligaste:

- **Administratörsrättigheter.** Barnkontot får aldrig vara med i gruppen `sudo`
  (`--lagg-till-barn` vägrar). Ge inte barnet administratörslösenordet.
- **GRUB, recovery mode och USB-start.** Sätt lösenord på GRUB och BIOS/UEFI och stäng av start
  från USB om det behövs.
- **Gästsession och andra konton.** Bara konton i gruppen `skarmtid` begränsas. Stäng av
  gästsessionen (Inloggningsfönster → Användare) och låt barnet inte ha flera konton.
- **Textterminaler (`Ctrl+Alt+F3`) och SSH.** Inloggningen spärras även där, men en redan öppen
  SSH-anslutning med nyckel räknas inte. Installera inte SSH-server i onödan.
- **Klockan.** Ändrade datum godkänns inte av servern, men utan internet litar datorn på sin klocka.
- **Mini-timern** kan stängas av barnet; den visar bara tiden. Räkningen och låsningen sköts av
  tjänsten som körs som root.
- **Video utan ljud** i helskärm utan att röra mus eller tangentbord räknas inte efter 5 minuter.
- **Timeshift** eller ominstallation tar bort spärren. Det kräver administratörslösenordet.

## Teknik

| Del | Fil |
|---|---|
| Tjänsten (root, systemd) | `/usr/lib/skarmtidstimer/skarmtidstimerd`, `skarmtidstimer.service` |
| Inloggningsspärren (PAM) | `/usr/share/pam-configs/skarmtidstimer`, `/usr/lib/skarmtidstimer/pam-hjalp` |
| Föräldralösenord (saltad hash, PBKDF2-SHA256, samma format som Windows) | `/etc/skarmtidstimer/config.json` |
| Kopplingen till telefonappen | `/etc/skarmtidstimer/enhet.json` |
| Dagens tid | `/var/lib/skarmtidstimer/usage.json` |
| Status för mini-timern | `/run/skarmtidstimer/status.json` |
| Loggen | `journalctl -u skarmtidstimer` |

Bygga och testa från källkoden:

```sh
cd linux
python3 -m unittest discover -s tester -v
./bygg-deb.sh 1.0.0           # dist/skarmtidstimer_1.0.0_all.deb
./bygg-deb.sh --test 1.0.0    # dist/skarmtidstimer-TESTLAGE_1.0.0_all.deb
```
