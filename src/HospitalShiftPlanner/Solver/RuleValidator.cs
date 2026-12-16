using HospitalShiftPlanner.Models;

namespace HospitalShiftPlanner.Solver;

/// <summary>
/// Drží měnitelný stav přiřazení lékařů během prohledávání stromu (DFS).
/// </summary>
public class SearchState
{
    public int[]?[] SlotAssignments { get; }
    public ushort[] SlotComboIndices { get; }
    public int[] TotalShifts { get; }
    public int[][] WeekShifts { get; }
    public int[][] WeekDayShifts { get; }
    public int[][] WeekNightShifts { get; }
    public int[] ConsecDays { get; }
    public int[] LastWorkedDay { get; }
    public int[] ConsecNights { get; }
    public int[] LastNightDay { get; }
    public int PrefScore { get; set; }
    public long ExploredCount { get; set; }

    public SearchState(int totalSlots, int numDoctors, int numWeeks)
    {
        SlotAssignments = new int[totalSlots][];
        SlotComboIndices = new ushort[totalSlots];
        TotalShifts = new int[numDoctors];
        WeekShifts = new int[numWeeks][];
        WeekDayShifts = new int[numWeeks][];
        WeekNightShifts = new int[numWeeks][];
        for (int w = 0; w < numWeeks; w++)
        {
            WeekShifts[w] = new int[numDoctors];
            WeekDayShifts[w] = new int[numDoctors];
            WeekNightShifts[w] = new int[numDoctors];
        }

        ConsecDays = new int[numDoctors];
        LastWorkedDay = new int[numDoctors];
        ConsecNights = new int[numDoctors];
        LastNightDay = new int[numDoctors];
        // Hodnota -2 zaručí, že den 0 nikdy nevypadá jako navazující na předchozí den.
        Array.Fill(LastWorkedDay, -2);
        Array.Fill(LastNightDay, -2);
    }
}

/// <summary>
/// Uložené předchozí hodnoty pro jednoho lékaře při návratu v DFS (undo).
/// </summary>
public readonly struct UndoEntry
{
    public readonly int DoctorIndex;
    public readonly int PrevLastWorkedDay;
    public readonly int PrevConsecDays;
    public readonly int PrevLastNightDay;
    public readonly int PrevConsecNights;

    public UndoEntry(int doctorIndex, int prevLastWorkedDay, int prevConsecDays, int prevLastNightDay, int prevConsecNights)
    {
        DoctorIndex = doctorIndex;
        PrevLastWorkedDay = prevLastWorkedDay;
        PrevConsecDays = prevConsecDays;
        PrevLastNightDay = prevLastNightDay;
        PrevConsecNights = prevConsecNights;
    }
}

/// <summary>
/// Validace pravidel nemocnice, generování přípustných kombinací směn a zpětné prohledávání (DFS).
/// </summary>
public class RuleValidator
{
    public HospitalConfig Config { get; }
    public List<Doctor> Doctors { get; }
    public int NumDoctors { get; }
    public int DaysCount { get; }
    public int TotalSlots { get; }
    public int NumWeeks { get; }
    public bool MaxOneShiftPerDay { get; }
    public bool ForbidDayAfterNight { get; }
    public bool UseSmartOrdering { get; }

    private readonly Dictionary<string, int> _nameToIndex = new(StringComparer.Ordinal);

    public int[] MinTotal { get; }
    public int?[] MaxTotal { get; }
    public int[] MinWeek { get; }
    public int?[] MaxWeek { get; }
    public int[] MinDayWeek { get; }
    public int[] MinNightWeek { get; }
    public int?[] MaxConsecDays { get; }
    public int?[] MaxConsecNights { get; }

    private readonly bool _hasAnyWeekDayMins;
    private readonly bool _hasAnyWeekMins;
    private readonly bool _hasAnyMaxWeek;
    private readonly int[] _minTotalIndices;
    private readonly int[] _maxTotalIndices;
    private readonly bool _hasAnyPreferences;

    public int[] SlotDays { get; }
    public bool[] SlotIsNight { get; }
    public int[] SlotWeeks { get; }
    public int[] SlotRequired { get; }
    public int[][] SlotAvailFlag { get; }
    public int[][][] SlotCombos { get; }
    public int[][] SlotComboPrefs { get; }

    private int[] _suffixSeats = Array.Empty<int>();
    private int[] _weekStartDay = Array.Empty<int>();
    private int[] _weekEndDay = Array.Empty<int>();
    private bool[] _weekIsFull = Array.Empty<bool>();
    private int[] _remWeekDaySeats = Array.Empty<int>();
    private int[] _remWeekNightSeats = Array.Empty<int>();
    private int[][] _daySlotCountable = Array.Empty<int[]>();
    private int[][] _remWeekDayAvail = Array.Empty<int[]>();
    private int[][] _remWeekNightAvail = Array.Empty<int[]>();
    private int[][] _remWeekMaxAvail = Array.Empty<int[]>();
    private int[][] _weekTotalAvail = Array.Empty<int[]>();
    private int[][] _suffixFutureWeekCap = Array.Empty<int[]>();
    private int[][] _remTotalAvailAfterDay = Array.Empty<int[]>();
    private int[] _uncappedRemAvailSum = Array.Empty<int>();

    public RuleValidator(HospitalConfig config)
    {
        Config = config;
        Doctors = config.Doctors.ToList();
        NumDoctors = Doctors.Count;
        DaysCount = config.DaysCount > 0 ? config.DaysCount : 0;
        TotalSlots = 2 * DaysCount;
        NumWeeks = DaysCount > 0 ? (DaysCount + 6) / 7 : 0;
        MaxOneShiftPerDay = config.MaxOneShiftPerDay;
        ForbidDayAfterNight = config.ForbidDayAfterNight;
        // V režimu UNLIMITED prohledáváme všechny větve, takže heuristické řazení není potřeba.
        UseSmartOrdering = config.SearchMode != ConfigConstants.ModeUnlimited;

        for (int i = 0; i < NumDoctors; i++)
        {
            Doctors[i].EnsureDays(DaysCount);
            string name = Doctors[i].Name;
            string trimmed = name.Trim();
            _nameToIndex.TryAdd(name, i);
            _nameToIndex.TryAdd(trimmed, i);
        }

        MinTotal = Doctors.Select(d => d.MinShiftsTotal).ToArray();
        MaxTotal = Doctors.Select(d => d.MaxShiftsTotal).ToArray();
        MinWeek = Doctors.Select(d => d.MinShiftsPerWeek).ToArray();
        MaxWeek = Doctors.Select(d => d.MaxShiftsPerWeek).ToArray();
        MinDayWeek = Doctors.Select(d => d.MinDayShiftsPerWeek).ToArray();
        MinNightWeek = Doctors.Select(d => d.MinNightShiftsPerWeek).ToArray();
        MaxConsecDays = Doctors.Select(d => d.MaxConsecutiveDays).ToArray();
        MaxConsecNights = Doctors.Select(d => d.MaxConsecutiveNights).ToArray();

        _hasAnyWeekDayMins = MinDayWeek.Any(v => v > 0);
        _hasAnyWeekMins = Enumerable.Range(0, NumDoctors).Any(d => MinWeek[d] > 0 || MinDayWeek[d] > 0 || MinNightWeek[d] > 0);
        _hasAnyMaxWeek = MaxWeek.Any(v => v.HasValue);
        _minTotalIndices = Enumerable.Range(0, NumDoctors).Where(d => MinTotal[d] > 0).ToArray();
        _maxTotalIndices = Enumerable.Range(0, NumDoctors).Where(d => MaxTotal[d].HasValue).ToArray();

        SlotDays = new int[TotalSlots];
        SlotIsNight = new bool[TotalSlots];
        SlotWeeks = new int[TotalSlots];
        SlotRequired = new int[TotalSlots];
        SlotAvailFlag = new int[TotalSlots][];
        SlotCombos = new int[TotalSlots][][];
        SlotComboPrefs = new int[TotalSlots][];

        bool anyPrefs = false;
        for (int slotIdx = 0; slotIdx < TotalSlots; slotIdx++)
        {
            int day = slotIdx / 2;
            bool isNight = (slotIdx % 2) == 1;
            string shiftType = isNight ? ShiftConstants.ShiftNight : ShiftConstants.ShiftDay;

            SlotDays[slotIdx] = day;
            SlotIsNight[slotIdx] = isNight;
            SlotWeeks[slotIdx] = day / 7;
            SlotRequired[slotIdx] = Config.GetRequiredDoctors(day, shiftType);

            var flags = new int[NumDoctors];
            for (int d = 0; d < NumDoctors; d++)
            {
                string st = Doctors[d].GetSlotState(day, shiftType);
                if (st == ShiftConstants.StateUnavailable)
                {
                    flags[d] = 0;
                }
                else if (st == ShiftConstants.StatePreferred)
                {
                    flags[d] = 2;
                    anyPrefs = true;
                }
                else
                {
                    flags[d] = 1;
                }
            }
            SlotAvailFlag[slotIdx] = flags;

            var (combos, prefs) = BuildSlotCombinations(slotIdx, day, shiftType, flags);
            SlotCombos[slotIdx] = combos;
            SlotComboPrefs[slotIdx] = prefs;
        }
        _hasAnyPreferences = anyPrefs;

        BuildCapacityTables();
    }

    private int? ResolveDoctorIndex(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        if (_nameToIndex.TryGetValue(name, out int idx))
        {
            return idx;
        }
        if (_nameToIndex.TryGetValue(name.Trim(), out idx))
        {
            return idx;
        }
        return null;
    }

    private (int[][] Combos, int[] Prefs) BuildSlotCombinations(int slotIdx, int day, string shiftType, int[] availFlags)
    {
        int required = SlotRequired[slotIdx];
        if (required < 0 || required > NumDoctors)
        {
            return (Array.Empty<int[]>(), Array.Empty<int>());
        }

        var availableDocs = new List<int>();
        for (int d = 0; d < NumDoctors; d++)
        {
            if (availFlags[d] > 0)
            {
                availableDocs.Add(d);
            }
        }

        if (availableDocs.Count < required)
        {
            return (Array.Empty<int[]>(), Array.Empty<int>());
        }

        // Požadavky na atestace platné pro tento typ směny.
        var qualChecks = new List<(int MinCount, HashSet<int> Qualified)>();
        foreach (var req in Config.QualificationRequirements)
        {
            if (!req.AppliesToShift(shiftType)) continue;
            var qualified = new HashSet<int>();
            foreach (int d in availableDocs)
            {
                if (Doctors[d].HasQualification(req.Qualification))
                {
                    qualified.Add(d);
                }
            }
            qualChecks.Add((req.MinCount, qualified));
        }

        // Párová pravidla platná pro daný den v týdnu.
        int weekday = Config.GetWeekday(day);
        var neverRules = new List<(int DoctorA, HashSet<int> Targets)>();
        var togetherRules = new List<(int DoctorA, HashSet<int> Targets)>();
        foreach (var rule in Config.PairRules)
        {
            if (!rule.AppliesOnWeekday(weekday)) continue;
            int? idxA = ResolveDoctorIndex(rule.DoctorA);
            if (!idxA.HasValue) continue;
            var targets = new HashSet<int>();
            foreach (var tName in rule.TargetDoctors)
            {
                int? idxT = ResolveDoctorIndex(tName);
                if (idxT.HasValue && idxT.Value != idxA.Value)
                {
                    targets.Add(idxT.Value);
                }
            }
            if (targets.Count == 0) continue;

            if (rule.RuleType == ConfigConstants.RuleNeverTogether)
            {
                neverRules.Add((idxA.Value, targets));
            }
            else if (rule.RuleType == ConfigConstants.RuleTogetherWithAny)
            {
                togetherRules.Add((idxA.Value, targets));
            }
        }

        var validCombos = new List<int[]>();
        var validPrefs = new List<int>();
        var current = new int[required];

        void Generate(int startIdx, int depth)
        {
            if (depth == required)
            {
                foreach (var (minCount, qualified) in qualChecks)
                {
                    int matched = 0;
                    for (int i = 0; i < required; i++)
                    {
                        if (qualified.Contains(current[i])) matched++;
                    }
                    if (matched < minCount) return;
                }

                if (neverRules.Count > 0 || togetherRules.Count > 0)
                {
                    var comboSet = new HashSet<int>(current);
                    foreach (var (idxA, targets) in neverRules)
                    {
                        if (comboSet.Contains(idxA) && targets.Any(t => comboSet.Contains(t)))
                        {
                            return;
                        }
                    }
                    foreach (var (idxA, targets) in togetherRules)
                    {
                        if (comboSet.Contains(idxA) && !targets.Any(t => comboSet.Contains(t)))
                        {
                            return;
                        }
                    }
                }

                var copy = new int[required];
                Array.Copy(current, copy, required);
                int prefScore = 0;
                for (int i = 0; i < required; i++)
                {
                    if (availFlags[copy[i]] == 2) prefScore++;
                }
                validCombos.Add(copy);
                validPrefs.Add(prefScore);
                return;
            }

            int maxStart = availableDocs.Count - (required - depth);
            for (int i = startIdx; i <= maxStart; i++)
            {
                current[depth] = availableDocs[i];
                Generate(i + 1, depth + 1);
            }
        }

        Generate(0, 0);
        return (validCombos.ToArray(), validPrefs.ToArray());
    }

    private void BuildCapacityTables()
    {
        _suffixSeats = new int[TotalSlots + 1];
        int runningSeats = 0;
        for (int slotIdx = TotalSlots - 1; slotIdx >= 0; slotIdx--)
        {
            if (SlotRequired[slotIdx] > 0)
            {
                runningSeats += SlotRequired[slotIdx];
            }
            _suffixSeats[slotIdx] = runningSeats;
        }

        _weekStartDay = new int[NumWeeks];
        _weekEndDay = new int[NumWeeks];
        _weekIsFull = new bool[NumWeeks];
        for (int w = 0; w < NumWeeks; w++)
        {
            int wStart = w * 7;
            int wEnd = Math.Min((w + 1) * 7, DaysCount) - 1;
            _weekStartDay[w] = wStart;
            _weekEndDay[w] = wEnd;
            _weekIsFull[w] = (wEnd - wStart + 1) == 7;
        }

        _remWeekDaySeats = new int[DaysCount];
        _remWeekNightSeats = new int[DaysCount];
        for (int w = 0; w < NumWeeks; w++)
        {
            int daySum = 0;
            int nightSum = 0;
            for (int day = _weekEndDay[w]; day >= _weekStartDay[w]; day--)
            {
                _remWeekDaySeats[day] = daySum;
                _remWeekNightSeats[day] = nightSum;
                if (SlotRequired[2 * day] > 0) daySum += SlotRequired[2 * day];
                if (SlotRequired[2 * day + 1] > 0) nightSum += SlotRequired[2 * day + 1];
            }
        }

        _daySlotCountable = new int[NumDoctors][];
        _remWeekDayAvail = new int[NumDoctors][];
        _remWeekNightAvail = new int[NumDoctors][];
        _remWeekMaxAvail = new int[NumDoctors][];
        _weekTotalAvail = new int[NumDoctors][];
        _suffixFutureWeekCap = new int[NumDoctors][];
        _remTotalAvailAfterDay = new int[NumDoctors][];

        for (int d = 0; d < NumDoctors; d++)
        {
            var countableDays = new int[DaysCount];
            var remDay = new int[DaysCount];
            var remNight = new int[DaysCount];
            var remMax = new int[DaysCount];
            var weekTot = new int[NumWeeks];

            for (int w = 0; w < NumWeeks; w++)
            {
                int dCnt = 0, nCnt = 0, mCnt = 0;
                for (int day = _weekEndDay[w]; day >= _weekStartDay[w]; day--)
                {
                    remDay[day] = dCnt;
                    remNight[day] = nCnt;
                    remMax[day] = mCnt;

                    int canDay = (SlotAvailFlag[2 * day][d] > 0 && SlotRequired[2 * day] > 0) ? 1 : 0;
                    int canNight = (SlotAvailFlag[2 * day + 1][d] > 0 && SlotRequired[2 * day + 1] > 0) ? 1 : 0;
                    countableDays[day] = canDay;
                    dCnt += canDay;
                    nCnt += canNight;
                    mCnt += MaxOneShiftPerDay ? ((canDay == 1 || canNight == 1) ? 1 : 0) : (canDay + canNight);
                }
                weekTot[w] = mCnt;
            }

            var suffixFuture = new int[NumWeeks];
            int accFuture = 0;
            int? maxW = MaxWeek[d];
            for (int w = NumWeeks - 1; w >= 0; w--)
            {
                suffixFuture[w] = accFuture;
                int capU = weekTot[w];
                if (maxW.HasValue && maxW.Value < capU) capU = maxW.Value;
                if (capU < 0) capU = 0;
                accFuture += capU;
            }

            var remTotal = new int[DaysCount];
            for (int day = 0; day < DaysCount; day++)
            {
                remTotal[day] = remMax[day] + suffixFuture[day / 7];
            }

            _daySlotCountable[d] = countableDays;
            _remWeekDayAvail[d] = remDay;
            _remWeekNightAvail[d] = remNight;
            _remWeekMaxAvail[d] = remMax;
            _weekTotalAvail[d] = weekTot;
            _suffixFutureWeekCap[d] = suffixFuture;
            _remTotalAvailAfterDay[d] = remTotal;
        }

        _uncappedRemAvailSum = new int[DaysCount];
        for (int day = 0; day < DaysCount; day++)
        {
            int sum = 0;
            for (int d = 0; d < NumDoctors; d++)
            {
                if (!MaxTotal[d].HasValue)
                {
                    sum += _remTotalAvailAfterDay[d][day];
                }
            }
            _uncappedRemAvailSum[day] = sum;
        }
    }

    public bool HasEmptySlot()
    {
        for (int i = 0; i < TotalSlots; i++)
        {
            if (SlotCombos[i].Length == 0) return true;
        }
        return false;
    }

    public bool HasStructuralImpossibility()
    {
        if (NumDoctors == 0 || DaysCount <= 0) return true;
        if (HasEmptySlot()) return true;

        if (MaxOneShiftPerDay)
        {
            for (int day = 0; day < DaysCount; day++)
            {
                bool foundDisjoint = false;
                foreach (var cDay in SlotCombos[2 * day])
                {
                    foreach (var cNight in SlotCombos[2 * day + 1])
                    {
                        if (AreDisjoint(cDay, cNight))
                        {
                            foundDisjoint = true;
                            break;
                        }
                    }
                    if (foundDisjoint) break;
                }
                if (!foundDisjoint) return true;
            }
        }

        if (ForbidDayAfterNight)
        {
            for (int day = 0; day < DaysCount - 1; day++)
            {
                bool foundTransition = false;
                foreach (var cNight in SlotCombos[2 * day + 1])
                {
                    foreach (var cNext in SlotCombos[2 * (day + 1)])
                    {
                        if (AreDisjoint(cNight, cNext))
                        {
                            foundTransition = true;
                            break;
                        }
                    }
                    if (foundTransition) break;
                }
                if (!foundTransition) return true;
            }
        }

        int sumCap = 0;
        int sumMin = 0;
        for (int d = 0; d < NumDoctors; d++)
        {
            int docCap = 0;
            for (int w = 0; w < NumWeeks; w++)
            {
                int availW = _weekTotalAvail[d][w];
                int? maxW = MaxWeek[d];
                docCap += (maxW.HasValue && maxW.Value < availW) ? Math.Max(0, maxW.Value) : availW;
            }
            if (MaxTotal[d].HasValue && MaxTotal[d]!.Value < docCap)
            {
                docCap = Math.Max(0, MaxTotal[d]!.Value);
            }
            if (docCap < MinTotal[d]) return true;
            sumCap += docCap;
            sumMin += MinTotal[d];
        }

        int totalSeats = _suffixSeats[0];
        if (sumCap < totalSeats || sumMin > totalSeats) return true;

        return false;
    }

    private static bool AreDisjoint(int[] a, int[] b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            for (int j = 0; j < b.Length; j++)
            {
                if (a[i] == b[j]) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Předběžně ověří konfiguraci a vrátí seznam srozumitelných českých varování.
    /// </summary>
    public List<string> ValidateConfiguration()
    {
        var warnings = new List<string>();
        if (NumDoctors == 0)
        {
            warnings.Add("Chyba: V konfiguraci není zadán žádný lékař.");
            return warnings;
        }
        if (DaysCount <= 0)
        {
            warnings.Add("Chyba: Počet dnů plánovaného období musí být kladný.");
            return warnings;
        }

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var doctor in Doctors)
        {
            string key = doctor.Name.Trim();
            if (!seenNames.Add(key))
            {
                warnings.Add($"Varování: Duplicitní jméno lékaře '{key}' může způsobit nejednoznačnost pravidel.");
            }
        }

        int maxPossiblePeriod = MaxOneShiftPerDay ? DaysCount : 2 * DaysCount;
        var unrestrictedLongStreak = new List<string>();
        for (int d = 0; d < NumDoctors; d++)
        {
            var doctor = Doctors[d];
            string name = doctor.Name;
            if (doctor.MinShiftsTotal < 0)
                warnings.Add($"Chyba pravidel lékaře {name}: min. celkový počet směn nesmí být záporný.");
            if (doctor.MaxShiftsTotal.HasValue && doctor.MinShiftsTotal > doctor.MaxShiftsTotal.Value)
                warnings.Add($"Chyba pravidel lékaře {name}: min. celkem ({doctor.MinShiftsTotal}) je větší než max. celkem ({doctor.MaxShiftsTotal.Value}).");
            if (doctor.MaxShiftsPerWeek.HasValue && doctor.MinShiftsPerWeek > doctor.MaxShiftsPerWeek.Value)
                warnings.Add($"Chyba pravidel lékaře {name}: min. za týden ({doctor.MinShiftsPerWeek}) je větší než max. za týden ({doctor.MaxShiftsPerWeek.Value}).");
            if (doctor.MaxShiftsPerWeek.HasValue && (doctor.MinDayShiftsPerWeek + doctor.MinNightShiftsPerWeek) > doctor.MaxShiftsPerWeek.Value)
                warnings.Add($"Chyba pravidel lékaře {name}: součet min. denních ({doctor.MinDayShiftsPerWeek}) a nočních ({doctor.MinNightShiftsPerWeek}) směn překračuje max. za týden ({doctor.MaxShiftsPerWeek.Value}).");
            if (doctor.MinShiftsTotal > maxPossiblePeriod)
                warnings.Add($"Chyba pravidel lékaře {name}: min. celkem ({doctor.MinShiftsTotal}) nelze splnit během {DaysCount} dnů.");
            if (doctor.MaxConsecutiveDays.HasValue && doctor.MaxConsecutiveDays.Value <= 0 && (doctor.MinShiftsTotal > 0 || doctor.MinShiftsPerWeek > 0))
                warnings.Add($"Chyba pravidel lékaře {name}: max. po sobě jdoucích dnů <= 0 znemožňuje splnit minima.");
            if (doctor.MaxConsecutiveNights.HasValue && doctor.MaxConsecutiveNights.Value <= 0 && doctor.MinNightShiftsPerWeek > 0)
                warnings.Add($"Chyba pravidel lékaře {name}: max. po sobě jdoucích nočních <= 0 znemožňuje splnit noční minimum.");

            int totalAvailCap = _weekTotalAvail[d].Sum();
            if (totalAvailCap < doctor.MinShiftsTotal)
                warnings.Add($"Nedostatečná dostupnost lékaře {name}: požadováno min. {doctor.MinShiftsTotal} směn, dostupných je jen {totalAvailCap}.");

            for (int w = 0; w < NumWeeks; w++)
            {
                if (!_weekIsFull[w]) continue;
                int availDayW = 0, availNightW = 0;
                for (int day = _weekStartDay[w]; day <= _weekEndDay[w]; day++)
                {
                    if (SlotAvailFlag[2 * day][d] > 0 && SlotRequired[2 * day] > 0) availDayW++;
                    if (SlotAvailFlag[2 * day + 1][d] > 0 && SlotRequired[2 * day + 1] > 0) availNightW++;
                }
                int availTotW = _weekTotalAvail[d][w];
                if (availDayW < doctor.MinDayShiftsPerWeek)
                    warnings.Add($"Nedostatečná dostupnost lékaře {name} v týdnu {w + 1}: min. denních směn {doctor.MinDayShiftsPerWeek}, dostupných jen {availDayW}.");
                if (availNightW < doctor.MinNightShiftsPerWeek)
                    warnings.Add($"Nedostatečná dostupnost lékaře {name} v týdnu {w + 1}: min. nočních směn {doctor.MinNightShiftsPerWeek}, dostupných jen {availNightW}.");
                if (availTotW < doctor.MinShiftsPerWeek)
                    warnings.Add($"Nedostatečná dostupnost lékaře {name} v týdnu {w + 1}: min. směn {doctor.MinShiftsPerWeek}, dostupných jen {availTotW}.");
            }

            if (DaysCount > 7)
            {
                bool noStreakLimit = !doctor.MaxConsecutiveDays.HasValue || doctor.MaxConsecutiveDays.Value > 7;
                bool couldExceedSeven = !doctor.MaxShiftsTotal.HasValue || doctor.MaxShiftsTotal.Value > 7;
                if (noStreakLimit && couldExceedSeven)
                {
                    unrestrictedLongStreak.Add(name);
                }
            }
        }

        int totalRequiredSeats = 0;
        for (int day = 0; day < DaysCount; day++)
        {
            string weekdayName = ShiftConstants.WeekdayNamesCs[Config.GetWeekday(day)];
            int reqDay = SlotRequired[2 * day];
            int reqNight = SlotRequired[2 * day + 1];
            totalRequiredSeats += Math.Max(0, reqDay) + Math.Max(0, reqNight);

            var availDay = Enumerable.Range(0, NumDoctors).Where(d => SlotAvailFlag[2 * day][d] > 0).ToList();
            var availNight = Enumerable.Range(0, NumDoctors).Where(d => SlotAvailFlag[2 * day + 1][d] > 0).ToList();

            bool dayShortage = false, nightShortage = false;
            if (reqDay > availDay.Count)
            {
                dayShortage = true;
                warnings.Add($"Nedostatek lékařů: Den {day + 1} ({weekdayName}) – denní směna vyžaduje {reqDay}, ale dostupných je jen {availDay.Count}.");
            }
            if (reqNight > availNight.Count)
            {
                nightShortage = true;
                warnings.Add($"Nedostatek lékařů: Den {day + 1} ({weekdayName}) – noční směna vyžaduje {reqNight}, ale dostupných je jen {availNight.Count}.");
            }

            var unionDay = new HashSet<int>(availDay);
            unionDay.UnionWith(availNight);
            if (MaxOneShiftPerDay && (reqDay + reqNight) > unionDay.Count)
            {
                warnings.Add($"Nedostatek personálu: Den {day + 1} ({weekdayName}) vyžaduje celkem {reqDay + reqNight} lékařů ({reqDay} denní + {reqNight} noční) při pravidle max. 1 směna denně, ale dostupných je jen {unionDay.Count}.");
            }

            var shiftSpecs = new[]
            {
                (SlotIdx: 2 * day, ShiftType: ShiftConstants.ShiftDay, Req: reqDay, Avail: availDay, Label: "denní", HadShortage: dayShortage),
                (SlotIdx: 2 * day + 1, ShiftType: ShiftConstants.ShiftNight, Req: reqNight, Avail: availNight, Label: "noční", HadShortage: nightShortage),
            };
            foreach (var spec in shiftSpecs)
            {
                bool qualIssue = false;
                foreach (var qreq in Config.QualificationRequirements)
                {
                    if (!qreq.AppliesToShift(spec.ShiftType)) continue;
                    if (qreq.MinCount > spec.Req)
                    {
                        qualIssue = true;
                        warnings.Add($"Neplatný požadavek atestace: Den {day + 1} ({weekdayName}) – {spec.Label} směna vyžaduje {qreq.MinCount}× '{qreq.Qualification}', ale velikost směny je jen {spec.Req}.");
                    }
                    else
                    {
                        int qualAvail = spec.Avail.Count(d => Doctors[d].HasQualification(qreq.Qualification));
                        if (qualAvail < qreq.MinCount)
                        {
                            qualIssue = true;
                            warnings.Add($"Nedostatek atestací: Den {day + 1} ({weekdayName}) – {spec.Label} směna vyžaduje {qreq.MinCount}× '{qreq.Qualification}', dostupných s atestací je jen {qualAvail}.");
                        }
                    }
                }
                if (!spec.HadShortage && !qualIssue && SlotCombos[spec.SlotIdx].Length == 0)
                {
                    warnings.Add($"Nemožná kombinace: Den {day + 1} ({weekdayName}) – {spec.Label} směna nemá žádnou přípustnou kombinaci lékařů splňující atestace a párová pravidla.");
                }
            }
        }

        foreach (var rule in Config.PairRules)
        {
            if (!ResolveDoctorIndex(rule.DoctorA).HasValue)
                warnings.Add($"Varování párového pravidla: Lékař '{rule.DoctorA}' nebyl v seznamu lékařů nalezen.");
            foreach (var targetName in rule.TargetDoctors)
            {
                if (!ResolveDoctorIndex(targetName).HasValue)
                    warnings.Add($"Varování párového pravidla: Cílový lékař '{targetName}' nebyl v seznamu lékařů nalezen.");
            }
        }

        if (Doctors.All(d => d.MaxShiftsTotal.HasValue))
        {
            int sumMax = Doctors.Sum(d => d.MaxShiftsTotal!.Value);
            if (totalRequiredSeats > sumMax)
                warnings.Add($"Nedostatečná celková kapacita: Období vyžaduje {totalRequiredSeats} směn, ale součet maximálních limitů lékařů je jen {sumMax}.");
        }

        int sumMin = MinTotal.Sum();
        if (sumMin > totalRequiredSeats)
            warnings.Add($"Chyba minimálních úvazků: Součet minimálních směn ({sumMin}) překračuje celkový počet vypsaných směn ({totalRequiredSeats}).");

        if (unrestrictedLongStreak.Count > 0)
            warnings.Add($"Etické doporučení: Lékaři bez omezení nejvýše 7 pracovních dnů v řadě ({string.Join(", ", unrestrictedLongStreak)}) mohou při delším období sloužit přes týden bez přestávky.");

        return warnings;
    }

    public SearchState CreateInitialState() => new(TotalSlots, NumDoctors, NumWeeks);

    public bool CanPlaceCombo(SearchState state, int slotIdx, int[] combo)
    {
        int day = SlotDays[slotIdx];
        bool isNight = SlotIsNight[slotIdx];
        int w = SlotWeeks[slotIdx];

        var lastWorked = state.LastWorkedDay;
        var consecDays = state.ConsecDays;
        var lastNight = state.LastNightDay;
        var consecNights = state.ConsecNights;
        var totalShifts = state.TotalShifts;
        var weekShiftsW = state.WeekShifts[w];

        for (int i = 0; i < combo.Length; i++)
        {
            int d = combo[i];
            if (isNight)
            {
                if (MaxOneShiftPerDay && lastWorked[d] == day) return false;
                if (MaxConsecNights[d].HasValue)
                {
                    int nStreak = (lastNight[d] == day - 1) ? consecNights[d] + 1 : 1;
                    if (nStreak > MaxConsecNights[d]!.Value) return false;
                }
                if (MaxConsecDays[d].HasValue && lastWorked[d] != day)
                {
                    int dStreak = (lastWorked[d] == day - 1) ? consecDays[d] + 1 : 1;
                    if (dStreak > MaxConsecDays[d]!.Value) return false;
                }
            }
            else
            {
                if (ForbidDayAfterNight && lastNight[d] == day - 1) return false;
                if (MaxConsecDays[d].HasValue)
                {
                    int dStreak = (lastWorked[d] == day - 1) ? consecDays[d] + 1 : 1;
                    if (dStreak > MaxConsecDays[d]!.Value) return false;
                }
            }

            if (MaxTotal[d].HasValue && totalShifts[d] + 1 > MaxTotal[d]!.Value) return false;
            if (MaxWeek[d].HasValue && weekShiftsW[d] + 1 > MaxWeek[d]!.Value) return false;
        }
        return true;
    }

    public UndoEntry[] ApplyCombo(SearchState state, int slotIdx, int comboIdx)
    {
        state.SlotComboIndices[slotIdx] = (ushort)comboIdx;
        int[] combo = SlotCombos[slotIdx][comboIdx];
        int prefDelta = _hasAnyPreferences ? SlotComboPrefs[slotIdx][comboIdx] : 0;
        return ApplyComboRaw(state, slotIdx, combo, prefDelta);
    }

    public UndoEntry[] ApplyComboRaw(SearchState state, int slotIdx, int[] combo, int prefDelta)
    {
        int day = SlotDays[slotIdx];
        bool isNight = SlotIsNight[slotIdx];
        int w = SlotWeeks[slotIdx];

        state.SlotAssignments[slotIdx] = combo;
        state.PrefScore += prefDelta;

        var saved = new UndoEntry[combo.Length];
        for (int i = 0; i < combo.Length; i++)
        {
            int d = combo[i];
            int prevLd = state.LastWorkedDay[d];
            int prevCd = state.ConsecDays[d];
            int prevLn = state.LastNightDay[d];
            int prevCn = state.ConsecNights[d];
            saved[i] = new UndoEntry(d, prevLd, prevCd, prevLn, prevCn);

            state.TotalShifts[d]++;
            state.WeekShifts[w][d]++;

            if (isNight)
            {
                state.WeekNightShifts[w][d]++;
                state.ConsecNights[d] = (prevLn == day - 1) ? prevCn + 1 : 1;
                state.LastNightDay[d] = day;
                if (prevLd != day)
                {
                    state.ConsecDays[d] = (prevLd == day - 1) ? prevCd + 1 : 1;
                    state.LastWorkedDay[d] = day;
                }
            }
            else
            {
                state.WeekDayShifts[w][d]++;
                state.ConsecDays[d] = (prevLd == day - 1) ? prevCd + 1 : 1;
                state.LastWorkedDay[d] = day;
            }
        }
        return saved;
    }

    public void UndoCombo(SearchState state, int slotIdx, int prefDelta, UndoEntry[] saved)
    {
        bool isNight = SlotIsNight[slotIdx];
        int w = SlotWeeks[slotIdx];

        state.SlotAssignments[slotIdx] = null;
        state.PrefScore -= prefDelta;

        for (int i = 0; i < saved.Length; i++)
        {
            var entry = saved[i];
            int d = entry.DoctorIndex;
            state.TotalShifts[d]--;
            state.WeekShifts[w][d]--;
            if (isNight) state.WeekNightShifts[w][d]--;
            else state.WeekDayShifts[w][d]--;
            state.LastWorkedDay[d] = entry.PrevLastWorkedDay;
            state.ConsecDays[d] = entry.PrevConsecDays;
            state.LastNightDay[d] = entry.PrevLastNightDay;
            state.ConsecNights[d] = entry.PrevConsecNights;
        }
    }

    public bool CanFinishFrom(SearchState state, int slotIdx)
    {
        int day = SlotDays[slotIdx];
        bool isNight = SlotIsNight[slotIdx];
        int w = SlotWeeks[slotIdx];

        if (!isNight)
        {
            if (_weekIsFull[w] && _hasAnyWeekDayMins)
            {
                int remDaySeatsW = _remWeekDaySeats[day];
                int sumNeedDay = 0;
                var weekDayW = state.WeekDayShifts[w];
                for (int d = 0; d < NumDoctors; d++)
                {
                    int needDay = MinDayWeek[d] - weekDayW[d];
                    if (needDay > 0)
                    {
                        if (needDay > _remWeekDayAvail[d][day]) return false;
                        sumNeedDay += needDay;
                    }
                }
                if (sumNeedDay > remDaySeatsW) return false;
            }
            return true;
        }

        int remSeatsTotal = _suffixSeats[slotIdx + 1];
        bool checkWeekMins = _weekIsFull[w] && _hasAnyWeekMins;

        // Rychlá cesta bez týdenních limitů (např. VT2, VO1).
        if (!_hasAnyMaxWeek && !checkWeekMins)
        {
            var totalShifts = state.TotalShifts;
            int sumNeedTotal = 0;
            for (int i = 0; i < _minTotalIndices.Length; i++)
            {
                int d = _minTotalIndices[i];
                int need = MinTotal[d] - totalShifts[d];
                if (need > 0)
                {
                    int remCapD = _remTotalAvailAfterDay[d][day];
                    if (MaxTotal[d].HasValue)
                    {
                        int remT = MaxTotal[d]!.Value - totalShifts[d];
                        if (remT < remCapD) remCapD = remT > 0 ? remT : 0;
                    }
                    if (need > remCapD) return false;
                    sumNeedTotal += need;
                }
            }
            if (sumNeedTotal > remSeatsTotal) return false;

            if (_uncappedRemAvailSum[day] < remSeatsTotal)
            {
                if (_maxTotalIndices.Length == 0) return false;
                int sumRemCap = _uncappedRemAvailSum[day];
                for (int i = 0; i < _maxTotalIndices.Length; i++)
                {
                    int d = _maxTotalIndices[i];
                    int remT = MaxTotal[d]!.Value - totalShifts[d];
                    if (remT > 0)
                    {
                        int availD = _remTotalAvailAfterDay[d][day];
                        sumRemCap += remT < availD ? remT : availD;
                    }
                }
                if (sumRemCap < remSeatsTotal) return false;
            }
            return true;
        }

        bool dayPlus1InWeek = (day + 1 <= _weekEndDay[w]);
        int sumRemCapAll = 0;
        int sumNeedTotAll = 0;
        int sumNeedDayW = 0;
        int sumNeedNightW = 0;
        int sumNeedWeekW = 0;

        var wkShifts = state.WeekShifts[w];
        var wkDay = state.WeekDayShifts[w];
        var wkNight = state.WeekNightShifts[w];
        var totShifts = state.TotalShifts;
        var lastNightDay = state.LastNightDay;

        for (int d = 0; d < NumDoctors; d++)
        {
            int remAvailW = _remWeekMaxAvail[d][day];
            int capW = remAvailW;
            if (MaxWeek[d].HasValue)
            {
                int remWCap = Math.Max(0, MaxWeek[d]!.Value - wkShifts[d]);
                if (remWCap < capW) capW = remWCap;
            }

            int remCapD = capW + _suffixFutureWeekCap[d][w];
            int capWEff = capW;
            if (MaxTotal[d].HasValue)
            {
                int remTCap = Math.Max(0, MaxTotal[d]!.Value - totShifts[d]);
                if (remTCap < remCapD) remCapD = remTCap;
                if (remTCap < capWEff) capWEff = remTCap;
            }

            sumRemCapAll += remCapD;

            int needTotal = MinTotal[d] - totShifts[d];
            if (needTotal > 0)
            {
                if (needTotal > remCapD) return false;
                sumNeedTotAll += needTotal;
            }

            if (checkWeekMins)
            {
                int needDay = MinDayWeek[d] - wkDay[d];
                if (needDay > 0)
                {
                    int remDayD = _remWeekDayAvail[d][day];
                    if (ForbidDayAfterNight && dayPlus1InWeek && lastNightDay[d] == day)
                    {
                        remDayD -= _daySlotCountable[d][day + 1];
                    }
                    if (needDay > remDayD) return false;
                    sumNeedDayW += needDay;
                }
                else needDay = 0;

                int needNight = MinNightWeek[d] - wkNight[d];
                if (needNight > 0)
                {
                    if (needNight > _remWeekNightAvail[d][day]) return false;
                    sumNeedNightW += needNight;
                }
                else needNight = 0;

                int needW = MinWeek[d] - wkShifts[d];
                if (needW > 0)
                {
                    if (needW > capWEff) return false;
                }
                else needW = 0;

                int combinedNeedW = Math.Max(needW, needDay + needNight);
                sumNeedWeekW += combinedNeedW;
            }
        }

        if (sumRemCapAll < remSeatsTotal) return false;
        if (sumNeedTotAll > remSeatsTotal) return false;

        if (checkWeekMins)
        {
            int remDaySeatsW = _remWeekDaySeats[day];
            int remNightSeatsW = _remWeekNightSeats[day];
            if (sumNeedDayW > remDaySeatsW) return false;
            if (sumNeedNightW > remNightSeatsW) return false;
            if (sumNeedWeekW > remDaySeatsW + remNightSeatsW) return false;
        }

        return true;
    }

    public bool IsCompleteStateValid(SearchState state)
    {
        for (int d = 0; d < NumDoctors; d++)
        {
            if (state.TotalShifts[d] < MinTotal[d]) return false;
        }
        for (int w = 0; w < NumWeeks; w++)
        {
            if (!_weekIsFull[w]) continue;
            for (int d = 0; d < NumDoctors; d++)
            {
                if (state.WeekShifts[w][d] < MinWeek[d]) return false;
                if (state.WeekDayShifts[w][d] < MinDayWeek[d]) return false;
                if (state.WeekNightShifts[w][d] < MinNightWeek[d]) return false;
            }
        }
        return true;
    }

    private int ScoreCombo(SearchState state, int slotIdx, int[] combo)
    {
        int day = SlotDays[slotIdx];
        bool isNight = SlotIsNight[slotIdx];
        int w = SlotWeeks[slotIdx];
        bool isFullWeek = _weekIsFull[w];

        var availFlags = SlotAvailFlag[slotIdx];
        var totalShifts = state.TotalShifts;
        var weekShiftsW = state.WeekShifts[w];
        var weekDayW = state.WeekDayShifts[w];
        var weekNightW = state.WeekNightShifts[w];
        var lastWorked = state.LastWorkedDay;
        var consecDays = state.ConsecDays;

        int score = 0;
        for (int i = 0; i < combo.Length; i++)
        {
            int d = combo[i];
            if (isFullWeek)
            {
                if (!isNight && weekDayW[d] < MinDayWeek[d]) score += 1000;
                if (isNight && weekNightW[d] < MinNightWeek[d]) score += 1000;
                if (weekShiftsW[d] < MinWeek[d]) score += 400;
            }

            if (totalShifts[d] < MinTotal[d]) score += 200;
            if (availFlags[d] == 2) score += 150;

            score -= totalShifts[d] * 10;
            score -= weekShiftsW[d] * 5;

            if (MaxTotal[d].HasValue)
            {
                int slack = MaxTotal[d]!.Value - totalShifts[d];
                score -= slack <= 4 ? 40 : 20;
            }

            if (MaxConsecDays[d].HasValue && lastWorked[d] == day - 1)
            {
                score -= (consecDays[d] + 1) * 20;
            }
        }
        return score;
    }

    public List<int> GetCandidateComboIndices(SearchState state, int slotIdx)
    {
        var combos = SlotCombos[slotIdx];
        var indices = new List<int>(combos.Length);
        if (!UseSmartOrdering || combos.Length <= 1)
        {
            for (int i = 0; i < combos.Length; i++) indices.Add(i);
            return indices;
        }

        var scored = new List<(int Score, int Index)>(combos.Length);
        for (int i = 0; i < combos.Length; i++)
        {
            if (CanPlaceCombo(state, slotIdx, combos[i]))
            {
                scored.Add((ScoreCombo(state, slotIdx, combos[i]), i));
            }
        }
        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        foreach (var item in scored) indices.Add(item.Index);
        return indices;
    }

    public ScheduleResult BuildScheduleResult(int[]?[] slotAssignments, int? preferenceScore = null)
    {
        var assignments = new List<DayAssignment>(DaysCount);
        var doctorCounts = new Dictionary<string, DoctorShiftCounts>(StringComparer.Ordinal);
        foreach (var doctor in Doctors)
        {
            doctorCounts[doctor.Name] = new DoctorShiftCounts();
        }

        int computedPref = 0;
        for (int day = 0; day < DaysCount; day++)
        {
            var dayTuple = slotAssignments[2 * day] ?? Array.Empty<int>();
            var nightTuple = slotAssignments[2 * day + 1] ?? Array.Empty<int>();

            var dayNames = new List<string>(dayTuple.Length);
            foreach (int d in dayTuple)
            {
                string name = Doctors[d].Name;
                dayNames.Add(name);
                doctorCounts[name].Day++;
                doctorCounts[name].Total++;
                if (!preferenceScore.HasValue && SlotAvailFlag[2 * day][d] == 2) computedPref++;
            }

            var nightNames = new List<string>(nightTuple.Length);
            foreach (int d in nightTuple)
            {
                string name = Doctors[d].Name;
                nightNames.Add(name);
                doctorCounts[name].Night++;
                doctorCounts[name].Total++;
                if (!preferenceScore.HasValue && SlotAvailFlag[2 * day + 1][d] == 2) computedPref++;
            }

            assignments.Add(new DayAssignment { Day = dayNames, Night = nightNames });
        }

        return new ScheduleResult
        {
            Assignments = assignments,
            PreferenceScore = preferenceScore ?? computedPref,
            DoctorCounts = doctorCounts,
        };
    }

    /// <summary>
    /// Rekonstruuje objekt ScheduleResult z kompaktního pole indexů kombinací jednotlivých slotů.
    /// </summary>
    public ScheduleResult BuildScheduleResultFromComboIndices(ReadOnlySpan<ushort> comboIndices)
    {
        var slotAssignments = new int[TotalSlots][];
        int prefScore = 0;
        for (int slotIdx = 0; slotIdx < TotalSlots; slotIdx++)
        {
            int comboIdx = comboIndices[slotIdx];
            slotAssignments[slotIdx] = SlotCombos[slotIdx][comboIdx];
            if (_hasAnyPreferences)
            {
                prefScore += SlotComboPrefs[slotIdx][comboIdx];
            }
        }
        return BuildScheduleResult(slotAssignments, prefScore);
    }

    /// <summary>
    /// Spočítá platná obsazení posledního slotu přímo bez rekurze do listů.
    /// </summary>
    private int CountLastSlot(SearchState state, int slotIdx, Action<ushort[], int>? onCompactSolution)
    {
        int day = SlotDays[slotIdx];
        bool isNight = SlotIsNight[slotIdx];
        int w = SlotWeeks[slotIdx];

        var mustDocs = new HashSet<int>();
        for (int i = 0; i < _minTotalIndices.Length; i++)
        {
            int d = _minTotalIndices[i];
            int need = MinTotal[d] - state.TotalShifts[d];
            if (need > 1) return 0;
            if (need == 1) mustDocs.Add(d);
        }

        if (_weekIsFull[w] && _hasAnyWeekMins)
        {
            for (int d = 0; d < NumDoctors; d++)
            {
                int needW = MinWeek[d] - state.WeekShifts[w][d];
                if (needW > 1) return 0;
                if (needW == 1) mustDocs.Add(d);

                if (isNight)
                {
                    int needN = MinNightWeek[d] - state.WeekNightShifts[w][d];
                    if (needN > 1) return 0;
                    if (needN == 1) mustDocs.Add(d);
                }
                else
                {
                    int needD = MinDayWeek[d] - state.WeekDayShifts[w][d];
                    if (needD > 1) return 0;
                    if (needD == 1) mustDocs.Add(d);
                }
            }
        }

        if (mustDocs.Count > SlotRequired[slotIdx]) return 0;

        var combos = SlotCombos[slotIdx];
        int count = 0;

        if (combos.Length > 0 && combos[0].Length == 1)
        {
            int reqDoc = mustDocs.Count == 1 ? mustDocs.First() : -1;
            var lastWorked = state.LastWorkedDay;
            var consecDays = state.ConsecDays;
            var lastNight = state.LastNightDay;
            var consecNights = state.ConsecNights;
            var totalShifts = state.TotalShifts;
            var weekShiftsW = state.WeekShifts[w];

            for (int i = 0; i < combos.Length; i++)
            {
                int d = combos[i][0];
                if (reqDoc != -1 && d != reqDoc) continue;
                if (isNight)
                {
                    if (MaxOneShiftPerDay && lastWorked[d] == day) continue;
                    if (MaxConsecNights[d].HasValue)
                    {
                        int nStreak = (lastNight[d] == day - 1) ? consecNights[d] + 1 : 1;
                        if (nStreak > MaxConsecNights[d]!.Value) continue;
                    }
                    if (MaxConsecDays[d].HasValue && lastWorked[d] != day)
                    {
                        int dStreak = (lastWorked[d] == day - 1) ? consecDays[d] + 1 : 1;
                        if (dStreak > MaxConsecDays[d]!.Value) continue;
                    }
                }
                else
                {
                    if (ForbidDayAfterNight && lastNight[d] == day - 1) continue;
                    if (MaxConsecDays[d].HasValue)
                    {
                        int dStreak = (lastWorked[d] == day - 1) ? consecDays[d] + 1 : 1;
                        if (dStreak > MaxConsecDays[d]!.Value) continue;
                    }
                }
                if (MaxTotal[d].HasValue && totalShifts[d] + 1 > MaxTotal[d]!.Value) continue;
                if (MaxWeek[d].HasValue && weekShiftsW[d] + 1 > MaxWeek[d]!.Value) continue;
                onCompactSolution?.Invoke(state.SlotComboIndices, i);
                count++;
            }
            return count;
        }

        for (int i = 0; i < combos.Length; i++)
        {
            var combo = combos[i];
            if (mustDocs.Count > 0 && !mustDocs.All(m => combo.Contains(m))) continue;
            if (CanPlaceCombo(state, slotIdx, combo))
            {
                onCompactSolution?.Invoke(state.SlotComboIndices, i);
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// Spustí rekurzivní DFS z daného prefixu a vrátí počet prohledaných větví.
    /// </summary>
    public long SolveFromPrefix(
        int[] prefixComboIndices,
        int nextSlot,
        Func<SearchState, bool> onSolution,
        Func<long, bool>? onNodeVisited = null,
        Func<int, bool>? onBatchFound = null,
        Func<bool>? isCountingOnly = null,
        Action<ushort[], int>? onCompactSolution = null)
    {
        if (HasStructuralImpossibility()) return 0;

        var state = CreateInitialState();
        for (int slotIdx = 0; slotIdx < nextSlot; slotIdx++)
        {
            int comboIdx = prefixComboIndices[slotIdx];
            var combo = SlotCombos[slotIdx][comboIdx];
            if (!CanPlaceCombo(state, slotIdx, combo)) return state.ExploredCount;
            ApplyCombo(state, slotIdx, comboIdx);
            if (!CanFinishFrom(state, slotIdx)) return state.ExploredCount;
        }

        DfsSearch(state, nextSlot, onSolution, onNodeVisited, onBatchFound, isCountingOnly, onCompactSolution);
        return state.ExploredCount;
    }

    private bool DfsSearch(
        SearchState state,
        int slotIdx,
        Func<SearchState, bool> onSolution,
        Func<long, bool>? onNodeVisited,
        Func<int, bool>? onBatchFound,
        Func<bool>? isCountingOnly,
        Action<ushort[], int>? onCompactSolution)
    {
        state.ExploredCount++;
        if (onNodeVisited != null && (state.ExploredCount == 1 || (state.ExploredCount & 2047) == 0))
        {
            if (!onNodeVisited(state.ExploredCount)) return false;
        }

        if (slotIdx == TotalSlots)
        {
            if (IsCompleteStateValid(state))
            {
                return onSolution(state);
            }
            return true;
        }

        bool countingOnly = isCountingOnly != null && isCountingOnly();
        if (countingOnly && slotIdx == TotalSlots - 1)
        {
            int cnt = CountLastSlot(state, slotIdx, onCompactSolution);
            if (cnt > 0 && onBatchFound != null)
            {
                return onBatchFound(cnt);
            }
            return true;
        }

        if (UseSmartOrdering && !countingOnly)
        {
            var candidates = GetCandidateComboIndices(state, slotIdx);
            for (int i = 0; i < candidates.Count; i++)
            {
                int comboIdx = candidates[i];
                int prefDelta = _hasAnyPreferences ? SlotComboPrefs[slotIdx][comboIdx] : 0;
                var saved = ApplyCombo(state, slotIdx, comboIdx);
                bool keepGoing = true;
                if (CanFinishFrom(state, slotIdx))
                {
                    keepGoing = DfsSearch(state, slotIdx + 1, onSolution, onNodeVisited, onBatchFound, isCountingOnly, onCompactSolution);
                }
                UndoCombo(state, slotIdx, prefDelta, saved);
                if (!keepGoing) return false;
            }
            return true;
        }

        return DfsUnlimitedSlot(state, slotIdx, onSolution, onNodeVisited, onBatchFound, isCountingOnly, onCompactSolution);
    }

    private bool DfsUnlimitedSlot(
        SearchState state,
        int slotIdx,
        Func<SearchState, bool> onSolution,
        Func<long, bool>? onNodeVisited,
        Func<int, bool>? onBatchFound,
        Func<bool>? isCountingOnly,
        Action<ushort[], int>? onCompactSolution)
    {
        var combos = SlotCombos[slotIdx];
        var prefs = SlotComboPrefs[slotIdx];
        int day = SlotDays[slotIdx];
        bool isNight = SlotIsNight[slotIdx];
        int w = SlotWeeks[slotIdx];

        var lastWorked = state.LastWorkedDay;
        var consecDays = state.ConsecDays;
        var lastNight = state.LastNightDay;
        var consecNights = state.ConsecNights;
        var totalShifts = state.TotalShifts;
        var weekShiftsW = state.WeekShifts[w];
        var slotAssignments = state.SlotAssignments;
        var slotComboIndices = state.SlotComboIndices;

        // Rychlá cesta pro směny s jedním lékařem bez alokace pole UndoEntry[].
        if (combos.Length > 0 && combos[0].Length == 1)
        {
            var shiftTypeArr = isNight ? state.WeekNightShifts[w] : state.WeekDayShifts[w];

            for (int i = 0; i < combos.Length; i++)
            {
                var combo = combos[i];
                int d = combo[0];

                if (isNight)
                {
                    if (MaxOneShiftPerDay && lastWorked[d] == day) continue;
                    if (MaxConsecNights[d].HasValue)
                    {
                        int nStreak = (lastNight[d] == day - 1) ? consecNights[d] + 1 : 1;
                        if (nStreak > MaxConsecNights[d]!.Value) continue;
                    }
                    if (MaxConsecDays[d].HasValue && lastWorked[d] != day)
                    {
                        int dStreak = (lastWorked[d] == day - 1) ? consecDays[d] + 1 : 1;
                        if (dStreak > MaxConsecDays[d]!.Value) continue;
                    }
                }
                else
                {
                    if (ForbidDayAfterNight && lastNight[d] == day - 1) continue;
                    if (MaxConsecDays[d].HasValue)
                    {
                        int dStreak = (lastWorked[d] == day - 1) ? consecDays[d] + 1 : 1;
                        if (dStreak > MaxConsecDays[d]!.Value) continue;
                    }
                }

                if (MaxTotal[d].HasValue && totalShifts[d] + 1 > MaxTotal[d]!.Value) continue;
                if (MaxWeek[d].HasValue && weekShiftsW[d] + 1 > MaxWeek[d]!.Value) continue;

                int prevLd = lastWorked[d];
                int prevCd = consecDays[d];
                int prevLn = lastNight[d];
                int prevCn = consecNights[d];
                int prefDelta = _hasAnyPreferences ? prefs[i] : 0;

                slotAssignments[slotIdx] = combo;
                slotComboIndices[slotIdx] = (ushort)i;
                totalShifts[d]++;
                weekShiftsW[d]++;
                shiftTypeArr[d]++;
                state.PrefScore += prefDelta;

                if (isNight)
                {
                    consecNights[d] = (prevLn == day - 1) ? prevCn + 1 : 1;
                    lastNight[d] = day;
                    if (prevLd != day)
                    {
                        consecDays[d] = (prevLd == day - 1) ? prevCd + 1 : 1;
                        lastWorked[d] = day;
                    }
                }
                else
                {
                    consecDays[d] = (prevLd == day - 1) ? prevCd + 1 : 1;
                    lastWorked[d] = day;
                }

                bool keepGoing = true;
                if (CanFinishFrom(state, slotIdx))
                {
                    keepGoing = DfsSearch(state, slotIdx + 1, onSolution, onNodeVisited, onBatchFound, isCountingOnly, onCompactSolution);
                }

                slotAssignments[slotIdx] = null;
                totalShifts[d]--;
                weekShiftsW[d]--;
                shiftTypeArr[d]--;
                state.PrefScore -= prefDelta;
                lastWorked[d] = prevLd;
                consecDays[d] = prevCd;
                lastNight[d] = prevLn;
                consecNights[d] = prevCn;

                if (!keepGoing) return false;
            }
            return true;
        }

        for (int i = 0; i < combos.Length; i++)
        {
            var combo = combos[i];
            if (!CanPlaceCombo(state, slotIdx, combo)) continue;

            slotComboIndices[slotIdx] = (ushort)i;
            int prefDelta = _hasAnyPreferences ? prefs[i] : 0;
            var saved = ApplyComboRaw(state, slotIdx, combo, prefDelta);
            bool keepGoing = true;
            if (CanFinishFrom(state, slotIdx))
            {
                keepGoing = DfsSearch(state, slotIdx + 1, onSolution, onNodeVisited, onBatchFound, isCountingOnly, onCompactSolution);
            }
            UndoCombo(state, slotIdx, prefDelta, saved);
            if (!keepGoing) return false;
        }

        return true;
    }

    /// <summary>
    /// Jednovláknový výpočet pro referenční ověření správnosti výsledků.
    /// </summary>
    public (long TotalFound, List<ScheduleResult> Samples) SolveSingleProcess(int maxStoredResults = 200)
    {
        if (HasStructuralImpossibility()) return (0, new List<ScheduleResult>());

        bool isLimit = Config.SearchMode == ConfigConstants.ModeLimit;
        int solutionLimit = Config.SolutionLimit;
        if (isLimit && solutionLimit <= 0) return (0, new List<ScheduleResult>());

        int maxToStore = isLimit ? Math.Min(solutionLimit, 1000) : Math.Max(0, maxStoredResults);
        long found = 0;
        var stored = new List<ScheduleResult>();
        bool countingOnly = !isLimit && maxToStore == 0;

        bool OnSolution(SearchState st)
        {
            if (isLimit && found >= solutionLimit) return false;
            found++;
            if (stored.Count < maxToStore)
            {
                stored.Add(BuildScheduleResult(st.SlotAssignments, st.PrefScore));
            }
            if (!isLimit && stored.Count >= maxToStore)
            {
                countingOnly = true;
            }
            return !(isLimit && found >= solutionLimit);
        }

        bool OnBatchFound(int batchCnt)
        {
            found += batchCnt;
            return true;
        }

        SolveFromPrefix(Array.Empty<int>(), 0, OnSolution, onBatchFound: OnBatchFound, isCountingOnly: () => countingOnly);
        return (found, stored);
    }
}
