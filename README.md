# Plánování směn v malé nemocnici (HospitalShiftPlannerCS)

Multiplatformní webová i konzolová aplikace v jazyce **C# (.NET 8.0)** pro paralelní generování a ověřování rozpisů 12hodinových lékařských služeb (denní a noční směny). Díky vestavěnému responzivnímu webovému rozhraní (ASP.NET Core) funguje na **jakémkoliv zařízení** (Windows, Linux, macOS, tablet i mobilní prohlížeč).

> **Školní projekt** — předmět Programové vybavení (PV), Střední průmyslová škola elektrotechnická, Praha 2, Ječná 30.  
> **Autor:** Štěpán Oberstein (`oberstein@spsejecna.cz`) | **Technologie:** C# / .NET 8.0 LTS (0 externích NuGet balíčků)

Kompletní technická a uživatelská dokumentace je v souboru **[doc/DOKUMENTACE.md](doc/DOKUMENTACE.md)**.

---

## Klíčové vlastnosti

- **100% standardní knihovna .NET 8.0 (`Microsoft.NET.Sdk.Web`)** — nulové externí NuGet závislosti; ihned sestavitelné a spustitelné i offline na školních stanicích.
- **Funguje na každém zařízení** — lokální webové rozhraní dostupné z libovolného prohlížeče (`http://localhost:5080`) plus dávkový konzolový režim `--headless`.
- **Skutečně paralelní vícevláknový řešič (`SchedulerEngine`)** — Producer-Consumer fronta disjunktních prefixů (`ConcurrentQueue`), živé řízení běhu (`Pozastavit`, `Obnovit`, `Restartovat`, `Zastavit`), režimy `BEZ OMEZENÍ`, `LIMIT N` a `TIMEOUT X (s)`.
- **Čitelný a rychlý backtracking (`RuleValidator`)** — přehledný rekurzivní DFS bez složitých bitmask/DP struktur s přímým sčítáním posledního slotu; scénář **VT2** (4 066 278 rozpisů) vyřeší v C# pod 1 sekundu.
- **Dlouhodobá paměť profilů lékařů (`DoctorProfileStore`)** — ukládání atestací, limitů a týdenních vzorů dostupnosti do `data/doctor_profiles.json`.
- **Export rozpisů a analýza poruch** — export do JSON i tisknutelného HTML pro lékaře a odolný JSONL deník událostí (`ActivityLogger`) s detekcí přerušených úloh po pádu systému.

---

## Požadavky a spuštění

Vyžaduje pouze **.NET 8.0 SDK** (nebo novější):

```bash
dotnet --version
```

### Spuštění webového rozhraní (libovolné zařízení)

- **Windows:** `bin\run.bat`
- **Linux / macOS:** `./bin/run.sh`
- **Přímo:** `dotnet run --project src/HospitalShiftPlanner -c Release`

Aplikace se spustí na `http://localhost:5080` (port lze změnit parametrem `--port <číslo>`).

### Konzolový režim (`--headless`)

```bash
dotnet run --project src/HospitalShiftPlanner -c Release -- --headless config/scenarios/vt2_dostupnost.json
```

### Spuštění automatických testů

- **Windows:** `bin\run_tests.bat`
- **Linux / macOS:** `./bin/run_tests.sh`
- **Přímo:** `dotnet run --project tests/HospitalShiftPlanner.Tests -c Release`

---

## Ukázkové scénáře (`config/scenarios/`)

| Soubor | Popis | Režim | Očekávaný výsledek |
| :--- | :--- | :--- | :--- |
| `config/default_config.json` | Výchozí týdenní provoz (5 lékařů, 7 dnů) | `LIMIT 10` | 10 platných rozpisů |
| `config/scenarios/vo1_jednoduchy.json` | `VO1` — 2 lékaři, 2 dny | `UNLIMITED` | Přesně **4** unikátní rozpisy |
| `config/scenarios/vt2_dostupnost.json` | `VT2` — 5 lékařů, 7 dnů, zákaz denní po noční | `UNLIMITED` | **4 066 278** platných rozpisů (uloženo 200 vzorků) |
| `config/scenarios/vu3_chirurgie.json` | `VU3` — 8 lékařů, atestace chirurgie, párová pravidla | `LIMIT 10` | **10** unikátních rozpisů |
| `config/scenarios/o4v_ctyri_tydny.json` | `O4V` — 10 lékařů, 28 dnů, preference | `LIMIT 1` | **1** platný 28denní rozpis |
| `config/scenarios/r5x_nedostatek.json` | `R5X` — 6 lékařů, 4 nedostupní v pátek | `UNLIMITED` | Varování pro Den 5 (Pátek), **0** rozpisů |
