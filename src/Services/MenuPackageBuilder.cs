using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace XcTools.Services
{
    /// <summary>
    /// 生成 .cuix（ZIP 容器）菜单包，AutoCAD 与浩辰CAD 共用。
    /// 文件结构以 AutoCAD 2026 官方 acad.CUIX 收编骨架为模板，逐成员一致。
    /// 宿主无关：不引用任何 CAD API。
    /// </summary>
    internal static class MenuPackageBuilder
    {
        public static void Build(
            string path,
            string menuGroupName,
            string displayName,
            string popMenuUid,
            IReadOnlyList<(string Name, string Command, bool SepAfter)> items)
        {
            const string xmlDecl = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n";
            const string ns = " xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"";

            string headerCui =
                xmlDecl +
                $"<CustSection{ns}>\n" +
                "  <FileVersion MajorVersion=\"0\" MinorVersion=\"6\" IncrementalVersion=\"1\" UserVersion=\"1\" />\n" +
                "  <Header>\n" +
                "    <CommonConfiguration>\n" +
                "      <CommonItems>\n" +
                "        <ModifiedRev MajorVersion=\"25\" MinorVersion=\"1\" UserVersion=\"1\" />\n" +
                "      </CommonItems>\n" +
                "    </CommonConfiguration>\n" +
                "  </Header>\n" +
                "</CustSection>\n";

            // ---- MenuGroup.cui：组名 + 全部菜单宏 ----
            var mg = new StringBuilder();
            mg.Append(xmlDecl);
            mg.Append($"<MenuGroup{ns} Name=\"{menuGroupName}\">\n");
            mg.Append("  <MacroGroup Name=\"XcToolsMacros\" Citizen=\"A\">\n");
            foreach (var (name, cmd, _) in items)
            {
                mg.Append($"    <MenuMacro UID=\"ID_XC_{cmd}\">\n");
                mg.Append("      <Macro type=\"Any\">\n");
                mg.Append("        <Revision MajorVersion=\"16\" MinorVersion=\"2\" UserVersion=\"0\" />\n");
                mg.Append("        <ModifiedRev MajorVersion=\"17\" MinorVersion=\"2\" UserVersion=\"0\" />\n");
                mg.Append($"        <Name xlate=\"true\">{name}</Name>\n");
                mg.Append($"        <Command>{cmd} </Command>\n");
                mg.Append("        <HelpString xlate=\"true\" />\n");
                mg.Append("      </Macro>\n");
                mg.Append("    </MenuMacro>\n");
            }
            mg.Append("  </MacroGroup>\n");
            mg.Append("</MenuGroup>\n");

            // ---- PopMenuRoot.cui：菜单栏弹出菜单 ----
            var pr = new StringBuilder();
            pr.Append(xmlDecl);
            pr.Append($"<PopMenuRoot{ns}>\n");
            pr.Append($"  <PopMenu hasDiesel=\"false\" UID=\"{popMenuUid}\">\n");
            pr.Append("    <ModifiedRev MajorVersion=\"25\" MinorVersion=\"1\" UserVersion=\"0\" />\n");
            pr.Append("    <Alias>POP11</Alias>\n");
            pr.Append($"    <Name xlate=\"true\">{displayName}</Name>\n");
            int i = 1;
            foreach (var (name, cmd, sepAfter) in items)
            {
                pr.Append($"    <PopMenuItem IsSeparator=\"false\" hasDiesel=\"false\" UID=\"PMI_XC_{i:D3}\">\n");
                pr.Append("      <ModifiedRev MajorVersion=\"16\" MinorVersion=\"2\" UserVersion=\"0\" />\n");
                pr.Append($"      <NameRef xlate=\"true\">{name}</NameRef>\n");
                pr.Append("      <MenuItem>\n");
                pr.Append($"        <MacroRef MenuMacroID=\"ID_XC_{cmd}\" />\n");
                pr.Append("      </MenuItem>\n");
                pr.Append("    </PopMenuItem>\n");
                if (sepAfter)
                {
                    pr.Append("    <PopMenuItem IsSeparator=\"true\" hasDiesel=\"false\">\n");
                    pr.Append("      <ModifiedRev MajorVersion=\"16\" MinorVersion=\"2\" UserVersion=\"0\" />\n");
                    pr.Append("    </PopMenuItem>\n");
                }
                i++;
            }
            pr.Append("  </PopMenu>\n");
            pr.Append("</PopMenuRoot>\n");

            // ---- 空根存根（与 AutoCAD 收编骨架一致）----
            string[] stubRoots =
            {
                "AcceleratorRoot", "DigitizerButtonRoot", "DoubleClickRoot",
                "ImageMenuRoot", "MouseButtonRoot", "OverrideRoot",
                "QuickAccessToolbarRoot", "QuickPropertiesRoot",
                "RolloverTooltipRoot", "ScreenMenuRoot", "TabletMenuRoot",
                "ToolbarRoot", "ToolPanelRoot"
            };

            string contentTypes =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"cui\" ContentType=\"text/xml\" /><Default Extension=\"xml\" ContentType=\"text/xml\" /><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\" /></Types>";

            string rels =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Type=\"CUI\" Target=\"/Header.cui\" Id=\"RXCTOOLS01\" />" +
                "<Relationship Type=\"CUI\" Target=\"/WorkspaceRoot.cui\" Id=\"RXCTOOLS02\" />" +
                "<Relationship Type=\"CUI\" Target=\"/MenuGroup.cui\" Id=\"RXCTOOLS03\" />" +
                "<Relationship Type=\"CUI\" Target=\"/PopMenuRoot.cui\" Id=\"RXCTOOLS04\" />" +
                "<Relationship Type=\"CUI\" Target=\"/LSPFiles.cui\" Id=\"RXCTOOLS05\" />" +
                "<Relationship Type=\"CUI\" Target=\"/PanelSetRoot.cui\" Id=\"RXCTOOLS06\" />";
            foreach (string r in stubRoots)
                rels += $"<Relationship Type=\"CUI\" Target=\"/{r}.cui\" Id=\"RXCT_{r}\" />";
            rels += "</Relationships>";

            // ---- Menu_Package_Info.xml：包部件清单 ----
            string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.ffffff+00:00");
            var mpi = new StringBuilder();
            mpi.Append(xmlDecl);
            mpi.Append("<MenuPackageParts>\n");
            mpi.Append($"  <PartData PartData_Name=\"/Header.cui\" PartData_Modified=\"{now}\" />\n");
            mpi.Append($"  <PartData PartData_Name=\"/MenuGroup.cui\" PartData_Modified=\"{now}\" />\n");
            mpi.Append($"  <PartData PartData_Name=\"/PopMenuRoot.cui\" PartData_Modified=\"{now}\" />\n");
            mpi.Append($"  <PartData PartData_Name=\"/WorkspaceRoot.cui\" PartData_Modified=\"{now}\" />\n");
            mpi.Append($"  <PartData PartData_Name=\"/LSPFiles.cui\" PartData_Modified=\"{now}\" />\n");
            mpi.Append($"  <PartData PartData_Name=\"/PanelSetRoot.cui\" PartData_Modified=\"{now}\" />\n");
            foreach (string r in stubRoots)
                mpi.Append($"  <PartData PartData_Name=\"/{r}.cui\" PartData_Modified=\"{now}\" />\n");
            mpi.Append($"  <PartData PartData_Name=\"/VirtualMNRRoot\" PartData_Modified=\"{now}\" />\n");
            mpi.Append($"  <PartData PartData_Name=\"/Menu_Package_Info.xml\" PartData_Modified=\"{now}\" />\n");
            mpi.Append("</MenuPackageParts>\n");

            string workspaceRoot =
                xmlDecl +
                $"<WorkspaceRoot{ns}>\n  <WorkspaceConfigRoot />\n</WorkspaceRoot>\n";

            string lspFiles = xmlDecl + $"<LSPFiles{ns} />\n";
            string panelSet = xmlDecl +
                $"<PanelSetRoot{ns}>\n  <ToolPanelSetRoot />\n</PanelSetRoot>\n";

            // ---- 写 ZIP ----
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "[Content_Types].xml", contentTypes);
                WriteEntry(zip, "_rels/.rels", rels);
                WriteEntry(zip, "Header.cui", headerCui);
                WriteEntry(zip, "MenuGroup.cui", mg.ToString());
                WriteEntry(zip, "PopMenuRoot.cui", pr.ToString());
                WriteEntry(zip, "Menu_Package_Info.xml", mpi.ToString());
                WriteEntry(zip, "WorkspaceRoot.cui", workspaceRoot);
                WriteEntry(zip, "LSPFiles.cui", lspFiles);
                WriteEntry(zip, "PanelSetRoot.cui", panelSet);
                foreach (string r in stubRoots)
                    WriteEntry(zip, $"{r}.cui", xmlDecl + $"<{r}{ns} />\n");
            }
        }

        private static void WriteEntry(ZipArchive zip, string name, string content)
        {
            ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false)))
            {
                w.Write(content);
            }
        }
    }
}
