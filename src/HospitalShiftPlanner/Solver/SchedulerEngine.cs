using System.Collections.Concurrent;
using System.Diagnostics;
using HospitalShiftPlanner.Models;
using HospitalShiftPlanner.Utils;

namespace HospitalShiftPlanner.Solver;

/// <summary>
/// Paralelní plánovací engine využívající více vláken (Producer-Consumer) s podporou pauzy, restartu a timeoutu.
/// </summary>
public class SchedulerEngine : IDisposable
{
    public const int MaxStoredResults = 200;
    public const int BatchFlushSize = 4096;
    private const int CompactChunkSize = 4096;
    private const long MaxCompactBytes = 200L * 1024 * 1024;

    private readonly string? _logsDir;
    private readonly object _stateLock = new();

    private string _state = "IDLE";
    private HospitalConfig? _lastConfig;
    private List<ScheduleResult> _results = new();
    private List<(ushort[] Data, int Count)> _compactChunks = new();
    private int _compactTotalSlots;
    private int _directStoredCount;
    private long _compactStoredCount;
    private long _compactMaxSolutions;
    private RuleValidator? _resultBuilderValidator;
    private List<string> _warnings = new();
    private string _errorMessage = string.Empty;
    private string _logFilePath = string.Empty;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _startTime;
    private double? _endTime;
    private double _pausedDuration;
    private double? _pauseStartedAt;

    private int _totalTasks;
    private int _completedTasks;
    private long _directFoundCount;
    private string? _stopReason;
    private int _runId;

    private long _sharedFoundCount;
    private int _sharedStoredCount;
    private int _sharedCompletedTasks;
    private object _counterLock = new();
    private object _logLock = new();

    private ManualResetEventSlim? _resumeEvent;
    private CancellationTokenSource? _stopCts;
    private List<Thread> _workerThreads = new();
    private Thread? _monitorThread;

    private WorkerSlotState[] _workerStates = Array.Empty<WorkerSlotState>();

    private sealed class WorkerSlotState
    {
        public int WorkerId;
        public volatile int ThreadId;
        public volatile string State = "IDLE";
        public volatile int TaskId = -1;
        public long ExploredBranches;
        public long FoundCount;
    }

    public SchedulerEngine(string? logsDir = null)
    {
        _logsDir = logsDir;
    }

    public static (long TotalFound, List<ScheduleResult> Samples) SolveSingleProcess(HospitalConfig config, int maxStoredResults = MaxStoredResults)
    {
        var copy = config.Clone();
        var validator = new RuleValidator(copy);
        return validator.SolveSingleProcess(maxStoredResults);
    }

    public void Start(HospitalConfig config)
    {
        var configCopy = config.Clone();
        if (GetStatus().State is "RUNNING" or "PAUSED")
        {
            ShutdownImmediately();
        }

        var validator = new RuleValidator(configCopy);
        var warnings = validator.ValidateConfiguration();
        string logPath = ActivityLogger.CreateLogPath(_logsDir);
        var logLock = new object();

        ActivityLogger.WriteEvent(
            logPath,
            logLock,
            "RUN_STARTED",
            "engine",
            new Dictionary<string, object?>
            {
                ["hospital_name"] = configCopy.HospitalName,
                ["days_count"] = configCopy.DaysCount,
                ["worker_count"] = configCopy.WorkerCount,
                ["search_mode"] = configCopy.SearchMode,
                ["solution_limit"] = configCopy.SolutionLimit,
                ["timeout_seconds"] = configCopy.TimeoutSeconds,
                ["warnings_count"] = warnings.Count,
            });

        int targetPrefixes = Math.Max(configCopy.WorkerCount * 4, 8);
        var (prefixes, directSolutions) = PrefixGenerator.GeneratePrefixes(configCopy, targetPrefixes);

        bool isLimitMode = configCopy.SearchMode == ConfigConstants.ModeLimit;
        int maxToStore;
        if (isLimitMode)
        {
            int limitVal = Math.Max(0, configCopy.SolutionLimit);
            if (directSolutions.Count > limitVal)
            {
                directSolutions = directSolutions.Take(limitVal).ToList();
            }
            maxToStore = Math.Min(limitVal, 1000);
        }
        else
        {
            maxToStore = MaxStoredResults;
        }

        var storedDirect = directSolutions.Take(maxToStore).ToList();
        for (int idx = 0; idx < storedDirect.Count; idx++)
        {
            ActivityLogger.WriteEvent(
                logPath,
                logLock,
                "SOLUTION_FOUND",
                "engine",
                new Dictionary<string, object?>
                {
                    ["global_found"] = idx + 1,
                    ["preference_score"] = storedDirect[idx].PreferenceScore,
                    ["direct"] = true,
                },
                sync: false);
        }

        int totalSlots = validator.TotalSlots;
        long maxCompactSolutions = Math.Max(
            MaxStoredResults,
            MaxCompactBytes / (Math.Max(1, totalSlots) * sizeof(ushort)));

        bool limitAlreadyMet = isLimitMode && directSolutions.Count >= configCopy.SolutionLimit;
        if (prefixes.Count == 0 || limitAlreadyMet)
        {
            double now = _clock.Elapsed.TotalSeconds;
            lock (_stateLock)
            {
                _runId++;
                _lastConfig = configCopy;
                _warnings = warnings;
                _results = storedDirect;
                _compactChunks = new List<(ushort[] Data, int Count)>();
                _compactTotalSlots = totalSlots;
                _directStoredCount = storedDirect.Count;
                Interlocked.Exchange(ref _compactStoredCount, 0);
                _compactMaxSolutions = maxCompactSolutions;
                _resultBuilderValidator = validator;
                _directFoundCount = directSolutions.Count;
                _sharedFoundCount = directSolutions.Count;
                _sharedStoredCount = storedDirect.Count;
                _sharedCompletedTasks = 0;
                _errorMessage = string.Empty;
                _logFilePath = logPath;
                _totalTasks = 0;
                _completedTasks = 0;
                _startTime = now;
                _endTime = now;
                _pausedDuration = 0.0;
                _pauseStartedAt = null;
                _stopReason = null;
                _workerStates = Array.Empty<WorkerSlotState>();
                _state = "FINISHED";
            }

            ActivityLogger.WriteEvent(
                logPath,
                logLock,
                "RUN_FINISHED",
                "engine",
                new Dictionary<string, object?>
                {
                    ["final_state"] = "FINISHED",
                    ["found_count"] = directSolutions.Count,
                    ["total_tasks"] = 0,
                });
            return;
        }

        int workerCount = Math.Max(1, configCopy.WorkerCount);
        var taskQueue = new ConcurrentQueue<PrefixTask>(prefixes);
        var resumeEvent = new ManualResetEventSlim(initialState: true);
        var stopCts = new CancellationTokenSource();
        var counterLock = new object();

        var workerStates = new WorkerSlotState[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            workerStates[i] = new WorkerSlotState { WorkerId = i };
        }

        int currentRunId;
        double startNow = _clock.Elapsed.TotalSeconds;
        lock (_stateLock)
        {
            _runId++;
            currentRunId = _runId;
            _lastConfig = configCopy;
            _warnings = warnings;
            _results = new List<ScheduleResult>(storedDirect);
            _compactChunks = new List<(ushort[] Data, int Count)>();
            _compactTotalSlots = totalSlots;
            _directStoredCount = storedDirect.Count;
            Interlocked.Exchange(ref _compactStoredCount, 0);
            _compactMaxSolutions = maxCompactSolutions;
            _resultBuilderValidator = validator;
            _directFoundCount = directSolutions.Count;
            _sharedFoundCount = directSolutions.Count;
            _sharedStoredCount = storedDirect.Count;
            _sharedCompletedTasks = 0;
            _counterLock = counterLock;
            _logLock = logLock;
            _errorMessage = string.Empty;
            _logFilePath = logPath;
            _totalTasks = prefixes.Count;
            _completedTasks = 0;
            _startTime = startNow;
            _endTime = null;
            _pausedDuration = 0.0;
            _pauseStartedAt = null;
            _stopReason = null;
            _resumeEvent = resumeEvent;
            _stopCts = stopCts;
            _workerStates = workerStates;
            _workerThreads = new List<Thread>(workerCount);
            _state = "RUNNING";
        }

        for (int workerId = 0; workerId < workerCount; workerId++)
        {
            int wid = workerId;
            var thread = new Thread(() => RunWorkerLoop(
                wid,
                currentRunId,
                configCopy,
                taskQueue,
                resumeEvent,
                stopCts,
                counterLock,
                logPath,
                logLock,
                workerStates[wid],
                maxToStore))
            {
                IsBackground = true,
                Name = $"SolverWorker-{wid}",
            };
            _workerThreads.Add(thread);
            thread.Start();
        }

        var workersSnapshot = _workerThreads.ToList();
        var monitor = new Thread(() => MonitorLoop(currentRunId, workersSnapshot, configCopy, stopCts, resumeEvent, logPath, logLock, prefixes.Count))
        {
            IsBackground = true,
            Name = $"SolverMonitor-{currentRunId}",
        };
        lock (_stateLock)
        {
            _monitorThread = monitor;
        }
        monitor.Start();
    }

    private void RunWorkerLoop(
        int workerId,
        int runId,
        HospitalConfig config,
        ConcurrentQueue<PrefixTask> taskQueue,
        ManualResetEventSlim resumeEvent,
        CancellationTokenSource stopCts,
        object counterLock,
        string logPath,
        object logLock,
        WorkerSlotState workerSlot,
        int maxToStore)
    {
        string actorName = $"worker-{workerId}";
        workerSlot.ThreadId = Environment.CurrentManagedThreadId;
        workerSlot.State = "IDLE";
        workerSlot.TaskId = -1;

        ActivityLogger.WriteEvent(
            logPath,
            logLock,
            "WORKER_STARTED",
            actorName,
            new Dictionary<string, object?> { ["worker_id"] = workerId },
            sync: false);

        var validator = new RuleValidator(config.Clone());
        int totalSlots = validator.TotalSlots;
        bool isLimitMode = config.SearchMode == ConfigConstants.ModeLimit;
        int solutionLimit = config.SolutionLimit;
        var token = stopCts.Token;

        long localExploredBase = 0;
        long localFoundTotal = 0;
        long localBatch = 0;
        bool storageFull = !isLimitMode && maxToStore <= 0;
        int currentTaskId = -1;

        long compactMax = _compactMaxSolutions;
        bool compactFull = totalSlots <= 0 || compactMax <= 0;
        ushort[] compactChunk = compactFull ? Array.Empty<ushort>() : new ushort[CompactChunkSize * totalSlots];
        int compactChunkCount = 0;

        void FlushCompactChunk(bool shrinkPartial = false)
        {
            if (compactChunkCount <= 0) return;
            bool allocateNew = false;
            lock (_stateLock)
            {
                if (_runId == runId && _compactStoredCount < compactMax)
                {
                    int remaining = (int)Math.Min(compactChunkCount, compactMax - _compactStoredCount);
                    if (remaining > 0)
                    {
                        ushort[] toStore;
                        if (shrinkPartial && remaining < CompactChunkSize)
                        {
                            toStore = new ushort[remaining * totalSlots];
                            Array.Copy(compactChunk, 0, toStore, 0, remaining * totalSlots);
                        }
                        else
                        {
                            toStore = compactChunk;
                            allocateNew = true;
                        }
                        _compactChunks.Add((toStore, remaining));
                        Interlocked.Add(ref _compactStoredCount, remaining);
                        if (_compactStoredCount >= compactMax)
                        {
                            compactFull = true;
                            allocateNew = false;
                        }
                    }
                    else
                    {
                        compactFull = true;
                    }
                }
                else
                {
                    compactFull = true;
                }
            }
            compactChunkCount = 0;
            if (allocateNew)
            {
                compactChunk = new ushort[CompactChunkSize * totalSlots];
            }
        }

        void RecordCompactFull(ushort[] slotComboIndices)
        {
            if (compactFull) return;
            if (Interlocked.Read(ref _compactStoredCount) >= compactMax)
            {
                compactFull = true;
                return;
            }
            int offset = compactChunkCount * totalSlots;
            slotComboIndices.AsSpan(0, totalSlots).CopyTo(compactChunk.AsSpan(offset));
            compactChunkCount++;
            if (compactChunkCount >= CompactChunkSize)
            {
                FlushCompactChunk(shrinkPartial: false);
            }
        }

        void RecordCompactLast(ushort[] slotComboIndices, int lastComboIdx)
        {
            if (compactFull) return;
            if (Interlocked.Read(ref _compactStoredCount) >= compactMax)
            {
                compactFull = true;
                return;
            }
            int offset = compactChunkCount * totalSlots;
            int prefixLen = totalSlots - 1;
            if (prefixLen > 0)
            {
                slotComboIndices.AsSpan(0, prefixLen).CopyTo(compactChunk.AsSpan(offset));
            }
            compactChunk[offset + prefixLen] = (ushort)lastComboIdx;
            compactChunkCount++;
            if (compactChunkCount >= CompactChunkSize)
            {
                FlushCompactChunk(shrinkPartial: false);
            }
        }

        void FlushFoundBatch()
        {
            if (localBatch <= 0) return;
            lock (counterLock)
            {
                _sharedFoundCount += localBatch;
            }
            localBatch = 0;
            Interlocked.Exchange(ref workerSlot.FoundCount, localFoundTotal);
        }

        bool WaitIfPaused()
        {
            if (token.IsCancellationRequested)
            {
                FlushFoundBatch();
                FlushCompactChunk(shrinkPartial: true);
                return false;
            }
            if (!resumeEvent.IsSet)
            {
                FlushFoundBatch();
                FlushCompactChunk(shrinkPartial: true);
                string prevState = workerSlot.State;
                workerSlot.State = "PAUSED";
                ActivityLogger.WriteEvent(
                    logPath,
                    logLock,
                    "PAUSED",
                    actorName,
                    new Dictionary<string, object?> { ["task_id"] = currentTaskId });

                while (!resumeEvent.IsSet)
                {
                    if (token.IsCancellationRequested) return false;
                    resumeEvent.Wait(100);
                }

                workerSlot.State = prevState;
                ActivityLogger.WriteEvent(
                    logPath,
                    logLock,
                    "RESUMED",
                    actorName,
                    new Dictionary<string, object?> { ["task_id"] = currentTaskId });
            }
            return !token.IsCancellationRequested;
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!WaitIfPaused()) break;
                if (!taskQueue.TryDequeue(out var task)) break;

                currentTaskId = task.TaskId;
                workerSlot.TaskId = task.TaskId;
                workerSlot.State = "WORKING";

                ActivityLogger.WriteEvent(
                    logPath,
                    logLock,
                    "TASK_CLAIMED",
                    actorName,
                    new Dictionary<string, object?> { ["task_id"] = task.TaskId, ["next_slot"] = task.NextSlot },
                    sync: false);

                bool OnNodeVisited(long taskNodes)
                {
                    Interlocked.Exchange(ref workerSlot.ExploredBranches, localExploredBase + taskNodes);
                    if (token.IsCancellationRequested)
                    {
                        FlushFoundBatch();
                        return false;
                    }
                    if (!resumeEvent.IsSet)
                    {
                        return WaitIfPaused();
                    }
                    return true;
                }

                bool OnBatchFound(int batchCnt)
                {
                    localFoundTotal += batchCnt;
                    localBatch += batchCnt;
                    if (localBatch >= BatchFlushSize)
                    {
                        FlushFoundBatch();
                        if (token.IsCancellationRequested) return false;
                    }
                    return true;
                }

                bool IsCountingOnly() => !isLimitMode && storageFull;

                bool OnSolution(SearchState st)
                {
                    if (!isLimitMode && storageFull)
                    {
                        RecordCompactFull(st.SlotComboIndices);
                        localFoundTotal++;
                        localBatch++;
                        if (localBatch >= BatchFlushSize)
                        {
                            FlushFoundBatch();
                            if (token.IsCancellationRequested) return false;
                        }
                        return true;
                    }

                    bool shouldStore = false;
                    long globalFound = 0;
                    bool limitReached = false;

                    lock (counterLock)
                    {
                        if (isLimitMode && _sharedFoundCount >= solutionLimit)
                        {
                            stopCts.Cancel();
                            return false;
                        }

                        _sharedFoundCount++;
                        globalFound = _sharedFoundCount;
                        localFoundTotal++;
                        Interlocked.Exchange(ref workerSlot.FoundCount, localFoundTotal);

                        if (_sharedStoredCount < maxToStore)
                        {
                            _sharedStoredCount++;
                            shouldStore = true;
                            if (!isLimitMode && _sharedStoredCount >= maxToStore)
                            {
                                storageFull = true;
                            }
                        }
                        else if (!isLimitMode)
                        {
                            storageFull = true;
                        }

                        if (isLimitMode && globalFound >= solutionLimit)
                        {
                            stopCts.Cancel();
                            limitReached = true;
                        }
                    }

                    RecordCompactFull(st.SlotComboIndices);

                    if (shouldStore)
                    {
                        var result = validator.BuildScheduleResult(st.SlotAssignments, st.PrefScore);
                        lock (_stateLock)
                        {
                            if (_runId == runId)
                            {
                                _results.Add(result);
                            }
                        }
                        ActivityLogger.WriteEvent(
                            logPath,
                            logLock,
                            "SOLUTION_FOUND",
                            actorName,
                            new Dictionary<string, object?>
                            {
                                ["task_id"] = task.TaskId,
                                ["global_found"] = globalFound,
                                ["preference_score"] = st.PrefScore,
                            },
                            sync: false);
                    }

                    return !limitReached;
                }

                long taskExplored = 0;
                try
                {
                    taskExplored = validator.SolveFromPrefix(
                        task.PrefixComboIndices,
                        task.NextSlot,
                        OnSolution,
                        onNodeVisited: OnNodeVisited,
                        onBatchFound: OnBatchFound,
                        isCountingOnly: IsCountingOnly,
                        onCompactSolution: RecordCompactLast);
                }
                finally
                {
                    FlushFoundBatch();
                    localExploredBase += taskExplored;
                    Interlocked.Exchange(ref workerSlot.ExploredBranches, localExploredBase);
                    Interlocked.Exchange(ref workerSlot.FoundCount, localFoundTotal);
                }

                ActivityLogger.WriteEvent(
                    logPath,
                    logLock,
                    "TASK_FINISHED",
                    actorName,
                    new Dictionary<string, object?>
                    {
                        ["task_id"] = task.TaskId,
                        ["explored_branches"] = taskExplored,
                        ["worker_found_total"] = localFoundTotal,
                        ["stopped_early"] = token.IsCancellationRequested,
                    },
                    sync: false);

                lock (counterLock)
                {
                    _sharedCompletedTasks++;
                }

                currentTaskId = -1;
                workerSlot.TaskId = -1;
            }

            string finalState = token.IsCancellationRequested ? "STOPPED" : "FINISHED";
            workerSlot.State = finalState;
            workerSlot.TaskId = -1;

            ActivityLogger.WriteEvent(
                logPath,
                logLock,
                "WORKER_EXITED",
                actorName,
                new Dictionary<string, object?>
                {
                    ["worker_id"] = workerId,
                    ["final_state"] = finalState,
                    ["found_total"] = localFoundTotal,
                    ["explored_branches"] = localExploredBase,
                },
                sync: false);
        }
        catch (Exception ex)
        {
            FlushFoundBatch();
            FlushCompactChunk(shrinkPartial: true);
            workerSlot.State = "STOPPED";
            ActivityLogger.WriteEvent(
                logPath,
                logLock,
                "WORKER_ERROR",
                actorName,
                new Dictionary<string, object?> { ["error"] = ex.Message });
        }
        finally
        {
            FlushFoundBatch();
            FlushCompactChunk(shrinkPartial: true);
        }
    }

    private void MonitorLoop(
        int runId,
        List<Thread> workers,
        HospitalConfig config,
        CancellationTokenSource stopCts,
        ManualResetEventSlim resumeEvent,
        string logPath,
        object logLock,
        int totalTasks)
    {
        while (true)
        {
            string currentState;
            double elapsedActive;
            lock (_stateLock)
            {
                if (_runId != runId) return;
                currentState = _state;
                elapsedActive = _clock.Elapsed.TotalSeconds - _startTime - _pausedDuration;
            }

            if (config.SearchMode == ConfigConstants.ModeTimeout
                && currentState == "RUNNING"
                && elapsedActive >= config.TimeoutSeconds)
            {
                lock (_stateLock)
                {
                    if (_runId == runId && _stopReason == null)
                    {
                        _stopReason = "TIMEOUT";
                    }
                }
                stopCts.Cancel();
                resumeEvent.Set();
            }

            bool anyAlive = workers.Any(t => t.IsAlive);
            if (!anyAlive)
            {
                foreach (var t in workers)
                {
                    try { t.Join(500); } catch { }
                }

                string finalState = "FINISHED";
                long finalFound;
                int finalCompleted;
                lock (_stateLock)
                {
                    if (_runId != runId) return;
                    if (_stopReason == "TIMEOUT") finalState = "TIMEOUT";
                    else if (_stopReason == "STOPPED") finalState = "STOPPED";

                    if (_pauseStartedAt.HasValue)
                    {
                        _pausedDuration += _clock.Elapsed.TotalSeconds - _pauseStartedAt.Value;
                        _pauseStartedAt = null;
                    }
                    _endTime = _clock.Elapsed.TotalSeconds;
                    _state = finalState;
                    lock (_counterLock)
                    {
                        finalFound = Math.Max(_sharedFoundCount, _results.Count);
                        finalCompleted = _sharedCompletedTasks;
                    }
                    _completedTasks = finalCompleted;
                }

                ActivityLogger.WriteEvent(
                    logPath,
                    logLock,
                    "RUN_FINISHED",
                    "engine",
                    new Dictionary<string, object?>
                    {
                        ["final_state"] = finalState,
                        ["found_count"] = finalFound,
                        ["completed_tasks"] = finalCompleted,
                        ["total_tasks"] = totalTasks,
                    });
                return;
            }

            Thread.Sleep(25);
        }
    }

    public void Pause()
    {
        string logPath;
        object logLock;
        lock (_stateLock)
        {
            if (_state != "RUNNING") return;
            _resumeEvent?.Reset();
            _state = "PAUSED";
            _pauseStartedAt = _clock.Elapsed.TotalSeconds;
            logPath = _logFilePath;
            logLock = _logLock;
        }
        ActivityLogger.WriteEvent(logPath, logLock, "RUN_PAUSED", "engine");
    }

    public void Resume()
    {
        string logPath;
        object logLock;
        lock (_stateLock)
        {
            if (_state != "PAUSED") return;
            if (_pauseStartedAt.HasValue)
            {
                _pausedDuration += _clock.Elapsed.TotalSeconds - _pauseStartedAt.Value;
                _pauseStartedAt = null;
            }
            _resumeEvent?.Set();
            _state = "RUNNING";
            logPath = _logFilePath;
            logLock = _logLock;
        }
        ActivityLogger.WriteEvent(logPath, logLock, "RUN_RESUMED", "engine");
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        ManualResetEventSlim? resumeEv;
        Thread? monitor;
        lock (_stateLock)
        {
            if (_state is not ("RUNNING" or "PAUSED")) return;
            _stopReason = "STOPPED";
            if (_pauseStartedAt.HasValue)
            {
                _pausedDuration += _clock.Elapsed.TotalSeconds - _pauseStartedAt.Value;
                _pauseStartedAt = null;
            }
            cts = _stopCts;
            resumeEv = _resumeEvent;
            monitor = _monitorThread;
        }

        cts?.Cancel();
        resumeEv?.Set();
        if (monitor != null && monitor.IsAlive)
        {
            monitor.Join(2000);
            if (monitor.IsAlive)
            {
                ShutdownImmediately();
            }
        }
    }

    public void Restart(HospitalConfig? newConfig = null)
    {
        HospitalConfig? fallback;
        lock (_stateLock)
        {
            fallback = _lastConfig;
        }
        var target = newConfig ?? fallback ?? throw new InvalidOperationException("Nelze restartovat výpočet bez konfigurace.");
        ShutdownImmediately();
        Start(target);
    }

    public void ShutdownImmediately()
    {
        bool wasActive;
        List<Thread> workers;
        Thread? monitor;
        CancellationTokenSource? cts;
        ManualResetEventSlim? resumeEv;
        string logPath;

        lock (_stateLock)
        {
            _runId++;
            wasActive = _state is "RUNNING" or "PAUSED";
            workers = _workerThreads.ToList();
            monitor = _monitorThread;
            cts = _stopCts;
            resumeEv = _resumeEvent;
            logPath = _logFilePath;

            if (wasActive)
            {
                _stopReason = "STOPPED";
                _state = "STOPPED";
                if (_pauseStartedAt.HasValue)
                {
                    _pausedDuration += _clock.Elapsed.TotalSeconds - _pauseStartedAt.Value;
                    _pauseStartedAt = null;
                }
                _endTime = _clock.Elapsed.TotalSeconds;
            }
        }

        try { cts?.Cancel(); } catch { }
        try { resumeEv?.Set(); } catch { }

        foreach (var w in workers)
        {
            try { w.Join(1500); } catch { }
        }
        try { monitor?.Join(500); } catch { }

        if (wasActive && !string.IsNullOrEmpty(logPath))
        {
            try { ActivityLogger.WriteEvent(logPath, null, "RUN_ABORTED", "engine"); } catch { }
        }

        lock (_stateLock)
        {
            _workerThreads.Clear();
            _monitorThread = null;
        }
    }

    public EngineStatus GetStatus()
    {
        lock (_stateLock)
        {
            double elapsed;
            if (_state == "IDLE") elapsed = 0.0;
            else if (_endTime.HasValue) elapsed = Math.Max(0.0, _endTime.Value - _startTime - _pausedDuration);
            else if (_pauseStartedAt.HasValue) elapsed = Math.Max(0.0, _pauseStartedAt.Value - _startTime - _pausedDuration);
            else elapsed = Math.Max(0.0, _clock.Elapsed.TotalSeconds - _startTime - _pausedDuration);

            long foundCount;
            int completedTasks;
            lock (_counterLock)
            {
                foundCount = Math.Max(Math.Max(_sharedFoundCount, _directFoundCount), _results.Count);
                completedTasks = Math.Max(_sharedCompletedTasks, _completedTasks);
            }

            long exploredBranches = 0;
            var workerStatuses = new List<WorkerStatus>(_workerStates.Length);
            foreach (var ws in _workerStates)
            {
                long wExplored = Interlocked.Read(ref ws.ExploredBranches);
                long wFound = Interlocked.Read(ref ws.FoundCount);
                exploredBranches += wExplored;
                workerStatuses.Add(new WorkerStatus
                {
                    WorkerId = ws.WorkerId,
                    ThreadId = ws.ThreadId,
                    State = ws.State,
                    TaskId = ws.TaskId,
                    ExploredBranches = wExplored,
                    FoundCount = wFound,
                });
            }

            return new EngineStatus
            {
                State = _state,
                ElapsedSeconds = elapsed,
                FoundCount = foundCount,
                ExploredBranches = exploredBranches,
                TotalTasks = _totalTasks,
                CompletedTasks = completedTasks,
                WorkerStatuses = workerStatuses,
                Warnings = new List<string>(_warnings),
                ErrorMessage = _errorMessage,
                LogFilePath = _logFilePath,
            };
        }
    }

    public List<ScheduleResult> GetResults(int? limit = null)
    {
        lock (_stateLock)
        {
            if (!limit.HasValue)
            {
                return _results.ToList();
            }
            return _results.Take(Math.Max(0, limit.Value)).ToList();
        }
    }

    /// <summary>
    /// Vrátí celkový počet rozpisů dostupných pro prohlížení (včetně kompaktně uložených).
    /// </summary>
    public long GetBrowsableResultCount()
    {
        lock (_stateLock)
        {
            long compactCount = Interlocked.Read(ref _compactStoredCount);
            if (compactCount > 0)
            {
                return _directStoredCount + compactCount;
            }
            return _results.Count;
        }
    }

    /// <summary>
    /// Vrátí konkrétní rozpis na pozici <paramref name="index"/> (0-based) s rekonstrukcí na vyžádání.
    /// </summary>
    public ScheduleResult? GetResultAt(long index)
    {
        if (index < 0) return null;
        lock (_stateLock)
        {
            long compactCount = Interlocked.Read(ref _compactStoredCount);
            if (compactCount > 0 && _resultBuilderValidator != null && _compactTotalSlots > 0)
            {
                if (index < _directStoredCount && index < _results.Count)
                {
                    return _results[(int)index];
                }

                long remaining = index - _directStoredCount;
                if (remaining >= 0 && remaining < compactCount)
                {
                    foreach (var (data, count) in _compactChunks)
                    {
                        if (remaining < count)
                        {
                            int offset = (int)remaining * _compactTotalSlots;
                            return _resultBuilderValidator.BuildScheduleResultFromComboIndices(
                                data.AsSpan(offset, _compactTotalSlots));
                        }
                        remaining -= count;
                    }
                }
                return null;
            }

            if (index < _results.Count)
            {
                return _results[(int)index];
            }
            return null;
        }
    }

    public void Dispose()
    {
        ShutdownImmediately();
    }
}
