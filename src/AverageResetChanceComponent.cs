using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Xml;
using LiveSplit.Model;
using LiveSplit.TimeFormatters;
using LiveSplit.UI;
using LiveSplit.UI.Components;

namespace LiveSplit.AverageResetChance
{
    public class AverageResetChanceComponent : IComponent
    {
        private static readonly string[] AltRunReset = new string[] { "Run Reset", "Reset Chance", "Reset %" };
        private static readonly string[] AltRunSurvival = new string[] { "Run Survival", "Survival Chance", "Survival %" };
        private static readonly string[] AltSegReset = new string[] { "Seg Reset", "Segment Reset", "Reset %" };
        private static readonly string[] AltSegSurvival = new string[] { "Seg Survival", "Segment Survival", "Survival %" };
        private static readonly string[] AltRemReset = new string[] { "Rem Reset", "Remaining %", "Reset %" };
        private static readonly string[] AltRemSurvival = new string[] { "Rem Survival", "Remaining %", "Survival %" };
        private static readonly string[] AltBothRunReset = new string[] { "Reset (R/S)", "Avg Reset", "Reset %" };
        private static readonly string[] AltBothRunSurvival = new string[] { "Survival (R/S)", "Avg Survival", "Survival %" };
        private static readonly string[] AltAvgReset = new string[] { "Avg Reset", "Reset Chance", "Reset %" };
        private static readonly string[] AltAvgSurvival = new string[] { "Avg Survival", "Survival Chance", "Survival %" };

        private readonly LiveSplitState _state;
        private readonly ResetChanceCalculator _calculator;
        private readonly AverageDisplayAugmenter _augmenter;
        private readonly ITimeFormatter _timeFormatter;

        private bool _settingsDirty;
        private bool _disposed;

        protected InfoTextComponent InternalComponent { get; set; }
        public AverageResetChanceSettings Settings { get; set; }

        public ResetChanceCalculator Calculator
        {
            get { return _calculator; }
        }

        public AverageDisplayAugmenter Augmenter
        {
            get { return _augmenter; }
        }

        public string ComponentName
        {
            get { return "Average Reset Chance"; }
        }

        private bool IsHidden
        {
            get { return Settings.DisplayMode == ComponentDisplayMode.HiddenOverlayOnly; }
        }

        public float HorizontalWidth
        {
            get { return IsHidden ? 0f : InternalComponent.HorizontalWidth; }
        }

        public float MinimumHeight
        {
            get { return IsHidden ? 0f : InternalComponent.MinimumHeight; }
        }

        public float VerticalHeight
        {
            get { return IsHidden ? 0f : InternalComponent.VerticalHeight; }
        }

        public float MinimumWidth
        {
            get { return IsHidden ? 0f : InternalComponent.MinimumWidth; }
        }

        public float PaddingTop
        {
            get { return IsHidden ? 0f : InternalComponent.PaddingTop; }
        }

        public float PaddingBottom
        {
            get { return IsHidden ? 0f : InternalComponent.PaddingBottom; }
        }

        public float PaddingLeft
        {
            get { return IsHidden ? 0f : InternalComponent.PaddingLeft; }
        }

        public float PaddingRight
        {
            get { return IsHidden ? 0f : InternalComponent.PaddingRight; }
        }

        public IDictionary<string, Action> ContextMenuControls
        {
            get { return null; }
        }

        public AverageResetChanceComponent(LiveSplitState state)
        {
            _state = state;
            Settings = new AverageResetChanceSettings();
            _calculator = new ResetChanceCalculator();
            _augmenter = new AverageDisplayAugmenter(Settings, _calculator);
            _timeFormatter = new ShortTimeFormatter();
            InternalComponent = new InfoTextComponent("Average Reset Chance", "-");

            Settings.SettingsChanged += OnSettingsChanged;

            if (_state != null)
            {
                _state.OnSplit += OnSplit;
                _state.OnReset += OnReset;
                _state.RunManuallyModified += OnRunDataChanged;
            }
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            _settingsDirty = true;
            _calculator.Invalidate();
        }

        private void OnSplit(object sender, EventArgs e)
        {
            // Only the final split appends a completed attempt to history.
            if (_state != null && _state.CurrentPhase == TimerPhase.Ended)
            {
                _calculator.Invalidate();
            }
        }

        private void OnRunDataChanged(object sender, EventArgs e)
        {
            _calculator.Invalidate();
        }

        private void OnReset(object sender, TimerPhase value)
        {
            _calculator.Invalidate();
        }

        public void DrawHorizontal(Graphics g, LiveSplitState state, float height, Region clipRegion)
        {
            if (IsHidden)
                return;

            InternalComponent.NameLabel.HasShadow = InternalComponent.ValueLabel.HasShadow = state.LayoutSettings.DropShadows;
            InternalComponent.NameLabel.ForeColor = state.LayoutSettings.TextColor;
            InternalComponent.ValueLabel.ForeColor = state.LayoutSettings.TextColor;
            InternalComponent.DrawHorizontal(g, state, height, clipRegion);
        }

        public void DrawVertical(Graphics g, LiveSplitState state, float width, Region clipRegion)
        {
            if (IsHidden)
                return;

            InternalComponent.NameLabel.HasShadow = InternalComponent.ValueLabel.HasShadow = state.LayoutSettings.DropShadows;
            InternalComponent.NameLabel.ForeColor = state.LayoutSettings.TextColor;
            InternalComponent.ValueLabel.ForeColor = state.LayoutSettings.TextColor;
            InternalComponent.DrawVertical(g, state, width, clipRegion);
        }

        public Control GetSettingsControl(LayoutMode mode)
        {
            return Settings;
        }

        public XmlNode GetSettings(XmlDocument document)
        {
            return Settings.GetSettings(document);
        }

        public int GetSettingsHashCode()
        {
            return Settings.GetSettingsHashCode();
        }

        public void SetSettings(XmlNode settings)
        {
            Settings.SetSettings(settings);
        }

        public void Update(IInvalidator invalidator, LiveSplitState state, float width, float height, LayoutMode mode)
        {
            if (_disposed || state == null)
                return;

            // Keep inline overlay proxies synchronized across the layout.
            _augmenter.SyncLayoutWrappers(state, this);

            if (_settingsDirty)
            {
                _settingsDirty = false;
                if (!Settings.AugmentAllAverageDisplays)
                {
                    _augmenter.UnwrapAll();
                }
                else
                {
                    ReapplyAllWrapped(state);
                }

                if (invalidator != null)
                {
                    invalidator.Invalidate(0, 0, width, height);
                }
            }

            if (IsHidden)
                return;

            RunResetSummary summary = _calculator.GetSummary(
                state.Run,
                state.CurrentTimingMethod,
                Settings.CalculationMode,
                ResetChanceCalculator.DefaultWeight,
                Settings.RecentAttemptsCount);

            string nameText;
            string valueText;
            string[] altNames;
            BuildDisplayText(state, summary, out nameText, out valueText, out altNames);

            InternalComponent.InformationName = nameText;
            InternalComponent.AlternateNameText = altNames;
            InternalComponent.InformationValue = valueText;
            InternalComponent.DisplayTwoRows = Settings.Display2Rows;
            InternalComponent.LongestString = "Avg Reset (Run / Seg)";
            InternalComponent.Update(invalidator, state, width, height, mode);
        }

        private void ReapplyAllWrapped(LiveSplitState state)
        {
            if (state == null || state.Layout == null || state.Layout.LayoutComponents == null)
                return;

            IList<ILayoutComponent> list = state.Layout.LayoutComponents;
            for (int i = 0; i < list.Count; i++)
            {
                AugmentingComponentProxy proxy = list[i].Component as AugmentingComponentProxy;
                if (proxy != null && object.ReferenceEquals(proxy.Augmenter, _augmenter))
                {
                    _augmenter.AugmentComponent(proxy.InnerComponent, state);
                }
            }
        }

        private void BuildDisplayText(LiveSplitState state, RunResetSummary summary, out string nameText, out string valueText, out string[] altNames)
        {
            bool survival = Settings.ShowSurvivalRateInstead;
            string metricWord = survival ? "Survival" : "Reset";
            bool isRunning = (state.CurrentPhase == TimerPhase.Running || state.CurrentPhase == TimerPhase.Paused);
            int curIdx = state.CurrentSplitIndex;
            bool hasCurrentSeg = summary != null
                && summary.Segments != null
                && curIdx >= 0
                && curIdx < summary.Segments.Length;

            switch (Settings.DisplayMode)
            {
                case ComponentDisplayMode.WholeRunOnly:
                    nameText = "Run " + metricWord + " Chance";
                    altNames = survival ? AltRunSurvival : AltRunReset;
                    valueText = FormatTimeAndChance(
                        summary != null ? summary.WholeRunAverageTime : null,
                        summary != null ? summary.WholeRunResetChance : null);
                    break;

                case ComponentDisplayMode.CurrentSegmentOnly:
                    nameText = "Seg " + metricWord + " Chance";
                    altNames = survival ? AltSegSurvival : AltSegReset;
                    if (hasCurrentSeg)
                    {
                        SegmentResetStats seg = summary.Segments[curIdx];
                        valueText = FormatTimeAndChance(seg.AverageSegmentTime, seg.SegmentResetChance);
                    }
                    else
                    {
                        valueText = "-";
                    }
                    break;

                case ComponentDisplayMode.RemainingRunOnly:
                    nameText = "Rem " + metricWord + " Chance";
                    altNames = survival ? AltRemSurvival : AltRemReset;
                    if (isRunning && hasCurrentSeg)
                    {
                        valueText = FormatChanceOrDash(summary.Segments[curIdx].RemainingResetChance);
                    }
                    else
                    {
                        valueText = FormatChanceOrDash(summary != null ? summary.WholeRunResetChance : null);
                    }
                    break;

                case ComponentDisplayMode.WholeRunAndSegment:
                default:
                    if (isRunning && hasCurrentSeg)
                    {
                        nameText = "Avg " + metricWord + " (Run / Seg)";
                        altNames = survival ? AltBothRunSurvival : AltBothRunReset;
                        string runStr = FormatChanceOrDash(summary.WholeRunResetChance);
                        string segStr = FormatChanceOrDash(summary.Segments[curIdx].SegmentResetChance);
                        valueText = runStr + " / " + segStr;
                    }
                    else
                    {
                        nameText = "Average " + metricWord + " Chance";
                        altNames = survival ? AltAvgSurvival : AltAvgReset;
                        valueText = FormatTimeAndChance(
                            summary != null ? summary.WholeRunAverageTime : null,
                            summary != null ? summary.WholeRunResetChance : null);
                    }
                    break;
            }
        }

        private string FormatTimeAndChance(TimeSpan? time, double? resetChance)
        {
            string pct = Settings.FormatChance(resetChance, false);
            if (!Settings.ShowAverageTimeInComponent || !time.HasValue)
            {
                return pct ?? "-";
            }

            string formattedTime = _timeFormatter.Format(time);
            if (string.IsNullOrEmpty(formattedTime) || formattedTime == "-")
                return pct ?? "-";

            if (pct == null)
                return formattedTime + " (-)";

            return formattedTime + " (" + pct + ")";
        }

        private string FormatChanceOrDash(double? resetChance)
        {
            string pct = Settings.FormatChance(resetChance, false);
            return pct ?? "-";
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            Settings.SettingsChanged -= OnSettingsChanged;

            if (_state != null)
            {
                _state.OnSplit -= OnSplit;
                _state.OnReset -= OnReset;
                _state.RunManuallyModified -= OnRunDataChanged;
            }

            _augmenter.Dispose();
            InternalComponent.Dispose();
        }
    }
}
