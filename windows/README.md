# Skärmtidstimer

> **Obs! Repot är offentligt.** Lägg aldrig in lösenord, privata nycklar eller personuppgifter här. Se [CLAUDE.md](../CLAUDE.md).

Ett Windows-program som visar hur mycket av dagens skärmtid som är kvar med en stor röd
sektor på en vit urtavla. Dagens tid styrs från telefonappen. När tiden är slut låses
datorn tills en förälder ger mer tid, från telefonen eller med lösenordet vid datorn.

**Linux Mint:** en motsvarande version som styrs från samma telefonapp finns i
[`linux/`](../linux/README.md).

![Ikon](verktyg/ikon-forhandsvisning.png)

---

## 1. Plan och uppbyggnad

| Del | Fil | Vad den gör |
|---|---|---|
| Barnkonton | `verktyg/barnkonton.ps1` | Används av installationen för att stänga av Aktivitetshanteraren för barnens konton. |
| Start och lägen | `src/Program.cs`, `src/App.cs` | Läser argumenten (`--autostart`, `--session-ui`, `--set-password`, `--koppla`, `--init-state`, `--service`, `--uppdatera`, `--installera-dotnet`), ser till att bara en instans körs och kopplar ihop allt. |
| .NET | `src/Core/DotnetRuntime.cs` | Programmet kräver .NET 10 Desktop Runtime. `Skarmtidstimer-Setup.exe` har .NET inbyggt, hämtar runtime från Microsoft (kontrollsumma enligt Microsofts versionslista och Microsofts Authenticode-signatur) och installerar den. Sedan håller Windows Update den uppdaterad. |
| Urtavlan | `src/Controls/ClockFace.cs` | Vit tavla, 60 minutstreck och en röd sektor som krymper medurs mot kl. 12. Hela varvet är 60 minuter. |
| Huvudfönster | `src/Windows/MainWindow.xaml` | För föräldern: dagens tid, Ge extra tid (15/30/45/60 eller egen), Pausa räkningen och Lås nu. Allt kräver lösenord. På ett konto som inte begränsas visas bara om datorn är kopplad. |
| Mini-timer | `src/Windows/MiniTimerWindow.xaml` | Liten flytande urtavla som alltid ligger överst. Den går att flytta men inte stänga. |
| Toabesök | `src/Windows/ToiletWindow.cs`, `src/Core/Budget.cs` | Med dagsgräns från telefonen: barnet klickar en gång på mini-timern och väljer ”Pausa för toabesök”. Tiden står still i högst 5 minuter (mini-timern visar ”Toa 4:59” på blå bakgrund). Efter 1 minut avslutar mus eller tangentbord pausen. Högst 2 gånger per dag och dator, inte när tiden är slut, pausad eller fri. |
| Förvarning | `src/Windows/WarningWindow.xaml` | ”5 minuter kvar – dags att avsluta och spara!” visas i 10 sekunder med en kort brummande ljudsignal, och mini-timern blinkar. Vid 30 sekunder kvar kommer signalen igen och mini-timern blinkar tills tiden är slut. Förvarningen visas inte om hela dagens tid är 5 minuter eller kortare. |
| Slutrutan | `src/Windows/LockWindow.xaml`, `LockScreenManager.cs` | Täcker alla skärmar och ligger alltid överst. Den minimerar först det aktiva programmet, tar tillbaka fokus direkt, anpassar sig när skärmar kopplas in eller upplösningen ändras, och har lösenord med väntetid. |
| Tangentbord | `src/Native/KeyboardBlocker.cs` | `WH_KEYBOARD_LL` blockerar Alt+Tab, Alt+F4, Alt+Esc, Alt+Mellanslag, Windows-tangenten, Ctrl+Esc och Ctrl+Shift+Esc. Den är bara aktiv medan slutrutan visas. |
| Lösenord | `src/Core/Config.cs`, `PasswordGate.cs` | PBKDF2-SHA256 (600 000 iterationer, slumpat salt) i `config.json`. Efter 3 fel kommer en väntetid på 30 s, som sedan fördubblas upp till max 5 min. |
| Dagens tid | `src/Core/Budget.cs`, `TimerController.cs` | Använd tid och regler från telefonen sparas i `usage.json` med HMAC-signatur. En ändrad eller trasig fil räknas som att tiden är slut. |
| En instans | `src/Core/SingleInstance.cs` | Mutex per session och en named pipe som ber det befintliga fönstret att visa sig. |
| Skyddat läge | `src/Service/TimerService.cs` | En Windows-tjänst som startar programmet som SYSTEM i varje inloggad session och startar om det om det försvinner. |
| Testläge | Debug-bygget (`TESTLAGE`) | Tiden räknas i sekunder och slutrutan har en nödutgångsknapp. Koden ligger inom `#if TESTLAGE` och finns därför inte alls i release-exe:n. |

Dagsgränsen gäller barnkontona på datorn. Finns flera barnkonton delar de på samma
dagstid, så att byta till ett syskons konto ger ingen ny tid.

### Filer på datorn

| Sökväg | Innehåll |
|---|---|
| `C:\Program Files\Skarmtidstimer\Skarmtidstimer.exe` | Programmet (cirka 1 MB). Barnen kan bara läsa och köra det. |
| `C:\Program Files\dotnet\` | .NET 10 Desktop Runtime, installerad av Setup och uppdaterad av Windows Update. |
| `C:\ProgramData\Skarmtidstimer\config.json` | Saltad lösenordshash. |
| `C:\ProgramData\Skarmtidstimer\enhet.json` | Kopplingen till telefonappen. |
| `C:\ProgramData\Skarmtidstimer\usage.json` | Dagens tid (signerad). |
| `%TEMP%\Skarmtidstimer.log` | Logg för felsökning. |

Exempel på `config.json`:

```json
{
  "version": 1,
  "algorithm": "PBKDF2-SHA256",
  "iterations": 600000,
  "salt": "kX1q…==",
  "hash": "4m8V…="
}
```

---

## 2. Sätt att kringgå programmet som finns kvar

Inget vanligt program kan låsa Windows helt. Det här är kvar:

| Sätt | Vad händer | Vad du kan göra |
|---|---|---|
| **Ctrl+Alt+Del** | Kan inte blockeras av något program. Barnet kommer åt Lås, Byt användare, Logga ut och Aktivitetshanteraren. | Se de tre raderna nedan. |
| **Logga ut / starta om / byta användare / stänga av med strömknappen** | Dagens tid är sparad. Vid nästa inloggning på ett barnkonto visas slutrutan direkt om tiden är slut. | Inget behövs. |
| **Aktivitetshanteraren eller `taskkill`** | *Standardläge:* barnet kan avsluta programmet. *Skyddat läge:* går inte, och tjänsten startar om programmet inom ca 3–5 s. | Stäng av Aktivitetshanteraren för barnens konton (avsnitt 7), eller välj skyddat läge. |
| **Pekplattegester och pekskärm** (3/4-fingersvep, svep från kanten, byta virtuellt skrivbord) | Gesterna går inte via tangentbordet, så hooken ser dem inte. Programmet tar tillbaka fokus 2–3 gånger per sekund och flyttar oftast tillbaka till rätt skrivbord, men en kort glimt kan synas. | Stäng av gesterna i Inställningar → Bluetooth och enheter → Styrplatta (per konto, så barnet kan slå på dem igen). |
| **Spel i exklusivt helskärmsläge** | Programmet minimerar spelet innan slutrutan visas. Vissa spel minimeras inte eller tar tillbaka skärmen. Mini-timern och förvarningen syns inte ovanpå exklusiv helskärm. | Ställ spelen på ”Helskärm i fönster” eller ”Kantlöst fönster”. Då fungerar både mini-timern och slutrutan. |
| **Program med högre behörighet har fokus** | Windows (UIPI) hindrar ett program från att påverka fönster med högre behörighet, så blockeringen kan sluta fungera. Barn utan admin kan inte starta sådana program utan ditt lösenord, så i praktiken gäller det mest ditt eget konto. | Skyddat läge körs som SYSTEM och har därför inte det problemet. |
| **Felsäkert läge** (Skift+Starta om från inloggningsskärmen) | Varken autostart eller tjänsten körs, men spel och grafikdrivrutiner fungerar oftast dåligt. | Lösenord i BIOS/UEFI och BitLocker om det blir ett problem. |
| **Win+L** | Låser bara datorn. Slutrutan finns kvar när man låser upp. | Inget behövs. |
| **Ändra klockan** | Vanliga användare får inte ändra klockan. Programmet räknar använd tid, inte klockslag, och servern godkänner inte ändrade datum. | Inget behövs. |
| **Standardläge: ”ockupera” programmets mutex med ett skript innan det startar**, eller återställa en gammal kopia av `usage.json` | Kräver programmeringskunskap. | Skyddat läge stoppar båda. |
| **Kunna ditt lösenord eller ha ett eget admin-konto** | Allt går. | Håll lösenordet hemligt och ge inte barnen admin. |

Om programmet kraschar eller avslutas släpper Windows alltid
tangentbordshooken, eftersom en hook aldrig överlever processen. Programmet
släpper den också själv när slutrutan stängs och vid fel. Om programmet hänger
kopplar Windows bort hooken efter en kort tid. Lösenordskontrollen körs därför
på en bakgrundstråd.

---

## 3. Behörighet: standardläge eller skyddat läge? Du väljer

Barnens konton är vanliga användarkonton. Att ”köra som administratör” via UAC
på ett barnkonto fungerar inte i praktiken, eftersom ditt admin-lösenord då
skulle krävas vid varje inloggning. Det praktiska sättet att få högre behörighet
är en **Windows-tjänst** som startar programmet som SYSTEM på barnets skrivbord.
Det är vad *skyddat läge* gör.

### Standardläge (startar vid inloggning, körs som barnet)

**Fördelar**
- Enklast och mest förutsägbart.
- Inget körs med hög behörighet. Ett eventuellt fel i programmet kan inte användas för att få administratörsrättigheter.
- Lätt att felsöka och ta bort.

**Nackdelar**
- Ett barn som hittar Aktivitetshanteraren eller `taskkill` kan avsluta programmet (motverkas med avsnitt 7).
- `usage.json` måste vara skrivbar för barnen. Ändringar för hand upptäcks och låser datorn. En gammal kopia av filen kan läggas tillbaka, men servern minns redan rapporterad tid.
- Blockeringen kan sluta fungera om ett program med högre behörighet har fokus.

### Skyddat läge (Windows-tjänst, SYSTEM)

**Fördelar**
- Barnen kan inte avsluta programmet, och tjänsten startar om det automatiskt.
- `config.json` och `usage.json` är helt skrivskyddade för barnen.
- Hook och fokus fungerar även mot program med högre behörighet.

**Nackdelar**
- Programmet körs med högsta möjliga behörighet på barnets skrivbord. Ett fel i programmet skulle i teorin kunna utnyttjas för att få full kontroll över datorn. Ytan är liten: inga fildialoger och ingen webbvy.
- Mer avancerat. Om något går fel är det också svårare att ta bort låsningen (se avsnitt 8).
- Vissa antivirusprogram reagerar på tjänster som startar program i användarsessioner.

**Valt: standardläge.** `installera.ps1` installerar standardläget om inget
annat anges, och stänger samtidigt av Aktivitetshanteraren för barnens konton.
Om barnen ändå lyckas avsluta programmet byter du till skyddat läge med
`.\installera.ps1 -Lage Skyddat`.

---

## 4. Bygga

Bygg på en Windows-dator, t.ex. ditt admin-konto.

1. Installera .NET 10 SDK (bara på datorn där du bygger, inte på barnens):
   `winget install Microsoft.DotNet.SDK.10`
2. Öppna PowerShell i mappen `windows`.
3. Om PowerShell vägrar köra skript: `Set-ExecutionPolicy -Scope Process Bypass`
4. Bygg:
   - Testversion: `.\bygg.ps1 -Test` → `publicerat\Test\Skarmtidstimer.exe`
   - Riktig version: `.\bygg.ps1` → `publicerat\Release\Skarmtidstimer.exe` (programmet, cirka 1 MB, kräver
     .NET 10 Desktop Runtime) och `publicerat\Setup\Skarmtidstimer-Setup.exe` (installationen, med .NET inbyggt,
     cirka 60 MB).

Bygget på GitHub gör samma sak och lägger båda filerna i en release.

---

## 5. Testa (gör detta före installationen)

### a) Testläget (sekunder och nödutgång)

Testversionen sparar allt i `%LOCALAPPDATA%\Skarmtidstimer-test\` och rör inte
den riktiga installationen. Den kräver inte admin.

1. `publicerat\Test\Skarmtidstimer.exe --set-password` och välj ett testlösenord.
2. Skapa ett testbarn i telefonappen med t.ex. 10 minuter per dag (= 10 sekunder i testläget). Välj
   Inställningar → **Koppla en dator** och kör `publicerat\Test\Skarmtidstimer.exe --koppla KODEN --konton DITTKONTO`.
3. Starta `publicerat\Test\Skarmtidstimer.exe`. Den gula raden ”TESTLÄGE” ska synas.
4. Prova:
   - [ ] **Mini-timer:** nere till höger. Den går att dra men inte stänga med Alt+F4.
   - [ ] **Toabesök:** ett klick på mini-timern. Tiden står still, och musen efter 1 s startar den igen.
   - [ ] **Förvarning:** visas vid 5 s kvar, med ljudsignal.
   - [ ] **Slutrutan:** täcker alla skärmar och det aktiva fönstret minimeras.
   - [ ] **Tangenter:** Alt+Tab, Win, Ctrl+Esc, Ctrl+Shift+Esc och Alt+F4 gör ingenting.
   - [ ] **Fel lösenord tre gånger:** en väntetid räknas ned.
   - [ ] **Rätt lösenord:** välj +15. Slutrutan stängs och tangenterna fungerar igen.
   - [ ] **Nödutgången:** stänger slutrutan utan lösenord.
   - [ ] **Telefonen:** Lås nu och extra tid från appen når datorn inom ungefär 20 sekunder.

### b) Riktiga versionen på ett testkonto

Skapa gärna ett vanligt användarkonto, t.ex. ”Test”, och installera (avsnitt 6).
Ge testbarnet några minuter i telefonappen, logga in som Test och kontrollera att
slutrutan kommer och att lösenordet låser upp. Pröva också att logga ut och in efter att
tiden gått ut. Har du en virtuell maskin är det ännu tryggare.

---

## 6. Installera

**Enklast:** ladda ner `Skarmtidstimer-Setup.exe` från den
[senaste releasen](https://github.com/holmelias-hub/skarmtidstimer/releases/latest) och dubbelklicka på den
från ditt administratörskonto. Guiden frågar vilka konton som är barnens och efter koden från telefonappen,
och öppnar fönstret för föräldralösenordet om inget finns ännu. Den installerar också **.NET 10 Desktop
Runtime** från Microsoft om den saknas, och slår på **uppdateringar för andra Microsoft-produkter** i
Windows Update så att .NET får säkerhetsuppdateringar automatiskt. Samma fil uppdaterar en befintlig
installation och behåller lösenord, koppling och inställningar. Windows SmartScreen kan varna för att filen
är okänd: välj **Mer information → Kör ändå**.

**Automatiska uppdateringar:** installationen lägger in den schemalagda aktiviteten
`Skarmtidstimer-uppdatering` (körs som SYSTEM varje dag kl. 12 och 10 minuter efter start). Den hämtar
`uppdatering-windows.json` från den senaste releasen och installerar bara en version som är signerad
av bygget på GitHub (ECDSA-nyckeln i GitHub-secreten `UPPDATERING_NYCKEL`) och vars SHA-256 stämmer.
Den hämtar bara den lilla programfilen (cirka 1 MB). Datorer som installerades med en äldre version,
där .NET var inbyggt i programfilen, installerar .NET och byter till den lilla filen av sig själva.
Den nya filen provstartas först; fungerar den inte behålls den gamla. Programmet som körs på barnets
konto märker den nya filen inom en halv minut och startar om sig självt (inte mitt i slutrutan eller en
lösenordsfråga). Versionen syns i föräldrafönstrets titelrad. Loggen finns i `C:\ProgramData\Skarmtidstimer\uppdatering.log`.
Stäng av med `.\installera.ps1 -IngaUppdateringar`.

**Avinstallera:** Inställningar → Appar → Skärmtidstimer → Avinstallera.

### Installera med PowerShell (som förut)

1. Bygg release-versionen (`.\bygg.ps1`) och installera .NET 10 Desktop Runtime
   (`winget install Microsoft.DotNet.DesktopRuntime.10`).
2. Öppna **PowerShell som administratör** i mappen `Skarmtidstimer`.
3. Kör `.\installera.ps1`. Om Windows säger att skript inte får köras: högerklicka i stället på
   **installera.cmd** och välj **Kör som administratör**. Den startar samma skript utan att
   ändra datorns inställningar för skript. Skriptet listar datorns vanliga (icke-admin) konton och frågar
   vilka som är barnens. Du kan också ange dem direkt: `.\installera.ps1 -Barnkonton "Alva","Theo"`.
   Barnkontona måste ha loggat in minst en gång innan.

Skriptet gör följande:
- kopierar exe:n till `C:\Program Files\Skarmtidstimer\`,
- skapar `C:\ProgramData\Skarmtidstimer\` med rätt behörigheter (avsnitt 7),
- öppnar fönstret för att välja föräldralösenord, om inget finns ännu,
- ordnar autostart (standardläge: `HKLM\...\Run` för alla användare; skyddat läge: tjänsten `Skarmtidstimer`),
- skapar genvägarna **Skärmtidstimer** på skrivbordet och i Start-menyn för alla användare,
- stänger av Aktivitetshanteraren för barnens konton, så att de inte kan avsluta programmet den vägen.

Barn som var inloggade under installationen behöver logga ut och in innan
spärren och autostarten gäller.

**Byta lösenord:** kör `"C:\Program Files\Skarmtidstimer\Skarmtidstimer.exe" --set-password`.
Om du inte redan är administratör frågar Windows efter ditt admin-lösenord (UAC).

**Avinstallera:** `.\avinstallera.ps1` som administratör, eller via Inställningar → Appar.

---

## 7. Skrivskydda config och dagens tid för barnens konton

Installationsskriptet gör detta automatiskt. Så här gör du för hand, eller
kontrollerar det, i en kommandotolk som administratör:

```bat
:: Mappen: bara SYSTEM och Administratörer får ändra, alla användare får läsa.
icacls "C:\ProgramData\Skarmtidstimer" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F *S-1-5-32-545:(OI)(CI)RX

:: Endast STANDARDLÄGE: programmet körs som barnet och måste kunna spara dagens tid.
:: (RX,W) = läsa + skriva, men inte ta bort filen eller ändra dess behörigheter.
icacls "C:\ProgramData\Skarmtidstimer\usage.json" /grant *S-1-5-32-545:(RX,W)

:: Kontrollera
icacls "C:\ProgramData\Skarmtidstimer\config.json"
icacls "C:\ProgramData\Skarmtidstimer\usage.json"
```

`*S-1-5-32-545` betyder gruppen Användare (Users), `*S-1-5-32-544` Administratörer
och `*S-1-5-18` SYSTEM. SID-formen fungerar oavsett språk på Windows.
I **skyddat läge** ska `usage.json` *inte* ha den extra skrivrätten.

### Stänga av Aktivitetshanteraren för ett barnkonto (rekommenderas i standardläge)

`installera.ps1` gör detta åt dig. `avinstallera.ps1` frågar om spärren ska tas
bort igen. Vill du göra det för hand gör du så här från ditt admin-konto medan
barnet är **utloggat**. Byt `Barnets
kontonamn` mot det riktiga namnet.

```powershell
reg load HKU\Barn "C:\Users\Barnets kontonamn\NTUSER.DAT"
reg add "HKU\Barn\Software\Microsoft\Windows\CurrentVersion\Policies\System" /v DisableTaskMgr /t REG_DWORD /d 1 /f
reg unload HKU\Barn
```

Barnet kan inte ändra detta själv, eftersom Policies-nyckeln bara får ändras av
administratörer. Ta bort spärren med `reg delete … /v DisableTaskMgr`.
Har du Windows Pro kan du i stället använda `gpedit.msc` med en
användarspecifik policy.

---

## 8. Om något går fel (nödläge)

Det finns ingen nödutgång i release-versionen. Om du inte kommer förbi
slutrutan, till exempel för att `config.json` har gått sönder:

1. **Ctrl+Alt+Del → Logga ut.** Logga in med ditt admin-konto och skriv lösenordet i slutrutan.
2. Om lösenordet inte fungerar: starta i **Felsäkert läge** (Skift+klicka på Starta om → Felsök → Avancerade alternativ → Startinställningar → 4). Varken autostarten eller tjänsten körs där. Öppna sedan PowerShell som administratör och kör:
   - `"C:\Program Files\Skarmtidstimer\Skarmtidstimer.exe" --set-password` för att välja nytt lösenord, eller
   - `.\avinstallera.ps1`.
3. Loggen `%TEMP%\Skarmtidstimer.log` visar vad som hände. För skyddat läge finns den i `C:\Windows\Temp\`, och där syns även vad tjänsten gjorde.

---

## 9. Övrigt

- .NET avinstalleras inte med programmet, eftersom andra program kan använda det. Ta bort det under
  Inställningar → Appar (*Microsoft Windows Desktop Runtime*) om du vill.
- Ikonen genereras av `verktyg/skapa_ikon.py` (Python och Pillow) om du vill ändra den.
- Inget varumärke eller någon logotyp används. Urtavlan är en egen enkel design.

## 10. Styra från telefonen (dagsgräns per barn)

Datorn kopplas till telefonappen. Där ställer du in en **daglig skärmtid** per barn:

- Du ställer in minuter för vardagar (mån–fre) och helger (lör–sön) per barn i telefonen.
- Telefonen visar använd och kvarvarande tid idag. Knapparna **+15 / +30 / +60 min** ger extra tid, **Lås nu** låser direkt, och **Lås upp** häver låset.
- Tiden räknas bara när barnet är inloggat och använder datorn. Den räknas när mus, tangentbord eller handkontroll har använts de senaste 5 minuterna, när ljud spelas (t.ex. YouTube eller SVT Play) eller när ett program körs i helskärm. Den står still när datorn är låst, sover eller inte används.
- Har barnet flera datorer läggs tiden ihop.
- Datorn synkar ungefär var 20:e sekund. Utan nät fortsätter den med de senaste reglerna och skickar tiden senare.
- På datorn fungerar föräldralösenordet som förut. På slutskärmen väljer du +15/+30/+60 min eller "Fritt resten av dagen". I huvudfönstret finns "Ge extra tid", "Pausa räkningen" (t.ex. för skolarbete) och "Lås nu".
- Dagsgränsen gäller bara de Windows-konton du valde som barnkonton vid installationen. Valde du inga gäller den alla konton utan administratörsrätt. Ditt eget administratörskonto räknas aldrig.

**Delar**

| Del | Fil |
|---|---|
| Databas (Supabase) | `../supabase/schema.sql`: tabeller, radnivåskydd och funktioner |
| Telefonappen (PWA) | `../app/`: publiceras på GitHub Pages |
| Datorn | `src/Core/Budget.cs`, `src/Core/DeviceConfig.cs`, `src/Native/ActivityMonitor.cs` |

**Koppla en dator**

1. I telefonen: välj barnet → Inställningar → **Koppla en dator**. En kod visas, t.ex. `K7QF-M2XP`. Den gäller i 15 minuter.
2. På datorn: kör `Skarmtidstimer-Setup.exe` och skriv in koden i guiden. Du kan också köra `"C:\Program Files\Skarmtidstimer\Skarmtidstimer.exe" --koppla`.
3. Barnet loggar ut och in igen.

Koppla bort datorn med `Skarmtidstimer.exe --avkoppla` (som administratör), eller ta bort den i telefonen.

**Säkerhet och sätt att kringgå**

- Datorns nyckel ligger i `C:\ProgramData\Skarmtidstimer\enhet.json`. Barnet kan läsa den men inte ändra den. Med nyckeln går det bara att rapportera tid och läsa reglerna för just det barnet. Rapporterad tid kan bara öka, så ett barn som skriver egna nätverksanrop kan inte "ta tillbaka" tid, bara låta bli att rapportera ny. I skyddat läge (tjänst) kan nyckeln skyddas helt.
- Att dra ur nätet stoppar inte räkningen. Det enda barnet vinner är att ny extra tid från telefonen inte kommer fram.
- Dagens tid sparas signerad i `usage.json`. En ändrad fil räknas som "tiden slut". Raderas filen återställs tiden från servern vid nästa synk.
- Tyst video som inte körs i helskärm och där ingen rör musen räknas inte efter 5 minuter.
