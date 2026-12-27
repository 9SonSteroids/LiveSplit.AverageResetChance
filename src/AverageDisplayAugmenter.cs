using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using LiveSplit.Model;
using LiveSplit.UI;
using LiveSplit.UI.Components;

namespace LiveSplit.AverageResetChance
{
    public sealed class AverageDisplayAugmenter : IDisposable
    {
        private sealed class LabelAugmentState
        {
            public string BaseText;
            public string AppliedSuffix;
            public string LastBaseText;
            public string LastSuffix;
            public string LastFinalText;
        }

        private struct LayoutSnapshotEntry
        {
            public ILayoutComponent LayoutComponent;
            public IComponent Component;
        }

        private const BindingFlags AllInstanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private readonly AverageResetChanceSettings _settings;
        private readonly ResetChanceCalculator _calculator;
        private readonly Dictionary<ILayoutComponent, AugmentingComponentProxy> _wrappedComponents;
        private readonly ConditionalWeakTable<SimpleLabel, LabelAugmentState> _labelStates;
        private readonly List<WeakReference> _trackedLabels;
        private readonly HashSet<SimpleLabel> _trackedLabelSet;

        // Track metadata caches per component type to keep reflection fast.
        private readonly Dictionary<Type, ComponentReflectionCache> _typeCaches;

        private struct LabelWidthKey : IEquatable<LabelWidthKey>
        {
            public Font Font;
            public bool IsMonospaced;
            public string Text;

            public bool Equals(LabelWidthKey other)
            {
                return object.ReferenceEquals(Font, other.Font)
                    && IsMonospaced == other.IsMonospaced
                    && string.Equals(Text, other.Text, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                if (obj is LabelWidthKey)
                    return Equals((LabelWidthKey)obj);
                return false;
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Font != null ? Font.GetHashCode() : 0;
                    h = (h * 397) ^ (IsMonospaced ? 1 : 0);
                    h = (h * 397) ^ (Text != null ? Text.GetHashCode() : 0);
                    return h;
                }
            }
        }

        private const int MaxWidthCacheEntries = 1024;

        // Zero-allocation fast-path caches.
        private IList<ILayoutComponent> _lastLayoutList;
        private bool _lastAugmentEnabled;
        private IComponent _lastSelfComponent;
        private readonly List<LayoutSnapshotEntry> _lastLayoutSnapshot;
        private readonly List<bool> _scratchIsAvgCol;
        private readonly List<bool> _scratchUseCumCol;
        private readonly List<bool> _scratchIsPureDeltaCol;
        private readonly Dictionary<LabelWidthKey, float> _labelWidthCache;
        private readonly SplitsDrawContext _reusableDrawContext;
        private readonly List<SplitsDrawRow> _reusableRowPool;
        private IRun _cachedSegMapRun;
        private int _cachedSegMapCount;
        private readonly Dictionary<ISegment, int> _segIndexMap;

        private sealed class ComponentReflectionCache
        {
            public bool IsSplitsLike;
            public bool IsDetailedTimer;
            public PropertyInfo PropSettings;
            public PropertyInfo PropInternalComponent;
            public PropertyInfo PropSplitComponents;
            public PropertyInfo PropComponents;
            public PropertyInfo PropColumnsList;
            public PropertyInfo PropComparison;
            public PropertyInfo PropComparison2;
            public PropertyInfo PropHideComparison;
            public PropertyInfo PropLabelSegment;
            public PropertyInfo PropLabelBest;
            public PropertyInfo PropSegmentTime;
            public PropertyInfo PropBestSegmentTime;
            public PropertyInfo PropSettingsComparison;
            public PropertyInfo PropSettingsComparison2;
            public PropertyInfo PropSettingsHideComparison;
            public PropertyInfo PropSettingsColumnsList;
            public PropertyInfo PropSettingsHeaderComparison;
            // Child / column caches
            public PropertyInfo PropSplit;
            public PropertyInfo PropNameLabel;
            public PropertyInfo PropLabelsList;
            public PropertyInfo PropColComparison;
            public PropertyInfo PropColType;
            // Subsplits-specific caches
            public PropertyInfo PropHeader;
            public PropertyInfo PropTopSplit;
            public PropertyInfo PropCollapsedSplit;
            public PropertyInfo PropTimeLabel;
            public PropertyInfo PropDeltaLabel;
        }

        public int WrappedComponentCount
        {
            get { return _wrappedComponents.Count; }
        }

        public AverageDisplayAugmenter(AverageResetChanceSettings settings, ResetChanceCalculator calculator)
        {
            _settings = settings;
            _calculator = calculator;
            _wrappedComponents = new Dictionary<ILayoutComponent, AugmentingComponentProxy>();
            _labelStates = new ConditionalWeakTable<SimpleLabel, LabelAugmentState>();
            _trackedLabels = new List<WeakReference>();
            _trackedLabelSet = new HashSet<SimpleLabel>();
            _typeCaches = new Dictionary<Type, ComponentReflectionCache>();
            _lastLayoutSnapshot = new List<LayoutSnapshotEntry>();
            _scratchIsAvgCol = new List<bool>();
            _scratchUseCumCol = new List<bool>();
            _scratchIsPureDeltaCol = new List<bool>();
            _labelWidthCache = new Dictionary<LabelWidthKey, float>();
            _reusableDrawContext = new SplitsDrawContext();
            _reusableDrawContext.Rows = new List<SplitsDrawRow>();
            _reusableRowPool = new List<SplitsDrawRow>();
            _segIndexMap = new Dictionary<ISegment, int>();
        }

        public void SyncLayoutWrappers(LiveSplitState state, IComponent selfComponent)
        {
            if (state == null || state.Layout == null || state.Layout.LayoutComponents == null)
                return;

            bool enabled = _settings.AugmentAllAverageDisplays;
            if (!enabled)
            {
                if (_wrappedComponents.Count > 0 || _lastAugmentEnabled)
                {
                    UnwrapAll();
                }
                _lastAugmentEnabled = false;
                _lastLayoutSnapshot.Clear();
                return;
            }

            IList<ILayoutComponent> layoutComponents = state.Layout.LayoutComponents;
            int count = layoutComponents.Count;

            // Zero-allocation fast path when layout membership/references have not changed.
            if (_lastAugmentEnabled
                && object.ReferenceEquals(_lastLayoutList, layoutComponents)
                && object.ReferenceEquals(_lastSelfComponent, selfComponent)
                && _lastLayoutSnapshot.Count == count)
            {
                bool unchanged = true;
                for (int i = 0; i < count; i++)
                {
                    ILayoutComponent lc = layoutComponents[i];
                    LayoutSnapshotEntry snap = _lastLayoutSnapshot[i];
                    if (!object.ReferenceEquals(snap.LayoutComponent, lc)
                        || !object.ReferenceEquals(snap.Component, lc != null ? lc.Component : null))
                    {
                        unchanged = false;
                        break;
                    }
                }
                if (unchanged)
                    return;
            }

            HashSet<ILayoutComponent> activeSet = new HashSet<ILayoutComponent>();

            for (int i = 0; i < count; i++)
            {
                ILayoutComponent lc = layoutComponents[i];
                if (lc == null)
                    continue;

                activeSet.Add(lc);

                IComponent current = lc.Component;
                if (current == null || object.ReferenceEquals(current, selfComponent))
                    continue;

                // Already wrapped by us.
                AugmentingComponentProxy existingProxy = current as AugmentingComponentProxy;
                if (existingProxy != null)
                {
                    if (object.ReferenceEquals(existingProxy.Augmenter, this))
                    {
                        _wrappedComponents[lc] = existingProxy;
                    }
                    continue;
                }

                // Skip components that cannot possibly display an Average comparison.
                if (!ShouldWrapComponent(current))
                    continue;

                AugmentingComponentProxy proxy = new AugmentingComponentProxy(current, this);
                try
                {
                    lc.Component = proxy;
                    _wrappedComponents[lc] = proxy;
                }
                catch
                {
                    // Ignore if a custom ILayoutComponent forbids assignment.
                }
            }

            // Clean up entries for removed layout components.
            List<ILayoutComponent> toRemove = null;
            foreach (KeyValuePair<ILayoutComponent, AugmentingComponentProxy> kvp in _wrappedComponents)
            {
                if (!activeSet.Contains(kvp.Key))
                {
                    if (toRemove == null)
                        toRemove = new List<ILayoutComponent>();
                    toRemove.Add(kvp.Key);
                }
            }

            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _wrappedComponents.Remove(toRemove[i]);
                }
            }

            // Rebuild zero-allocation snapshot.
            _lastLayoutList = layoutComponents;
            _lastSelfComponent = selfComponent;
            _lastAugmentEnabled = true;
            _lastLayoutSnapshot.Clear();
            if (_lastLayoutSnapshot.Capacity < count)
                _lastLayoutSnapshot.Capacity = count;
            for (int i = 0; i < count; i++)
            {
                ILayoutComponent lc = layoutComponents[i];
                LayoutSnapshotEntry entry;
                entry.LayoutComponent = lc;
                entry.Component = lc != null ? lc.Component : null;
                _lastLayoutSnapshot.Add(entry);
            }
        }

        public void UnwrapAll()
        {
            RestoreAllLabels();

            foreach (KeyValuePair<ILayoutComponent, AugmentingComponentProxy> kvp in _wrappedComponents)
            {
                try
                {
                    if (kvp.Key != null && object.ReferenceEquals(kvp.Key.Component, kvp.Value))
                    {
                        kvp.Key.Component = kvp.Value.InnerComponent;
                    }
                }
                catch
                {
                    // Ignore defensive unwrap errors.
                }
            }

            _wrappedComponents.Clear();
            _lastLayoutSnapshot.Clear();
            _lastLayoutList = null;
            _lastAugmentEnabled = false;
        }

        public void RestoreAllLabels()
        {
            for (int i = _trackedLabels.Count - 1; i >= 0; i--)
            {
                WeakReference wr = _trackedLabels[i];
                SimpleLabel label = wr.Target as SimpleLabel;
                if (label == null)
                {
                    _trackedLabels.RemoveAt(i);
                    continue;
                }

                LabelAugmentState st;
                if (_labelStates.TryGetValue(label, out st) && st != null && !string.IsNullOrEmpty(st.AppliedSuffix))
                {
                    string cur = label.Text ?? string.Empty;
                    if (cur.EndsWith(st.AppliedSuffix, StringComparison.Ordinal))
                    {
                        label.Text = cur.Substring(0, cur.Length - st.AppliedSuffix.Length);
                    }
                    else
                    {
                        label.Text = st.BaseText;
                    }
                    st.AppliedSuffix = string.Empty;
                    st.LastFinalText = null;
                }

                _trackedLabelSet.Remove(label);
                _trackedLabels.RemoveAt(i);
            }
        }

        public bool AugmentComponent(IComponent component, LiveSplitState state)
        {
            if (component == null || state == null || !_settings.AugmentAllAverageDisplays)
                return false;

            try
            {
                RunResetSummary summary = _calculator.GetSummary(
                    state.Run,
                    state.CurrentTimingMethod,
                    _settings.CalculationMode,
                    ResetChanceCalculator.DefaultWeight,
                    _settings.RecentAttemptsCount);

                if (summary == null)
                    return false;

                Type type = component.GetType();
                ComponentReflectionCache cache = GetTypeCache(type);

                if (cache.IsSplitsLike)
                {
                    return AugmentSplitsComponent(component, cache, state, summary);
                }

                if (cache.IsDetailedTimer)
                {
                    return AugmentDetailedTimer(component, cache, state, summary);
                }

                string typeName = type.Name;
                if (string.Equals(typeName, "CurrentComparison", StringComparison.Ordinal))
                {
                    return AugmentCurrentComparison(component, cache, state, summary);
                }

                if (string.Equals(typeName, "RunPrediction", StringComparison.Ordinal))
                {
                    return AugmentRunPrediction(component, cache, state, summary);
                }

                if (string.Equals(typeName, "DeltaComponent", StringComparison.Ordinal)
                    || string.Equals(typeName, "Delta", StringComparison.Ordinal))
                {
                    return AugmentDelta(component, cache, state, summary);
                }

                if (string.Equals(typeName, "PreviousSegment", StringComparison.Ordinal))
                {
                    return AugmentPreviousSegment(component, cache, state, summary);
                }

                if (string.Equals(typeName, "PossibleTimeSave", StringComparison.Ordinal))
                {
                    return AugmentPossibleTimeSave(component, cache, state, summary);
                }

                if (string.Equals(typeName, "ComparisonTime", StringComparison.Ordinal))
                {
                    return AugmentComparisonTime(component, cache, state, summary);
                }

                return AugmentGenericInfoTextComponent(component, cache, state, summary);
            }
            catch
            {
                return false;
            }
        }

        private bool ShouldWrapComponent(IComponent component)
        {
            if (component is LogicComponent)
                return false;

            Type type = component.GetType();
            ComponentReflectionCache cache = GetTypeCache(type);

            if (cache.IsSplitsLike || cache.IsDetailedTimer)
                return true;

            string typeName = type.Name;
            if (string.Equals(typeName, "CurrentComparison", StringComparison.Ordinal)
                || string.Equals(typeName, "RunPrediction", StringComparison.Ordinal)
                || string.Equals(typeName, "DeltaComponent", StringComparison.Ordinal)
                || string.Equals(typeName, "Delta", StringComparison.Ordinal)
                || string.Equals(typeName, "PreviousSegment", StringComparison.Ordinal)
                || string.Equals(typeName, "PossibleTimeSave", StringComparison.Ordinal)
                || string.Equals(typeName, "ComparisonTime", StringComparison.Ordinal))
            {
                return true;
            }

            // Generic fallback: any component that has Settings.Comparison and an InfoTextComponent InternalComponent.
            if (cache.PropInternalComponent != null
                && typeof(InfoTextComponent).IsAssignableFrom(cache.PropInternalComponent.PropertyType)
                && cache.PropSettings != null
                && cache.PropSettingsComparison != null)
            {
                return true;
            }

            return false;
        }

        private ComponentReflectionCache GetTypeCache(Type type)
        {
            ComponentReflectionCache cache;
            if (_typeCaches.TryGetValue(type, out cache))
                return cache;

            cache = new ComponentReflectionCache();
            cache.PropSettings = type.GetProperty("Settings", AllInstanceFlags);
            cache.PropInternalComponent = type.GetProperty("InternalComponent", AllInstanceFlags);
            cache.PropSplitComponents = type.GetProperty("SplitComponents", AllInstanceFlags);
            cache.PropComponents = type.GetProperty("Components", AllInstanceFlags);
            cache.PropColumnsList = type.GetProperty("ColumnsList", AllInstanceFlags);
            cache.PropSplit = type.GetProperty("Split", AllInstanceFlags);
            cache.PropNameLabel = type.GetProperty("NameLabel", AllInstanceFlags);
            cache.PropLabelsList = type.GetProperty("LabelsList", AllInstanceFlags);
            cache.PropColComparison = type.GetProperty("Comparison", AllInstanceFlags);
            cache.PropColType = type.GetProperty("Type", AllInstanceFlags);
            cache.PropHeader = type.GetProperty("Header", AllInstanceFlags);
            cache.PropTopSplit = type.GetProperty("TopSplit", AllInstanceFlags);
            cache.PropCollapsedSplit = type.GetProperty("CollapsedSplit", AllInstanceFlags);
            cache.PropTimeLabel = type.GetProperty("TimeLabel", AllInstanceFlags);
            cache.PropDeltaLabel = type.GetProperty("DeltaLabel", AllInstanceFlags);

            if (cache.PropSettings != null)
            {
                Type st = cache.PropSettings.PropertyType;
                cache.PropSettingsComparison = st.GetProperty("Comparison", AllInstanceFlags);
                cache.PropSettingsComparison2 = st.GetProperty("Comparison2", AllInstanceFlags);
                cache.PropSettingsHideComparison = st.GetProperty("HideComparison", AllInstanceFlags);
                cache.PropSettingsColumnsList = st.GetProperty("ColumnsList", AllInstanceFlags);
                cache.PropSettingsHeaderComparison = st.GetProperty("HeaderComparison", AllInstanceFlags);
            }

            string name = type.Name;
            if ((string.Equals(name, "SplitsComponent", StringComparison.Ordinal)
                 || string.Equals(name, "SubsplitsComponent", StringComparison.Ordinal))
                && cache.PropSplitComponents != null
                && cache.PropColumnsList != null)
            {
                cache.IsSplitsLike = true;
            }
            else if (string.Equals(name, "DetailedTimer", StringComparison.Ordinal))
            {
                cache.IsDetailedTimer = true;
                cache.PropComparison = type.GetProperty("Comparison", AllInstanceFlags);
                cache.PropComparison2 = type.GetProperty("Comparison2", AllInstanceFlags);
                cache.PropHideComparison = type.GetProperty("HideComparison", AllInstanceFlags);
                cache.PropLabelSegment = type.GetProperty("LabelSegment", AllInstanceFlags);
                cache.PropLabelBest = type.GetProperty("LabelBest", AllInstanceFlags);
                cache.PropSegmentTime = type.GetProperty("SegmentTime", AllInstanceFlags);
                cache.PropBestSegmentTime = type.GetProperty("BestSegmentTime", AllInstanceFlags);
            }

            _typeCaches[type] = cache;
            return cache;
        }

        private bool AugmentSplitsComponent(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            if (state.Run == null || summary.Segments == null)
                return false;

            IEnumerable colsEnum = cache.PropColumnsList.GetValue(component, null) as IEnumerable;
            IList splitRows = cache.PropSplitComponents.GetValue(component, null) as IList;
            if (colsEnum == null || splitRows == null)
                return false;

            _scratchIsAvgCol.Clear();
            _scratchUseCumCol.Clear();
            _scratchIsPureDeltaCol.Clear();

            bool hasAverageTimeCol = false;
            foreach (object colObj in colsEnum)
            {
                if (colObj == null)
                {
                    _scratchIsAvgCol.Add(false);
                    _scratchUseCumCol.Add(false);
                    _scratchIsPureDeltaCol.Add(false);
                    continue;
                }

                ComponentReflectionCache colCache = GetTypeCache(colObj.GetType());
                PropertyInfo pComp = colCache.PropColComparison;
                PropertyInfo pType = colCache.PropColType;

                string configuredComp = pComp != null ? (pComp.GetValue(colObj, null) as string) : null;
                string effectiveComp = ResetChanceCalculator.ResolveComparison(configuredComp, state.CurrentComparison);
                bool isAvg = ResetChanceCalculator.IsAverageComparison(effectiveComp);
                _scratchIsAvgCol.Add(isAvg);

                bool useCum = false;
                bool isPureDelta = false;
                if (pType != null)
                {
                    object colTypeVal = pType.GetValue(colObj, null);
                    string colTypeStr = colTypeVal != null ? colTypeVal.ToString() : string.Empty;
                    isPureDelta = (colTypeStr == "Delta" || colTypeStr == "SegmentDelta");

                    if (_settings.SplitsColumnMode == SplitsResetColumnMode.Cumulative)
                    {
                        useCum = true;
                    }
                    else if (_settings.SplitsColumnMode == SplitsResetColumnMode.AutoByColumnType)
                    {
                        useCum = (colTypeStr == "Delta" || colTypeStr == "SplitTime" || colTypeStr == "DeltaorSplitTime");
                    }
                }
                else if (_settings.SplitsColumnMode == SplitsResetColumnMode.Cumulative)
                {
                    useCum = true;
                }

                _scratchUseCumCol.Add(useCum);
                _scratchIsPureDeltaCol.Add(isPureDelta);
                if (isAvg && !isPureDelta)
                    hasAverageTimeCol = true;
            }

            // When both a Delta column and a Time column show Average Segments, only badge the Time column
            // to avoid duplicating the same % twice on every row and crushing split names on narrow layouts.
            if (hasAverageTimeCol)
            {
                for (int c = 0; c < _scratchIsAvgCol.Count; c++)
                {
                    if (_scratchIsAvgCol[c] && _scratchIsPureDeltaCol[c])
                        _scratchIsAvgCol[c] = false;
                }
            }

            bool hasAverageHeader = false;
            if (cache.PropSettings != null)
            {
                object settingsObj = cache.PropSettings.GetValue(component, null);
                if (settingsObj != null)
                {
                    ComponentReflectionCache settingsCache = GetTypeCache(settingsObj.GetType());
                    if (settingsCache.PropSettingsHeaderComparison == null)
                        settingsCache.PropSettingsHeaderComparison = settingsObj.GetType().GetProperty("HeaderComparison", AllInstanceFlags);
                    if (settingsCache.PropSettingsHeaderComparison != null)
                    {
                        string headerComp = settingsCache.PropSettingsHeaderComparison.GetValue(settingsObj, null) as string;
                        string effectiveHeaderComp = ResetChanceCalculator.ResolveComparison(headerComp, state.CurrentComparison);
                        hasAverageHeader = ResetChanceCalculator.IsAverageComparison(effectiveHeaderComp);
                    }
                }
            }

            if (_scratchIsAvgCol.Count == 0 && !hasAverageHeader)
                return false;

            // Reuse cached reference-based segment index lookup unless run or segment count changed.
            int runCount = state.Run.Count;
            if (!object.ReferenceEquals(_cachedSegMapRun, state.Run) || _cachedSegMapCount != runCount)
            {
                _segIndexMap.Clear();
                for (int i = 0; i < runCount; i++)
                {
                    ISegment seg = state.Run[i];
                    if (seg != null && !_segIndexMap.ContainsKey(seg))
                        _segIndexMap[seg] = i;
                }
                _cachedSegMapRun = state.Run;
                _cachedSegMapCount = runCount;
            }

            bool anyChanged = false;

            for (int r = 0; r < splitRows.Count; r++)
            {
                object row = splitRows[r];
                if (row == null)
                    continue;

                ComponentReflectionCache rowCache = GetTypeCache(row.GetType());
                PropertyInfo pSplit = rowCache.PropSplit;
                PropertyInfo pLabels = rowCache.PropLabelsList;
                if (pSplit == null)
                    continue;

                ISegment split = pSplit.GetValue(row, null) as ISegment;
                IList labels = pLabels != null ? (pLabels.GetValue(row, null) as IList) : null;

                int segIdx = -1;
                if (split != null && !_segIndexMap.TryGetValue(split, out segIdx))
                    segIdx = -1;

                bool isHeader = false;
                if (rowCache.PropHeader != null)
                {
                    object hv = rowCache.PropHeader.GetValue(row, null);
                    if (hv is bool) isHeader = (bool)hv;
                }

                bool isCollapsed = false;
                if (rowCache.PropCollapsedSplit != null)
                {
                    object cv = rowCache.PropCollapsedSplit.GetValue(row, null);
                    if (cv is bool) isCollapsed = (bool)cv;
                }

                int topSplit = -1;
                if (rowCache.PropTopSplit != null)
                {
                    object tv = rowCache.PropTopSplit.GetValue(row, null);
                    if (tv is int) topSplit = (int)tv;
                }

                SimpleLabel timeLabel = rowCache.PropTimeLabel != null ? (rowCache.PropTimeLabel.GetValue(row, null) as SimpleLabel) : null;

                if (isHeader)
                {
                    // Subsplits header rows render TimeLabel/DeltaLabel and do NOT render LabelsList.
                    if (labels != null)
                    {
                        for (int c = 0; c < labels.Count; c++)
                        {
                            SimpleLabel lbl = labels[c] as SimpleLabel;
                            if (lbl != null && ApplyLabelSuffix(lbl, null))
                                anyChanged = true;
                        }
                    }

                    if (timeLabel != null)
                    {
                        if (hasAverageHeader && segIdx >= 0 && segIdx < summary.Segments.Length)
                        {
                            int startIdx = (topSplit >= 0 && topSplit <= segIdx) ? topSplit : segIdx;
                            double? chance = (_settings.SplitsColumnMode == SplitsResetColumnMode.Cumulative)
                                ? summary.Segments[segIdx].CumulativeResetChance
                                : ResetChanceCalculator.ComputeCompoundReset(summary.Segments, startIdx, segIdx);
                            string badge = _settings.FormatBadge(chance);
                            if (ApplyLabelSuffix(timeLabel, badge))
                                anyChanged = true;
                        }
                        else
                        {
                            if (ApplyLabelSuffix(timeLabel, null))
                                anyChanged = true;
                        }
                    }
                    continue;
                }

                // Non-header rows: ensure TimeLabel is not left with a stale badge.
                if (timeLabel != null && ApplyLabelSuffix(timeLabel, null))
                    anyChanged = true;

                if (labels == null)
                    continue;

                int count = Math.Min(labels.Count, _scratchIsAvgCol.Count);
                for (int c = 0; c < count; c++)
                {
                    SimpleLabel label = labels[c] as SimpleLabel;
                    if (label == null)
                        continue;

                    if (_scratchIsAvgCol[c] && segIdx >= 0 && segIdx < summary.Segments.Length)
                    {
                        double? chance;
                        if (isCollapsed)
                        {
                            if (_scratchUseCumCol[c])
                            {
                                chance = summary.Segments[segIdx].CumulativeResetChance;
                            }
                            else
                            {
                                int startIdx = (topSplit >= 0 && topSplit <= segIdx) ? topSplit : segIdx;
                                chance = ResetChanceCalculator.ComputeCompoundReset(summary.Segments, startIdx, segIdx);
                            }
                        }
                        else
                        {
                            SegmentResetStats stats = summary.Segments[segIdx];
                            chance = _scratchUseCumCol[c] ? stats.CumulativeResetChance : stats.SegmentResetChance;
                        }

                        string badge = _settings.FormatBadge(chance);
                        if (ApplyLabelSuffix(label, badge))
                            anyChanged = true;
                    }
                    else
                    {
                        if (ApplyLabelSuffix(label, null))
                            anyChanged = true;
                    }
                }
            }

            return anyChanged;
        }

        private bool AugmentCurrentComparison(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            InfoTextComponent internalComp = GetInternalInfoText(component, cache);
            if (internalComp == null || internalComp.ValueLabel == null)
                return false;

            if (ResetChanceCalculator.IsAverageComparison(state.CurrentComparison))
            {
                return ApplyLabelSuffix(internalComp.ValueLabel, _settings.FormatBadge(summary.WholeRunResetChance));
            }
            return ApplyLabelSuffix(internalComp.ValueLabel, null);
        }

        private bool AugmentRunPrediction(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            InfoTextComponent internalComp = GetInternalInfoText(component, cache);
            if (internalComp == null || internalComp.ValueLabel == null)
                return false;

            string effective = GetEffectiveSettingsComparison(component, cache, state);
            if (!ResetChanceCalculator.IsAverageComparison(effective))
                return ApplyLabelSuffix(internalComp.ValueLabel, null);

            double? chance = summary.WholeRunResetChance;
            if ((state.CurrentPhase == TimerPhase.Running || state.CurrentPhase == TimerPhase.Paused)
                && summary.Segments != null
                && state.CurrentSplitIndex >= 0
                && state.CurrentSplitIndex < summary.Segments.Length)
            {
                chance = summary.Segments[state.CurrentSplitIndex].RemainingResetChance;
            }

            return ApplyLabelSuffix(internalComp.ValueLabel, _settings.FormatBadge(chance));
        }

        private bool AugmentDelta(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            InfoTextComponent internalComp = GetInternalInfoText(component, cache);
            if (internalComp == null || internalComp.ValueLabel == null)
                return false;

            string effective = GetEffectiveSettingsComparison(component, cache, state);
            if (!ResetChanceCalculator.IsAverageComparison(effective))
                return ApplyLabelSuffix(internalComp.ValueLabel, null);

            int idx = state.CurrentSplitIndex;
            double? chance = null;
            if (summary.Segments != null && summary.Segments.Length > 0)
            {
                if (idx < 0)
                    chance = summary.WholeRunResetChance;
                else if (idx < summary.Segments.Length)
                    chance = summary.Segments[idx].SegmentResetChance;
                else
                    chance = summary.WholeRunResetChance;
            }

            return ApplyLabelSuffix(internalComp.ValueLabel, _settings.FormatBadge(chance));
        }

        private bool AugmentPreviousSegment(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            InfoTextComponent internalComp = GetInternalInfoText(component, cache);
            if (internalComp == null || internalComp.ValueLabel == null)
                return false;

            string effective = GetEffectiveSettingsComparison(component, cache, state);
            if (!ResetChanceCalculator.IsAverageComparison(effective))
                return ApplyLabelSuffix(internalComp.ValueLabel, null);

            double? chance = null;
            if (summary.Segments != null && summary.Segments.Length > 0)
            {
                int prevIdx = state.CurrentPhase == TimerPhase.Ended
                    ? (summary.Segments.Length - 1)
                    : (state.CurrentSplitIndex - 1);

                if (prevIdx >= 0 && prevIdx < summary.Segments.Length)
                    chance = summary.Segments[prevIdx].SegmentResetChance;
            }

            return ApplyLabelSuffix(internalComp.ValueLabel, _settings.FormatBadge(chance));
        }

        private bool AugmentPossibleTimeSave(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            InfoTextComponent internalComp = GetInternalInfoText(component, cache);
            if (internalComp == null || internalComp.ValueLabel == null)
                return false;

            string effective = GetEffectiveSettingsComparison(component, cache, state);
            if (!ResetChanceCalculator.IsAverageComparison(effective))
                return ApplyLabelSuffix(internalComp.ValueLabel, null);

            double? chance = null;
            if (summary.Segments != null && summary.Segments.Length > 0)
            {
                int idx = state.CurrentSplitIndex;
                if (idx >= 0 && idx < summary.Segments.Length)
                    chance = summary.Segments[idx].SegmentResetChance;
                else if (state.CurrentPhase == TimerPhase.NotRunning)
                    chance = summary.Segments[0].SegmentResetChance;
            }

            return ApplyLabelSuffix(internalComp.ValueLabel, _settings.FormatBadge(chance));
        }

        private bool AugmentComparisonTime(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            InfoTextComponent internalComp = GetInternalInfoText(component, cache);
            if (internalComp == null || internalComp.ValueLabel == null)
                return false;

            string effective = GetEffectiveSettingsComparison(component, cache, state);
            if (!ResetChanceCalculator.IsAverageComparison(effective))
                return ApplyLabelSuffix(internalComp.ValueLabel, null);

            return ApplyLabelSuffix(internalComp.ValueLabel, _settings.FormatBadge(summary.WholeRunResetChance));
        }

        private bool AugmentDetailedTimer(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            bool changed = false;

            string comp1 = null;
            string comp2 = null;
            bool hideComp = false;

            if (cache.PropComparison != null)
                comp1 = cache.PropComparison.GetValue(component, null) as string;
            if (cache.PropComparison2 != null)
                comp2 = cache.PropComparison2.GetValue(component, null) as string;
            if (cache.PropHideComparison != null)
            {
                object h = cache.PropHideComparison.GetValue(component, null);
                if (h is bool) hideComp = (bool)h;
            }

            string effective1 = ResetChanceCalculator.ResolveComparison(comp1, state.CurrentComparison);
            string effective2 = ResetChanceCalculator.ResolveComparison(comp2, state.CurrentComparison);

            double? currentSegChance = null;
            if (summary.Segments != null && summary.Segments.Length > 0)
            {
                int idx = state.CurrentSplitIndex;
                if (idx >= 0 && idx < summary.Segments.Length)
                    currentSegChance = summary.Segments[idx].SegmentResetChance;
                else if (state.CurrentPhase == TimerPhase.Ended)
                    currentSegChance = summary.Segments[summary.Segments.Length - 1].SegmentResetChance;
            }

            SimpleLabel segTimeLabel = cache.PropSegmentTime != null ? (cache.PropSegmentTime.GetValue(component, null) as SimpleLabel) : null;
            SimpleLabel bestSegTimeLabel = cache.PropBestSegmentTime != null ? (cache.PropBestSegmentTime.GetValue(component, null) as SimpleLabel) : null;

            if (segTimeLabel != null)
            {
                if (ResetChanceCalculator.IsAverageComparison(effective1))
                {
                    if (ApplyLabelSuffix(segTimeLabel, _settings.FormatBadge(currentSegChance ?? summary.WholeRunResetChance)))
                        changed = true;
                }
                else
                {
                    if (ApplyLabelSuffix(segTimeLabel, null))
                        changed = true;
                }
            }

            if (bestSegTimeLabel != null)
            {
                if (!hideComp && ResetChanceCalculator.IsAverageComparison(effective2))
                {
                    if (ApplyLabelSuffix(bestSegTimeLabel, _settings.FormatBadge(currentSegChance ?? summary.WholeRunResetChance)))
                        changed = true;
                }
                else
                {
                    if (ApplyLabelSuffix(bestSegTimeLabel, null))
                        changed = true;
                }
            }

            return changed;
        }

        private bool AugmentGenericInfoTextComponent(IComponent component, ComponentReflectionCache cache, LiveSplitState state, RunResetSummary summary)
        {
            InfoTextComponent internalComp = GetInternalInfoText(component, cache);
            if (internalComp == null || internalComp.ValueLabel == null)
                return false;

            string effective = GetEffectiveSettingsComparison(component, cache, state);
            if (!ResetChanceCalculator.IsAverageComparison(effective))
                return ApplyLabelSuffix(internalComp.ValueLabel, null);

            double? chance = summary.WholeRunResetChance;
            string compName = component.GetType().Name ?? string.Empty;
            if (compName.IndexOf("Segment", StringComparison.OrdinalIgnoreCase) >= 0
                && summary.Segments != null
                && state.CurrentSplitIndex >= 0
                && state.CurrentSplitIndex < summary.Segments.Length)
            {
                chance = summary.Segments[state.CurrentSplitIndex].SegmentResetChance;
            }

            return ApplyLabelSuffix(internalComp.ValueLabel, _settings.FormatBadge(chance));
        }

        private static InfoTextComponent GetInternalInfoText(IComponent component, ComponentReflectionCache cache)
        {
            if (cache.PropInternalComponent == null)
                return null;
            return cache.PropInternalComponent.GetValue(component, null) as InfoTextComponent;
        }

        private static string GetEffectiveSettingsComparison(IComponent component, ComponentReflectionCache cache, LiveSplitState state)
        {
            string configured = null;
            if (cache.PropSettings != null && cache.PropSettingsComparison != null)
            {
                object settingsObj = cache.PropSettings.GetValue(component, null);
                if (settingsObj != null)
                {
                    configured = cache.PropSettingsComparison.GetValue(settingsObj, null) as string;
                }
            }
            return ResetChanceCalculator.ResolveComparison(configured, state.CurrentComparison);
        }

        internal bool ApplyLabelSuffix(SimpleLabel label, string suffix)
        {
            if (label == null)
                return false;

            string current = label.Text ?? string.Empty;
            LabelAugmentState st;
            if (!_labelStates.TryGetValue(label, out st))
            {
                st = new LabelAugmentState();
                st.BaseText = current;
                st.AppliedSuffix = string.Empty;
                _labelStates.Add(label, st);
            }
            else if (!string.IsNullOrEmpty(st.AppliedSuffix)
                && current.EndsWith(st.AppliedSuffix, StringComparison.Ordinal))
            {
                st.BaseText = current.Substring(0, current.Length - st.AppliedSuffix.Length);
            }
            else
            {
                st.BaseText = current;
                st.AppliedSuffix = string.Empty;
            }

            string baseText = st.BaseText ?? string.Empty;
            bool suppress = string.IsNullOrEmpty(suffix)
                || string.IsNullOrEmpty(baseText.Trim())
                || string.Equals(baseText.Trim(), "-", StringComparison.Ordinal)
                || string.Equals(baseText.Trim(), "—", StringComparison.Ordinal);

            string appliedSuffix = suppress ? string.Empty : suffix;
            string finalText;
            if (st.LastFinalText != null
                && string.Equals(st.LastBaseText, baseText, StringComparison.Ordinal)
                && string.Equals(st.LastSuffix, appliedSuffix, StringComparison.Ordinal))
            {
                finalText = st.LastFinalText;
            }
            else
            {
                finalText = suppress ? baseText : (baseText + appliedSuffix);
            }

            if (suppress)
            {
                st.AppliedSuffix = string.Empty;
            }
            else
            {
                st.AppliedSuffix = appliedSuffix;
                if (_trackedLabelSet.Add(label))
                {
                    _trackedLabels.Add(new WeakReference(label));
                }
            }

            if (!string.Equals(current, finalText, StringComparison.Ordinal))
            {
                label.Text = finalText;
            }

            // Only request an invalidation/repaint when the final rendered text actually changed
            // relative to what we previously rendered. This prevents 60 FPS repaint storms when
            // inner components overwrite label.Text with raw text every tick.
            bool changed = !string.Equals(st.LastFinalText, finalText, StringComparison.Ordinal);
            st.LastBaseText = baseText;
            st.LastSuffix = appliedSuffix;
            if (changed)
            {
                st.LastFinalText = finalText;
                return true;
            }

            return false;
        }

        public bool IsSplitsLikeComponent(IComponent component)
        {
            if (component == null)
                return false;
            return GetTypeCache(component.GetType()).IsSplitsLike;
        }

        private float MeasureLabelWidthFast(SimpleLabel lbl, Graphics g)
        {
            if (lbl == null || string.IsNullOrEmpty(lbl.Text))
                return 0f;

            // Measure proportionally (IsMonospaced=false) because SimpleLabel.Draw is ~31x slower
            // when drawing character-by-character in monospace mode.
            LabelWidthKey key;
            key.Font = lbl.Font;
            key.IsMonospaced = false;
            key.Text = lbl.Text;

            float cached;
            if (_labelWidthCache.TryGetValue(key, out cached))
                return cached;

            bool prevMono = lbl.IsMonospaced;
            float w;
            try
            {
                lbl.IsMonospaced = false;
                lbl.SetActualWidth(g);
                w = lbl.ActualWidth;
            }
            finally
            {
                lbl.IsMonospaced = prevMono;
            }

            if (_labelWidthCache.Count >= MaxWidthCacheEntries)
                _labelWidthCache.Clear();
            _labelWidthCache[key] = w;
            return w;
        }

        private static void DrawLabelFast(SimpleLabel lbl, Graphics g, float x, float width)
        {
            bool prevMono = lbl.IsMonospaced;
            try
            {
                lbl.IsMonospaced = false;
                lbl.HorizontalAlignment = StringAlignment.Far;
                lbl.Width = width;
                lbl.X = x;
                lbl.Draw(g);
            }
            finally
            {
                lbl.IsMonospaced = prevMono;
            }
        }

        private SplitsDrawRow RentDrawRow(int poolIndex)
        {
            while (_reusableRowPool.Count <= poolIndex)
            {
                SplitsDrawRow created = new SplitsDrawRow();
                created.Labels = new List<SimpleLabel>();
                created.SavedLabelTexts = new List<string>();
                _reusableRowPool.Add(created);
            }
            SplitsDrawRow row = _reusableRowPool[poolIndex];
            row.Component = null;
            row.IsLabelsHeader = false;
            row.IsSubsplitsHeader = false;
            row.IsVisibleInClip = false;
            row.NameLabel = null;
            row.SavedNameText = null;
            row.TimeLabel = null;
            row.SavedTimeText = null;
            row.DeltaLabel = null;
            row.SavedDeltaText = null;
            row.Labels.Clear();
            row.SavedLabelTexts.Clear();
            return row;
        }

        public sealed class SplitsDrawRow
        {
            public IComponent Component;
            public bool IsLabelsHeader;
            public bool IsSubsplitsHeader;
            public bool IsVisibleInClip;
            public float RowY;
            public SimpleLabel NameLabel;
            public string SavedNameText;
            public SimpleLabel TimeLabel;
            public string SavedTimeText;
            public SimpleLabel DeltaLabel;
            public string SavedDeltaText;
            public List<SimpleLabel> Labels;
            public List<string> SavedLabelTexts;
        }

        public sealed class SplitsDrawContext
        {
            public IList OrderedComponents;
            public List<SplitsDrawRow> Rows;
            public int ColumnCount;
            public bool AnyNormalRowVisible;
            public bool Restored;
        }

        /// <summary>
        /// Before SplitsComponent.DrawVertical runs, temporarily clears label texts on rows/headers
        /// visible inside clipRegion when any column or Subsplits header shows Average Segments.
        /// SplitsComponent still draws exact native backgrounds, highlights, separators, icons, and
        /// configures label fonts/colors/Y/height — then EndSplitsVerticalDraw restores and draws
        /// aligned, un-truncated columns, Subsplits header TimeLabel/DeltaLabel, and split names.
        /// </summary>
        public SplitsDrawContext BeginSplitsVerticalDraw(IComponent component, LiveSplitState state, Graphics g, float width, Region clipRegion)
        {
            if (component == null || state == null || !_settings.AugmentAllAverageDisplays)
                return null;

            ComponentReflectionCache cache = GetTypeCache(component.GetType());
            if (!cache.IsSplitsLike || cache.PropColumnsList == null)
                return null;

            try
            {
                IEnumerable colsEnum = cache.PropColumnsList.GetValue(component, null) as IEnumerable;
                if (colsEnum == null)
                    return null;

                int colCount = 0;
                bool hasAverageColumn = false;
                foreach (object colObj in colsEnum)
                {
                    colCount++;
                    if (colObj == null) continue;
                    ComponentReflectionCache colCache = GetTypeCache(colObj.GetType());
                    PropertyInfo pComp = colCache.PropColComparison;
                    string configured = pComp != null ? (pComp.GetValue(colObj, null) as string) : null;
                    string effective = ResetChanceCalculator.ResolveComparison(configured, state.CurrentComparison);
                    if (ResetChanceCalculator.IsAverageComparison(effective))
                        hasAverageColumn = true;
                }

                bool hasAverageHeader = false;
                if (cache.PropSettings != null)
                {
                    object settingsObj = cache.PropSettings.GetValue(component, null);
                    if (settingsObj != null)
                    {
                        ComponentReflectionCache settingsCache = GetTypeCache(settingsObj.GetType());
                        if (settingsCache.PropSettingsHeaderComparison == null)
                            settingsCache.PropSettingsHeaderComparison = settingsObj.GetType().GetProperty("HeaderComparison", AllInstanceFlags);
                        if (settingsCache.PropSettingsHeaderComparison != null)
                        {
                            string headerComp = settingsCache.PropSettingsHeaderComparison.GetValue(settingsObj, null) as string;
                            string effectiveHeaderComp = ResetChanceCalculator.ResolveComparison(headerComp, state.CurrentComparison);
                            hasAverageHeader = ResetChanceCalculator.IsAverageComparison(effectiveHeaderComp);
                        }
                    }
                }

                if ((colCount == 0 || !hasAverageColumn) && !hasAverageHeader)
                    return null;

                PropertyInfo pComponents = cache.PropComponents;
                IList ordered = pComponents != null ? (pComponents.GetValue(component, null) as IList) : null;
                if (ordered == null)
                    ordered = cache.PropSplitComponents != null ? (cache.PropSplitComponents.GetValue(component, null) as IList) : null;
                if (ordered == null || ordered.Count == 0)
                    return null;

                bool checkClip = (g != null && clipRegion != null && !clipRegion.IsInfinite(g));
                float scale = 1f;
                float offsetX = 0f;
                float offsetY = 0f;
                if (checkClip)
                {
                    using (System.Drawing.Drawing2D.Matrix mat = g.Transform)
                    {
                        float[] elems = mat.Elements;
                        scale = elems[0];
                        offsetX = elems[4];
                        offsetY = elems[5];
                    }
                }

                SplitsDrawContext ctx = _reusableDrawContext;
                ctx.OrderedComponents = ordered;
                ctx.Rows.Clear();
                ctx.ColumnCount = colCount;
                ctx.AnyNormalRowVisible = false;
                ctx.Restored = false;

                int poolIdx = 0;
                float curY = 0f;
                int totalComps = ordered.Count;

                for (int i = 0; i < totalComps; i++)
                {
                    IComponent child = ordered[i] as IComponent;
                    if (child == null)
                        continue;

                    float childHeight = child.VerticalHeight;
                    float bottomPad = 0f;
                    if (i + 1 < totalComps)
                    {
                        IComponent next = ordered[i + 1] as IComponent;
                        if (next != null)
                            bottomPad = Math.Min(next.PaddingTop, child.PaddingBottom) / 2f;
                    }

                    bool isVisible = true;
                    if (checkClip)
                    {
                        float top = offsetY + curY * scale;
                        float h = childHeight * scale;
                        if (h <= 0.5f)
                        {
                            isVisible = false;
                        }
                        else
                        {
                            RectangleF rowBounds = new RectangleF(
                                offsetX,
                                top + 0.5f,
                                width * scale,
                                h - 1f);
                            isVisible = clipRegion.IsVisible(rowBounds);
                        }
                    }

                    Type ct = child.GetType();
                    string cname = ct.Name;

                    if (string.Equals(cname, "SplitComponent", StringComparison.Ordinal))
                    {
                        ComponentReflectionCache childCache = GetTypeCache(ct);
                        PropertyInfo pSplit = childCache.PropSplit;
                        ISegment split = pSplit != null ? (pSplit.GetValue(child, null) as ISegment) : null;
                        if (split != null)
                        {
                            bool isSubsplitsHeader = false;
                            if (childCache.PropHeader != null)
                            {
                                object hv = childCache.PropHeader.GetValue(child, null);
                                if (hv is bool) isSubsplitsHeader = (bool)hv;
                            }

                            SplitsDrawRow row = RentDrawRow(poolIdx++);
                            row.Component = child;
                            row.IsLabelsHeader = false;
                            row.IsSubsplitsHeader = isSubsplitsHeader;
                            row.IsVisibleInClip = isVisible;
                            row.RowY = curY;

                            if (isVisible)
                            {
                                PropertyInfo pName = childCache.PropNameLabel;
                                SimpleLabel nameLabel = pName != null ? (pName.GetValue(child, null) as SimpleLabel) : null;
                                row.NameLabel = nameLabel;
                                row.SavedNameText = nameLabel != null ? (nameLabel.Text ?? string.Empty) : null;
                                if (nameLabel != null)
                                    nameLabel.Text = string.Empty;

                                if (isSubsplitsHeader)
                                {
                                    SimpleLabel timeLabel = childCache.PropTimeLabel != null ? (childCache.PropTimeLabel.GetValue(child, null) as SimpleLabel) : null;
                                    SimpleLabel deltaLabel = childCache.PropDeltaLabel != null ? (childCache.PropDeltaLabel.GetValue(child, null) as SimpleLabel) : null;

                                    row.TimeLabel = timeLabel;
                                    row.SavedTimeText = timeLabel != null ? (timeLabel.Text ?? string.Empty) : null;
                                    row.DeltaLabel = deltaLabel;
                                    row.SavedDeltaText = deltaLabel != null ? (deltaLabel.Text ?? string.Empty) : null;

                                    if (timeLabel != null)
                                        timeLabel.Text = string.Empty;
                                    if (deltaLabel != null)
                                        deltaLabel.Text = string.Empty;
                                }
                                else
                                {
                                    ctx.AnyNormalRowVisible = true;
                                    PropertyInfo pLabels = childCache.PropLabelsList;
                                    IList labels = pLabels != null ? (pLabels.GetValue(child, null) as IList) : null;
                                    if (labels != null)
                                    {
                                        for (int c = 0; c < labels.Count; c++)
                                        {
                                            SimpleLabel lbl = labels[c] as SimpleLabel;
                                            row.Labels.Add(lbl);
                                            row.SavedLabelTexts.Add(lbl != null ? (lbl.Text ?? string.Empty) : null);
                                            if (lbl != null)
                                                lbl.Text = string.Empty;
                                        }
                                    }
                                }
                            }
                            else if (!isSubsplitsHeader)
                            {
                                // Keep reference to non-visible normal row labels only for cached column width measurement.
                                PropertyInfo pLabels = childCache.PropLabelsList;
                                IList labels = pLabels != null ? (pLabels.GetValue(child, null) as IList) : null;
                                if (labels != null)
                                {
                                    for (int c = 0; c < labels.Count; c++)
                                        row.Labels.Add(labels[c] as SimpleLabel);
                                }
                            }

                            ctx.Rows.Add(row);
                        }
                    }
                    else if (string.Equals(cname, "LabelsComponent", StringComparison.Ordinal))
                    {
                        ComponentReflectionCache childCache = GetTypeCache(ct);
                        PropertyInfo pLabels = childCache.PropLabelsList;
                        IList labels = pLabels != null ? (pLabels.GetValue(child, null) as IList) : null;
                        if (labels != null)
                        {
                            SplitsDrawRow row = RentDrawRow(poolIdx++);
                            row.Component = child;
                            row.IsLabelsHeader = true;
                            row.IsVisibleInClip = isVisible;
                            row.RowY = curY;

                            if (isVisible)
                            {
                                ctx.AnyNormalRowVisible = true;
                                for (int c = 0; c < labels.Count; c++)
                                {
                                    SimpleLabel lbl = labels[c] as SimpleLabel;
                                    row.Labels.Add(lbl);
                                    row.SavedLabelTexts.Add(lbl != null ? (lbl.Text ?? string.Empty) : null);
                                    if (lbl != null)
                                        lbl.Text = string.Empty;
                                }
                            }
                            else
                            {
                                for (int c = 0; c < labels.Count; c++)
                                    row.Labels.Add(labels[c] as SimpleLabel);
                            }

                            ctx.Rows.Add(row);
                        }
                    }

                    curY += childHeight - (bottomPad * 2f);
                }

                if (ctx.Rows.Count == 0)
                    return null;

                return ctx;
            }
            catch
            {
                return null;
            }
        }

        public static void RestoreSplitsDrawContext(SplitsDrawContext ctx)
        {
            if (ctx == null || ctx.Restored)
                return;

            ctx.Restored = true;
            for (int r = 0; r < ctx.Rows.Count; r++)
            {
                SplitsDrawRow row = ctx.Rows[r];
                if (!row.IsVisibleInClip)
                    continue;
                if (row.NameLabel != null && row.SavedNameText != null)
                {
                    row.NameLabel.Text = row.SavedNameText;
                }
                if (row.TimeLabel != null && row.SavedTimeText != null)
                {
                    row.TimeLabel.Text = row.SavedTimeText;
                }
                if (row.DeltaLabel != null && row.SavedDeltaText != null)
                {
                    row.DeltaLabel.Text = row.SavedDeltaText;
                }
                for (int c = 0; c < row.SavedLabelTexts.Count; c++)
                {
                    if (row.Labels[c] != null && row.SavedLabelTexts[c] != null)
                    {
                        row.Labels[c].Text = row.SavedLabelTexts[c];
                    }
                }
            }
        }

        public void EndSplitsVerticalDraw(SplitsDrawContext ctx, Graphics g, LiveSplitState state, float width, Region clipRegion)
        {
            if (ctx == null)
                return;

            // Always restore saved texts first so nothing is ever left blank.
            RestoreSplitsDrawContext(ctx);

            if (g == null || ctx.Rows.Count == 0)
                return;

            const float RightMargin = 5f;
            const float ColSpacing = 6f;
            const float ColSafetyPad = 2f;
            const float NameGap = 4f;

            try
            {
                float[] colWidths = null;
                float[] colRightEdges = null;

                // Only measure uniform LabelsList columns when at least one normal/header-labels row is in clipRegion.
                // During 60 FPS Subsplits SectionTimer ticks, only the header row is visible so this entire block is skipped!
                if (ctx.AnyNormalRowVisible)
                {
                    int maxCols = ctx.ColumnCount;
                    for (int r = 0; r < ctx.Rows.Count; r++)
                    {
                        if (ctx.Rows[r].Labels.Count > maxCols)
                            maxCols = ctx.Rows[r].Labels.Count;
                    }

                    float[] colContentWidths = new float[maxCols];
                    for (int r = 0; r < ctx.Rows.Count; r++)
                    {
                        SplitsDrawRow row = ctx.Rows[r];
                        if (row.IsSubsplitsHeader)
                            continue;
                        for (int c = 0; c < row.Labels.Count; c++)
                        {
                            SimpleLabel lbl = row.Labels[c];
                            if (lbl == null || string.IsNullOrEmpty(lbl.Text))
                                continue;
                            float w = MeasureLabelWidthFast(lbl, g);
                            if (w > colContentWidths[c])
                                colContentWidths[c] = w;
                        }
                    }

                    colWidths = new float[maxCols];
                    colRightEdges = new float[maxCols];
                    float curRight = width - RightMargin;

                    for (int c = maxCols - 1; c >= 0; c--)
                    {
                        if (colContentWidths[c] <= 0f)
                            continue;

                        float w = (float)Math.Ceiling(colContentWidths[c] + ColSafetyPad);
                        colWidths[c] = w;
                        colRightEdges[c] = curRight;
                        curRight = (curRight - w) - ColSpacing;
                    }
                }

                // Draw only the rows actually visible in clipRegion.
                for (int r = 0; r < ctx.Rows.Count; r++)
                {
                    SplitsDrawRow row = ctx.Rows[r];
                    if (!row.IsVisibleInClip)
                        continue;

                    System.Drawing.Drawing2D.GraphicsState gs = g.Save();
                    g.TranslateTransform(0f, row.RowY);

                    if (row.IsSubsplitsHeader)
                    {
                        float headerRight = width - RightMargin;
                        float leftmostHeaderX = headerRight;
                        bool anyHeaderRight = false;

                        if (row.TimeLabel != null && !string.IsNullOrEmpty(row.TimeLabel.Text))
                        {
                            float tw = (float)Math.Ceiling(MeasureLabelWidthFast(row.TimeLabel, g) + ColSafetyPad);
                            DrawLabelFast(row.TimeLabel, g, headerRight - tw, tw);
                            leftmostHeaderX = row.TimeLabel.X;
                            headerRight = leftmostHeaderX - ColSpacing;
                            anyHeaderRight = true;
                        }

                        if (row.DeltaLabel != null && !string.IsNullOrEmpty(row.DeltaLabel.Text))
                        {
                            float dw = (float)Math.Ceiling(MeasureLabelWidthFast(row.DeltaLabel, g) + ColSafetyPad);
                            DrawLabelFast(row.DeltaLabel, g, headerRight - dw, dw);
                            leftmostHeaderX = row.DeltaLabel.X;
                            anyHeaderRight = true;
                        }

                        if (row.NameLabel != null && !string.IsNullOrEmpty(row.NameLabel.Text))
                        {
                            float rightBound = anyHeaderRight ? (leftmostHeaderX - NameGap) : (width - RightMargin);
                            row.NameLabel.Width = Math.Max(0f, rightBound - row.NameLabel.X);
                            row.NameLabel.Draw(g);
                        }
                    }
                    else if (colWidths != null)
                    {
                        float rowLeftmostX = width - RightMargin;
                        bool rowHasAnyCol = false;

                        for (int c = 0; c < row.Labels.Count; c++)
                        {
                            SimpleLabel lbl = row.Labels[c];
                            if (lbl == null || colWidths[c] <= 0f || string.IsNullOrEmpty(lbl.Text))
                                continue;

                            DrawLabelFast(lbl, g, colRightEdges[c] - colWidths[c], colWidths[c]);

                            if (lbl.X < rowLeftmostX)
                                rowLeftmostX = lbl.X;
                            rowHasAnyCol = true;
                        }

                        if (!row.IsLabelsHeader && row.NameLabel != null && !string.IsNullOrEmpty(row.NameLabel.Text))
                        {
                            float rightBound = rowHasAnyCol ? (rowLeftmostX - NameGap) : (width - RightMargin);
                            row.NameLabel.Width = Math.Max(0f, rightBound - row.NameLabel.X);
                            row.NameLabel.Draw(g);
                        }
                    }

                    g.Restore(gs);
                }
            }
            catch
            {
                // Texts are already restored; avoid crashing LiveSplit's paint loop.
            }
        }

        public void Dispose()
        {
            UnwrapAll();
        }
    }
}
