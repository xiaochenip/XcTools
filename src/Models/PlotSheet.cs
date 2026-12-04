using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace XcTools.Models
{
    /// <summary>
    /// 批量打印中的一个图框（一张图纸）。
    /// 该类型不引用任何 CAD API，方便在 WPF 面板中直接绑定。
    /// </summary>
    public class PlotSheet : INotifyPropertyChanged
    {
        private bool _selected = true;
        private string _name;
        private string _number;
        private string _outputPath;

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>是否参与本次打印</summary>
        public bool Selected
        {
            get { return _selected; }
            set { if (_selected != value) { _selected = value; OnPropertyChanged(); } }
        }

        /// <summary>序号（从 1 开始）</summary>
        public int Index { get; set; }

        /// <summary>图名</summary>
        public string Name
        {
            get { return _name; }
            set { if (_name != value) { _name = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayTitle)); } }
        }

        /// <summary>图号</summary>
        public string Number
        {
            get { return _number; }
            set { if (_number != value) { _number = value; OnPropertyChanged(); } }
        }

        /// <summary>所属布局名（模型空间为 "Model"）</summary>
        public string LayoutName { get; set; }

        /// <summary>图框在图纸坐标系中的范围（图形单位）</summary>
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }

        /// <summary>图形单位 -> 毫米的换算系数</summary>
        public double UnitToMM { get; set; } = 1.0;

        /// <summary>实测图框宽度（毫米）</summary>
        public double WidthMM { get; set; }

        /// <summary>实测图框高度（毫米）</summary>
        public double HeightMM { get; set; }

        /// <summary>匹配到的图幅名称（A4/A3/.../自定义）</summary>
        public string PaperName { get; set; }

        /// <summary>纸张短边（毫米）</summary>
        public double PaperWidthMM { get; set; }

        /// <summary>纸张长边（毫米）</summary>
        public double PaperHeightMM { get; set; }

        /// <summary>旋转角度（0 或 90），打印时按纸张方向自动设置</summary>
        public int Rotation { get; set; }

        /// <summary>输出文件完整路径（由服务最终确定）</summary>
        public string OutputPath
        {
            get { return _outputPath; }
            set { if (_outputPath != value) { _outputPath = value; OnPropertyChanged(); } }
        }

        public bool IsFromLayout
        {
            get { return !string.Equals(LayoutName, "Model", StringComparison.OrdinalIgnoreCase); }
        }

        public string IndexText
        {
            get { return Index.ToString("D2"); }
        }

        public string Direction
        {
            get { return WidthMM >= HeightMM ? "横向" : "纵向"; }
        }

        public string PaperDisplay
        {
            get
            {
                string paper = string.IsNullOrEmpty(PaperName) ? "自定义" : PaperName;
                return Rotation == 0 ? paper : paper + " ↻90°";
            }
        }

        public string DisplayTitle
        {
            get
            {
                if (string.IsNullOrEmpty(Number) && string.IsNullOrEmpty(Name)) return "（未识别）";
                if (string.IsNullOrEmpty(Name)) return Number;
                if (string.IsNullOrEmpty(Number)) return Name;
                return Number + "  " + Name;
            }
        }

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>
    /// 批量打印参数。由面板收集，命令层执行打印时使用。
    /// </summary>
    public class BatchPlotOptions
    {
        public string OutputDirectory { get; set; }

        /// <summary>文件命名规则，支持 {序号} {图名} {图号} {图幅} {布局}</summary>
        public string NamePattern { get; set; } = "{序号}-{图号}-{图名}";

        /// <summary>图框边距（毫米）：正值外扩留白，负值向内裁边，默认 -0.5 用于裁掉图框黑边</summary>
        public double MarginMM { get; set; } = -0.5;

        /// <summary>合并为一个多页文件（同一文档内两张及以上即可）</summary>
        public bool MergeToSinglePdf { get; set; }

        /// <summary>合并文件名（不含路径与扩展名）</summary>
        public string MergedFileName { get; set; } = "批量打印";

        /// <summary>输出打印设备（如 DWG To PDF.pc3、DWF6 ePlot.pc3）</summary>
        public string DeviceName { get; set; }

        /// <summary>输出文件扩展名（.pdf/.dwf/.dwfx/.png/.jpg）</summary>
        public string OutputExtension { get; set; } = ".pdf";

        /// <summary>打印样式表名称；为空表示沿用布局设置</summary>
        public string StyleSheet { get; set; }

        /// <summary>图幅覆盖：null/空=自动匹配，A0-A4 表示统一使用该标准图幅</summary>
        public string PaperSize { get; set; }

        /// <summary>方向覆盖：null/空=自动，横向 / 竖向</summary>
        public string Orientation { get; set; }

        /// <summary>是否打印对象线宽</summary>
        public bool PrintLineweights { get; set; } = true;
    }
}
