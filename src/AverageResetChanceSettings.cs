using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using System.Xml;
using LiveSplit.UI;

namespace LiveSplit.AverageResetChance
{
    public enum ComponentDisplayMode
    {
        WholeRunAndSegment = 0,
        WholeRunOnly = 1,
        CurrentSegmentOnly = 2,
        RemainingRunOnly = 3,
        HiddenOverlayOnly = 4
    }

    public enum SplitsResetColumnMode
    {
        PerSegment = 0,
        Cumulative = 1,
        AutoByColumnType = 2
    }

    public class AverageResetChanceSettings : UserControl
    {
        public event EventHandler SettingsChanged;

        private ResetCalculationMode _calculationMode;
        private int _recentAttemptsCount;
        private ComponentDisplayMode _displayMode;
        private bool _augmentAllAverageDisplays;
        private SplitsResetColumnMode _splitsColumnMode;
        private bool _showSurvivalRateInstead;
        private int _decimalPlaces;
        private bool _showAverageTimeInComponent;
        private bool _display2Rows;
        private bool _useCompactBadge;

        private ComboBox _cmbCalculationMode;
        private NumericUpDown _numRecentAttempts;
        private ComboBox _cmbDisplayMode;
        private CheckBox _chkAugmentAll;
        private ComboBox _cmbSplitsColumnMode;
        private CheckBox _chkShowSurvival;
        private NumericUpDown _numDecimalPlaces;
        private CheckBox _chkShowAverageTime;
        private CheckBox _chkDisplay2Rows;
        private CheckBox _chkUseCompactBadge;
        private Label _lblRecentAttempts;
        private bool _updatingUi;

        public ResetCalculationMode CalculationMode
        {
            get { return _calculationMode; }
            set { _calculationMode = value; SyncUi(); OnSettingsChanged(); }
        }

        public int RecentAttemptsCount
        {
            get { return _recentAttemptsCount; }
            set
            {
                if (value < 1) value = 1;
                if (value > 10000) value = 10000;
                _recentAttemptsCount = value;
                SyncUi();
                OnSettingsChanged();
            }
        }

        public ComponentDisplayMode DisplayMode
        {
            get { return _displayMode; }
            set { _displayMode = value; SyncUi(); OnSettingsChanged(); }
        }

        public bool AugmentAllAverageDisplays
        {
            get { return _augmentAllAverageDisplays; }
            set { _augmentAllAverageDisplays = value; SyncUi(); OnSettingsChanged(); }
        }

        public SplitsResetColumnMode SplitsColumnMode
        {
            get { return _splitsColumnMode; }
            set { _splitsColumnMode = value; SyncUi(); OnSettingsChanged(); }
        }

        public bool ShowSurvivalRateInstead
        {
            get { return _showSurvivalRateInstead; }
            set { _showSurvivalRateInstead = value; SyncUi(); OnSettingsChanged(); }
        }

        public int DecimalPlaces
        {
            get { return _decimalPlaces; }
            set
            {
                if (value < 0) value = 0;
                if (value > 2) value = 2;
                _decimalPlaces = value;
                SyncUi();
                OnSettingsChanged();
            }
        }

        public bool ShowAverageTimeInComponent
        {
            get { return _showAverageTimeInComponent; }
            set { _showAverageTimeInComponent = value; SyncUi(); OnSettingsChanged(); }
        }

        public bool Display2Rows
        {
            get { return _display2Rows; }
            set { _display2Rows = value; SyncUi(); OnSettingsChanged(); }
        }

        public bool UseCompactBadge
        {
            get { return _useCompactBadge; }
            set { _useCompactBadge = value; SyncUi(); OnSettingsChanged(); }
        }

        public AverageResetChanceSettings()
        {
            _calculationMode = ResetCalculationMode.Weighted;
            _recentAttemptsCount = 20;
            _displayMode = ComponentDisplayMode.WholeRunAndSegment;
            _augmentAllAverageDisplays = true;
            _splitsColumnMode = SplitsResetColumnMode.PerSegment;
            _showSurvivalRateInstead = false;
            _decimalPlaces = 1;
            _showAverageTimeInComponent = true;
            _display2Rows = false;
            _useCompactBadge = true;

            BuildUi();
            SyncUi();
        }

        private void BuildUi()
        {
            this.SuspendLayout();
            this.AutoSize = true;
            this.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            this.Padding = new Padding(8);
            this.MinimumSize = new Size(360, 290);

            TableLayoutPanel table = new TableLayoutPanel();
            table.Dock = DockStyle.Fill;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnCount = 2;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));

            int row = 0;

            // Calculation Mode
            table.Controls.Add(MakeLabel("Calculation Mode:"), 0, row);
            _cmbCalculationMode = new ComboBox();
            _cmbCalculationMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbCalculationMode.Dock = DockStyle.Fill;
            _cmbCalculationMode.Items.AddRange(new object[]
            {
                "Weighted (matches Average, w=0.75)",
                "All Time (unweighted)",
                "Recent N Attempts"
            });
            _cmbCalculationMode.SelectedIndexChanged += delegate
            {
                if (_updatingUi) return;
                _calculationMode = (ResetCalculationMode)_cmbCalculationMode.SelectedIndex;
                UpdateEnabledStates();
                OnSettingsChanged();
            };
            table.Controls.Add(_cmbCalculationMode, 1, row);
            row++;

            // Recent N Attempts
            _lblRecentAttempts = MakeLabel("Recent Attempts (N):");
            table.Controls.Add(_lblRecentAttempts, 0, row);
            _numRecentAttempts = new NumericUpDown();
            _numRecentAttempts.Minimum = 1;
            _numRecentAttempts.Maximum = 10000;
            _numRecentAttempts.Dock = DockStyle.Fill;
            _numRecentAttempts.ValueChanged += delegate
            {
                if (_updatingUi) return;
                _recentAttemptsCount = (int)_numRecentAttempts.Value;
                OnSettingsChanged();
            };
            table.Controls.Add(_numRecentAttempts, 1, row);
            row++;

            // Display Mode
            table.Controls.Add(MakeLabel("Component Display:"), 0, row);
            _cmbDisplayMode = new ComboBox();
            _cmbDisplayMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbDisplayMode.Dock = DockStyle.Fill;
            _cmbDisplayMode.Items.AddRange(new object[]
            {
                "Whole Run & Current Segment",
                "Whole Run Only",
                "Current Segment Only",
                "Remaining Run Only",
                "Hidden (Inline Overlay Only)"
            });
            _cmbDisplayMode.SelectedIndexChanged += delegate
            {
                if (_updatingUi) return;
                _displayMode = (ComponentDisplayMode)_cmbDisplayMode.SelectedIndex;
                OnSettingsChanged();
            };
            table.Controls.Add(_cmbDisplayMode, 1, row);
            row++;

            // Splits Column Mode
            table.Controls.Add(MakeLabel("Splits Column Reset %:"), 0, row);
            _cmbSplitsColumnMode = new ComboBox();
            _cmbSplitsColumnMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbSplitsColumnMode.Dock = DockStyle.Fill;
            _cmbSplitsColumnMode.Items.AddRange(new object[]
            {
                "Per Segment",
                "Cumulative",
                "Auto by Column Type"
            });
            _cmbSplitsColumnMode.SelectedIndexChanged += delegate
            {
                if (_updatingUi) return;
                _splitsColumnMode = (SplitsResetColumnMode)_cmbSplitsColumnMode.SelectedIndex;
                OnSettingsChanged();
            };
            table.Controls.Add(_cmbSplitsColumnMode, 1, row);
            row++;

            // Decimal Places
            table.Controls.Add(MakeLabel("Decimal Places:"), 0, row);
            _numDecimalPlaces = new NumericUpDown();
            _numDecimalPlaces.Minimum = 0;
            _numDecimalPlaces.Maximum = 2;
            _numDecimalPlaces.Dock = DockStyle.Fill;
            _numDecimalPlaces.ValueChanged += delegate
            {
                if (_updatingUi) return;
                _decimalPlaces = (int)_numDecimalPlaces.Value;
                OnSettingsChanged();
            };
            table.Controls.Add(_numDecimalPlaces, 1, row);
            row++;

            // Augment all average displays
            _chkAugmentAll = MakeCheckBox("Show % everywhere an Average is displayed");
            _chkAugmentAll.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _augmentAllAverageDisplays = _chkAugmentAll.Checked;
                UpdateEnabledStates();
                OnSettingsChanged();
            };
            table.Controls.Add(_chkAugmentAll, 0, row);
            table.SetColumnSpan(_chkAugmentAll, 2);
            row++;

            // Show survival rate instead
            _chkShowSurvival = MakeCheckBox("Show finish/survival rate instead of reset chance");
            _chkShowSurvival.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _showSurvivalRateInstead = _chkShowSurvival.Checked;
                OnSettingsChanged();
            };
            table.Controls.Add(_chkShowSurvival, 0, row);
            table.SetColumnSpan(_chkShowSurvival, 2);
            row++;

            // Use compact badge
            _chkUseCompactBadge = MakeCheckBox("Compact inline badge (e.g. \"(42.3%)\" instead of \"(42.3% rst)\")");
            _chkUseCompactBadge.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _useCompactBadge = _chkUseCompactBadge.Checked;
                OnSettingsChanged();
            };
            table.Controls.Add(_chkUseCompactBadge, 0, row);
            table.SetColumnSpan(_chkUseCompactBadge, 2);
            row++;

            // Show average time in component
            _chkShowAverageTime = MakeCheckBox("Show Average time alongside % in this component");
            _chkShowAverageTime.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _showAverageTimeInComponent = _chkShowAverageTime.Checked;
                OnSettingsChanged();
            };
            table.Controls.Add(_chkShowAverageTime, 0, row);
            table.SetColumnSpan(_chkShowAverageTime, 2);
            row++;

            // Display 2 rows
            _chkDisplay2Rows = MakeCheckBox("Display label and value on two rows");
            _chkDisplay2Rows.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _display2Rows = _chkDisplay2Rows.Checked;
                OnSettingsChanged();
            };
            table.Controls.Add(_chkDisplay2Rows, 0, row);
            table.SetColumnSpan(_chkDisplay2Rows, 2);
            row++;

            this.Controls.Add(table);
            this.ResumeLayout(false);
            this.PerformLayout();
        }

        private static Label MakeLabel(string text)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.AutoSize = true;
            lbl.Anchor = AnchorStyles.Left;
            lbl.Margin = new Padding(3, 6, 6, 6);
            return lbl;
        }

        private static CheckBox MakeCheckBox(string text)
        {
            CheckBox chk = new CheckBox();
            chk.Text = text;
            chk.AutoSize = true;
            chk.Margin = new Padding(3, 4, 3, 4);
            return chk;
        }

        private void SyncUi()
        {
            if (_cmbCalculationMode == null)
                return;

            _updatingUi = true;
            try
            {
                int calcIdx = (int)_calculationMode;
                if (calcIdx < 0 || calcIdx >= _cmbCalculationMode.Items.Count)
                    calcIdx = 0;
                _cmbCalculationMode.SelectedIndex = calcIdx;

                _numRecentAttempts.Value = Math.Max(_numRecentAttempts.Minimum, Math.Min(_numRecentAttempts.Maximum, _recentAttemptsCount));

                int dispIdx = (int)_displayMode;
                if (dispIdx < 0 || dispIdx >= _cmbDisplayMode.Items.Count)
                    dispIdx = 0;
                _cmbDisplayMode.SelectedIndex = dispIdx;

                int colIdx = (int)_splitsColumnMode;
                if (colIdx < 0 || colIdx >= _cmbSplitsColumnMode.Items.Count)
                    colIdx = 0;
                _cmbSplitsColumnMode.SelectedIndex = colIdx;

                _numDecimalPlaces.Value = Math.Max(_numDecimalPlaces.Minimum, Math.Min(_numDecimalPlaces.Maximum, _decimalPlaces));
                _chkAugmentAll.Checked = _augmentAllAverageDisplays;
                _chkShowSurvival.Checked = _showSurvivalRateInstead;
                _chkUseCompactBadge.Checked = _useCompactBadge;
                _chkShowAverageTime.Checked = _showAverageTimeInComponent;
                _chkDisplay2Rows.Checked = _display2Rows;

                UpdateEnabledStates();
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private void UpdateEnabledStates()
        {
            bool isRecent = (_calculationMode == ResetCalculationMode.RecentN);
            _numRecentAttempts.Enabled = isRecent;
            _lblRecentAttempts.Enabled = isRecent;
            _cmbSplitsColumnMode.Enabled = _augmentAllAverageDisplays;
            _chkUseCompactBadge.Enabled = _augmentAllAverageDisplays;
        }

        private void OnSettingsChanged()
        {
            EventHandler handler = SettingsChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        public string FormatChance(double? resetChance, bool includeWordLabel)
        {
            if (!resetChance.HasValue)
                return null;

            double pct = (_showSurvivalRateInstead ? (1.0 - resetChance.Value) : resetChance.Value) * 100.0;
            if (pct < 0.0) pct = 0.0;
            if (pct > 100.0) pct = 100.0;

            string fmt = "F" + _decimalPlaces.ToString(CultureInfo.InvariantCulture);
            string number = pct.ToString(fmt, CultureInfo.InvariantCulture) + "%";

            if (!includeWordLabel)
                return number;

            return number + (_showSurvivalRateInstead ? " fin" : " rst");
        }

        public string FormatBadge(double? resetChance)
        {
            string formatted = FormatChance(resetChance, !_useCompactBadge);
            if (string.IsNullOrEmpty(formatted))
                return null;
            return " (" + formatted + ")";
        }

        public string FormatBadgeWorstCase()
        {
            return FormatBadge(1.0);
        }

        public XmlNode GetSettings(XmlDocument document)
        {
            XmlElement parent = document.CreateElement("Settings");
            CreateSettingsNode(document, parent);
            return parent;
        }

        public int GetSettingsHashCode()
        {
            return CreateSettingsNode(null, null);
        }

        private int CreateSettingsNode(XmlDocument document, XmlElement parent)
        {
            int hash = 17;
            unchecked
            {
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "Version", "1.0.0");
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "CalculationMode", _calculationMode);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "RecentAttemptsCount", _recentAttemptsCount);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "DisplayMode", _displayMode);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "AugmentAllAverageDisplays", _augmentAllAverageDisplays);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "SplitsColumnMode", _splitsColumnMode);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "ShowSurvivalRateInstead", _showSurvivalRateInstead);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "DecimalPlaces", _decimalPlaces);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "ShowAverageTimeInComponent", _showAverageTimeInComponent);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "Display2Rows", _display2Rows);
                hash = hash * 31 + SettingsHelper.CreateSetting(document, parent, "UseCompactBadge", _useCompactBadge);
            }
            return hash;
        }

        public void SetSettings(XmlNode node)
        {
            XmlElement element = node as XmlElement;
            if (element == null)
                return;

            _calculationMode = SettingsHelper.ParseEnum<ResetCalculationMode>(element["CalculationMode"], ResetCalculationMode.Weighted);
            int recent = SettingsHelper.ParseInt(element["RecentAttemptsCount"], 20);
            if (recent < 1) recent = 1;
            if (recent > 10000) recent = 10000;
            _recentAttemptsCount = recent;

            _displayMode = SettingsHelper.ParseEnum<ComponentDisplayMode>(element["DisplayMode"], ComponentDisplayMode.WholeRunAndSegment);
            _augmentAllAverageDisplays = SettingsHelper.ParseBool(element["AugmentAllAverageDisplays"], true);
            _splitsColumnMode = SettingsHelper.ParseEnum<SplitsResetColumnMode>(element["SplitsColumnMode"], SplitsResetColumnMode.PerSegment);
            _showSurvivalRateInstead = SettingsHelper.ParseBool(element["ShowSurvivalRateInstead"], false);

            int dec = SettingsHelper.ParseInt(element["DecimalPlaces"], 1);
            if (dec < 0) dec = 0;
            if (dec > 2) dec = 2;
            _decimalPlaces = dec;

            _showAverageTimeInComponent = SettingsHelper.ParseBool(element["ShowAverageTimeInComponent"], true);
            _display2Rows = SettingsHelper.ParseBool(element["Display2Rows"], false);
            _useCompactBadge = SettingsHelper.ParseBool(element["UseCompactBadge"], true);

            SyncUi();
            OnSettingsChanged();
        }
    }
}
