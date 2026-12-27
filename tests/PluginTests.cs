using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Xml;
using LiveSplit.Model;
using LiveSplit.Model.Comparisons;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using LiveSplit.UI.LayoutSavers;

namespace LiveSplit.AverageResetChance.Tests
{
    internal sealed class TestInvalidator : IInvalidator
    {
        public int InvalidateCount;
        public System.Drawing.Drawing2D.Matrix Transform { get; set; }

        public TestInvalidator()
        {
            Transform = new System.Drawing.Drawing2D.Matrix();
        }

        public void Invalidate(float x, float y, float width, float height)
        {
            InvalidateCount++;
        }

        public void Restart()
        {
        }
    }

    internal static class Program
    {
        private static string _lsDir;
        private static string _compDir;
        private static string _pluginDll;
        private static int _passed;
        private static int _failed;
        private static bool _inResolve;

        [STAThread]
        private static int Main(string[] args)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            // bin\Test -> repo root
            string repoRoot = Path.GetFullPath(Path.Combine(baseDir, @"..\.."));
            _lsDir = Path.Combine(repoRoot, @"tools\LiveSplit");
            _compDir = Path.Combine(_lsDir, "Components");
            _pluginDll = Path.Combine(repoRoot, @"bin\Release\LiveSplit.AverageResetChance.dll");

            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;

            RunTest("FactoryDiscovery", TestFactoryDiscovery);
            RunTest("Math_AllTime_Weighted_RecentN_Skipped_NegativeId", TestMathCore);
            RunTest("Math_EmptyRun", TestEmptyRun);
            RunTest("Math_AllResetOnSplit0", TestAllResetOnSplit0);
            RunTest("Math_SingleSegment", TestSingleSegment);
            RunTest("Math_TelescopingProperty", TestTelescopingProperty);
            RunTest("Math_GameTimeCompletion", TestGameTimeCompletion);
            RunTest("Settings_XmlRoundTrip_And_UI", TestSettingsRoundTripAndUi);
            RunTest("Integration_PluginBeforeSplits_And_AllComponents", delegate { TestFullIntegration(true, Path.Combine(baseDir, "preview_before.png")); });
            RunTest("Integration_PluginAfterSplits_And_MultiColumn", delegate { TestFullIntegration(false, Path.Combine(baseDir, "preview_after.png")); });
            RunTest("Integration_HiddenOverlayOnly", TestHiddenOverlayOnly);
            RunTest("Integration_XmlLayoutSaverCompatibility", TestXmlLayoutSaver);
            RunTest("Integration_ToggleOffAndDisposeUnwrap", TestToggleOffAndDispose);
            RunTest("Integration_Subsplits_HeaderAndSubsplits", delegate { TestSubsplitsIntegration(Path.Combine(baseDir, "preview_subsplits.png")); });
            RunTest("Performance_NoRepaintStorm_FastSettingsHash_And_ASLCoexistence", TestPerformanceAndAsl);
            RunTest("Performance_RunningSubsplits642Attempts_MatchesStockSpeed", TestRunningSubsplitsPerf);

            Console.WriteLine();
            Console.WriteLine("TOTAL: {0} passed, {1} failed", _passed, _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs e)
        {
            if (_inResolve)
                return null;
            _inResolve = true;
            try
            {
                string name = new AssemblyName(e.Name).Name;
                if (name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
                    return null;
                string p1 = Path.Combine(_lsDir, name + ".dll");
                if (File.Exists(p1)) return Assembly.LoadFrom(p1);
                string p2 = Path.Combine(_compDir, name + ".dll");
                if (File.Exists(p2)) return Assembly.LoadFrom(p2);
                string p3 = Path.Combine(Path.GetDirectoryName(_pluginDll), name + ".dll");
                if (File.Exists(p3)) return Assembly.LoadFrom(p3);
                return null;
            }
            finally
            {
                _inResolve = false;
            }
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + ": " + ex.Message);
                Console.WriteLine(ex.StackTrace);
            }
        }

        private static void AssertTrue(bool cond, string msg)
        {
            if (!cond)
                throw new Exception("Assertion failed: " + msg);
        }

        private static void AssertNear(double? actual, double expected, double tol, string msg)
        {
            if (!actual.HasValue)
                throw new Exception(string.Format("Assertion failed: {0} (expected {1:F6}, got null)", msg, expected));
            if (Math.Abs(actual.Value - expected) > tol)
                throw new Exception(string.Format("Assertion failed: {0} (expected {1:F6}, got {2:F6})", msg, expected, actual.Value));
        }

        private static void AssertNull(double? actual, string msg)
        {
            if (actual.HasValue)
                throw new Exception(string.Format("Assertion failed: {0} (expected null, got {1:F6})", msg, actual.Value));
        }

        private static void AssertEqual(string actual, string expected, string msg)
        {
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                throw new Exception(string.Format("Assertion failed: {0} (expected \"{1}\", got \"{2}\")", msg, expected, actual));
        }

        private static Time RT(double seconds)
        {
            Time t = default(Time);
            t.RealTime = TimeSpan.FromSeconds(seconds);
            return t;
        }

        private static Time GT(double seconds)
        {
            Time t = default(Time);
            t.GameTime = TimeSpan.FromSeconds(seconds);
            return t;
        }

        private static Run BuildSampleRun()
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            run.GameName = "Test Game";
            run.CategoryName = "Any%";
            run.AddSegment("Intro");
            run.AddSegment("Boss 1");
            run.AddSegment("Boss 2");
            run.AddSegment("Final");

            // Negative/zero historical entries (MUST be ignored!)
            run[0].SegmentHistory.Add(0, RT(999));
            run[0].SegmentHistory.Add(-1, RT(888));

            // 6 actual attempts:
            // Attempt 1: Completed (30, 40, 50, 60 -> total 180)
            AddAttempt(run, 1, RT(180));
            run[0].SegmentHistory.Add(1, RT(30));
            run[1].SegmentHistory.Add(1, RT(40));
            run[2].SegmentHistory.Add(1, RT(50));
            run[3].SegmentHistory.Add(1, RT(60));

            // Attempt 2: Reset on split 0 (no segment history!)
            AddAttempt(run, 2, default(Time));

            // Attempt 3: Completed WITH skipped split 1 (Time.Empty at index 1 MUST NOT count as reset on split 1!)
            AddAttempt(run, 3, RT(175));
            run[0].SegmentHistory.Add(3, RT(28));
            run[1].SegmentHistory.Add(3, default(Time));
            run[2].SegmentHistory.Add(3, RT(87));
            run[3].SegmentHistory.Add(3, RT(60));

            // Attempt 4: Reset on split 1 (recorded split 0 only)
            AddAttempt(run, 4, default(Time));
            run[0].SegmentHistory.Add(4, RT(32));

            // Attempt 5: Reset on split 3 (recorded splits 0, 1, 2)
            AddAttempt(run, 5, default(Time));
            run[0].SegmentHistory.Add(5, RT(29));
            run[1].SegmentHistory.Add(5, RT(41));
            run[2].SegmentHistory.Add(5, RT(52));

            // Attempt 6: Completed (25, 38, 49, 58 -> total 170)
            AddAttempt(run, 6, RT(170));
            run[0].SegmentHistory.Add(6, RT(25));
            run[1].SegmentHistory.Add(6, RT(38));
            run[2].SegmentHistory.Add(6, RT(49));
            run[3].SegmentHistory.Add(6, RT(58));

            run.AttemptCount = 6;

            // Populate Average Segments comparison using LiveSplit's real generator.
            AverageSegmentsComparisonGenerator avgGen = new AverageSegmentsComparisonGenerator(run);
            avgGen.Generate(TimingMethod.RealTime);
            // Also populate PB and BestSegmentTime so switching away from Average & PossibleTimeSave work cleanly.
            run[0].PersonalBestSplitTime = RT(25);
            run[1].PersonalBestSplitTime = RT(63);
            run[2].PersonalBestSplitTime = RT(112);
            run[3].PersonalBestSplitTime = RT(170);
            run[0].BestSegmentTime = RT(25);
            run[1].BestSegmentTime = RT(36);
            run[2].BestSegmentTime = RT(47);
            run[3].BestSegmentTime = RT(55);

            return run;
        }

        private static void AddAttempt(Run run, int id, Time time)
        {
            run.AttemptHistory.Add(new Attempt(id, time, null, null, null));
        }

        private static void TestFactoryDiscovery()
        {
            Assembly asm = Assembly.LoadFrom(_pluginDll);
            ComponentFactoryAttribute attr = (ComponentFactoryAttribute)asm.GetCustomAttributes(typeof(ComponentFactoryAttribute), false).FirstOrDefault();
            AssertTrue(attr != null, "Missing [ComponentFactory] attribute");
            IComponentFactory factory = (IComponentFactory)Activator.CreateInstance(attr.ComponentFactoryClassType);
            AssertEqual(factory.ComponentName, "Average Reset Chance", "Factory ComponentName");
            AssertTrue(!string.IsNullOrEmpty(factory.Description), "Factory Description empty");
            AssertTrue(factory.Category == ComponentCategory.Information, "Factory Category should be Information");
            AssertTrue(factory.Version.Major == 1, "Factory Version major should be 1");

            Run run = BuildSampleRun();
            LiveSplitState state = new LiveSplitState(run, null, new Layout(), null, null);
            IComponent comp = factory.Create(state);
            AssertTrue(comp != null, "Create returned null");
            comp.Dispose();
        }

        private static void TestMathCore()
        {
            Run run = BuildSampleRun();

            // AllTime:
            // Attempts: 1(C), 2(R0), 3(C, skip1), 4(R1), 5(R3), 6(C)
            // Seg 0: entered=6 (1,2,3,4,5,6), reset=1 (2) -> 1/6
            // Seg 1: entered=5 (1,3,4,5,6),   reset=1 (4) -> 1/5
            // Seg 2: entered=4 (1,3,5,6),     reset=0     -> 0/4
            // Seg 3: entered=4 (1,3,5,6),     reset=1 (5) -> 1/4
            // Completed: 3/6 -> whole-run reset = 0.5
            RunResetSummary all = ResetChanceCalculator.ComputeSummary(run, TimingMethod.RealTime, ResetCalculationMode.AllTime, 0.75, 20);
            AssertTrue(all.TotalAttempts == 6, "TotalAttempts == 6");
            AssertTrue(all.CompletedRuns == 3, "CompletedRuns == 3");
            AssertNear(all.WholeRunResetChance, 0.5, 1e-6, "AllTime whole-run reset");
            AssertNear(all.Segments[0].SegmentResetChance, 1.0 / 6.0, 1e-6, "AllTime seg0");
            AssertNear(all.Segments[1].SegmentResetChance, 1.0 / 5.0, 1e-6, "AllTime seg1 (skip not reset!)");
            AssertNear(all.Segments[2].SegmentResetChance, 0.0, 1e-6, "AllTime seg2");
            AssertNear(all.Segments[3].SegmentResetChance, 1.0 / 4.0, 1e-6, "AllTime seg3");
            AssertNear(all.Segments[0].CumulativeResetChance, 1.0 / 6.0, 1e-6, "AllTime cum0");
            AssertNear(all.Segments[1].CumulativeResetChance, 1.0 - (5.0 / 6.0) * (4.0 / 5.0), 1e-6, "AllTime cum1");
            AssertNear(all.Segments[3].CumulativeResetChance, 0.5, 1e-6, "AllTime cum3 == 0.5");
            AssertNear(all.Segments[3].RemainingResetChance, 0.25, 1e-6, "AllTime rem3 == 0.25");
            AssertTrue(all.WholeRunAverageTime.HasValue, "WholeRunAverageTime populated");

            // Weighted (w = 0.75), descending id order:
            // Seg 0 entering ids: 6(ok,1), 5(ok,0.75), 4(ok,0.5625), 3(ok,0.421875), 2(RST,0.31640625), 1(ok,0.2373046875)
            double w = 0.75;
            double expSeg0 = Math.Pow(w, 4) / (1 + w + w * w + Math.Pow(w, 3) + Math.Pow(w, 4) + Math.Pow(w, 5));
            // Seg 1 entering ids: 6(ok,1), 5(ok,w), 4(RST,w^2), 3(ok,w^3), 1(ok,w^4)
            double expSeg1 = (w * w) / (1 + w + w * w + Math.Pow(w, 3) + Math.Pow(w, 4));
            // Seg 2 entering ids: 6,5,3,1 -> all ok -> 0
            // Seg 3 entering ids: 6(ok,1), 5(RST,w), 3(ok,w^2), 1(ok,w^3)
            double expSeg3 = w / (1 + w + w * w + Math.Pow(w, 3));
            double expWholeW = 1.0 - (1 - expSeg0) * (1 - expSeg1) * (1 - 0.0) * (1 - expSeg3);

            RunResetSummary wt = ResetChanceCalculator.ComputeSummary(run, TimingMethod.RealTime, ResetCalculationMode.Weighted, 0.75, 20);
            AssertNear(wt.Segments[0].SegmentResetChance, expSeg0, 1e-6, "Weighted seg0");
            AssertNear(wt.Segments[1].SegmentResetChance, expSeg1, 1e-6, "Weighted seg1");
            AssertNear(wt.Segments[2].SegmentResetChance, 0.0, 1e-6, "Weighted seg2");
            AssertNear(wt.Segments[3].SegmentResetChance, expSeg3, 1e-6, "Weighted seg3");
            AssertNear(wt.WholeRunResetChance, expWholeW, 1e-6, "Weighted whole-run");

            // RecentN (N = 3):
            // Seg 0 last 3: 6(ok), 5(ok), 4(ok) -> 0/3
            // Seg 1 last 3: 6(ok), 5(ok), 4(RST) -> 1/3
            // Seg 2 last 3: 6(ok), 5(ok), 3(ok) -> 0/3
            // Seg 3 last 3: 6(ok), 5(RST), 3(ok) -> 1/3
            RunResetSummary rec = ResetChanceCalculator.ComputeSummary(run, TimingMethod.RealTime, ResetCalculationMode.RecentN, 0.75, 3);
            AssertNear(rec.Segments[0].SegmentResetChance, 0.0, 1e-6, "Recent3 seg0");
            AssertNear(rec.Segments[1].SegmentResetChance, 1.0 / 3.0, 1e-6, "Recent3 seg1");
            AssertNear(rec.Segments[2].SegmentResetChance, 0.0, 1e-6, "Recent3 seg2");
            AssertNear(rec.Segments[3].SegmentResetChance, 1.0 / 3.0, 1e-6, "Recent3 seg3");
            AssertNear(rec.WholeRunResetChance, 1.0 - (2.0 / 3.0) * (2.0 / 3.0), 1e-6, "Recent3 whole-run");
        }

        private static void TestEmptyRun()
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            run.AddSegment("A");
            run.AddSegment("B");
            RunResetSummary s = ResetChanceCalculator.ComputeSummary(run, TimingMethod.RealTime, ResetCalculationMode.Weighted, 0.75, 20);
            AssertTrue(s.TotalAttempts == 0, "TotalAttempts == 0");
            AssertNull(s.WholeRunResetChance, "Empty whole-run reset is null");
            AssertNull(s.Segments[0].SegmentResetChance, "Empty seg0 is null");
            AssertNull(s.Segments[0].CumulativeResetChance, "Empty cum0 is null");

            LiveSplitState state = new LiveSplitState(run, null, new Layout(), null, null);
            AverageResetChanceComponent comp = new AverageResetChanceComponent(state);
            comp.Update(new TestInvalidator(), state, 300, 30, LayoutMode.Vertical);
            comp.Dispose();
        }

        private static void TestAllResetOnSplit0()
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            run.AddSegment("A");
            run.AddSegment("B");
            run.AddSegment("C");
            AddAttempt(run, 1, default(Time));
            AddAttempt(run, 2, default(Time));
            AddAttempt(run, 3, default(Time));
            run.AttemptCount = 3;

            RunResetSummary s = ResetChanceCalculator.ComputeSummary(run, TimingMethod.RealTime, ResetCalculationMode.Weighted, 0.75, 20);
            AssertNear(s.Segments[0].SegmentResetChance, 1.0, 1e-9, "AllReset seg0 == 1.0");
            AssertNull(s.Segments[1].SegmentResetChance, "AllReset seg1 == null (never entered)");
            AssertNear(s.Segments[1].CumulativeResetChance, 1.0, 1e-9, "AllReset cum1 == 1.0");
            AssertNear(s.Segments[2].CumulativeResetChance, 1.0, 1e-9, "AllReset cum2 == 1.0");
            AssertNear(s.WholeRunResetChance, 1.0, 1e-9, "AllReset whole-run == 1.0");
        }

        private static void TestSingleSegment()
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            run.AddSegment("Only");
            AddAttempt(run, 1, RT(10));
            run[0].SegmentHistory.Add(1, RT(10));
            AddAttempt(run, 2, default(Time));
            run.AttemptCount = 2;

            RunResetSummary s = ResetChanceCalculator.ComputeSummary(run, TimingMethod.RealTime, ResetCalculationMode.AllTime, 0.75, 20);
            AssertNear(s.Segments[0].SegmentResetChance, 0.5, 1e-9, "SingleSeg seg0 == 0.5");
            AssertNear(s.Segments[0].CumulativeResetChance, 0.5, 1e-9, "SingleSeg cum0 == 0.5");
            AssertNear(s.Segments[0].RemainingResetChance, 0.5, 1e-9, "SingleSeg rem0 == 0.5");
            AssertNear(s.WholeRunResetChance, 0.5, 1e-9, "SingleSeg whole == 0.5");
        }

        private static void TestTelescopingProperty()
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            for (int i = 0; i < 6; i++) run.AddSegment("S" + i);
            Random rng = new Random(42);
            int total = 100;
            int completed = 0;
            for (int a = 1; a <= total; a++)
            {
                int stop = rng.Next(0, 8); // 0..5 reset at stop, >=6 completed
                if (stop >= 6)
                {
                    AddAttempt(run, a, RT(100 + a));
                    for (int s = 0; s < 6; s++) run[s].SegmentHistory.Add(a, RT(15 + s));
                    completed++;
                }
                else
                {
                    AddAttempt(run, a, default(Time));
                    for (int s = 0; s < stop; s++) run[s].SegmentHistory.Add(a, RT(15 + s));
                }
            }
            run.AttemptCount = total;

            RunResetSummary all = ResetChanceCalculator.ComputeSummary(run, TimingMethod.RealTime, ResetCalculationMode.AllTime, 0.75, 20);
            double surv = 1.0;
            for (int s = 0; s < 6; s++) surv *= (1.0 - all.Segments[s].SegmentResetChance.Value);
            double fromProd = 1.0 - surv;
            double fromCounts = 1.0 - ((double)completed / (double)total);
            AssertNear(fromProd, fromCounts, 1e-9, "Telescoping product matches 1 - completed/total");
            AssertNear(all.WholeRunResetChance, fromCounts, 1e-9, "WholeRun matches 1 - completed/total");
        }

        private static void TestGameTimeCompletion()
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            run.AddSegment("A");
            run.AddSegment("B");
            AddAttempt(run, 1, GT(50));
            run[0].SegmentHistory.Add(1, GT(20));
            run[1].SegmentHistory.Add(1, GT(30));
            AddAttempt(run, 2, default(Time));
            run[0].SegmentHistory.Add(2, GT(22));
            run.AttemptCount = 2;

            RunResetSummary s = ResetChanceCalculator.ComputeSummary(run, TimingMethod.GameTime, ResetCalculationMode.AllTime, 0.75, 20);
            AssertTrue(s.CompletedRuns == 1, "GameTime CompletedRuns == 1");
            AssertNear(s.WholeRunResetChance, 0.5, 1e-9, "GameTime WholeRun == 0.5");
        }

        private static void TestSettingsRoundTripAndUi()
        {
            AverageResetChanceSettings s1 = new AverageResetChanceSettings();
            s1.CalculationMode = ResetCalculationMode.RecentN;
            s1.RecentAttemptsCount = 37;
            s1.DisplayMode = ComponentDisplayMode.RemainingRunOnly;
            s1.AugmentAllAverageDisplays = false;
            s1.SplitsColumnMode = SplitsResetColumnMode.AutoByColumnType;
            s1.ShowSurvivalRateInstead = true;
            s1.DecimalPlaces = 2;
            s1.ShowAverageTimeInComponent = false;
            s1.Display2Rows = true;
            s1.UseCompactBadge = false;

            XmlDocument doc = new XmlDocument();
            XmlNode node = s1.GetSettings(doc);

            AverageResetChanceSettings s2 = new AverageResetChanceSettings();
            s2.SetSettings(node);

            AssertTrue(s2.CalculationMode == ResetCalculationMode.RecentN, "RoundTrip CalculationMode");
            AssertTrue(s2.RecentAttemptsCount == 37, "RoundTrip RecentAttemptsCount");
            AssertTrue(s2.DisplayMode == ComponentDisplayMode.RemainingRunOnly, "RoundTrip DisplayMode");
            AssertTrue(s2.AugmentAllAverageDisplays == false, "RoundTrip AugmentAllAverageDisplays");
            AssertTrue(s2.SplitsColumnMode == SplitsResetColumnMode.AutoByColumnType, "RoundTrip SplitsColumnMode");
            AssertTrue(s2.ShowSurvivalRateInstead == true, "RoundTrip ShowSurvivalRateInstead");
            AssertTrue(s2.DecimalPlaces == 2, "RoundTrip DecimalPlaces");
            AssertTrue(s2.ShowAverageTimeInComponent == false, "RoundTrip ShowAverageTimeInComponent");
            AssertTrue(s2.Display2Rows == true, "RoundTrip Display2Rows");
            AssertTrue(s2.UseCompactBadge == false, "RoundTrip UseCompactBadge");

            // Check survival formatting: reset=0.25 -> survival=75.00% fin
            AssertEqual(s2.FormatBadge(0.25), " (75.00% fin)", "FormatBadge survival non-compact 2dp");

            // Force WinForms handle/layout without displaying
            s2.CreateControl();
            AssertTrue(s2.Controls.Count > 0, "Settings UI has child controls");
            s2.Dispose();
            s1.Dispose();
        }

        private static IComponent LoadRealComponent(string dllFileName, LiveSplitState state)
        {
            string fullPath = Path.Combine(_compDir, dllFileName);
            Assembly asm = Assembly.LoadFrom(fullPath);
            ComponentFactoryAttribute attr = (ComponentFactoryAttribute)asm.GetCustomAttributes(typeof(ComponentFactoryAttribute), false).First();
            IComponentFactory factory = (IComponentFactory)Activator.CreateInstance(attr.ComponentFactoryClassType);
            return factory.Create(state);
        }

        private static void TestFullIntegration(bool pluginBeforeSplits, string previewPngPath)
        {
            Run run = BuildSampleRun();
            Layout layout = new Layout();
            layout.Settings = new LiveSplit.Options.SettingsFactories.StandardLayoutSettingsFactory().Create();
            LiveSplitState state = new LiveSplitState(run, null, layout, null, null);
            state.LayoutSettings = layout.Settings;
            state.CurrentComparison = AverageSegmentsComparisonGenerator.ComparisonName;
            state.CurrentTimingMethod = TimingMethod.RealTime;
            state.CurrentPhase = TimerPhase.NotRunning;

            IComponent splits = LoadRealComponent("LiveSplit.Splits.dll", state);
            IComponent curComp = LoadRealComponent("LiveSplit.CurrentComparison.dll", state);
            IComponent runPred = LoadRealComponent("LiveSplit.RunPrediction.dll", state);
            IComponent delta = LoadRealComponent("LiveSplit.Delta.dll", state);
            IComponent prevSeg = LoadRealComponent("LiveSplit.PreviousSegment.dll", state);
            IComponent possSave = LoadRealComponent("LiveSplit.PossibleTimeSave.dll", state);
            IComponent compTime = LoadRealComponent("LiveSplit.ComparisonTime.dll", state);
            IComponent detTimer = LoadRealComponent("LiveSplit.DetailedTimer.dll", state);

            // Configure DetailedTimer to show Average Segments in Comparison 1 and Comparison 2
            SetProp(GetProp(detTimer, "Settings"), "Comparison", AverageSegmentsComparisonGenerator.ComparisonName);
            SetProp(GetProp(detTimer, "Settings"), "Comparison2", AverageSegmentsComparisonGenerator.ComparisonName);
            SetProp(GetProp(detTimer, "Settings"), "HideComparison", false);

            // On the "after" test, add a multi-column Splits layout where column 0 is pinned to Average Segments
            // and column 1 follows Current Comparison (testing both pinned and dynamic + multi-column padding!)
            if (!pluginBeforeSplits)
            {
                object splitsSettings = GetProp(splits, "Settings");
                IList cols = GetProp(splitsSettings, "ColumnsList") as IList;
                if (cols != null && cols.Count >= 2)
                {
                    SetProp(cols[0], "Comparison", AverageSegmentsComparisonGenerator.ComparisonName);
                    SetProp(cols[0], "Type", "SegmentTime");
                    SetProp(cols[1], "Comparison", "Current Comparison");
                    SetProp(cols[1], "Type", "SplitTime");
                }
            }

            AverageResetChanceComponent plugin = new AverageResetChanceComponent(state);
            plugin.Settings.CalculationMode = ResetCalculationMode.AllTime;

            if (pluginBeforeSplits)
                layout.LayoutComponents.Add(new LayoutComponent("plugin.dll", plugin));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Splits.dll", splits));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.CurrentComparison.dll", curComp));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.RunPrediction.dll", runPred));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Delta.dll", delta));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.PreviousSegment.dll", prevSeg));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.PossibleTimeSave.dll", possSave));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.ComparisonTime.dll", compTime));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.DetailedTimer.dll", detTimer));
            if (!pluginBeforeSplits)
                layout.LayoutComponents.Add(new LayoutComponent("plugin.dll", plugin));

            TestInvalidator inv = new TestInvalidator();
            float width = 420f;

            // Simulate LiveSplit's real Update -> DrawVertical loop so SplitsComponent.Prepare()
            // initializes SplitComponents on frame 1 and subsequent frames populate & augment rows.
            using (Bitmap warmupBmp = new Bitmap((int)width, 650))
            using (Graphics wg = Graphics.FromImage(warmupBmp))
            {
                for (int frame = 0; frame < 3; frame++)
                {
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                    {
                        lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);
                    }
                    float wy = 0;
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                    {
                        System.Drawing.Drawing2D.GraphicsState gs = wg.Save();
                        wg.TranslateTransform(0, wy);
                        Region clip = new Region();
                        clip.MakeInfinite();
                        lc.Component.DrawVertical(wg, state, width, clip);
                        clip.Dispose();
                        wg.Restore(gs);
                        wy += lc.Component.VerticalHeight;
                    }
                }
            }

            // 10 consecutive Update ticks to verify idempotency (no duplicate badges).
            for (int tick = 0; tick < 10; tick++)
            {
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                {
                    lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);
                }
            }

            // Simulate running on split 1 so Delta / PreviousSegment / PossibleTimeSave / DetailedTimer all have values!
            state.CurrentPhase = TimerPhase.Running;
            state.CurrentSplitIndex = 1;
            state.AttemptStarted = new AtomicDateTime(DateTime.UtcNow - TimeSpan.FromSeconds(45), true);
            run[0].SplitTime = RT(28);
            for (int tick = 0; tick < 5; tick++)
            {
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                {
                    lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);
                }
            }

            // Render vertical to bitmap & save preview PNG
            using (Bitmap bmp = new Bitmap((int)width, 650))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(20, 20, 25));
                float y = 0;
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                {
                    System.Drawing.Drawing2D.GraphicsState gs = g.Save();
                    g.TranslateTransform(0, y);
                    // Pass an infinite clip region just like LiveSplit's initial render pass
                    Region clip = new Region();
                    clip.MakeInfinite();
                    lc.Component.DrawVertical(g, state, width, clip);
                    clip.Dispose();
                    g.Restore(gs);
                    y += lc.Component.VerticalHeight;
                }
                bmp.Save(previewPngPath, ImageFormat.Png);
            }

            // Assert badges appear and are NOT duplicated!
            AssertBadgePresent(GetValueLabelText(curComp), "50.0%", "CurrentComparison");
            AssertBadgePresent(GetValueLabelText(runPred), "%", "RunPrediction");
            AssertBadgePresent(GetValueLabelText(delta), "20.0%", "Delta");
            AssertBadgePresent(GetValueLabelText(prevSeg), "16.7%", "PreviousSegment");
            AssertBadgePresent(GetValueLabelText(possSave), "20.0%", "PossibleTimeSave");
            AssertBadgePresent(GetValueLabelText(compTime), "50.0%", "ComparisonTime");

            SimpleLabel dtSeg = GetProp(detTimer, "SegmentTime") as SimpleLabel;
            SimpleLabel dtBest = GetProp(detTimer, "BestSegmentTime") as SimpleLabel;
            Console.WriteLine("  [DEBUG] DetailedTimer: LabelSeg=\"{0}\" SegTime=\"{1}\" (X={2:F1} W={3:F1} AW={4:F1}) LabelBest=\"{5}\" BestTime=\"{6}\"",
                ((SimpleLabel)GetProp(detTimer, "LabelSegment")).Text,
                dtSeg != null ? dtSeg.Text : "",
                dtSeg != null ? dtSeg.X : 0,
                dtSeg != null ? dtSeg.Width : 0,
                dtSeg != null ? dtSeg.ActualWidth : 0,
                ((SimpleLabel)GetProp(detTimer, "LabelBest")).Text,
                dtBest != null ? dtBest.Text : "");
            AssertBadgePresent(dtSeg != null ? dtSeg.Text : "", "20.0%", "DetailedTimer.SegmentTime");

            // Check SplitsComponent row labels & vertical layout geometry (zero truncation, zero overlap)
            IList splitRows = GetProp(splits, "SplitComponents") as IList;
            AssertTrue(splitRows != null && splitRows.Count > 0, "Splits rows present");
            int badgedRows = 0;
            float col0LeftWhenPresent = -1f;
            for (int r = 0; r < splitRows.Count; r++)
            {
                object row = splitRows[r];
                ISegment seg = GetProp(row, "Split") as ISegment;
                if (seg == null) continue;
                SimpleLabel nameLbl = GetProp(row, "NameLabel") as SimpleLabel;
                IList labels = GetProp(row, "LabelsList") as IList;
                string dbg = string.Format("  [DEBUG] Split[{0}] name=\"{1}\" (X={2:F1} W={3:F1})", r, nameLbl != null ? nameLbl.Text : "", nameLbl != null ? nameLbl.X : 0, nameLbl != null ? nameLbl.Width : 0);
                SimpleLabel prevNonEmpty = null;
                SimpleLabel leftmostNonEmpty = null;
                for (int c = 0; c < labels.Count; c++)
                {
                    SimpleLabel lbl = labels[c] as SimpleLabel;
                    if (lbl != null)
                        dbg += string.Format(" | col{0}=\"{1}\" (X={2:F1} W={3:F1} AW={4:F1} left={5:F1})", c, lbl.Text, lbl.X, lbl.Width, lbl.ActualWidth, lbl.X + lbl.Width - lbl.ActualWidth);
                    if (lbl != null && !string.IsNullOrEmpty(lbl.Text))
                    {
                        if (c == 0 && col0LeftWhenPresent < 0f)
                            col0LeftWhenPresent = lbl.X;
                        AssertTrue(lbl.Width >= lbl.ActualWidth - 0.5f,
                            string.Format("Splits row {0} col {1} truncated: Width={2:F1} < ActualWidth={3:F1} text=\"{4}\"", r, c, lbl.Width, lbl.ActualWidth, lbl.Text));
                        if (leftmostNonEmpty == null)
                            leftmostNonEmpty = lbl;
                        if (prevNonEmpty != null)
                        {
                            AssertTrue(prevNonEmpty.X + prevNonEmpty.Width <= lbl.X + 0.5f,
                                string.Format("Splits row {0} overlap between col {1} (right={2:F1}) and col {3} (left={4:F1})", r, c - 1, prevNonEmpty.X + prevNonEmpty.Width, c, lbl.X));
                        }
                        prevNonEmpty = lbl;
                    }
                    if (lbl != null && lbl.Text != null && lbl.Text.Contains("%"))
                    {
                        if (pluginBeforeSplits && c == 0)
                            throw new Exception("Delta col0 should NOT duplicate % badge when SplitTime col1 shows Average: " + lbl.Text);
                        badgedRows++;
                        int pctCount = lbl.Text.Split('%').Length - 1;
                        AssertTrue(pctCount == 1, "Duplicate badge detected in Splits row: " + lbl.Text);
                    }
                }
                if (nameLbl != null && leftmostNonEmpty != null)
                {
                    AssertTrue(nameLbl.X + nameLbl.Width <= leftmostNonEmpty.X + 0.5f,
                        string.Format("Splits row {0} NameLabel (right={1:F1}) overlaps column (left={2:F1})", r, nameLbl.X + nameLbl.Width, leftmostNonEmpty.X));
                    // On rows with empty Delta col0, verify NameLabel expands past col0's occupied position!
                    if (pluginBeforeSplits && labels.Count >= 2 && string.IsNullOrEmpty(((SimpleLabel)labels[0]).Text) && col0LeftWhenPresent > 0f)
                    {
                        AssertTrue(nameLbl.X + nameLbl.Width > col0LeftWhenPresent + 1f,
                            string.Format("Splits row {0} NameLabel did not reclaim empty Delta column space (right={1:F1}, col0Left={2:F1})", r, nameLbl.X + nameLbl.Width, col0LeftWhenPresent));
                    }
                }
                Console.WriteLine(dbg);
            }
            AssertTrue(badgedRows >= 4, "Expected at least 4 badged Splits labels, got " + badgedRows);

            // Also verify DrawHorizontal doesn't throw (after checking vertical layout bounds)
            using (Bitmap hbmp = new Bitmap(800, 120))
            using (Graphics g = Graphics.FromImage(hbmp))
            {
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                {
                    lc.Component.DrawHorizontal(g, state, 60f, new Region(new RectangleF(0, 0, Math.Max(1, lc.Component.HorizontalWidth), 60f)));
                }
            }

            // Switch CurrentComparison to Personal Best -> comparison-following components must lose badges!
            state.CurrentComparison = Run.PersonalBestComparisonName;
            for (int tick = 0; tick < 3; tick++)
            {
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                {
                    lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);
                }
            }

            AssertTrue(!GetValueLabelText(curComp).Contains("%"), "CurrentComparison should remove badge on PB: " + GetValueLabelText(curComp));
            AssertTrue(!GetValueLabelText(runPred).Contains("%"), "RunPrediction should remove badge on PB: " + GetValueLabelText(runPred));
            AssertTrue(!GetValueLabelText(delta).Contains("%"), "Delta should remove badge on PB: " + GetValueLabelText(delta));

            if (!pluginBeforeSplits)
            {
                // Column 0 was explicitly pinned to Average Segments -> MUST STILL have badges!
                int pinnedBadges = 0;
                for (int r = 0; r < splitRows.Count; r++)
                {
                    object row = splitRows[r];
                    if (GetProp(row, "Split") == null) continue;
                    IList labels = GetProp(row, "LabelsList") as IList;
                    if (labels.Count > 0 && ((SimpleLabel)labels[0]).Text.Contains("%"))
                        pinnedBadges++;
                }
                AssertTrue(pinnedBadges >= 4, "Pinned Average column should keep badges on PB, got " + pinnedBadges);
            }

            // Clean up & verify unwrap
            plugin.Dispose();
            foreach (ILayoutComponent lc in layout.LayoutComponents)
            {
                AssertTrue(!(lc.Component is AugmentingComponentProxy), "Component still wrapped after Dispose: " + lc.Path);
            }
            foreach (ILayoutComponent lc in layout.LayoutComponents)
            {
                if (!object.ReferenceEquals(lc.Component, plugin))
                    lc.Component.Dispose();
            }
        }

        private static void TestHiddenOverlayOnly()
        {
            Run run = BuildSampleRun();
            Layout layout = new Layout();
            layout.Settings = new LiveSplit.Options.SettingsFactories.StandardLayoutSettingsFactory().Create();
            LiveSplitState state = new LiveSplitState(run, null, layout, null, null);
            state.LayoutSettings = layout.Settings;
            state.CurrentComparison = AverageSegmentsComparisonGenerator.ComparisonName;

            IComponent curComp = LoadRealComponent("LiveSplit.CurrentComparison.dll", state);
            AverageResetChanceComponent plugin = new AverageResetChanceComponent(state);
            plugin.Settings.CalculationMode = ResetCalculationMode.AllTime;
            plugin.Settings.DisplayMode = ComponentDisplayMode.HiddenOverlayOnly;

            layout.LayoutComponents.Add(new LayoutComponent("plugin.dll", plugin));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.CurrentComparison.dll", curComp));

            AssertTrue(plugin.VerticalHeight == 0f, "Hidden VerticalHeight == 0");
            AssertTrue(plugin.HorizontalWidth == 0f, "Hidden HorizontalWidth == 0");
            AssertTrue(plugin.MinimumHeight == 0f, "Hidden MinimumHeight == 0");
            AssertTrue(plugin.MinimumWidth == 0f, "Hidden MinimumWidth == 0");

            TestInvalidator inv = new TestInvalidator();
            for (int i = 0; i < 3; i++)
            {
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                    lc.Component.Update(inv, state, 300, lc.Component.VerticalHeight, LayoutMode.Vertical);
            }

            AssertBadgePresent(GetValueLabelText(curComp), "50.0%", "Hidden mode still augments CurrentComparison");
            plugin.Dispose();
            curComp.Dispose();
        }

        private static void TestXmlLayoutSaver()
        {
            Run run = BuildSampleRun();
            Layout layout = new Layout();
            layout.Settings = new LiveSplit.Options.SettingsFactories.StandardLayoutSettingsFactory().Create();
            LiveSplitState state = new LiveSplitState(run, null, layout, null, null);
            state.LayoutSettings = layout.Settings;
            state.CurrentComparison = AverageSegmentsComparisonGenerator.ComparisonName;

            IComponent curComp = LoadRealComponent("LiveSplit.CurrentComparison.dll", state);
            AverageResetChanceComponent plugin = new AverageResetChanceComponent(state);
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.AverageResetChance.dll", plugin));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.CurrentComparison.dll", curComp));

            TestInvalidator inv = new TestInvalidator();
            foreach (ILayoutComponent lc in layout.LayoutComponents)
                lc.Component.Update(inv, state, 300, lc.Component.VerticalHeight, LayoutMode.Vertical);

            XMLLayoutSaver saver = new XMLLayoutSaver();
            using (MemoryStream ms = new MemoryStream())
            {
                saver.Save(layout, ms);
                ms.Position = 0;
                XmlDocument doc = new XmlDocument();
                doc.Load(ms);
                string xml = doc.OuterXml;
                AssertTrue(xml.Contains("LiveSplit.AverageResetChance.dll"), "Saved XML contains plugin path");
                AssertTrue(xml.Contains("LiveSplit.CurrentComparison.dll"), "Saved XML contains CurrentComparison path");
                AssertTrue(xml.Contains("AugmentAllAverageDisplays"), "Saved XML contains plugin settings");
            }

            plugin.Dispose();
            curComp.Dispose();
        }

        private static void TestToggleOffAndDispose()
        {
            Run run = BuildSampleRun();
            Layout layout = new Layout();
            layout.Settings = new LiveSplit.Options.SettingsFactories.StandardLayoutSettingsFactory().Create();
            LiveSplitState state = new LiveSplitState(run, null, layout, null, null);
            state.LayoutSettings = layout.Settings;
            state.CurrentComparison = AverageSegmentsComparisonGenerator.ComparisonName;

            IComponent curComp = LoadRealComponent("LiveSplit.CurrentComparison.dll", state);
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.CurrentComparison.dll", curComp));
            AverageResetChanceComponent plugin = new AverageResetChanceComponent(state);
            plugin.Settings.CalculationMode = ResetCalculationMode.AllTime;
            layout.LayoutComponents.Add(new LayoutComponent("plugin.dll", plugin));

            TestInvalidator inv = new TestInvalidator();
            for (int i = 0; i < 3; i++)
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                    lc.Component.Update(inv, state, 300, lc.Component.VerticalHeight, LayoutMode.Vertical);

            AssertTrue(layout.LayoutComponents[0].Component is AugmentingComponentProxy, "Component should be wrapped");
            AssertBadgePresent(GetValueLabelText(curComp), "50.0%", "Wrapped CurrentComparison has badge");

            // Disable augmentation
            plugin.Settings.AugmentAllAverageDisplays = false;
            foreach (ILayoutComponent lc in layout.LayoutComponents)
                lc.Component.Update(inv, state, 300, lc.Component.VerticalHeight, LayoutMode.Vertical);

            AssertTrue(object.ReferenceEquals(layout.LayoutComponents[0].Component, curComp), "Component unwrapped when toggled off");
            AssertTrue(!GetValueLabelText(curComp).Contains("%"), "Badge cleanly removed when toggled off: " + GetValueLabelText(curComp));

            plugin.Dispose();
            curComp.Dispose();
        }

        private static void TestPerformanceAndAsl()
        {
            Run run = BuildSampleRun();
            Layout layout = new Layout();
            layout.Settings = new LiveSplit.Options.SettingsFactories.StandardLayoutSettingsFactory().Create();
            LiveSplitState state = new LiveSplitState(run, null, layout, null, null);
            state.LayoutSettings = layout.Settings;
            state.CurrentComparison = AverageSegmentsComparisonGenerator.ComparisonName;
            state.CurrentTimingMethod = TimingMethod.RealTime;
            state.CurrentPhase = TimerPhase.NotRunning;

            IComponent splits = LoadRealComponent("LiveSplit.Splits.dll", state);
            IComponent curComp = LoadRealComponent("LiveSplit.CurrentComparison.dll", state);
            IComponent runPred = LoadRealComponent("LiveSplit.RunPrediction.dll", state);
            IComponent delta = LoadRealComponent("LiveSplit.Delta.dll", state);
            IComponent prevSeg = LoadRealComponent("LiveSplit.PreviousSegment.dll", state);
            IComponent possSave = LoadRealComponent("LiveSplit.PossibleTimeSave.dll", state);
            IComponent compTime = LoadRealComponent("LiveSplit.ComparisonTime.dll", state);
            IComponent detTimer = LoadRealComponent("LiveSplit.DetailedTimer.dll", state);
            IComponent asl = LoadRealComponent("LiveSplit.ScriptableAutoSplit.dll", state);

            SetProp(GetProp(detTimer, "Settings"), "Comparison", AverageSegmentsComparisonGenerator.ComparisonName);
            SetProp(GetProp(detTimer, "Settings"), "Comparison2", AverageSegmentsComparisonGenerator.ComparisonName);
            SetProp(GetProp(detTimer, "Settings"), "HideComparison", false);

            AverageResetChanceComponent plugin = new AverageResetChanceComponent(state);

            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Splits.dll", splits));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.CurrentComparison.dll", curComp));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.RunPrediction.dll", runPred));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Delta.dll", delta));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.PreviousSegment.dll", prevSeg));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.PossibleTimeSave.dll", possSave));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.ComparisonTime.dll", compTime));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.DetailedTimer.dll", detTimer));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.ScriptableAutoSplit.dll", asl));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.AverageResetChance.dll", plugin));

            TestInvalidator inv = new TestInvalidator();
            float width = 380f;

            // Warmup full Update -> DrawVertical frames so everything initializes and wraps.
            using (Bitmap bmp = new Bitmap((int)width, 650))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                for (int f = 0; f < 3; f++)
                {
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                        lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);
                    float y = 0;
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                    {
                        System.Drawing.Drawing2D.GraphicsState gs = g.Save();
                        g.TranslateTransform(0, y);
                        Region clip = new Region();
                        clip.MakeInfinite();
                        lc.Component.DrawVertical(g, state, width, clip);
                        clip.Dispose();
                        g.Restore(gs);
                        y += lc.Component.VerticalHeight;
                    }
                }
            }

            // 1. Verify ASLComponent is NOT wrapped.
            ILayoutComponent aslLc = layout.LayoutComponents[8];
            AssertTrue(object.ReferenceEquals(aslLc.Component, asl), "ASLComponent must NOT be wrapped by AugmentingComponentProxy");
            AssertTrue(!(aslLc.Component is AugmentingComponentProxy), "ASLComponent is not a proxy");

            // 2. Verify AverageResetChanceComponent and every AugmentingComponentProxy expose public int GetSettingsHashCode().
            MethodInfo pluginHashMethod = plugin.GetType().GetMethod("GetSettingsHashCode", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            AssertTrue(pluginHashMethod != null && pluginHashMethod.ReturnType == typeof(int), "AverageResetChanceComponent missing public int GetSettingsHashCode()");
            for (int i = 0; i < layout.LayoutComponents.Count; i++)
            {
                AugmentingComponentProxy proxy = layout.LayoutComponents[i].Component as AugmentingComponentProxy;
                if (proxy != null)
                {
                    MethodInfo pm = proxy.GetType().GetMethod("GetSettingsHashCode", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    AssertTrue(pm != null && pm.ReturnType == typeof(int), "AugmentingComponentProxy missing public int GetSettingsHashCode()");
                    // Invoke once to confirm it works cleanly.
                    int h = proxy.GetSettingsHashCode();
                    GC.KeepAlive(h);
                }
            }

            // 3. Benchmark 500 calls to XMLLayoutSaver.CreateLayoutNode(null, null, layout).
            XMLLayoutSaver saver = new XMLLayoutSaver();
            System.Diagnostics.Stopwatch swHash = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 500; i++)
            {
                saver.CreateLayoutNode(null, null, layout);
            }
            swHash.Stop();
            Console.WriteLine("  [BENCH] 500x XMLLayoutSaver.CreateLayoutNode: {0} ms", swHash.ElapsedMilliseconds);
            AssertTrue(swHash.ElapsedMilliseconds < 250, "CreateLayoutNode too slow (XML fallback active?): " + swHash.ElapsedMilliseconds + " ms");

            // 4. Verify ZERO repaint storm across 500 idle Update() ticks on all components.
            inv.InvalidateCount = 0;
            System.Diagnostics.Stopwatch swUpd = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < 500; t++)
            {
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                {
                    lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);
                }
            }
            swUpd.Stop();
            Console.WriteLine("  [BENCH] 500x full-layout Update() ticks: {0} ms, InvalidateCount={1}", swUpd.ElapsedMilliseconds, inv.InvalidateCount);
            AssertTrue(inv.InvalidateCount == 0, "Repaint storm detected! Expected 0 invalidations while idle, got " + inv.InvalidateCount);
            AssertTrue(swUpd.ElapsedMilliseconds < 300, "Update() ticks too slow: " + swUpd.ElapsedMilliseconds + " ms");

            plugin.Dispose();
            foreach (ILayoutComponent lc in layout.LayoutComponents)
            {
                if (!object.ReferenceEquals(lc.Component, plugin))
                    lc.Component.Dispose();
            }
        }

        private static void TestRunningSubsplitsPerf()
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            Random rng = new Random(42);
            for (int s = 0; s < 60; s++)
            {
                string name = (s % 6 == 5) ? ("{Section" + (s / 6) + "}Final" + s) : ("-Sub" + s);
                run.AddSegment(name);
            }
            for (int a = 1; a <= 642; a++)
            {
                int stop = rng.Next(0, 75);
                if (stop >= 60)
                {
                    AddAttempt(run, a, RT(5000 + a % 100));
                    for (int s = 0; s < 60; s++) run[s].SegmentHistory.Add(a, RT(60 + (s % 30)));
                }
                else
                {
                    AddAttempt(run, a, default(Time));
                    for (int s = 0; s < stop; s++) run[s].SegmentHistory.Add(a, RT(60 + (s % 30)));
                }
            }
            run.AttemptCount = 642;
            new AverageSegmentsComparisonGenerator(run).Generate(TimingMethod.RealTime);

            Layout layout = new Layout();
            layout.Settings = new LiveSplit.Options.SettingsFactories.StandardLayoutSettingsFactory().Create();
            LiveSplitState state = new LiveSplitState(run, null, layout, null, null);
            state.LayoutSettings = layout.Settings;
            state.CurrentComparison = AverageSegmentsComparisonGenerator.ComparisonName;
            state.CurrentTimingMethod = TimingMethod.RealTime;
            state.CurrentPhase = TimerPhase.Running;
            state.CurrentSplitIndex = 8;
            state.AttemptStarted = new AtomicDateTime(DateTime.UtcNow - TimeSpan.FromSeconds(400), true);

            IComponent sub = LoadRealComponent("LiveSplit.Subsplits.dll", state);
            object ss = GetProp(sub, "Settings");
            SetProp(ss, "ShowHeader", true);
            SetProp(ss, "HeaderTimes", true);
            SetProp(ss, "SectionTimer", true);
            SetProp(ss, "VisualSplitCount", 8);

            AverageResetChanceComponent plugin = new AverageResetChanceComponent(state);
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Subsplits.dll", sub));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.AverageResetChance.dll", plugin));

            // Verify OnSplit on an intermediate split does NOT invalidate the cached summary.
            RunResetSummary sBefore = plugin.Calculator.GetSummary(run, TimingMethod.RealTime, plugin.Settings.CalculationMode, ResetChanceCalculator.DefaultWeight, plugin.Settings.RecentAttemptsCount);
            MethodInfo onSplitMethod = plugin.GetType().GetMethod("OnSplit", BindingFlags.NonPublic | BindingFlags.Instance);
            AssertTrue(onSplitMethod != null, "OnSplit handler exists");
            onSplitMethod.Invoke(plugin, new object[] { state, EventArgs.Empty });
            RunResetSummary sAfter = plugin.Calculator.GetSummary(run, TimingMethod.RealTime, plugin.Settings.CalculationMode, ResetChanceCalculator.DefaultWeight, plugin.Settings.RecentAttemptsCount);
            AssertTrue(object.ReferenceEquals(sBefore, sAfter), "Intermediate OnSplit must NOT trigger summary recomputation");

            using (Bitmap bmp = new Bitmap(230, 300))
            using (Graphics g = Graphics.FromImage(bmp))
            using (Region fullClip = new Region())
            using (Region headerClip = new Region(new RectangleF(0, 0, 230, 26)))
            {
                fullClip.MakeInfinite();
                for (int i = 0; i < 3; i++)
                {
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                        lc.Component.Update(null, state, 230, lc.Component.VerticalHeight, LayoutMode.Vertical);
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                        lc.Component.DrawVertical(g, state, 230, fullClip);
                }

                IComponent wrappedSub = layout.LayoutComponents[0].Component;
                // Warm up both paths once before timing so JIT/GDI+ font caches are identical.
                sub.Update(null, state, 230, sub.VerticalHeight, LayoutMode.Vertical);
                sub.DrawVertical(g, state, 230, headerClip);
                wrappedSub.Update(null, state, 230, wrappedSub.VerticalHeight, LayoutMode.Vertical);
                wrappedSub.DrawVertical(g, state, 230, headerClip);

                System.Diagnostics.Stopwatch swStock = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 200; i++)
                {
                    sub.Update(null, state, 230, sub.VerticalHeight, LayoutMode.Vertical);
                    sub.DrawVertical(g, state, 230, headerClip);
                }
                swStock.Stop();

                System.Diagnostics.Stopwatch swWrapped = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 200; i++)
                {
                    wrappedSub.Update(null, state, 230, wrappedSub.VerticalHeight, LayoutMode.Vertical);
                    wrappedSub.DrawVertical(g, state, 230, headerClip);
                }
                swWrapped.Stop();

                double wrappedPerFrame = swWrapped.ElapsedMilliseconds / 200.0;
                double stockPerFrame = swStock.ElapsedMilliseconds / 200.0;
                double overheadPerFrame = wrappedPerFrame - stockPerFrame;
                Console.WriteLine("  [BENCH] 200x running Subsplits header-clip: WRAPPED={0} ms ({1:F2} ms/f) vs STOCK={2} ms ({3:F2} ms/f) | overhead={4:+0.00;-0.00;0.00} ms/f",
                    swWrapped.ElapsedMilliseconds, wrappedPerFrame, swStock.ElapsedMilliseconds, stockPerFrame, overheadPerFrame);

                AssertTrue(overheadPerFrame < 1.5, string.Format("Header-clip plugin overhead too high: {0:F2} ms/frame (must be < 1.5 ms/frame)", overheadPerFrame));
                AssertTrue(swWrapped.ElapsedMilliseconds < (swStock.ElapsedMilliseconds * 2 + 150),
                    string.Format("WRAPPED ({0} ms) more than 2x+150ms slower than STOCK ({1} ms)", swWrapped.ElapsedMilliseconds, swStock.ElapsedMilliseconds));

                // FULL-CLIP benchmark (simulates Win32 rcPaint union of Subsplits header + DetailedTimer!)
                System.Diagnostics.Stopwatch swStockFull = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 100; i++)
                {
                    sub.Update(null, state, 230, sub.VerticalHeight, LayoutMode.Vertical);
                    sub.DrawVertical(g, state, 230, fullClip);
                }
                swStockFull.Stop();

                System.Diagnostics.Stopwatch swWrappedFull = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 100; i++)
                {
                    wrappedSub.Update(null, state, 230, wrappedSub.VerticalHeight, LayoutMode.Vertical);
                    wrappedSub.DrawVertical(g, state, 230, fullClip);
                }
                swWrappedFull.Stop();

                Console.WriteLine("  [BENCH] 100x running Subsplits FULL-CLIP:   WRAPPED={0} ms ({1:F2} ms/f) vs STOCK={2} ms ({3:F2} ms/f)",
                    swWrappedFull.ElapsedMilliseconds, swWrappedFull.ElapsedMilliseconds / 100.0,
                    swStockFull.ElapsedMilliseconds, swStockFull.ElapsedMilliseconds / 100.0);

                AssertTrue(swWrappedFull.ElapsedMilliseconds <= (swStockFull.ElapsedMilliseconds * 1.15 + 150),
                    string.Format("FULL-CLIP WRAPPED ({0} ms) slower than STOCK ({1} ms)", swWrappedFull.ElapsedMilliseconds, swStockFull.ElapsedMilliseconds));
            }

            plugin.Dispose();
            sub.Dispose();
        }

        private static void TestSubsplitsIntegration(string previewPngPath)
        {
            Run run = new Run(new StandardComparisonGeneratorsFactory());
            run.GameName = "NieR: Automata";
            run.CategoryName = "[A] VC3Mod";
            run.AddSegment("-Perchmup");
            run.AddSegment("-Imagine being");
            run.AddSegment("-Big chainsaw");
            run.AddSegment("{Cucklogued}God laser");
            run.AddSegment("SIT!");

            // 10 attempts with resets so section reset chance != 0 and != 100%
            for (int a = 1; a <= 10; a++)
            {
                if (a == 2 || a == 6)
                {
                    // Reset on Perchmup (seg 0)
                    AddAttempt(run, a, default(Time));
                }
                else if (a == 4)
                {
                    // Reset on God laser (seg 3)
                    AddAttempt(run, a, default(Time));
                    run[0].SegmentHistory.Add(a, RT(260));
                    run[1].SegmentHistory.Add(a, RT(35));
                    run[2].SegmentHistory.Add(a, RT(40));
                }
                else if (a == 9)
                {
                    // Reset on SIT! (seg 4)
                    AddAttempt(run, a, default(Time));
                    run[0].SegmentHistory.Add(a, RT(261));
                    run[1].SegmentHistory.Add(a, RT(34));
                    run[2].SegmentHistory.Add(a, RT(41));
                    run[3].SegmentHistory.Add(a, RT(145));
                }
                else
                {
                    AddAttempt(run, a, RT(84 * 60 + 27));
                    run[0].SegmentHistory.Add(a, RT(261));
                    run[1].SegmentHistory.Add(a, RT(34));
                    run[2].SegmentHistory.Add(a, RT(40));
                    run[3].SegmentHistory.Add(a, RT(145));
                    run[4].SegmentHistory.Add(a, RT(4567));
                }
            }
            run.AttemptCount = 10;
            for (int s = 0; s < run.Count; s++) run[s].BestSegmentTime = RT(20 + s * 10);

            AverageSegmentsComparisonGenerator avgGen = new AverageSegmentsComparisonGenerator(run);
            avgGen.Generate(TimingMethod.RealTime);
            run[0].PersonalBestSplitTime = RT(260);
            run[1].PersonalBestSplitTime = RT(294);
            run[2].PersonalBestSplitTime = RT(334);
            run[3].PersonalBestSplitTime = RT(479);
            run[4].PersonalBestSplitTime = RT(5040);

            Layout layout = new Layout();
            layout.Settings = new LiveSplit.Options.SettingsFactories.StandardLayoutSettingsFactory().Create();
            LiveSplitState state = new LiveSplitState(run, null, layout, null, null);
            state.LayoutSettings = layout.Settings;
            state.CurrentComparison = AverageSegmentsComparisonGenerator.ComparisonName;
            state.CurrentTimingMethod = TimingMethod.RealTime;
            state.CurrentPhase = TimerPhase.NotRunning;

            IComponent subsplits = LoadRealComponent("LiveSplit.Subsplits.dll", state);
            object ss = GetProp(subsplits, "Settings");
            SetProp(ss, "ShowHeader", true);
            SetProp(ss, "HeaderTimes", true);
            SetProp(ss, "HeaderText", true);
            SetProp(ss, "SectionTimer", true);
            SetProp(ss, "HeaderComparison", "Current Comparison");
            SetProp(ss, "VisualSplitCount", 7);
            SetProp(ss, "AlwaysShowLastSplit", true);
            SetProp(ss, "SeparatorLastSplit", true);

            // Simulate a running run (split 2 active, splits 0 & 1 completed with deltas!)
            state.CurrentPhase = TimerPhase.Running;
            state.CurrentSplitIndex = 2;
            state.AttemptStarted = new AtomicDateTime(DateTime.UtcNow - TimeSpan.FromSeconds(305), true);
            run[0].SplitTime = RT(263); // +2s behind avg
            run[1].SplitTime = RT(290); // -4s ahead of avg

            AverageResetChanceComponent plugin = new AverageResetChanceComponent(state);
            plugin.Settings.CalculationMode = ResetCalculationMode.AllTime;

            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Subsplits.dll", subsplits));
            layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.AverageResetChance.dll", plugin));

            TestInvalidator inv = new TestInvalidator();
            float width = 230f;

            // Warmup & final draw at narrow width matching user's screenshot.
            using (Bitmap bmp = new Bitmap((int)width, 320))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(18, 18, 22));
                for (int frame = 0; frame < 4; frame++)
                {
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                        lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);

                    if (frame == 3)
                        g.Clear(Color.FromArgb(18, 18, 22));

                    float y = 0;
                    foreach (ILayoutComponent lc in layout.LayoutComponents)
                    {
                        System.Drawing.Drawing2D.GraphicsState gs = g.Save();
                        g.TranslateTransform(0, y);
                        Region clip = new Region();
                        clip.MakeInfinite();
                        lc.Component.DrawVertical(g, state, width, clip);
                        clip.Dispose();
                        g.Restore(gs);
                        y += lc.Component.VerticalHeight;
                    }
                }
                bmp.Save(previewPngPath, ImageFormat.Png);
            }

            IList rows = GetProp(subsplits, "SplitComponents") as IList;
            AssertTrue(rows != null && rows.Count > 0, "Subsplits rows present");

            int headerCount = 0;
            int normalBadgedCount = 0;
            for (int r = 0; r < rows.Count; r++)
            {
                object row = rows[r];
                ISegment seg = GetProp(row, "Split") as ISegment;
                if (seg == null) continue;
                bool isHeader = (bool)GetProp(row, "Header");
                SimpleLabel nameLbl = GetProp(row, "NameLabel") as SimpleLabel;
                SimpleLabel timeLbl = GetProp(row, "TimeLabel") as SimpleLabel;
                IList labels = GetProp(row, "LabelsList") as IList;

                if (isHeader)
                {
                    headerCount++;
                    SimpleLabel deltaLbl = GetProp(row, "DeltaLabel") as SimpleLabel;
                    Console.WriteLine("  [DEBUG] Subsplits HEADER[{0}] name=\"{1}\" (X={2:F1} W={3:F1}) delta=\"{4}\" (X={5:F1} W={6:F1} AW={7:F1}) time=\"{8}\" (X={9:F1} W={10:F1} AW={11:F1})",
                        r, nameLbl.Text, nameLbl.X, nameLbl.Width,
                        deltaLbl != null ? deltaLbl.Text : "", deltaLbl != null ? deltaLbl.X : 0, deltaLbl != null ? deltaLbl.Width : 0, deltaLbl != null ? deltaLbl.ActualWidth : 0,
                        timeLbl.Text, timeLbl.X, timeLbl.Width, timeLbl.ActualWidth);

                    // Section {Cucklogued} covers segs 0..3: 3 resets out of 10 entered -> 30.0%
                    AssertBadgePresent(timeLbl.Text, "30.0%", "Subsplits Header TimeLabel");
                    AssertTrue(timeLbl.Width >= timeLbl.ActualWidth - 0.5f,
                        "Subsplits header TimeLabel truncated: " + timeLbl.Width + " < " + timeLbl.ActualWidth);
                    float leftHeaderX = timeLbl.X;
                    if (deltaLbl != null && !string.IsNullOrEmpty(deltaLbl.Text))
                    {
                        AssertTrue(deltaLbl.X + deltaLbl.Width <= timeLbl.X + 0.5f,
                            string.Format("Subsplits header DeltaLabel (right={0:F1}) overlaps TimeLabel (left={1:F1})", deltaLbl.X + deltaLbl.Width, timeLbl.X));
                        leftHeaderX = Math.Min(leftHeaderX, deltaLbl.X);
                    }
                    AssertTrue(nameLbl.X + nameLbl.Width <= leftHeaderX + 0.5f,
                        string.Format("Subsplits header NameLabel (right={0:F1}) overlaps header right labels (left={1:F1})", nameLbl.X + nameLbl.Width, leftHeaderX));

                    // LabelsList on header rows must NOT have badges
                    for (int c = 0; c < labels.Count; c++)
                    {
                        SimpleLabel lbl = labels[c] as SimpleLabel;
                        AssertTrue(lbl == null || lbl.Text == null || !lbl.Text.Contains("%"),
                            "Header row LabelsList must not contain badge: " + (lbl != null ? lbl.Text : ""));
                    }
                }
                else
                {
                    string dbg = string.Format("  [DEBUG] Subsplits ROW[{0}] name=\"{1}\" (X={2:F1} W={3:F1})", r, nameLbl.Text, nameLbl.X, nameLbl.Width);
                    for (int c = 0; c < labels.Count; c++)
                    {
                        SimpleLabel lbl = labels[c] as SimpleLabel;
                        if (lbl != null)
                        {
                            dbg += string.Format(" | col{0}=\"{1}\" (X={2:F1} W={3:F1} AW={4:F1})", c, lbl.Text, lbl.X, lbl.Width, lbl.ActualWidth);
                            if (lbl.Text != null && lbl.Text.Contains("%"))
                            {
                                if (c == 0)
                                    throw new Exception("Subsplits Delta col0 should NOT duplicate % badge: " + lbl.Text);
                                normalBadgedCount++;
                                AssertTrue(lbl.Width >= lbl.ActualWidth - 0.5f, "Subsplits row truncated: " + lbl.Text);
                                AssertTrue(lbl.Text.Split('%').Length - 1 == 1, "Duplicate badge: " + lbl.Text);
                            }
                        }
                    }
                    Console.WriteLine(dbg);
                }
            }
            AssertTrue(headerCount >= 1, "Expected at least 1 Subsplits header row, got " + headerCount);
            AssertTrue(normalBadgedCount >= 4, "Expected at least 4 badged Subsplits rows, got " + normalBadgedCount);

            // Switch to Personal Best -> both header TimeLabel and row LabelsList lose badges
            state.CurrentComparison = Run.PersonalBestComparisonName;
            for (int t = 0; t < 3; t++)
            {
                foreach (ILayoutComponent lc in layout.LayoutComponents)
                    lc.Component.Update(inv, state, width, lc.Component.VerticalHeight, LayoutMode.Vertical);
            }
            for (int r = 0; r < rows.Count; r++)
            {
                object row = rows[r];
                if (GetProp(row, "Split") == null) continue;
                bool isHeader = (bool)GetProp(row, "Header");
                if (isHeader)
                {
                    SimpleLabel timeLbl = GetProp(row, "TimeLabel") as SimpleLabel;
                    AssertTrue(!timeLbl.Text.Contains("%"), "Header TimeLabel should clear badge on PB: " + timeLbl.Text);
                }
                else
                {
                    IList labels = GetProp(row, "LabelsList") as IList;
                    for (int c = 0; c < labels.Count; c++)
                    {
                        SimpleLabel lbl = labels[c] as SimpleLabel;
                        AssertTrue(lbl == null || lbl.Text == null || !lbl.Text.Contains("%"),
                            "Row should clear badge on PB: " + (lbl != null ? lbl.Text : ""));
                    }
                }
            }

            plugin.Dispose();
            subsplits.Dispose();
        }

        private static void AssertBadgePresent(string text, string expectedSubstring, string label)
        {
            AssertTrue(!string.IsNullOrEmpty(text) && text.Contains(expectedSubstring),
                string.Format("{0} missing badge \"{1}\" (actual: \"{2}\")", label, expectedSubstring, text));
            int pctCount = text.Split('%').Length - 1;
            AssertTrue(pctCount == 1,
                string.Format("{0} has duplicate '%' badges (actual: \"{1}\")", label, text));
        }

        private static string GetValueLabelText(IComponent component)
        {
            InfoTextComponent itc = GetProp(component, "InternalComponent") as InfoTextComponent;
            if (itc == null || itc.ValueLabel == null)
                return string.Empty;
            return itc.ValueLabel.Text ?? string.Empty;
        }

        private static object GetProp(object obj, string name)
        {
            if (obj == null) return null;
            PropertyInfo p = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return p != null ? p.GetValue(obj, null) : null;
        }

        private static void SetProp(object obj, string name, object value)
        {
            if (obj == null) return;
            PropertyInfo p = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null && p.CanWrite)
                p.SetValue(obj, value, null);
        }
    }
}
