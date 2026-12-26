using System;
using System.Collections.Generic;
using LiveSplit.Model;
using LiveSplit.Model.Comparisons;

namespace LiveSplit.AverageResetChance
{
    public enum ResetCalculationMode
    {
        Weighted = 0,
        AllTime = 1,
        RecentN = 2
    }

    public sealed class SegmentResetStats
    {
        public int SegmentIndex { get; set; }
        public string SegmentName { get; set; }
        public int EnteredCount { get; set; }
        public int ResetCount { get; set; }
        public double? SegmentResetChance { get; set; }
        public double? CumulativeResetChance { get; set; }
        public double? RemainingResetChance { get; set; }
        public TimeSpan? AverageSegmentTime { get; set; }
        public TimeSpan? AverageSplitTime { get; set; }
    }

    public sealed class RunResetSummary
    {
        public int TotalAttempts { get; set; }
        public int CompletedRuns { get; set; }
        public double? WholeRunResetChance { get; set; }
        public double? AllTimeRunResetChance { get; set; }
        public TimeSpan? WholeRunAverageTime { get; set; }
        public SegmentResetStats[] Segments { get; set; }
    }

    public sealed class ResetChanceCalculator
    {
        public static readonly string AverageComparisonName = AverageSegmentsComparisonGenerator.ComparisonName;
        public static readonly string AverageShortComparisonName = AverageSegmentsComparisonGenerator.ShortComparisonName;
        public static readonly double DefaultWeight = AverageSegmentsComparisonGenerator.Weight;

        private const double MinWeightEpsilon = 1e-12;

        private IRun _cachedRun;
        private int _cachedAttemptCount;
        private int _cachedAttemptHistoryCount;
        private int _cachedSegmentCount;
        private int _cachedTotalSegmentHistoryEntries;
        private TimingMethod _cachedTimingMethod;
        private ResetCalculationMode _cachedMode;
        private double _cachedWeight;
        private int _cachedRecentCount;
        private int _cachedAverageSignature;
        private int _lastSignatureCheckTick;
        private bool _hasSignatureCheck;
        private bool _dirty = true;
        private RunResetSummary _cachedSummary;

        private const int SignatureRecheckIntervalMs = 5000;

        public void Invalidate()
        {
            _dirty = true;
            _hasSignatureCheck = false;
        }

        public static bool IsAverageComparison(string comparisonName)
        {
            if (string.IsNullOrEmpty(comparisonName))
                return false;

            return string.Equals(comparisonName, AverageComparisonName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(comparisonName, AverageShortComparisonName, StringComparison.OrdinalIgnoreCase);
        }

        public static string ResolveComparison(string configuredComparison, string currentComparison)
        {
            if (string.IsNullOrEmpty(configuredComparison)
                || string.Equals(configuredComparison, "Current Comparison", StringComparison.OrdinalIgnoreCase))
            {
                return currentComparison;
            }
            return configuredComparison;
        }

        public RunResetSummary GetSummary(
            IRun run,
            TimingMethod timingMethod,
            ResetCalculationMode mode,
            double weight,
            int recentCount)
        {
            if (weight <= 0.0 || weight >= 1.0)
                weight = DefaultWeight;
            if (recentCount < 1)
                recentCount = 1;

            int segCount = run != null ? run.Count : 0;
            int attemptCount = run != null ? run.AttemptCount : 0;
            int attemptHistoryCount = (run != null && run.AttemptHistory != null) ? run.AttemptHistory.Count : 0;

            bool cheapMatch = !_dirty
                && _cachedSummary != null
                && object.ReferenceEquals(_cachedRun, run)
                && _cachedAttemptCount == attemptCount
                && _cachedAttemptHistoryCount == attemptHistoryCount
                && _cachedSegmentCount == segCount
                && _cachedTimingMethod == timingMethod
                && _cachedMode == mode
                && Math.Abs(_cachedWeight - weight) < 1e-12
                && _cachedRecentCount == recentCount;

            int nowTick = Environment.TickCount;
            if (cheapMatch && _hasSignatureCheck && unchecked(nowTick - _lastSignatureCheckTick) < SignatureRecheckIntervalMs)
            {
                return _cachedSummary;
            }

            int totalSegHistEntries = 0;
            int avgSig = 0;

            if (run != null)
            {
                unchecked
                {
                    for (int i = 0; i < segCount; i++)
                    {
                        ISegment seg = run[i];
                        if (seg == null)
                            continue;
                        if (seg.SegmentHistory != null)
                            totalSegHistEntries += seg.SegmentHistory.Count;
                        if (seg.Comparisons != null && seg.Comparisons.ContainsKey(AverageComparisonName))
                        {
                            TimeSpan? avgTime = seg.Comparisons[AverageComparisonName][timingMethod];
                            avgSig = (avgSig * 397) ^ (avgTime.HasValue ? avgTime.Value.GetHashCode() : 0);
                        }
                        else
                        {
                            avgSig = (avgSig * 397) ^ 17;
                        }
                    }
                }
            }

            _lastSignatureCheckTick = nowTick;
            _hasSignatureCheck = true;

            if (cheapMatch
                && _cachedTotalSegmentHistoryEntries == totalSegHistEntries
                && _cachedAverageSignature == avgSig)
            {
                return _cachedSummary;
            }

            RunResetSummary summary = ComputeSummary(run, timingMethod, mode, weight, recentCount);

            _cachedRun = run;
            _cachedAttemptCount = attemptCount;
            _cachedAttemptHistoryCount = attemptHistoryCount;
            _cachedSegmentCount = segCount;
            _cachedTotalSegmentHistoryEntries = totalSegHistEntries;
            _cachedTimingMethod = timingMethod;
            _cachedMode = mode;
            _cachedWeight = weight;
            _cachedRecentCount = recentCount;
            _cachedAverageSignature = avgSig;
            _cachedSummary = summary;
            _dirty = false;

            return summary;
        }

        public static RunResetSummary ComputeSummary(
            IRun run,
            TimingMethod timingMethod,
            ResetCalculationMode mode,
            double weight,
            int recentCount)
        {
            RunResetSummary summary = new RunResetSummary();

            if (run == null || run.Count == 0)
            {
                summary.Segments = new SegmentResetStats[0];
                return summary;
            }

            if (weight <= 0.0 || weight >= 1.0)
                weight = DefaultWeight;
            if (recentCount < 1)
                recentCount = 1;

            int segCount = run.Count;
            SegmentResetStats[] segments = new SegmentResetStats[segCount];
            for (int i = 0; i < segCount; i++)
            {
                SegmentResetStats stats = new SegmentResetStats();
                stats.SegmentIndex = i;
                stats.SegmentName = run[i] != null ? (run[i].Name ?? string.Empty) : string.Empty;
                segments[i] = stats;
            }

            // Populate Average Segments split & segment times.
            TimeSpan? prevAvgSplit = TimeSpan.Zero;
            for (int i = 0; i < segCount; i++)
            {
                ISegment seg = run[i];
                TimeSpan? avgSplit = null;
                if (seg != null && seg.Comparisons != null && seg.Comparisons.ContainsKey(AverageComparisonName))
                {
                    avgSplit = seg.Comparisons[AverageComparisonName][timingMethod];
                }

                segments[i].AverageSplitTime = avgSplit;
                if (avgSplit.HasValue && prevAvgSplit.HasValue)
                {
                    segments[i].AverageSegmentTime = avgSplit.Value - prevAvgSplit.Value;
                }
                else
                {
                    segments[i].AverageSegmentTime = null;
                }

                prevAvgSplit = avgSplit;
            }
            summary.WholeRunAverageTime = segments[segCount - 1].AverageSplitTime;

            // Collect all actual attempt IDs (id > 0) from AttemptHistory and all SegmentHistories.
            Dictionary<int, Attempt> attemptMap = new Dictionary<int, Attempt>();
            HashSet<int> attemptIdSet = new HashSet<int>();

            if (run.AttemptHistory != null)
            {
                for (int i = 0; i < run.AttemptHistory.Count; i++)
                {
                    Attempt att = run.AttemptHistory[i];
                    if (att.Index > 0)
                    {
                        attemptMap[att.Index] = att;
                        attemptIdSet.Add(att.Index);
                    }
                }
            }

            for (int s = 0; s < segCount; s++)
            {
                ISegment seg = run[s];
                if (seg == null || seg.SegmentHistory == null)
                    continue;
                foreach (KeyValuePair<int, Time> kvp in seg.SegmentHistory)
                {
                    if (kvp.Key > 0)
                        attemptIdSet.Add(kvp.Key);
                }
            }

            List<int> attemptIds = new List<int>(attemptIdSet);
            attemptIds.Sort();

            // Precompute last recorded segment index & completion status per attempt.
            int numAttempts = attemptIds.Count;
            Dictionary<int, int> attemptPos = new Dictionary<int, int>(numAttempts);
            for (int a = 0; a < numAttempts; a++)
                attemptPos[attemptIds[a]] = a;

            int[] lastRecordedSegment = new int[numAttempts];
            for (int a = 0; a < numAttempts; a++)
                lastRecordedSegment[a] = -1;

            for (int s = 0; s < segCount; s++)
            {
                ISegment seg = run[s];
                if (seg == null || seg.SegmentHistory == null)
                    continue;
                foreach (KeyValuePair<int, Time> kvp in seg.SegmentHistory)
                {
                    if (kvp.Key > 0)
                    {
                        int pos;
                        if (attemptPos.TryGetValue(kvp.Key, out pos) && s > lastRecordedSegment[pos])
                            lastRecordedSegment[pos] = s;
                    }
                }
            }

            bool[] completed = new bool[numAttempts];
            int completedRuns = 0;
            ISegment lastSeg = run[segCount - 1];

            for (int a = 0; a < numAttempts; a++)
            {
                int id = attemptIds[a];
                bool isComplete = false;

                Attempt att;
                if (attemptMap.TryGetValue(id, out att))
                {
                    if (att.Time[timingMethod].HasValue || att.Time.RealTime.HasValue)
                        isComplete = true;
                }

                if (!isComplete && lastRecordedSegment[a] == segCount - 1 && lastSeg != null && lastSeg.SegmentHistory != null)
                {
                    Time lastTime;
                    if (lastSeg.SegmentHistory.TryGetValue(id, out lastTime))
                    {
                        if (lastTime[timingMethod].HasValue || lastTime.RealTime.HasValue)
                            isComplete = true;
                    }
                }

                completed[a] = isComplete;
                if (isComplete)
                    completedRuns++;
            }

            summary.TotalAttempts = numAttempts;
            summary.CompletedRuns = completedRuns;
            if (numAttempts > 0)
            {
                summary.AllTimeRunResetChance = 1.0 - ((double)completedRuns / (double)numAttempts);
            }
            else
            {
                summary.AllTimeRunResetChance = null;
            }

            // For each segment, iterate entering attempts in descending id order (most recent first).
            for (int i = 0; i < segCount; i++)
            {
                int enteredCount = 0;
                int resetCount = 0;

                double currentWeight = 1.0;
                double totalWeight = 0.0;
                double resetWeight = 0.0;

                int recentEntered = 0;
                int recentResets = 0;

                bool isLastSegment = (i == segCount - 1);

                for (int a = numAttempts - 1; a >= 0; a--)
                {
                    int lastRec = lastRecordedSegment[a];
                    bool isComplete = completed[a];

                    bool entered = (i == 0) || (lastRec >= i - 1) || isComplete;
                    if (!entered)
                        continue;

                    bool resetHere = isLastSegment ? !isComplete : (lastRec < i && !isComplete);

                    enteredCount++;
                    if (resetHere)
                        resetCount++;

                    if (mode == ResetCalculationMode.Weighted && currentWeight >= MinWeightEpsilon)
                    {
                        totalWeight += currentWeight;
                        if (resetHere)
                            resetWeight += currentWeight;
                        currentWeight *= weight;
                    }
                    else if (mode == ResetCalculationMode.RecentN && recentEntered < recentCount)
                    {
                        recentEntered++;
                        if (resetHere)
                            recentResets++;
                    }
                }

                segments[i].EnteredCount = enteredCount;
                segments[i].ResetCount = resetCount;

                if (enteredCount == 0)
                {
                    segments[i].SegmentResetChance = null;
                }
                else if (mode == ResetCalculationMode.Weighted)
                {
                    segments[i].SegmentResetChance = totalWeight > 0.0 ? (double?)(resetWeight / totalWeight) : null;
                }
                else if (mode == ResetCalculationMode.AllTime)
                {
                    segments[i].SegmentResetChance = (double)resetCount / (double)enteredCount;
                }
                else
                {
                    segments[i].SegmentResetChance = recentEntered > 0 ? (double?)((double)recentResets / (double)recentEntered) : null;
                }
            }

            // Compute cumulative reset chance: 1 - prod_{j=0..k}(1 - r_j).
            // If any r_j == 1.0, survival becomes 0.0 so cumulative is 1.0 even if later segments have no data.
            double cumSurvival = 1.0;
            bool cumUnknown = false;
            for (int k = 0; k < segCount; k++)
            {
                if (cumSurvival <= 0.0)
                {
                    segments[k].CumulativeResetChance = 1.0;
                    continue;
                }

                double? r = segments[k].SegmentResetChance;
                if (!r.HasValue)
                {
                    cumUnknown = true;
                    segments[k].CumulativeResetChance = null;
                }
                else
                {
                    double surv = 1.0 - r.Value;
                    if (surv <= 0.0)
                    {
                        cumSurvival = 0.0;
                        cumUnknown = false;
                        segments[k].CumulativeResetChance = 1.0;
                    }
                    else if (cumUnknown)
                    {
                        segments[k].CumulativeResetChance = null;
                    }
                    else
                    {
                        cumSurvival *= surv;
                        segments[k].CumulativeResetChance = Clamp01(1.0 - cumSurvival);
                    }
                }
            }

            // Compute remaining reset chance from segment i through end of run.
            for (int startIdx = 0; startIdx < segCount; startIdx++)
            {
                segments[startIdx].RemainingResetChance = ComputeCompoundReset(segments, startIdx, segCount - 1);
            }

            // Whole-run reset chance.
            if (numAttempts == 0)
            {
                summary.WholeRunResetChance = null;
            }
            else if (mode == ResetCalculationMode.AllTime)
            {
                summary.WholeRunResetChance = summary.AllTimeRunResetChance;
            }
            else
            {
                summary.WholeRunResetChance = ComputeCompoundReset(segments, 0, segCount - 1);
            }

            summary.Segments = segments;
            return summary;
        }

        public static double? ComputeCompoundReset(SegmentResetStats[] segments, int startIndex, int endIndex)
        {
            if (segments == null || startIndex < 0 || endIndex < startIndex || endIndex >= segments.Length)
                return null;

            double survival = 1.0;
            bool sawNull = false;

            for (int j = startIndex; j <= endIndex; j++)
            {
                double? r = segments[j].SegmentResetChance;
                if (!r.HasValue)
                {
                    sawNull = true;
                    continue;
                }

                double segSurvival = 1.0 - r.Value;
                if (segSurvival <= 0.0)
                    return 1.0;

                survival *= segSurvival;
            }

            if (sawNull)
                return null;

            return Clamp01(1.0 - survival);
        }

        private static double Clamp01(double value)
        {
            if (value < 0.0)
                return 0.0;
            if (value > 1.0)
                return 1.0;
            return value;
        }
    }
}
