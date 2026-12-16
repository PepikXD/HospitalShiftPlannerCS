using HospitalShiftPlanner.Models;

namespace HospitalShiftPlanner.Solver;

/// <summary>
/// Jedna disjunktní prefixová podúloha pro paralelní worker vlákno.
/// </summary>
public readonly struct PrefixTask
{
    public int TaskId { get; }
    public int NextSlot { get; }
    public int[] PrefixComboIndices { get; }

    public PrefixTask(int taskId, int nextSlot, int[] prefixComboIndices)
    {
        TaskId = taskId;
        NextSlot = nextSlot;
        PrefixComboIndices = prefixComboIndices;
    }
}

/// <summary>
/// Rozděluje horní patra vyhledávacího stromu na disjunktní prefixové podúlohy.
/// </summary>
public static class PrefixGenerator
{
    public static (List<PrefixTask> Prefixes, List<ScheduleResult> DirectSolutions) GeneratePrefixes(
        HospitalConfig config,
        int targetPrefixCount = 16)
    {
        var validator = new RuleValidator(config);
        if (validator.HasStructuralImpossibility())
        {
            return (new List<PrefixTask>(), new List<ScheduleResult>());
        }

        int totalSlots = validator.TotalSlots;
        int maxDepth = Math.Min(4, totalSlots);
        int targetCount = Math.Max(1, targetPrefixCount);

        var frontier = new List<int[]> { Array.Empty<int>() };
        int currentDepth = 0;

        for (int slotIdx = 0; slotIdx < maxDepth; slotIdx++)
        {
            var nextFrontier = new List<int[]>();
            foreach (var prefix in frontier)
            {
                var state = validator.CreateInitialState();
                bool prefixValid = true;
                for (int prevSlot = 0; prevSlot < slotIdx; prevSlot++)
                {
                    int prevComboIdx = prefix[prevSlot];
                    var prevCombo = validator.SlotCombos[prevSlot][prevComboIdx];
                    if (!validator.CanPlaceCombo(state, prevSlot, prevCombo))
                    {
                        prefixValid = false;
                        break;
                    }
                    validator.ApplyCombo(state, prevSlot, prevComboIdx);
                    if (!validator.CanFinishFrom(state, prevSlot))
                    {
                        prefixValid = false;
                        break;
                    }
                }

                if (!prefixValid) continue;

                var candidates = validator.GetCandidateComboIndices(state, slotIdx);
                foreach (int comboIdx in candidates)
                {
                    var combo = validator.SlotCombos[slotIdx][comboIdx];
                    if (!validator.UseSmartOrdering && !validator.CanPlaceCombo(state, slotIdx, combo))
                    {
                        continue;
                    }

                    int prefDelta = validator.SlotComboPrefs[slotIdx][comboIdx];
                    var saved = validator.ApplyCombo(state, slotIdx, comboIdx);
                    if (validator.CanFinishFrom(state, slotIdx))
                    {
                        var nextPrefix = new int[slotIdx + 1];
                        Array.Copy(prefix, nextPrefix, slotIdx);
                        nextPrefix[slotIdx] = comboIdx;
                        nextFrontier.Add(nextPrefix);
                    }
                    validator.UndoCombo(state, slotIdx, prefDelta, saved);
                }
            }

            frontier = nextFrontier;
            currentDepth = slotIdx + 1;

            if (frontier.Count == 0)
            {
                return (new List<PrefixTask>(), new List<ScheduleResult>());
            }
            if (currentDepth == totalSlots || frontier.Count >= targetCount)
            {
                break;
            }
        }

        // Pokud jsme došli až do listů stromu, vrátíme přímá řešení bez spouštění workerů.
        if (currentDepth == totalSlots)
        {
            var directSolutions = new List<ScheduleResult>();
            foreach (var prefix in frontier)
            {
                var state = validator.CreateInitialState();
                bool ok = true;
                for (int sIdx = 0; sIdx < totalSlots; sIdx++)
                {
                    int comboIdx = prefix[sIdx];
                    var combo = validator.SlotCombos[sIdx][comboIdx];
                    if (!validator.CanPlaceCombo(state, sIdx, combo))
                    {
                        ok = false;
                        break;
                    }
                    validator.ApplyCombo(state, sIdx, comboIdx);
                }
                if (ok && validator.IsCompleteStateValid(state))
                {
                    directSolutions.Add(validator.BuildScheduleResult(state.SlotAssignments, state.PrefScore));
                }
            }
            return (new List<PrefixTask>(), directSolutions);
        }

        var prefixes = new List<PrefixTask>(frontier.Count);
        for (int taskId = 0; taskId < frontier.Count; taskId++)
        {
            prefixes.Add(new PrefixTask(taskId, currentDepth, frontier[taskId]));
        }

        return (prefixes, new List<ScheduleResult>());
    }
}
