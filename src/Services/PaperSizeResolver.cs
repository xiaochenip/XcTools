using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace XcTools.Services
{
    /// <summary>图幅匹配结果（均为毫米，短边在前）。</summary>
    public class PaperMatch
    {
        public string Name { get; set; }
        public double ShortSideMM { get; set; }
        public double LongSideMM { get; set; }

        /// <summary>是否匹配到标准图幅（含加长时为基础图幅）</summary>
        public bool IsStandard { get; set; }

        /// <summary>是否加长幅面（按实测尺寸出图，纸张交给打印驱动取最接近值）</summary>
        public bool IsExtended { get; set; }
    }

    /// <summary>
    /// 图幅识别：优先使用标题栏文字/属性中标注的 A0–A4（可带“加长”），
    /// 否则按图框实测尺寸匹配标准图幅。
    /// 不引用任何 CAD API，纯计算，便于复用与测试。
    /// </summary>
    public static class PaperSizeResolver
    {
        // 标准图幅（纵向：短边 x 长边，单位毫米）
        private static readonly string[] StandardNames = { "A4", "A3", "A2", "A1", "A0" };
        private static readonly double[] StandardShort = { 210, 297, 420, 594, 841 };
        private static readonly double[] StandardLong = { 297, 420, 594, 841, 1189 };

        private static readonly Regex PaperRegex =
            new Regex(@"(?<![A-Za-z0-9])A\s*([0-4])\s*(?<ext>加长|\+|plus)?", RegexOptions.IgnoreCase);

        /// <summary>从任意文字中提取图幅标记，例如 "A3"、"A3加长"。</summary>
        public static string ExtractPaperText(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            Match m = PaperRegex.Match(text);
            if (!m.Success) return null;
            string name = "A" + m.Groups[1].Value;
            if (m.Groups["ext"].Success) name += "加长";
            return name;
        }

        /// <summary>
        /// 解析图幅。
        /// </summary>
        /// <param name="widthMM">实测宽度（毫米）</param>
        /// <param name="heightMM">实测高度（毫米）</param>
        /// <param name="explicitPaper">标题栏中标注的图幅文字（可为空）</param>
        public static PaperMatch Resolve(double widthMM, double heightMM, string explicitPaper)
        {
            double shortSide = Math.Min(widthMM, heightMM);
            double longSide = Math.Max(widthMM, heightMM);

            string annotated = ExtractPaperText(explicitPaper);
            bool annotatedExtended = annotated != null && annotated.EndsWith("加长", StringComparison.Ordinal);

            string baseName = null;
            if (annotated != null)
            {
                baseName = annotated.Replace("加长", string.Empty).ToUpperInvariant();
            }

            int standardIndex = Array.IndexOf(StandardNames, baseName ?? string.Empty);

            // 1) 标注了标准图幅且实测尺寸与标准接近 => 采用标准尺寸
            if (standardIndex >= 0 && !annotatedExtended)
            {
                double stdShort = StandardShort[standardIndex];
                double stdLong = StandardLong[standardIndex];
                if (IsClose(shortSide, stdShort, 25) && IsClose(longSide, stdLong, 45))
                {
                    return new PaperMatch
                    {
                        Name = StandardNames[standardIndex],
                        ShortSideMM = stdShort,
                        LongSideMM = stdLong,
                        IsStandard = true
                    };
                }

                // 标注了标准图幅但实测明显更长 => 视为加长
                if (IsClose(shortSide, stdShort, 25) && longSide > stdLong * 1.06)
                {
                    return new PaperMatch
                    {
                        Name = StandardNames[standardIndex] + "加长",
                        ShortSideMM = Round(shortSide),
                        LongSideMM = Round(longSide),
                        IsStandard = false,
                        IsExtended = true
                    };
                }
            }

            // 2) 明确标注“加长”
            if (annotatedExtended)
            {
                string name = standardIndex >= 0 ? StandardNames[standardIndex] + "加长" : "加长幅面";
                return new PaperMatch
                {
                    Name = name,
                    ShortSideMM = Round(shortSide),
                    LongSideMM = Round(longSide),
                    IsStandard = false,
                    IsExtended = true
                };
            }

            // 3) 按实测尺寸匹配标准图幅（短边接近 + 长宽比接近 1.414）
            int best = -1;
            double bestError = double.MaxValue;
            for (int i = 0; i < StandardNames.Length; i++)
            {
                double shortError = Math.Abs(shortSide - StandardShort[i]) / StandardShort[i];
                double ratio = longSide / Math.Max(shortSide, 0.001);
                if (shortError < 0.09 && ratio > 1.20 && ratio < 1.75)
                {
                    if (shortError < bestError)
                    {
                        bestError = shortError;
                        best = i;
                    }
                }
            }

            if (best >= 0 && longSide <= StandardLong[best] * 1.06)
            {
                return new PaperMatch
                {
                    Name = StandardNames[best],
                    ShortSideMM = StandardShort[best],
                    LongSideMM = StandardLong[best],
                    IsStandard = true
                };
            }

            // 加长：短边匹配到某个标准图幅但长边更长
            if (best >= 0)
            {
                return new PaperMatch
                {
                    Name = StandardNames[best] + "加长",
                    ShortSideMM = Round(shortSide),
                    LongSideMM = Round(longSide),
                    IsStandard = false,
                    IsExtended = true
                };
            }

            // 4) 无法匹配：自定义幅面
            return new PaperMatch
            {
                Name = "自定义",
                ShortSideMM = Round(shortSide),
                LongSideMM = Round(longSide),
                IsStandard = false
            };
        }

        private static bool IsClose(double actual, double expected, double toleranceMM)
        {
            return Math.Abs(actual - expected) <= toleranceMM;
        }

        private static double Round(double value)
        {
            return Math.Round(value, 0, MidpointRounding.AwayFromZero);
        }

        /// <summary>生成用于显示的图幅说明，例如 "A3（420×297）"。</summary>
        public static string Describe(PaperMatch match, bool landscape)
        {
            if (match == null) return "自定义";
            double w = landscape ? match.LongSideMM : match.ShortSideMM;
            double h = landscape ? match.ShortSideMM : match.LongSideMM;
            return string.Format(CultureInfo.InvariantCulture, "{0}（{1:0}×{2:0}）", match.Name, w, h);
        }
    }
}
