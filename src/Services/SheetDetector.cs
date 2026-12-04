#if GSTARCAD
using Gssoft.Gscad.ApplicationServices;
using Gssoft.Gscad.DatabaseServices;
using Gssoft.Gscad.Geometry;
#else
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using XcTools.Models;

namespace XcTools.Services
{
    /// <summary>
    /// 从用户框选的对象中识别图框，并解析图名、图号、图幅与所属布局。
    /// 图框判定：块参照或闭合多段线（含二维/三维多段线）。
    /// </summary>
    public static class SheetDetector
    {
        private const string ModelLayoutName = "Model";

        private static readonly string[] TitleTags =
        {
            "图名", "图纸名称", "图纸名", "工程名称", "名称", "TITLE", "DWGNAME", "SHEETNAME", "SHEETTITLE"
        };

        private static readonly string[] NumberTags =
        {
            "图号", "图纸编号", "图纸号", "编号", "DWGNO", "DWG_NO", "SHEETNO", "SHEET_NO", "NUMBER", "NO"
        };

        private static readonly string[] PaperTags =
        {
            "图幅", "幅面", "图纸幅面", "纸张", "规格", "SIZE", "PAPERSIZE", "PAPER_SIZE"
        };

        private static readonly Regex NumberRegex =
            new Regex(@"^[A-Za-z\u4e00-\u9fa5]{1,8}\s*[-—－_/]\s*\d{1,4}[A-Za-z]?$", RegexOptions.Compiled);

        /// <summary>
        /// 识别所选对象中的图框。必须在有活动文档的命令上下文中调用。
        /// </summary>
        public static List<PlotSheet> Detect(Document doc, ObjectId[] selectedIds)
        {
            List<PlotSheet> result = new List<PlotSheet>();
            if (doc == null || selectedIds == null || selectedIds.Length == 0) return result;

            Database db = doc.Database;
            double unitToMM = GetUnitToMM(db);

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                ObjectId modelBtrId = blockTable[BlockTableRecord.ModelSpace];
                Dictionary<ObjectId, string> layoutNames = BuildLayoutMap(db, tr, modelBtrId);
                Dictionary<string, List<TextItem>> textsByLayout = CollectTexts(tr, layoutNames);

                List<FrameCandidate> frames = CollectFrames(tr, selectedIds, layoutNames, modelBtrId, unitToMM);
                frames = DeduplicateAndSort(frames);

                int index = 1;
                foreach (FrameCandidate frame in frames)
                {
                    List<TextItem> texts;
                    if (!textsByLayout.TryGetValue(frame.LayoutName, out texts))
                    {
                        texts = new List<TextItem>();
                    }

                    result.Add(BuildSheet(frame, texts, index, unitToMM));
                    index++;
                }

                tr.Commit();
            }

            return result;
        }

        /// <summary>图形单位 -> 毫米。</summary>
        public static double GetUnitToMM(Database db)
        {
            try
            {
                int units = Convert.ToInt32(db.Insunits);
                switch (units)
                {
                    case 1: return 25.4;    // 英寸
                    case 2: return 304.8;   // 英尺
                    case 5: return 10.0;    // 厘米
                    case 6: return 1000.0;  // 米
                    default: return 1.0;    // 毫米 / 无单位
                }
            }
            catch
            {
                return 1.0;
            }
        }

        private static Dictionary<ObjectId, string> BuildLayoutMap(Database db, Transaction tr, ObjectId modelBtrId)
        {
            Dictionary<ObjectId, string> map = new Dictionary<ObjectId, string>();
            try
            {
                DBDictionary dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in dict)
                {
                    Layout layout = tr.GetObject(entry.Value, OpenMode.ForRead, false) as Layout;
                    if (layout != null)
                    {
                        map[layout.BlockTableRecordId] = layout.LayoutName;
                    }
                }
            }
            catch
            {
            }

            if (!map.ContainsKey(modelBtrId)) map[modelBtrId] = ModelLayoutName;
            return map;
        }

        private static Dictionary<string, List<TextItem>> CollectTexts(Transaction tr, Dictionary<ObjectId, string> layoutNames)
        {
            Dictionary<string, List<TextItem>> result =
                new Dictionary<string, List<TextItem>>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<ObjectId, string> kv in layoutNames)
            {
                List<TextItem> list = new List<TextItem>();
                try
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(kv.Key, OpenMode.ForRead, false);
                    foreach (ObjectId entityId in btr)
                    {
                        DBObject obj;
                        try { obj = tr.GetObject(entityId, OpenMode.ForRead, false); }
                        catch { continue; }

                        BlockReference blockRef = obj as BlockReference;
                        if (blockRef != null)
                        {
                            try
                            {
                                foreach (ObjectId attId in blockRef.AttributeCollection)
                                {
                                    AttributeReference att =
                                        tr.GetObject(attId, OpenMode.ForRead, false) as AttributeReference;
                                    if (att == null) continue;
                                    TextItem item = CreateTextItem(att, att.TextString, att.Tag);
                                    if (item != null) list.Add(item);
                                }
                            }
                            catch
                            {
                            }
                            continue;
                        }

                        DBText dbText = obj as DBText;
                        if (dbText != null)
                        {
                            TextItem item = CreateTextItem(dbText, dbText.TextString, null);
                            if (item != null) list.Add(item);
                            continue;
                        }

                        MText mtext = obj as MText;
                        if (mtext != null)
                        {
                            TextItem item = CreateTextItem(mtext, mtext.Text, null);
                            if (item != null) list.Add(item);
                        }
                    }
                }
                catch
                {
                }

                result[kv.Value] = list;
            }

            return result;
        }

        private static TextItem CreateTextItem(Entity entity, string value, string tag)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;

            double height = 0;
            DBText dbText = entity as DBText;
            if (dbText != null)
            {
                height = dbText.Height;
            }
            else
            {
                MText mtext = entity as MText;
                if (mtext != null) height = mtext.TextHeight;
            }

            try
            {
                Extents3d ext = entity.GeometricExtents;
                return new TextItem
                {
                    Value = CleanText(value),
                    Tag = tag,
                    IsAttribute = !string.IsNullOrEmpty(tag),
                    Height = height,
                    CenterX = (ext.MinPoint.X + ext.MaxPoint.X) / 2.0,
                    CenterY = (ext.MinPoint.Y + ext.MaxPoint.Y) / 2.0
                };
            }
            catch
            {
                return null;
            }
        }

        private static List<FrameCandidate> CollectFrames(
            Transaction tr,
            ObjectId[] selectedIds,
            Dictionary<ObjectId, string> layoutNames,
            ObjectId modelBtrId,
            double unitToMM)
        {
            List<FrameCandidate> list = new List<FrameCandidate>();

            foreach (ObjectId id in selectedIds)
            {
                DBObject obj;
                try { obj = tr.GetObject(id, OpenMode.ForRead, false); }
                catch { continue; }

                Entity entity = obj as Entity;
                if (entity == null) continue;

                BlockReference blockRef = obj as BlockReference;
                bool isFrame = blockRef != null || IsClosedPolyline(obj);
                if (!isFrame) continue;

                Extents3d ext;
                try { ext = entity.GeometricExtents; }
                catch { continue; }

                double width = ext.MaxPoint.X - ext.MinPoint.X;
                double height = ext.MaxPoint.Y - ext.MinPoint.Y;
                if (width <= 0 || height <= 0) continue;

                double shortMM = Math.Min(width, height) * unitToMM;
                double longMM = Math.Max(width, height) * unitToMM;
                if (shortMM < 40.0) continue;
                if (longMM / Math.Max(shortMM, 0.001) > 8.0) continue;

                FrameCandidate candidate = new FrameCandidate
                {
                    MinX = ext.MinPoint.X,
                    MinY = ext.MinPoint.Y,
                    MaxX = ext.MaxPoint.X,
                    MaxY = ext.MaxPoint.Y,
                    LayoutName = ResolveLayoutName(entity, layoutNames, modelBtrId),
                    BlockName = blockRef != null ? blockRef.Name : null
                };

                if (blockRef != null)
                {
                    candidate.BlockPaperText = PaperSizeResolver.ExtractPaperText(blockRef.Name);
                }

                list.Add(candidate);
            }

            return list;
        }

        private static bool IsClosedPolyline(DBObject obj)
        {
            Polyline pline = obj as Polyline;
            if (pline != null) return pline.Closed;

            Polyline2d pline2d = obj as Polyline2d;
            if (pline2d != null) return pline2d.Closed;

            Polyline3d pline3d = obj as Polyline3d;
            if (pline3d != null) return pline3d.Closed;

            return false;
        }

        private static string ResolveLayoutName(Entity entity, Dictionary<ObjectId, string> layoutNames, ObjectId modelBtrId)
        {
            ObjectId ownerId = entity.OwnerId;
            string layoutName;
            if (layoutNames.TryGetValue(ownerId, out layoutName)) return layoutName;
            if (ownerId == modelBtrId) return ModelLayoutName;
            return ModelLayoutName;
        }

        private static List<FrameCandidate> DeduplicateAndSort(List<FrameCandidate> frames)
        {
            List<FrameCandidate> kept = new List<FrameCandidate>();

            foreach (FrameCandidate frame in frames.OrderByDescending(f => f.Area))
            {
                bool duplicate = false;
                foreach (FrameCandidate other in kept)
                {
                    double tolerance = Math.Max(1.0, 0.004 * Math.Max(other.Width, other.Height));
                    if (Math.Abs(frame.MinX - other.MinX) <= tolerance &&
                        Math.Abs(frame.MinY - other.MinY) <= tolerance &&
                        Math.Abs(frame.MaxX - other.MaxX) <= tolerance &&
                        Math.Abs(frame.MaxY - other.MaxY) <= tolerance)
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate) kept.Add(frame);
            }

            // 嵌套图框只保留最外层：大框已经包含小框时，不再把里面的框当成独立图纸
            List<FrameCandidate> outermost = new List<FrameCandidate>();
            foreach (FrameCandidate frame in kept.OrderByDescending(f => f.Area))
            {
                bool contained = false;
                foreach (FrameCandidate outer in outermost)
                {
                    if (!string.Equals(outer.LayoutName, frame.LayoutName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    double tolerance = Math.Max(1.0, 0.002 * Math.Max(outer.Width, outer.Height));
                    if (frame.MinX >= outer.MinX - tolerance &&
                        frame.MinY >= outer.MinY - tolerance &&
                        frame.MaxX <= outer.MaxX + tolerance &&
                        frame.MaxY <= outer.MaxY + tolerance)
                    {
                        contained = true;
                        break;
                    }
                }

                if (!contained) outermost.Add(frame);
            }

            return SortByRows(outermost);
        }

        /// <summary>
        /// 按打印顺序排列：从上到下逐行，每行内从左到右。
        /// 采用垂直重叠比例判断是否同一行，兼容图框高度不一致的情况。
        /// </summary>
        private static List<FrameCandidate> SortByRows(List<FrameCandidate> frames)
        {
            List<FrameCandidate> remaining = frames.OrderByDescending(f => f.MaxY).ToList();
            List<FrameCandidate> sorted = new List<FrameCandidate>();

            while (remaining.Count > 0)
            {
                FrameCandidate anchor = remaining[0];

                List<FrameCandidate> row = remaining
                    .Where(f => VerticalOverlapRatio(anchor, f) >= 0.5)
                    .OrderBy(f => f.MinX)
                    .ToList();

                sorted.AddRange(row);
                foreach (FrameCandidate item in row) remaining.Remove(item);
            }

            return sorted;
        }

        /// <summary>两个图框在垂直方向的重叠比例（相对于较矮的一个）。</summary>
        private static double VerticalOverlapRatio(FrameCandidate a, FrameCandidate b)
        {
            double overlap = Math.Min(a.MaxY, b.MaxY) - Math.Max(a.MinY, b.MinY);
            double minHeight = Math.Min(a.Height, b.Height);
            if (minHeight <= 0.0001) return 0;

            return overlap / minHeight;
        }

        private static PlotSheet BuildSheet(FrameCandidate frame, List<TextItem> texts, int index, double unitToMM)
        {
            double widthMM = frame.Width * unitToMM;
            double heightMM = frame.Height * unitToMM;

            double tolerance = Math.Max(1.0, 0.005 * Math.Max(frame.Width, frame.Height));
            List<TextItem> inside = texts
                .Where(t => t.CenterX >= frame.MinX - tolerance && t.CenterX <= frame.MaxX + tolerance &&
                            t.CenterY >= frame.MinY - tolerance && t.CenterY <= frame.MaxY + tolerance)
                .ToList();

            HashSet<TextItem> used = new HashSet<TextItem>();

            string title = FindValueByTag(inside, TitleTags, used);
            if (string.IsNullOrEmpty(title)) title = FindPrefixedValue(inside, new[] { "图名", "图纸名称" }, used);
            if (string.IsNullOrEmpty(title)) title = GuessTitle(inside, frame, used);

            string number = FindValueByTag(inside, NumberTags, used);
            if (string.IsNullOrEmpty(number)) number = FindPrefixedValue(inside, new[] { "图号", "图纸编号" }, used);
            if (string.IsNullOrEmpty(number)) number = GuessNumber(inside, frame, used);

            string paperText = FindValueByTag(inside, PaperTags, used);
            if (string.IsNullOrEmpty(paperText)) paperText = FindPaperText(inside);
            if (string.IsNullOrEmpty(paperText)) paperText = frame.BlockPaperText;

            PaperMatch paper = PaperSizeResolver.Resolve(widthMM, heightMM, paperText);
            bool landscape = widthMM >= heightMM;

            if (string.IsNullOrEmpty(title)) title = "未识别图名";
            if (string.IsNullOrEmpty(number)) number = index.ToString("D2");

            return new PlotSheet
            {
                Index = index,
                Name = title,
                Number = number,
                LayoutName = frame.LayoutName,
                MinX = frame.MinX,
                MinY = frame.MinY,
                MaxX = frame.MaxX,
                MaxY = frame.MaxY,
                UnitToMM = unitToMM,
                WidthMM = Math.Round(widthMM, 1),
                HeightMM = Math.Round(heightMM, 1),
                PaperName = paper.Name,
                PaperWidthMM = paper.ShortSideMM,
                PaperHeightMM = paper.LongSideMM,
                Rotation = landscape ? 90 : 0
            };
        }

        private static string FindValueByTag(List<TextItem> texts, string[] tags, HashSet<TextItem> used)
        {
            foreach (string tag in tags)
            {
                TextItem best = null;
                foreach (TextItem item in texts)
                {
                    if (!item.IsAttribute || string.IsNullOrEmpty(item.Tag)) continue;
                    if (item.Tag.IndexOf(tag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (string.IsNullOrWhiteSpace(item.Value)) continue;
                    if (best == null || item.Height > best.Height) best = item;
                }

                if (best != null)
                {
                    used.Add(best);
                    return best.Value;
                }
            }

            return null;
        }

        private static string FindPrefixedValue(List<TextItem> texts, string[] prefixes, HashSet<TextItem> used)
        {
            foreach (TextItem item in texts.OrderByDescending(t => t.Height))
            {
                foreach (string prefix in prefixes)
                {
                    int idx = item.Value.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;

                    string value = item.Value.Substring(idx + prefix.Length).Trim(' ', ':', '：', '\t', '-', '—');
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        used.Add(item);
                        return value;
                    }
                }
            }

            return null;
        }

        private static string GuessTitle(List<TextItem> texts, FrameCandidate frame, HashSet<TextItem> used)
        {
            double bandTop = frame.MinY + frame.Height * 0.45;

            TextItem best = null;
            foreach (TextItem item in texts)
            {
                if (used.Contains(item)) continue;
                if (item.CenterY > bandTop) continue;
                if (LooksLikeNumber(item.Value) || PaperSizeResolver.ExtractPaperText(item.Value) != null) continue;

                if (best == null ||
                    item.Height > best.Height ||
                    (Math.Abs(item.Height - best.Height) < 0.001 && item.CenterX > best.CenterX))
                {
                    best = item;
                }
            }

            if (best != null) used.Add(best);
            return best != null ? best.Value : null;
        }

        private static string GuessNumber(List<TextItem> texts, FrameCandidate frame, HashSet<TextItem> used)
        {
            double bandTop = frame.MinY + frame.Height * 0.45;

            TextItem best = null;
            foreach (TextItem item in texts)
            {
                if (used.Contains(item)) continue;
                if (item.CenterY > bandTop) continue;
                if (!NumberRegex.IsMatch(item.Value)) continue;

                if (best == null ||
                    item.Height > best.Height ||
                    (Math.Abs(item.Height - best.Height) < 0.001 && item.CenterX > best.CenterX))
                {
                    best = item;
                }
            }

            if (best != null) used.Add(best);
            return best != null ? best.Value : null;
        }

        private static string FindPaperText(List<TextItem> texts)
        {
            foreach (TextItem item in texts.OrderByDescending(t => t.Height))
            {
                string paper = PaperSizeResolver.ExtractPaperText(item.Value);
                if (!string.IsNullOrEmpty(paper)) return paper;
            }

            return null;
        }

        private static bool LooksLikeNumber(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            if (NumberRegex.IsMatch(value)) return true;
            return Regex.IsMatch(value, @"^\d{1,6}$");
        }

        private static string CleanText(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private class FrameCandidate
        {
            public double MinX { get; set; }
            public double MinY { get; set; }
            public double MaxX { get; set; }
            public double MaxY { get; set; }
            public string LayoutName { get; set; }
            public string BlockName { get; set; }
            public string BlockPaperText { get; set; }

            public double Width { get { return MaxX - MinX; } }
            public double Height { get { return MaxY - MinY; } }
            public double Area { get { return Width * Height; } }
            public double CenterY { get { return (MinY + MaxY) / 2.0; } }
        }

        private class TextItem
        {
            public string Value { get; set; }
            public string Tag { get; set; }
            public bool IsAttribute { get; set; }
            public double Height { get; set; }
            public double CenterX { get; set; }
            public double CenterY { get; set; }
        }
    }
}
