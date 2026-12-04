using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using XcTools.Models;
using XcTools.Services;

namespace XcTools.Views
{
    /// <summary>
    /// 批量打印面板：展示识别到的图框，收集输出目录、命名规则、边距与合并方式。
    /// 打印动作由命令层在窗口关闭后执行。
    /// </summary>
    public partial class BatchPlotView : Window
    {
        private readonly ObservableCollection<PlotSheet> _sheets;
        private readonly bool _allowMerge;
        private bool _loading;
        private List<PlotOutputDevice> _devices = new List<PlotOutputDevice>();
        private const string InheritStyle = "（沿用布局）";

        /// <summary>用户确认后的打印参数。</summary>
        public BatchPlotOptions Options { get; private set; }

        /// <summary>用户勾选参与打印的图框。</summary>
        public IList<PlotSheet> SelectedSheets { get; private set; }

        public BatchPlotView(IList<PlotSheet> sheets, string defaultOutputDirectory)
        {
            InitializeComponent();

            Icon = App.LoadWindowIcon();
            WindowStateService.RestoreWindowState("BatchPlotView", this);
            Closing += BatchPlotView_Closing;

            _sheets = new ObservableCollection<PlotSheet>(sheets ?? new List<PlotSheet>());
            SheetGrid.ItemsSource = _sheets;

            foreach (PlotSheet sheet in _sheets)
            {
                sheet.PropertyChanged += Sheet_PropertyChanged;
            }

            _allowMerge = PlotService.CanMerge(_sheets);
            MergeRadio.IsEnabled = _allowMerge;
            MergeHint.Text = _allowMerge
                ? "合并时所有页面统一使用同一纸张与方向（可在上方指定图幅/方向），按纸张可打印区域自动缩放。"
                : "合并打印至少需要勾选两张图纸。";

            LoadOutputDevices();
            LoadStyleSheets();
            LoadSettings(defaultOutputDirectory);

            OutputDirBox.TextChanged += (s, e) => RefreshPreview();
            PatternBox.TextChanged += (s, e) => RefreshPreview();

            HeaderText.Text = string.Format("已识别 {0} 个图框（可直接修改图名/图号，取消勾选可跳过）", _sheets.Count);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Icon = App.LoadWindowIcon();
        }

        private void BatchPlotView_Closing(object sender, CancelEventArgs e)
        {
            WindowStateService.SaveWindowState("BatchPlotView", this);
        }

        private void LoadOutputDevices()
        {
            _devices = PlotService.GetOutputDevices();
            FormatCombo.ItemsSource = _devices;
            FormatCombo.DisplayMemberPath = "Label";

            PlotOutputDevice defaultDevice = _devices.FirstOrDefault(d =>
                string.Equals(d.Extension, ".pdf", StringComparison.OrdinalIgnoreCase));
            FormatCombo.SelectedItem = defaultDevice ?? _devices.FirstOrDefault();
        }

        private void LoadStyleSheets()
        {
            List<string> styles = PlotService.GetStyleSheetNames();
            styles.Insert(0, InheritStyle);
            StyleCombo.ItemsSource = styles;
            StyleCombo.SelectedIndex = 0;
        }

        private void LoadSettings(string defaultOutputDirectory)
        {
            _loading = true;
            try
            {
                AppSettings settings = SettingsService.LoadSettings();

                // 默认输出到当前 DWG 所在目录
                string outputDirectory = defaultOutputDirectory;
                if (string.IsNullOrWhiteSpace(outputDirectory))
                {
                    outputDirectory = settings.BatchPlotOutputDir;
                }

                OutputDirBox.Text = outputDirectory ?? string.Empty;
                PatternBox.Text = string.IsNullOrWhiteSpace(settings.BatchPlotNamePattern)
                    ? "{序号}-{图号}-{图名}"
                    : settings.BatchPlotNamePattern;

                // 默认内缩 0.5mm，把图框线本身裁到纸张外，避免页面四周出现一圈黑边
                MarginBox.Text = "-0.5";

                SelectDevice(settings.BatchPlotDevice);
                SelectStyle(settings.BatchPlotStyle);
                SelectComboContent(PaperCombo, settings.BatchPlotPaperSize);
                SelectComboContent(OrientationCombo, settings.BatchPlotOrientation);
                LineWeightCheck.IsChecked = settings.BatchPlotPrintLineweights;

                if (_allowMerge && settings.BatchPlotMerge)
                {
                    MergeRadio.IsChecked = true;
                }
                else
                {
                    SeparateRadio.IsChecked = true;
                }

                if (!string.IsNullOrWhiteSpace(settings.BatchPlotMergeName))
                {
                    MergeNameBox.Text = settings.BatchPlotMergeName;
                }
            }
            finally
            {
                _loading = false;
            }

            UpdateMergeControls();
            RefreshPreview();
        }

        private void SelectDevice(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return;

            PlotOutputDevice device = _devices.FirstOrDefault(d =>
                string.Equals(d.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
            if (device != null) FormatCombo.SelectedItem = device;
        }

        private void SelectStyle(string styleName)
        {
            if (string.IsNullOrWhiteSpace(styleName)) return;

            List<string> styles = StyleCombo.ItemsSource as List<string>;
            if (styles == null) return;

            int index = styles.FindIndex(s => string.Equals(s, styleName, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) StyleCombo.SelectedIndex = index;
        }

        private static void SelectComboContent(System.Windows.Controls.ComboBox combo, string value)
        {
            if (combo == null) return;
            if (string.IsNullOrWhiteSpace(value))
            {
                combo.SelectedIndex = 0;
                return;
            }

            foreach (object item in combo.Items)
            {
                System.Windows.Controls.ComboBoxItem comboItem = item as System.Windows.Controls.ComboBoxItem;
                if (comboItem != null &&
                    string.Equals(comboItem.Content as string, value, StringComparison.Ordinal))
                {
                    combo.SelectedItem = comboItem;
                    return;
                }
            }

            combo.SelectedIndex = 0;
        }

        private static string GetComboValue(System.Windows.Controls.ComboBox combo)
        {
            if (combo == null) return null;

            System.Windows.Controls.ComboBoxItem item = combo.SelectedItem as System.Windows.Controls.ComboBoxItem;
            string value = item == null ? null : item.Content as string;
            if (string.IsNullOrWhiteSpace(value) || value == "自动") return null;
            return value;
        }

        private void Sheet_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_loading) return;
            if (e.PropertyName == nameof(PlotSheet.Name) || e.PropertyName == nameof(PlotSheet.Number))
            {
                RefreshPreview();
            }
        }

        private void RefreshPreview()
        {
            if (_loading) return;

            BatchPlotOptions options = BuildOptions();
            foreach (PlotSheet sheet in _sheets)
            {
                sheet.OutputPath = PlotService.BuildPreviewPath(sheet, options);
            }
        }

        private BatchPlotOptions BuildOptions()
        {
            double margin;
            string marginText = MarginBox == null ? "-0.5" : MarginBox.Text;
            if (!double.TryParse(marginText, NumberStyles.Float, CultureInfo.InvariantCulture, out margin))
            {
                margin = -0.5;
            }

            PlotOutputDevice device = FormatCombo == null ? null : FormatCombo.SelectedItem as PlotOutputDevice;
            string style = StyleCombo == null ? null : StyleCombo.SelectedItem as string;
            if (string.Equals(style, InheritStyle, StringComparison.Ordinal)) style = null;

            return new BatchPlotOptions
            {
                OutputDirectory = OutputDirBox == null ? string.Empty : OutputDirBox.Text.Trim(),
                NamePattern = PatternBox == null || string.IsNullOrWhiteSpace(PatternBox.Text)
                    ? "{序号}-{图号}-{图名}"
                    : PatternBox.Text.Trim(),
                MarginMM = margin,
                MergeToSinglePdf = MergeRadio != null && MergeRadio.IsChecked == true,
                MergedFileName = MergeNameBox == null || string.IsNullOrWhiteSpace(MergeNameBox.Text)
                    ? "批量打印"
                    : MergeNameBox.Text.Trim(),
                DeviceName = device == null ? null : device.DeviceName,
                OutputExtension = device == null ? ".pdf" : device.Extension,
                StyleSheet = style,
                PaperSize = GetComboValue(PaperCombo),
                Orientation = GetComboValue(OrientationCombo),
                PrintLineweights = LineWeightCheck == null || LineWeightCheck.IsChecked == true
            };
        }

        private void FormatCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!IsInitialized) return;
            RefreshPreview();
        }

        private void StyleCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
        }

        private void UpdateMergeControls()
        {
            bool merge = MergeRadio.IsChecked == true;
            if (MergeNameBox != null) MergeNameBox.IsEnabled = merge;
        }

        private void ModeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            UpdateMergeControls();
            RefreshPreview();
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "选择输出目录";
                dialog.ShowNewFolderButton = true;
                if (!string.IsNullOrWhiteSpace(OutputDirBox.Text) && Directory.Exists(OutputDirBox.Text))
                {
                    dialog.SelectedPath = OutputDirBox.Text;
                }

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    OutputDirBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            List<PlotSheet> selected = _sheets.Where(s => s.Selected).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "请至少勾选一个图框。", "批量打印",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            BatchPlotOptions options = BuildOptions();
            if (string.IsNullOrWhiteSpace(options.OutputDirectory))
            {
                MessageBox.Show(this, "请选择输出目录。", "批量打印",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (options.MergeToSinglePdf && !PlotService.CanMerge(selected))
            {
                MessageBox.Show(this, "合并打印至少需要勾选两张图纸。",
                    "批量打印", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (options.MergeToSinglePdf &&
                (string.Equals(options.OutputExtension, ".png", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(options.OutputExtension, ".jpg", StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "图片格式不支持多页合并，请选择逐张输出或改用 PDF/DWF。",
                    "批量打印", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                Directory.CreateDirectory(options.OutputDirectory);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法创建输出目录：" + ex.Message, "批量打印",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            AppSettings settings = SettingsService.LoadSettings();
            settings.BatchPlotOutputDir = options.OutputDirectory;
            settings.BatchPlotNamePattern = options.NamePattern;
            settings.BatchPlotMargin = options.MarginMM;
            settings.BatchPlotMerge = options.MergeToSinglePdf;
            settings.BatchPlotDevice = options.DeviceName;
            settings.BatchPlotStyle = options.StyleSheet;
            settings.BatchPlotMergeName = options.MergedFileName;
            settings.BatchPlotPaperSize = options.PaperSize;
            settings.BatchPlotOrientation = options.Orientation;
            settings.BatchPlotPrintLineweights = options.PrintLineweights;
            SettingsService.SaveSettings(settings);

            Options = options;
            SelectedSheets = selected;
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
