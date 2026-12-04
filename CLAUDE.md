# Viktigt: repot är OFFENTLIGT

Allt här (kod, historik, releaser, testresultat och skärmbilder) syns för alla på internet.

- Lägg aldrig in känslig information: lösenord, `service_role`-nyckeln eller databaslösenordet till Supabase, personliga e-postadresser, barnens riktiga namn, skärmbilder från hemmadatorn eller andra personuppgifter.
- Påminn ägaren om detta innan något sådant läggs till, även om det bara är tillfälligt. Det som har pushats finns kvar i historiken.
- Supabase-nyckeln `sb_publishable_…` i koden är publik av design. Skyddet ligger i radnivåskyddet i `supabase/schema.sql`.
- Hemligheter som behövs i byggen läggs som GitHub Actions-secrets, aldrig i filer.
