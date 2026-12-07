# Skärmtidstimer

> **Obs! Repot är offentligt.** Lägg aldrig in lösenord, privata nycklar eller personuppgifter här. Se [CLAUDE.md](CLAUDE.md).

Skärmtid för barnens datorer, med en röd sektor på en vit urtavla som visar hur mycket tid som
är kvar. När tiden är slut låses datorn tills en förälder ger mer tid. Dagens tid för varje barn
styrs från telefonen.

![Ikon](windows/verktyg/ikon-forhandsvisning.png)

| Del | Mapp | Ladda ner |
|---|---|---|
| Windows 10/11 | [`windows/`](windows/README.md) | `Skarmtidstimer-Setup.exe` i den [senaste releasen](https://github.com/holmelias-hub/skarmtidstimer/releases/latest) |
| Linux Mint 22 | [`linux/`](linux/README.md) | `wget -qO- https://holmelias-hub.github.io/skarmtidstimer/linux.sh \| sudo sh` |
| Telefonappen | [`app/`](app/) | Öppna [holmelias-hub.github.io/skarmtidstimer](https://holmelias-hub.github.io/skarmtidstimer/) och välj *Lägg till på hemskärmen* |
| Databasen (Supabase) | [`supabase/`](supabase/schema.sql) | Tabeller, radnivåskydd och funktioner |

Samma telefonapp styr både Windows- och Linux-datorer. Ett barn kan ha flera datorer; tiden
räknas ihop. Datorerna uppdaterar sig själva varje dag, och bara med versioner som är signerade av
bygget här på GitHub.

Barnen kan själva klicka på mini-timern och välja **Toabesök** två gånger per dag. Då står tiden
still i högst 5 minuter; efter 1 minut startar den igen när musen eller tangentbordet används.
