# Dokumentace projektu: Plánování směn v malé nemocnici (C# / .NET 8.0)

---

## 1. Základní identifikační údaje projektu

| Položka | Údaj |
| :--- | :--- |
| **Název projektu** | Plánování směn v malé nemocnici (`HospitalShiftPlannerCS`) |
| **Typ práce** | **Školní projekt** — předmět **Programové vybavení (PV)** |
| **Škola** | Střední průmyslová škola elektrotechnická, Praha 2, Ječná 30 |
| **Autor** | Štěpán Oberstein (`oberstein@spsejecna.cz`) |
| **Použitá technologie** | **C# / .NET 8.0 LTS** (100% standardní knihovna + ASP.NET Core, 0 externích NuGet balíčků) |
| **Uživatelské rozhraní** | Responzivní webové UI (HTML5 / CSS3 / JS) dostupné na libovolném zařízení + `--headless` CLI |
| **Licence** | MIT Licence |

---

## 2. Architektura aplikace

Architektura odděluje doménové modely, paralelní řešič, utility a webovou/konzolovou vrstvu:

1. **Datová vrstva (`src/HospitalShiftPlanner/Models/`)** — čisté C# modely (`Doctor`, `HospitalConfig`, `PairRule`, `QualificationRequirement`, `ScheduleResult`, `EngineStatus`) s JSON serializací `System.Text.Json` plně kompatibilní se všemi soubory `config/scenarios/*.json`.
2. **Výpočetní vrstva (`src/HospitalShiftPlanner/Solver/`)**:
   - `RuleValidator` — předběžná validace konfigurace (`ValidateConfiguration`), strukturální kontrola (`HasStructuralImpossibility`), generování přípustných kombinací směn a přehledný rekurzivní backtracking (`SolveFromPrefix`, `DfsSearch`, `CountLastSlot`).
   - `PrefixGenerator` — rozdělení horních pater stromu (do hloubky 4) na disjunktní prefixové podúlohy (`PrefixTask`).
   - `SchedulerEngine` — vícevláknový Producer-Consumer engine (`ConcurrentQueue<PrefixTask>`, `Thread` workery, `ManualResetEventSlim` pro pauzu/obnovení, `CancellationTokenSource` pro zastavení/timeout, `Interlocked` atomické čítače).
3. **Podpůrné služby (`src/HospitalShiftPlanner/Utils/`)**:
   - `ConfigLoader` — načítání/ukládání konfigurací JSON a export výsledků do JSON i tisknutelného českého HTML.
   - `DoctorProfileStore` — dlouhodobá paměť profilů lékařů a týdenních vzorů dostupnosti (`data/doctor_profiles.json`).
   - `ActivityLogger` — odolný JSONL deník událostí se zápisem `Flush(flushToDisk: true)` a analyzátorem přerušených úloh po pádu.
4. **Prezentační vrstva a CLI (`Program.cs`, `wwwroot/`)**:
   - Konzolový režim `--headless <cesta.json>` pro dávkové spuštění bez prohlížeče.
   - Lokální ASP.NET Core server (`http://localhost:5080`) se 4 responzivními kartami (`1. Zadání a lékaři`, `2. Výpočet a řízení`, `3. Nalezené rozpisy`, `4. Historie a analýza logů`), který funguje na Windows, Linuxu, macOS, tabletech i telefonech.

---

## 3. Paralelismus a ochrana paměti

- **Omezení uložených vzorků (`MaxStoredResults = 200`)**: v režimech `UNLIMITED` a `TIMEOUT` se ukládá nejvýše 200 vzorků rozpisů (v režimu `LIMIT` nejvýše `min(solution_limit, 1000)`), aby scénáře s miliony řešení (např. `VT2`) nevyčerpaly paměť RAM.
- **Dávkové počítání (`BatchFlushSize = 4096`) a přímé sčítání posledního slotu (`CountLastSlot`)**: po naplnění 200 vzorků se v posledním slotu přímo spočítá počet platných kombinací bez rekurze do listů a počty se přičítají dávkově pod zámkem `counterLock`.
- **Nativní výkon .NET 8.0 (RyuJIT)**: bez nutnosti složitých bitových masek či dynamického programování dokončí C# řešič celý scénář `VT2` (4 066 278 rozpisů) pod 1 sekundu.

---

## 4. Struktura projektu

```text
HospitalShiftPlannerCS/
├── HospitalShiftPlanner.sln
├── README.md
├── bin/
│   ├── run.bat / run.sh
│   └── run_tests.bat / run_tests.sh
├── config/
│   ├── default_config.json
│   └── scenarios/ (vo1, vt2, vu3, o4v, r5x)
├── data/
│   └── doctor_profiles.json
├── doc/
│   └── DOKUMENTACE.md
├── logs/
│   └── .gitkeep
├── src/HospitalShiftPlanner/
│   ├── HospitalShiftPlanner.csproj
│   ├── Program.cs
│   ├── Models/ (Doctor.cs, HospitalConfig.cs, ScheduleResult.cs)
│   ├── Solver/ (RuleValidator.cs, PrefixGenerator.cs, SchedulerEngine.cs)
│   ├── Utils/ (ActivityLogger.cs, ConfigLoader.cs, DoctorProfileStore.cs)
│   └── wwwroot/ (index.html, styles.css, app.js)
└── tests/HospitalShiftPlanner.Tests/
    ├── HospitalShiftPlanner.Tests.csproj
    ├── Program.cs
    ├── ScenarioTests.cs
    └── EngineControlTests.cs
```

---

## 5. Spuštění a testování

```bash
# Webové rozhraní (otevře http://localhost:5080)
./bin/run.sh

# Konzolový režim
dotnet run --project src/HospitalShiftPlanner -c Release -- --headless config/scenarios/vt2_dostupnost.json

# Automatická testovací sada (14 testů, 0 NuGet závislostí)
./bin/run_tests.sh
```
