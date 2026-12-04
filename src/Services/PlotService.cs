#if GSTARCAD
using AcApp = Gssoft.Gscad.ApplicationServices.Application;
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
using Gssoft.Gscad.PlottingServices;
using PlotType = Gssoft.Gscad.DatabaseServices.PlotType;
#else
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using PlotType = Autodesk.AutoCAD.DatabaseServices.PlotType;
#endif
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using XcTools.Models;

namespace XcTools.Services
{
    /// <summary>批量打印结果。</summary>
    public class BatchPlotResult
    {
        public int Total { get; set; }
        public int Success { get; set; }
        public int Failed { get; set; }
        public string MergedFilePath { get; set; }
        public List<string> Errors { get; set; } = new List<string>();
    }

    /// <summary>可用的文件输出设备（PDF/DWF/DWFx/PNG/JPG）。</summary>
    public class PlotOutputDevice
    {
        public string DeviceName { get; set; }
        public string Label { get; set; }
        public string Extension { get; set; }
    }

    /// <summary>
    /// 批量打印服务：使用 CAD 自带打印引擎输出文件。
    /// - 单张 / 逐张：PlotEngine 每个图框输出一个单页文件；
    /// - 合并：同一文档内多页输出为一个多页文件（统一标准纸张，超尺寸自动缩小）。
    /// 不依赖任何第三方 PDF 库。
    /// </summary>
    public static class PlotService
    {
        private const string DefaultPattern = "{序号}-{图号}-{图名}";

        /// <summary>枚举可用的输出格式（每个格式只保留一个首选打印设备）。</summary>
        public static List<PlotOutputDevice> GetOutputDevices()
        {
            List<PlotOutputDevice> result = new List<PlotOutputDevice>();

            List<PlotConfigInfo> all = new List<PlotConfigInfo>();
            try
            {
                PlotConfigManager.RefreshList(RefreshCode.All);
                foreach (PlotConfigInfo info in PlotConfigManager.Devices)
                {
                    if (info != null && !string.IsNullOrEmpty(info.DeviceName)) all.Add(info);
                }

                // 优先标准 PC3；浩辰的 “-p.pc3” 为系统打印机样式，页边距很大（如上17mm）
                all = all
                    .OrderBy(i => IsPrinterStyleDevice(i.DeviceName) == PreferPrinterStyleDevice ? 0 : 1)
                    .ThenBy(i => i.DeviceName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex)
            {
                App.Log("PlotService.GetOutputDevices 失败: " + ex.Message);
            }

            AddOutputDevice(result, all, "PDF",
                n => n.IndexOf("GENERAL DOCUMENTATION", StringComparison.OrdinalIgnoreCase) >= 0,
                n => n.IndexOf("AUTOCAD PDF", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     n.IndexOf("GCAD PDF", StringComparison.OrdinalIgnoreCase) >= 0,
                n => n.IndexOf("DWG TO PDF", StringComparison.OrdinalIgnoreCase) >= 0,
                n => n.IndexOf("PDF", StringComparison.OrdinalIgnoreCase) >= 0);
            AddOutputDevice(result, all, "DWF", n => n.IndexOf("DWF", StringComparison.OrdinalIgnoreCase) >= 0 &&
                n.IndexOf("DWFX", StringComparison.OrdinalIgnoreCase) < 0);
            AddOutputDevice(result, all, "DWFx", n => n.IndexOf("DWFX", StringComparison.OrdinalIgnoreCase) >= 0);
            AddOutputDevice(result, all, "PNG", n => n.IndexOf("PNG", StringComparison.OrdinalIgnoreCase) >= 0);
            AddOutputDevice(result, all, "JPG", n => n.IndexOf("JPG", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("JPEG", StringComparison.OrdinalIgnoreCase) >= 0);

            return result;
        }

        private static void AddOutputDevice(
            List<PlotOutputDevice> result,
            List<PlotConfigInfo> all,
            string label,
            params Func<string, bool>[] matchers)
        {
            foreach (Func<string, bool> matcher in matchers)
            {
                foreach (PlotConfigInfo info in all)
                {
                    if (!matcher(info.DeviceName)) continue;

                    string extension = GetOutputExtension(info.DeviceName);
                    if (extension == null) continue;

                    bool exists = result.Any(d =>
                        string.Equals(d.DeviceName, info.DeviceName, StringComparison.OrdinalIgnoreCase));
                    if (exists) continue;

                    result.Add(new PlotOutputDevice
                    {
                        DeviceName = info.DeviceName,
                        Extension = extension,
                        Label = label
                    });
                    return;
                }
            }
        }

        /// <summary>是否为系统打印机样式的 PC3（文件名带 -p），这类设备页边距通常很大。</summary>
        private static bool IsPrinterStyleDevice(string deviceName)
        {
            return !string.IsNullOrEmpty(deviceName) &&
                   deviceName.IndexOf("-p.pc3", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// 是否优先使用 -p 系统打印机样式设备。
        /// 浩辰的 -p PDF 设备边距写在 PC3 设备配置里，改成 0 后输出内容会丢失，
        /// 因此始终优先使用标准 PC3。
        /// </summary>
        private static bool PreferPrinterStyleDevice
        {
            get { return false; }
        }

#if GSTARCAD
        /// <summary>
        /// 还原之前被修改过的 “DWG To PDF-p.pc3”（存在 .xctools.bak 时）。
        /// 早期版本会把它改坏（输出空白），这里在启动时恢复原厂配置。
        /// </summary>
        public static void RestoreGstarPdfConfig()
        {
            try
            {
                string[] roots =
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                };

                foreach (string root in roots)
                {
                    if (string.IsNullOrEmpty(root)) continue;
                    string vendor = Path.Combine(root, "Gstarsoft");
                    if (!Directory.Exists(vendor)) continue;

                    foreach (string backup in Directory.EnumerateFiles(vendor, "DWG To PDF-p.pc3.xctools.bak", SearchOption.AllDirectories))
                    {
                        try
                        {
                            string target = backup.Substring(0, backup.Length - ".xctools.bak".Length);
                            if (File.Exists(target)) File.Copy(backup, target, true);
                            File.Delete(backup);
                            App.Log("PlotService: 已还原 PDF 打印设备配置: " + target);
                        }
                        catch (Exception ex)
                        {
                            App.Log($"PlotService: 还原 PDF 打印设备配置失败 {backup}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log("PlotService.RestoreGstarPdfConfig ERROR: " + ex.Message);
            }
        }
#endif

        /// <summary>把当前 PDF 设备的所有纸张名称与尺寸写入日志，便于排查纸张选择。</summary>
        public static void DumpMediaList()
        {
            try
            {
                PlotConfigManager.RefreshList(RefreshCode.All);
                App.Log("=== PlotService 打印设备 ===");
                foreach (PlotConfigInfo info in PlotConfigManager.Devices)
                {
                    if (info != null && !string.IsNullOrEmpty(info.DeviceName))
                        App.Log("DEV: " + info.DeviceName);
                }

                string device = FindPdfDevice();
                App.Log("=== PDF 设备: " + device + " 纸张列表 ===");

                using (PlotSettings probe = new PlotSettings(true))
                {
                    PlotSettingsValidator validator = PlotSettingsValidator.Current;
                    validator.SetPlotConfigurationName(probe, device, null);
                    validator.RefreshLists(probe);

                    System.Collections.Specialized.StringCollection names = validator.GetCanonicalMediaNameList(probe);
                    for (int i = 0; i < names.Count; i++)
                    {
                        try
                        {
                            validator.SetCanonicalMediaName(probe, names[i]);
                            Point2d size = probe.PlotPaperSize;
                            App.Log($"MEDIA[{i}] {names[i]} => {size.X:0.#}x{size.Y:0.#}");
                        }
                        catch (Exception ex)
                        {
                            App.Log($"MEDIA[{i}] {names[i]} => ERR {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log("PlotService.DumpMediaList ERROR: " + ex.Message);
            }
        }

        /// <summary>根据打印设备推断输出扩展名；不是文件输出设备时返回 null。</summary>
        public static string GetOutputExtension(string deviceName)
        {
            if (string.IsNullOrEmpty(deviceName)) return null;

            string upper = deviceName.ToUpperInvariant();
            if (upper.Contains("PDF")) return ".pdf";
            if (upper.Contains("DWFX")) return ".dwfx";
            if (upper.Contains("DWF")) return ".dwf";
            if (upper.Contains("PNG")) return ".png";
            if (upper.Contains("JPG") || upper.Contains("JPEG")) return ".jpg";
            return null;
        }

        /// <summary>获取可用打印样式表列表（CTB/STB）。</summary>
        public static List<string> GetStyleSheetNames()
        {
            List<string> names = new List<string>();
            try
            {
                foreach (string name in PlotSettingsValidator.Current.GetPlotStyleSheetList())
                {
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                }
            }
            catch (Exception ex)
            {
                App.Log("PlotService.GetStyleSheetNames 失败: " + ex.Message);
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        /// <summary>合并打印是否可用（同一文档内两张及以上即可合并）。</summary>
        public static bool CanMerge(IList<PlotSheet> sheets)
        {
            return sheets != null && sheets.Count >= 2;
        }

        /// <summary>查找 PDF 打印驱动名称。</summary>
        public static string FindPdfDevice()
        {
            try
            {
                PlotConfigManager.RefreshList(RefreshCode.All);

                // 优先使用无边距（full bleed）支持的 AutoCAD PDF 驱动
                string[] preferred =
                {
                    "GENERAL DOCUMENTATION",
                    "AUTOCAD PDF",
                    "GCAD PDF",
                    "DWG TO PDF"
                };

                // 浩辰修正过 -p 设备边距时，-p 设备优先（无边距）；否则标准 PC3 优先
                List<PlotConfigInfo> devices = new List<PlotConfigInfo>();
                foreach (PlotConfigInfo info in PlotConfigManager.Devices)
                {
                    if (info != null && !string.IsNullOrEmpty(info.DeviceName)) devices.Add(info);
                }
                devices = devices
                    .OrderBy(i => IsPrinterStyleDevice(i.DeviceName) == PreferPrinterStyleDevice ? 0 : 1)
                    .ThenBy(i => i.DeviceName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (string keyword in preferred)
                {
                    foreach (PlotConfigInfo info in devices)
                    {
                        if (info.DeviceName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                            return info.DeviceName;
                    }
                }

                foreach (PlotConfigInfo info in devices)
                {
                    if (info.DeviceName.IndexOf("PDF", StringComparison.OrdinalIgnoreCase) >= 0)
                        return info.DeviceName;
                }
            }
            catch
            {
            }

            try
            {
                PlotConfig current = PlotConfigManager.CurrentConfig;
                if (current != null && !string.IsNullOrEmpty(current.DeviceName) &&
                    current.DeviceName.IndexOf("PDF", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return current.DeviceName;
                }
            }
            catch
            {
            }

            return null;
        }

        /// <summary>生成默认的逐张输出文件路径（用于面板预览）。</summary>
        public static string BuildPreviewPath(PlotSheet sheet, BatchPlotOptions options)
        {
            if (sheet == null || options == null) return string.Empty;

            string name = ApplyPattern(sheet, options.NamePattern);
            string extension = string.IsNullOrEmpty(options.OutputExtension) ? ".pdf" : options.OutputExtension;
            string directory = options.OutputDirectory;
            if (string.IsNullOrEmpty(directory)) return name + extension;
            return Path.Combine(directory, name + extension);
        }

        /// <summary>
        /// 执行批量打印。该方法会阻塞直到打印完成，需在 CAD 命令上下文中调用。
        /// </summary>
        public static BatchPlotResult Plot(
            Document doc,
            IList<PlotSheet> sheets,
            BatchPlotOptions options,
            Action<string> log)
        {
            BatchPlotResult result = new BatchPlotResult { Total = sheets != null ? sheets.Count : 0 };
            if (doc == null || sheets == null || sheets.Count == 0)
            {
                result.Errors.Add("没有需要打印的图框。");
                return result;
            }

            Action<string> write = log ?? (s => { });

            string device = options.DeviceName;
            if (string.IsNullOrEmpty(device) || GetOutputExtension(device) == null)
            {
                device = FindPdfDevice();
            }

            if (string.IsNullOrEmpty(device))
            {
                result.Failed = sheets.Count;
                result.Errors.Add("未找到可用的文件输出打印驱动（例如 DWG To PDF.pc3）。");
                return result;
            }

            string extension = GetOutputExtension(device) ?? ".pdf";
            options.DeviceName = device;
            options.OutputExtension = extension;

            try
            {
                if (!string.IsNullOrEmpty(options.OutputDirectory) &&
                    !Directory.Exists(options.OutputDirectory))
                {
                    Directory.CreateDirectory(options.OutputDirectory);
                }
            }
            catch (Exception ex)
            {
                result.Failed = sheets.Count;
                result.Errors.Add("无法创建输出目录: " + ex.Message);
                return result;
            }

            write($"打印驱动: {device}");

            object backgroundPlot = null;
            string originalLayout = null;

            try
            {
                // 官方示例要求：使用 PlotEngine 输出文件时必须关闭后台打印
                try
                {
                    backgroundPlot = AcApp.GetSystemVariable("BACKGROUNDPLOT");
                    AcApp.SetSystemVariable("BACKGROUNDPLOT", (short)0);
                }
                catch
                {
                }

                try
                {
                    originalLayout = LayoutManager.Current.CurrentLayout;
                }
                catch
                {
                }

                if (options.MergeToSinglePdf)
                {
                    if (!CanMerge(sheets))
                    {
                        result.Failed = sheets.Count;
                        result.Errors.Add("合并打印至少需要两张图纸。");
                        return result;
                    }

                    return PlotMerged(doc, sheets, options, device, write);
                }

                return PlotSeparate(doc, sheets, options, device, write);
            }
            finally
            {
                try
                {
                    if (backgroundPlot != null) AcApp.SetSystemVariable("BACKGROUNDPLOT", backgroundPlot);
                }
                catch
                {
                }

                // 恢复用户原来的当前布局
                try
                {
                    if (!string.IsNullOrEmpty(originalLayout))
                    {
                        LayoutManager.Current.CurrentLayout = originalLayout;
                    }
                }
                catch
                {
                }
            }
        }

        private static BatchPlotResult PlotSeparate(
            Document doc,
            IList<PlotSheet> sheets,
            BatchPlotOptions options,
            string device,
            Action<string> write)
        {
            BatchPlotResult result = new BatchPlotResult { Total = sheets.Count };
            HashSet<string> usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (PlotSheet sheet in sheets)
            {
                string fileName = MakeUniqueFileName(sheet, options, usedPaths);
                string outputPath = Path.Combine(options.OutputDirectory, fileName);
                sheet.OutputPath = outputPath;

                try
                {
                    write($"正在打印 {sheet.DisplayTitle} -> {fileName}");
                    PlotSingleSheet(doc, sheet, outputPath, device, options, write);
                    result.Success++;
                    write($"完成: {fileName}");
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    result.Errors.Add($"{sheet.DisplayTitle}: {ex.Message}");
                    App.Log($"PlotService 打印失败 {fileName}: {ex.Message}\r\n{ex.StackTrace}");
                    write($"失败: {fileName} - {ex.Message}");
                }
            }

            return result;
        }

        private static BatchPlotResult PlotMerged(
            Document doc,
            IList<PlotSheet> sheets,
            BatchPlotOptions options,
            string device,
            Action<string> write)
        {
            BatchPlotResult result = new BatchPlotResult { Total = sheets.Count };

            string extension = string.IsNullOrEmpty(options.OutputExtension) ? ".pdf" : options.OutputExtension;
            string mergedName = string.IsNullOrWhiteSpace(options.MergedFileName)
                ? "批量打印"
                : options.MergedFileName.Trim();

            mergedName = SanitizeFileName(Path.GetFileNameWithoutExtension(mergedName));
            if (string.IsNullOrEmpty(mergedName)) mergedName = "批量打印";
            mergedName += extension;
            string mergedPath = Path.Combine(options.OutputDirectory, mergedName);
            result.MergedFilePath = mergedPath;

            if (File.Exists(mergedPath))
            {
                try { File.Delete(mergedPath); }
                catch (Exception ex)
                {
                    result.Failed = sheets.Count;
                    result.Errors.Add("无法覆盖已存在的文件: " + ex.Message);
                    return result;
                }
            }

            Database db = doc.Database;
            List<PlotInfo> pageInfos = new List<PlotInfo>();
            List<PlotSettings> settingsList = new List<PlotSettings>();
            PlotEngine engine = null;

            PlotRotation commonRotation;
            MediaChoice commonMedia = ChooseCommonMedia(device, sheets, options, out commonRotation);
            if (commonMedia == null)
            {
                result.Failed = sheets.Count;
                result.Errors.Add("打印设备没有可用纸张: " + device);
                return result;
            }

            string paperInfo = commonMedia.HasSize
                ? $"{commonMedia.Name}（{commonMedia.WidthMM:0}×{commonMedia.HeightMM:0}）"
                : commonMedia.Name;
            write($"合并纸张: {paperInfo}，旋转 {commonRotation}");

            try
            {
                // 1) 在当前图形内存中准备好每一页的打印设置（不改动布局本身）
                //    合并要求所有页面纸张/方向一致，这里统一使用同一纸张。
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (PlotSheet sheet in sheets)
                    {
                        ObjectId layoutId = LayoutManager.Current.GetLayoutId(sheet.LayoutName);
                        if (layoutId.IsNull) throw new InvalidOperationException("找不到布局: " + sheet.LayoutName);

                        Layout layout = (Layout)tr.GetObject(layoutId, OpenMode.ForRead);

                        PlotSettings settings = new PlotSettings(layout.ModelType);
                        settings.CopyFrom(layout);
                        ConfigurePlotSettings(settings, sheet, device, options.MarginMM, commonMedia, commonRotation, options.StyleSheet, options.PrintLineweights);

                        PlotInfo info = new PlotInfo();
                        info.Layout = layoutId;
                        info.OverrideSettings = settings;

                        PlotInfoValidator validator = new PlotInfoValidator();
                        try
                        {
                            validator.MediaMatchingPolicy = MatchingPolicy.MatchEnabled;
                            RunStep("校验打印设置(布局 " + sheet.LayoutName + ")", () => validator.Validate(info));
                        }
                        finally
                        {
                            try { validator.Dispose(); } catch { }
                        }

                        settingsList.Add(settings);
                        pageInfos.Add(info);
                    }

                    tr.Commit();
                }

                // 2) 同一文档内逐页输出到一个多页文件（全部使用 CAD 自带打印引擎）
                write($"正在合并 {sheets.Count} 张图纸为一个多页文件...");

                try { LayoutManager.Current.CurrentLayout = sheets[0].LayoutName; } catch { }
                try
                {
                    if (sheets[0].IsFromLayout) AcApp.DocumentManager.MdiActiveDocument.Editor.SwitchToPaperSpace();
                    else AcApp.DocumentManager.MdiActiveDocument.Editor.SwitchToModelSpace();
                }
                catch
                {
                }

                engine = PlotFactory.CreatePublishEngine();
                engine.BeginPlot(null, null);

                try
                {
                    string documentName = string.IsNullOrEmpty(doc.Name) ? "XcTools" : doc.Name;
                    engine.BeginDocument(
                        pageInfos[0],
                        documentName,
                        null,
                        1,
                        true,
                        mergedPath);

                    for (int i = 0; i < pageInfos.Count; i++)
                    {
                        try { LayoutManager.Current.CurrentLayout = sheets[i].LayoutName; } catch { }
                        try
                        {
                            if (sheets[i].IsFromLayout) AcApp.DocumentManager.MdiActiveDocument.Editor.SwitchToPaperSpace();
                            else AcApp.DocumentManager.MdiActiveDocument.Editor.SwitchToModelSpace();
                        }
                        catch
                        {
                        }

                        PlotPageInfo pageInfo = new PlotPageInfo();
                        try
                        {
                            RunStep("输出页面(" + sheets[i].LayoutName + ")", () =>
                            {
                                engine.BeginPage(pageInfo, pageInfos[i], i == pageInfos.Count - 1, null);
                                engine.BeginGenerateGraphics(null);
                                engine.EndGenerateGraphics(null);
                                engine.EndPage(null);
                            });
                        }
                        finally
                        {
                            try { pageInfo.Dispose(); } catch { }
                        }
                    }

                    engine.EndDocument(null);
                }
                finally
                {
                    try { engine.EndPlot(null); } catch { }
                }

                if (File.Exists(mergedPath))
                {
                    result.Success = sheets.Count;
                    write("合并完成: " + mergedPath);
                }
                else
                {
                    result.Failed = sheets.Count;
                    result.Errors.Add("合并打印未生成输出文件，请检查打印驱动或页面设置。");
                }
            }
            catch (Exception ex)
            {
                result.Failed = sheets.Count;
                result.Errors.Add("合并打印失败: " + ex.Message);
                App.Log($"PlotService 合并打印失败: {ex.Message}\r\n{ex.StackTrace}");
            }
            finally
            {
                if (engine != null) { try { engine.Destroy(); } catch { } }
                foreach (PlotInfo info in pageInfos) { try { info.Dispose(); } catch { } }
                foreach (PlotSettings settings in settingsList) { try { settings.Dispose(); } catch { } }
            }

            return result;
        }

        private static void PlotSingleSheet(
            Document doc,
            PlotSheet sheet,
            string outputPath,
            string device,
            BatchPlotOptions options,
            Action<string> write)
        {
            if (File.Exists(outputPath))
            {
                try { File.Delete(outputPath); } catch { }
            }

            Database db = doc.Database;

            // BeginDocument 要求 plotInfo 指向的布局为当前布局，先切换
            try { LayoutManager.Current.CurrentLayout = sheet.LayoutName; } catch { }
            try
            {
                if (sheet.IsFromLayout) AcApp.DocumentManager.MdiActiveDocument.Editor.SwitchToPaperSpace();
                else AcApp.DocumentManager.MdiActiveDocument.Editor.SwitchToModelSpace();
            }
            catch
            {
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                ObjectId layoutId = LayoutManager.Current.GetLayoutId(sheet.LayoutName);
                if (layoutId.IsNull) throw new InvalidOperationException("找不到布局: " + sheet.LayoutName);

                Layout layout = (Layout)tr.GetObject(layoutId, OpenMode.ForRead);

                PlotEngine engine = null;
                PlotSettings settings = null;
                PlotInfo plotInfo = null;
                PlotInfoValidator validator = null;

                try
                {
                    settings = new PlotSettings(layout.ModelType);
                    settings.CopyFrom(layout);

                    PlotRotation rotation;
                    MediaChoice media = ChooseMedia(device, sheet, options, out rotation);
                    if (media == null) throw new InvalidOperationException("打印设备没有可用纸张: " + device);
                    if (write != null)
                    {
                        write($"用纸: {media.Name}（{media.WidthMM:0}×{media.HeightMM:0}mm），旋转 {rotation}，图框 {sheet.WidthMM:0}×{sheet.HeightMM:0}mm");
                    }
                    App.Log($"PlotService: {sheet.DisplayTitle} 图框 {sheet.WidthMM:0.#}×{sheet.HeightMM:0.#}mm，用纸 {media.Name}（{media.WidthMM:0}×{media.HeightMM:0}），旋转 {rotation}");

                    ConfigurePlotSettings(settings, sheet, device, options.MarginMM, media, rotation, options.StyleSheet, options.PrintLineweights);

                    plotInfo = new PlotInfo();
                    plotInfo.Layout = layoutId;
                    plotInfo.OverrideSettings = settings;

                    validator = new PlotInfoValidator();
                    validator.MediaMatchingPolicy = MatchingPolicy.MatchEnabled;
                    RunStep("校验打印设置(布局 " + sheet.LayoutName + ")", () => validator.Validate(plotInfo));

                    engine = PlotFactory.CreatePublishEngine();
                    engine.BeginPlot(null, null);

                    try
                    {
                        string documentName = string.IsNullOrEmpty(doc.Name) ? "XcTools" : doc.Name;
                        RunStep("开始输出文档", () => engine.BeginDocument(
                            plotInfo,
                            documentName,
                            null,
                            1,
                            true,
                            outputPath));

                        PlotPageInfo pageInfo = new PlotPageInfo();
                        try
                        {
                            RunStep("输出页面", () =>
                            {
                                engine.BeginPage(pageInfo, plotInfo, true, null);
                                engine.BeginGenerateGraphics(null);
                                engine.EndGenerateGraphics(null);
                                engine.EndPage(null);
                            });
                        }
                        finally
                        {
                            try { pageInfo.Dispose(); } catch { }
                        }

                        engine.EndDocument(null);
                    }
                    finally
                    {
                        try { engine.EndPlot(null); } catch { }
                    }
                }
                finally
                {
                    if (engine != null) { try { engine.Destroy(); } catch { } }
                    if (validator != null) { try { validator.Dispose(); } catch { } }
                    if (plotInfo != null) { try { plotInfo.Dispose(); } catch { } }
                    if (settings != null) { try { settings.Dispose(); } catch { } }
                }

                tr.Commit();
            }

            if (!File.Exists(outputPath))
            {
                throw new InvalidOperationException("打印驱动未生成输出文件。");
            }
        }

        private static readonly Dictionary<string, List<string>> MediaListCache =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        // 纸张实际尺寸缓存（设备名|介质名）：部分 CAD（如浩辰）的介质名不含尺寸，
        // 需要通过打印设置实际测量，避免退化成“列表第一个纸张”。
        private static readonly Dictionary<string, Point2d> MediaSizeCache =
            new Dictionary<string, Point2d>(StringComparer.OrdinalIgnoreCase);

        private static readonly Regex MediaSizeRegex =
            new Regex(@"(\d+(?:\.\d+)?)\s*_?\s*[xX×]\s*_?\s*(\d+(?:\.\d+)?)", RegexOptions.Compiled);

        private class MediaChoice
        {
            public string Name;
            public double WidthMM;
            public double HeightMM;
            public bool HasSize;
            public bool IsLandscape { get { return WidthMM > HeightMM; } }
        }

        /// <summary>读取指定打印设备的可用介质（规范名）列表。</summary>
        private static List<string> GetMediaList(string deviceName)
        {
            List<string> cached;
            if (MediaListCache.TryGetValue(deviceName, out cached)) return cached;

            List<string> list = new List<string>();
            string originalDevice = null;

            try
            {
                try
                {
                    PlotConfig current = PlotConfigManager.CurrentConfig;
                    if (current != null) originalDevice = current.DeviceName;
                }
                catch
                {
                }

                PlotConfig config = PlotConfigManager.SetCurrentConfig(deviceName);
                if (config != null && config.CanonicalMediaNames != null)
                {
                    foreach (string name in config.CanonicalMediaNames)
                    {
                        if (!string.IsNullOrEmpty(name)) list.Add(name);
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log($"PlotService.GetMediaList({deviceName}) 失败: {ex.Message}");
            }
            finally
            {
                try
                {
                    if (!string.IsNullOrEmpty(originalDevice))
                    {
                        PlotConfigManager.SetCurrentConfig(originalDevice);
                    }
                }
                catch
                {
                }
            }

            MediaListCache[deviceName] = list;
            return list;
        }

        /// <summary>解析介质名中的尺寸（如 ISO_A3_(420.00_x_297.00_MM)），统一换算为毫米。</summary>
        private static bool TryParseMediaSize(string name, out double widthMM, out double heightMM)
        {
            widthMM = 0;
            heightMM = 0;
            if (string.IsNullOrEmpty(name)) return false;

            Match match = MediaSizeRegex.Match(name);
            if (!match.Success) return false;

            double width;
            double height;
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out width) ||
                !double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out height))
            {
                return false;
            }

            string upper = name.ToUpperInvariant();
            double factor;
            if (upper.Contains("PIXEL")) return false;
            if (upper.Contains("INCH")) factor = 25.4;
            else if (upper.Contains("FEET") || upper.Contains("FOOT")) factor = 304.8;
            else factor = 1.0;

            widthMM = width * factor;
            heightMM = height * factor;
            return widthMM > 0 && heightMM > 0;
        }

        /// <summary>
        /// 通过临时打印设置实际测量介质尺寸（毫米）。
        /// 兼容浩辰CAD等介质名不含尺寸的情况。
        /// </summary>
        private static bool TryMeasureMediaSize(string deviceName, string mediaName, out double widthMM, out double heightMM)
        {
            widthMM = 0;
            heightMM = 0;
            if (string.IsNullOrEmpty(deviceName) || string.IsNullOrEmpty(mediaName)) return false;

            string key = deviceName + "|" + mediaName;
            Point2d cached;
            if (MediaSizeCache.TryGetValue(key, out cached))
            {
                widthMM = cached.X;
                heightMM = cached.Y;
                return widthMM > 0 && heightMM > 0;
            }

            PlotSettings probe = null;
            try
            {
                probe = new PlotSettings(false);
                PlotSettingsValidator validator = PlotSettingsValidator.Current;
                validator.SetPlotConfigurationName(probe, deviceName, mediaName);
                validator.SetPlotPaperUnits(probe, PlotPaperUnit.Millimeters);

                Point2d size = probe.PlotPaperSize;
                widthMM = size.X;
                heightMM = size.Y;

                if (widthMM > 0 && heightMM > 0)
                {
                    MediaSizeCache[key] = size;
                    return true;
                }
            }
            catch (Exception ex)
            {
                App.Log($"PlotService: 测量纸张 {mediaName} 失败: {ex.Message}");
            }
            finally
            {
                if (probe != null) probe.Dispose();
            }

            return false;
        }

        private static bool TryGetStandardPaper(string name, out double shortMM, out double longMM)
        {
            shortMM = 0;
            longMM = 0;

            switch ((name ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "A4": shortMM = 210; longMM = 297; return true;
                case "A3": shortMM = 297; longMM = 420; return true;
                case "A2": shortMM = 420; longMM = 594; return true;
                case "A1": shortMM = 594; longMM = 841; return true;
                case "A0": shortMM = 841; longMM = 1189; return true;
            }

            return false;
        }

        private static bool IsPaperSizeMatch(double widthMM, double heightMM, double shortMM, double longMM)
        {
            double candidateShort = Math.Min(widthMM, heightMM);
            double candidateLong = Math.Max(widthMM, heightMM);
            return Math.Abs(candidateShort - shortMM) <= 3.0 && Math.Abs(candidateLong - longMM) <= 4.0;
        }

        /// <summary>
        /// 在设备介质中挑选与图框最贴合的纸张（偏差最小，支持旋转），
        /// 使页面尽量贴合图框，减少白边；也支持用户指定图幅与方向。
        /// </summary>
        private static MediaChoice SelectMedia(
            string deviceName,
            double requiredWidthMM,
            double requiredHeightMM,
            BatchPlotOptions options,
            out PlotRotation rotation)
        {
            rotation = PlotRotation.Degrees000;

            List<string> mediaNames = GetMediaList(deviceName);
            if (mediaNames.Count == 0) return null;

            List<MediaChoice> parsed = new List<MediaChoice>();
            DateTime measureStart = DateTime.UtcNow;
            int measured = 0;
            foreach (string name in mediaNames)
            {
                double width;
                double height;
                // 先解析介质名中的尺寸；解析不到时（浩辰的介质名常见为 User200 等）实际测量
                bool ok = TryParseMediaSize(name, out width, out height);
                if (!ok)
                {
                    ok = TryMeasureMediaSize(deviceName, name, out width, out height);
                    if (ok) measured++;
                }
                if (!ok) continue;

                parsed.Add(new MediaChoice
                {
                    Name = name,
                    WidthMM = width,
                    HeightMM = height,
                    HasSize = true
                });
            }

            if (measured > 0)
            {
                App.Log($"PlotService: 实测 {measured} 个纸张尺寸，用时 {(DateTime.UtcNow - measureStart).TotalMilliseconds:0}ms。");
            }

#if GSTARCAD
            // 诊断：确认浩辰驱动是否暴露了“无页边距”纸张
            int fullBleedCount = parsed.Count(m => IsFullBleedMedia(m.Name));
            App.Log($"PlotService: 介质 {parsed.Count} 个，Full Bleed {fullBleedCount} 个。");
            if (fullBleedCount == 0)
            {
                App.Log("PlotService: 介质名示例: " + string.Join(" | ", parsed.Take(12).Select(m => m.Name)));
            }
#endif

            if (parsed.Count == 0)
            {
                return new MediaChoice { Name = mediaNames[0], HasSize = false };
            }

            List<MediaChoice> candidates = parsed;

            // 指定图幅
            double paperShort;
            double paperLong;
            string paper = options == null ? null : options.PaperSize;
            if (TryGetStandardPaper(paper, out paperShort, out paperLong))
            {
                List<MediaChoice> filtered = parsed
                    .Where(m => IsPaperSizeMatch(m.WidthMM, m.HeightMM, paperShort, paperLong))
                    .ToList();

                if (filtered.Count > 0) candidates = filtered;
                else App.Log($"PlotService: 打印设备中没有 {paper} 纸张，按自动匹配处理。");
            }

            // 指定方向：横向=纸张宽大于高，竖向=高大于宽
            string orientation = options == null ? null : options.Orientation;
            bool wantLandscape = string.Equals(orientation, "横向", StringComparison.Ordinal);
            bool wantPortrait = string.Equals(orientation, "竖向", StringComparison.Ordinal);
            if (wantLandscape || wantPortrait)
            {
                List<MediaChoice> oriented = candidates
                    .Where(m => wantLandscape ? m.WidthMM > m.HeightMM : m.HeightMM > m.WidthMM)
                    .ToList();

                // 只有方向符合的纸张中存在与图框尺寸接近的，才优先使用；
                // 否则保留全部纸张用旋转适配，避免为了方向被迫选到过大的图纸。
                bool hasClose = oriented.Any(m =>
                    SizeMismatch(m.WidthMM, m.HeightMM, requiredWidthMM, requiredHeightMM) < 0.15 ||
                    SizeMismatch(m.WidthMM, m.HeightMM, requiredHeightMM, requiredWidthMM) < 0.15);

                if (oriented.Count > 0 && hasClose) candidates = oriented;
            }

            MediaChoice best = null;
            double bestScore = double.MaxValue;
            PlotRotation bestRotation = PlotRotation.Degrees000;

            // 浩辰旋转 90° 时会把图形转进竖版纸张，页面方向错误；
            // 因此大幅提高“旋转”的代价，优先选择与图框同向的纸张（旋转 0）。
            double rotationPenalty = 0.03;
#if GSTARCAD
            rotationPenalty = 0.12;
#endif

            foreach (MediaChoice choice in candidates)
            {
                for (int i = 0; i < 2; i++)
                {
                    PlotRotation candidateRotation = i == 0 ? PlotRotation.Degrees000 : PlotRotation.Degrees090;
                    double needWidth = i == 0 ? requiredWidthMM : requiredHeightMM;
                    double needHeight = i == 0 ? requiredHeightMM : requiredWidthMM;

                    double score = SizeMismatch(choice.WidthMM, choice.HeightMM, needWidth, needHeight);

                    // 同等尺寸优先“不旋转”：部分 CAD（浩辰）旋转 90° 后页面方向/边距处理异常，
                    // 容易出现整页大白边，因此把旋转的代价设得比纸张名称偏好更高。
                    if (candidateRotation != PlotRotation.Degrees000)
                    {
                        score += rotationPenalty;
                    }

                    // 优先无边距纸张和标准 ISO 纸张；尽量避免 UserN 自定义纸张（边距通常未校准）
                    string upperName = choice.Name.ToUpperInvariant();
                    if (IsFullBleedMedia(choice.Name))
                    {
                        score -= 0.05;
                    }
                    else if (upperName.Contains("ISO") || upperName.Contains("ANSI") || upperName.Contains("ARCH"))
                    {
                        score -= 0.02;
                    }

                    if (upperName.StartsWith("USER"))
                    {
                        score += 0.05;
                    }

                    bool better = score < bestScore - 0.0001 ||
                        (Math.Abs(score - bestScore) <= 0.0001 &&
                         candidateRotation == PlotRotation.Degrees000 &&
                         bestRotation != PlotRotation.Degrees000);

                    if (better)
                    {
                        best = choice;
                        bestScore = score;
                        bestRotation = candidateRotation;
                    }
                }
            }

            if (best == null)
            {
                best = candidates[0];
                bestRotation = PlotRotation.Degrees000;
            }

            rotation = bestRotation;
            return best;
        }

        /// <summary>是否为无边距纸张（名称包含 Full Bleed）。</summary>
        private static bool IsFullBleedMedia(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;

            string normalized = name.Replace('_', ' ').ToUpperInvariant();
            return normalized.Contains("FULL BLEED") || normalized.Contains("FULLBLEED");
        }

        /// <summary>纸张与图框的尺寸/宽高比偏差，越小越贴合。</summary>
        private static double SizeMismatch(double mediaWidth, double mediaHeight, double needWidth, double needHeight)
        {
            double widthError = Math.Abs(mediaWidth - needWidth) / Math.Max(needWidth, 1.0);
            double heightError = Math.Abs(mediaHeight - needHeight) / Math.Max(needHeight, 1.0);

            double mediaRatio = mediaWidth / Math.Max(mediaHeight, 0.0001);
            double needRatio = needWidth / Math.Max(needHeight, 0.0001);
            double ratioError = Math.Abs(mediaRatio - needRatio) / Math.Max(needRatio, 0.0001);

            return widthError + heightError + ratioError * 0.5;
        }

        private static MediaChoice ChooseMedia(
            string deviceName,
            PlotSheet sheet,
            BatchPlotOptions options,
            out PlotRotation rotation)
        {
            return SelectMedia(deviceName, sheet.WidthMM, sheet.HeightMM, options, out rotation);
        }

        /// <summary>
        /// 合并打印要求所有页面“文档兼容”（同一设备、同一纸张尺寸、同一方向）。
        /// 这里统一挑选与最大图框最贴合的纸张，并统一旋转方向。
        /// </summary>
        private static MediaChoice ChooseCommonMedia(
            string deviceName,
            IList<PlotSheet> sheets,
            BatchPlotOptions options,
            out PlotRotation rotation)
        {
            double requiredWidth = 0;
            double requiredHeight = 0;
            foreach (PlotSheet sheet in sheets)
            {
                requiredWidth = Math.Max(requiredWidth, sheet.WidthMM);
                requiredHeight = Math.Max(requiredHeight, sheet.HeightMM);
            }

            return SelectMedia(deviceName, requiredWidth, requiredHeight, options, out rotation);
        }

        private static void ConfigurePlotSettings(
            PlotSettings settings,
            PlotSheet sheet,
            string device,
            double marginMM,
            MediaChoice media,
            PlotRotation rotation,
            string styleSheet,
            bool printLineweights)
        {
            PlotSettingsValidator validator = PlotSettingsValidator.Current;

            if (media == null)
            {
                throw new InvalidOperationException("打印设备没有可用纸张: " + device);
            }

            double margin = marginMM / Math.Max(sheet.UnitToMM, 0.0001);

            // 负边距用于向内裁边：把图框线本身裁到纸张外，避免页面四周出现一圈黑边
            double maxInset = Math.Min(sheet.MaxX - sheet.MinX, sheet.MaxY - sheet.MinY) * 0.45;
            if (margin < -maxInset) margin = -maxInset;

            // 顺序与 Autodesk 官方示例一致：先设置窗口区域与打印范围，再设置设备/纸张。
            // 新建图纸的布局没有任何页面设置时，先设置窗口区域可避免 SetPlotType 抛出 eInvalidInput。
            RunStep("设置打印窗口", () => validator.SetPlotWindowArea(settings, new Extents2d(
                sheet.MinX - margin,
                sheet.MinY - margin,
                sheet.MaxX + margin,
                sheet.MaxY + margin)));

            RunStep("设置打印范围为窗口", () => validator.SetPlotType(settings, PlotType.Window));

            RunStep("设置打印设备/纸张(" + device + " / " + media.Name + ")", () =>
                validator.SetPlotConfigurationName(settings, device, media.Name));

            RunStep("刷新打印配置", () => validator.RefreshLists(settings));
            RunStep("设置纸张单位", () => validator.SetPlotPaperUnits(settings, PlotPaperUnit.Millimeters));

            // 部分 CAD（如浩辰）在设置设备/纸张、刷新配置后会把打印范围重置为“布局”，
            // 这里再设置一次窗口范围与 Window 类型，确保按图框出图而不是按整个布局范围。
            RunStep("重新设置打印窗口", () => validator.SetPlotWindowArea(settings, new Extents2d(
                sheet.MinX - margin,
                sheet.MinY - margin,
                sheet.MaxX + margin,
                sheet.MaxY + margin)));
            RunStep("重新设置打印范围为窗口", () => validator.SetPlotType(settings, PlotType.Window));

            RunStep("设置居中打印", () => validator.SetPlotCentered(settings, true));
            RunStep("设置打印旋转", () => validator.SetPlotRotation(settings, rotation));
            RunStep("设置打印线宽", () => settings.PrintLineweights = printLineweights);

            if (!string.IsNullOrWhiteSpace(styleSheet))
            {
                RunStep("设置打印样式(" + styleSheet + ")", () =>
                {
                    settings.PlotPlotStyles = true;
                    validator.SetCurrentStyleSheet(settings, styleSheet);
                });
            }

            // 使用 CAD 自带的“布满图纸”，由打印引擎按可打印区域自动缩放，
            // 保证不裁剪，并尽量减少白边
            RunStep("设置布满图纸", () =>
            {
                validator.SetUseStandardScale(settings, true);
                validator.SetStdScaleType(settings, StdScaleType.ScaleToFit);
            });

            try
            {
                Point2d paperSize = settings.PlotPaperSize;
                Extents2d printable = settings.PlotPaperMargins;
                double printableWidth = printable.MaxPoint.X - printable.MinPoint.X;
                double printableHeight = printable.MaxPoint.Y - printable.MinPoint.Y;

                Extents2d window = settings.PlotWindowArea;
                double windowWidth = window.MaxPoint.X - window.MinPoint.X;
                double windowHeight = window.MaxPoint.Y - window.MinPoint.Y;

                App.Log($"PlotService: {sheet.DisplayTitle} 图框 {sheet.WidthMM:0.#}×{sheet.HeightMM:0.#}mm，" +
                        $"纸张 {media.Name}（{paperSize.X:0.#}×{paperSize.Y:0.#}），可打印 {printableWidth:0.#}×{printableHeight:0.#}，" +
                        $"范围={settings.PlotType}，窗口 {windowWidth:0.#}×{windowHeight:0.#}，" +
                        $"旋转 {rotation}，缩放=布满图纸");
            }
            catch
            {
            }
        }

        private static void RunStep(string stepName, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(stepName + " 失败: " + ex.Message, ex);
            }
        }

        private static string MakeUniqueFileName(PlotSheet sheet, BatchPlotOptions options, HashSet<string> used)
        {
            string extension = string.IsNullOrEmpty(options.OutputExtension) ? ".pdf" : options.OutputExtension;
            string baseName = ApplyPattern(sheet, options.NamePattern);
            string candidate = baseName + extension;
            int suffix = 2;

            while (used.Contains(candidate))
            {
                candidate = baseName + "_" + suffix.ToString() + extension;
                suffix++;
            }

            used.Add(candidate);
            return candidate;
        }

        private static string ApplyPattern(PlotSheet sheet, string pattern)
        {
            string value = string.IsNullOrWhiteSpace(pattern) ? DefaultPattern : pattern;
            value = value
                .Replace("{序号}", sheet.Index.ToString("D2"))
                .Replace("{图名}", sheet.Name ?? string.Empty)
                .Replace("{图号}", sheet.Number ?? string.Empty)
                .Replace("{图幅}", sheet.PaperName ?? string.Empty)
                .Replace("{布局}", sheet.LayoutName ?? string.Empty);

            value = SanitizeFileName(value);
            if (string.IsNullOrWhiteSpace(value)) value = "图" + sheet.Index.ToString("D2");
            return value;
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder builder = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }

            string result = builder.ToString().Trim(' ', '.');
            if (result.Length > 120) result = result.Substring(0, 120).Trim();
            return result;
        }
    }
}
