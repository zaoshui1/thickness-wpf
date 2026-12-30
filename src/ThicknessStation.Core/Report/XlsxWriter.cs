using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ThicknessStation.Core.Report
{
    /// <summary>一张工作表：表头 + 数据行 + 列宽。</summary>
    public sealed class XlsxSheet
    {
        public string Name = "Sheet1";
        public string Title;
        public readonly List<string> Headers = new List<string>();
        public readonly List<object[]> Rows = new List<object[]>();
        public readonly List<double> ColumnWidths = new List<double>();
    }

    /// <summary>
    /// 最小 Open XML（.xlsx）写入器：只用到表格、表头样式、数值四位小数格式，
    /// 以及结果列的绿 / 红底填充（#00B050 / #FF0000）。
    /// 不依赖 Excel 与第三方库，部署时不用带 DLL。
    /// </summary>
    public static class XlsxWriter
    {
        private const int StyleDefault = 0;
        private const int StyleHeader = 1;
        private const int StyleNumber = 2;
        private const int StyleText = 3;
        private const int StylePass = 4;
        private const int StyleFail = 5;

        public static void Write(string path, XlsxSheet sheet)
        {
            if (sheet == null) throw new ArgumentNullException("sheet");

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            if (File.Exists(path)) File.Delete(path);

            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "[Content_Types].xml", ContentTypes());
                WriteEntry(zip, "_rels/.rels", RootRels());
                WriteEntry(zip, "xl/workbook.xml", Workbook(sheet.Name));
                WriteEntry(zip, "xl/_rels/workbook.xml.rels", WorkbookRels());
                WriteEntry(zip, "xl/styles.xml", Styles());
                WriteEntry(zip, "xl/worksheets/sheet1.xml", SheetXml(sheet));
            }
        }

        private static void WriteEntry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var stream = entry.Open())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(content);
            }
        }

        private static string ContentTypes()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                   "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                   "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                   "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                   "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                   "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                   "</Types>";
        }

        private static string RootRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                   "</Relationships>";
        }

        private static string Workbook(string sheetName)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
                   "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                   "<sheets><sheet name=\"" + Escape(sheetName) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
                   "</workbook>";
        }

        private static string WorkbookRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                   "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                   "</Relationships>";
        }

        private static string Styles()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                   "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.0000\"/></numFmts>" +
                   "<fonts count=\"2\">" +
                   "<font><sz val=\"11\"/><name val=\"宋体\"/></font>" +
                   "<font><b/><sz val=\"11\"/><name val=\"宋体\"/></font>" +
                   "</fonts>" +
                   "<fills count=\"4\">" +
                   "<fill><patternFill patternType=\"none\"/></fill>" +
                   "<fill><patternFill patternType=\"gray125\"/></fill>" +
                   "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF00B050\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                   "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFF0000\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                   "</fills>" +
                   "<borders count=\"2\">" +
                   "<border><left/><right/><top/><bottom/><diagonal/></border>" +
                   "<border><left style=\"thin\"><color rgb=\"FFD3DAE4\"/></left><right style=\"thin\"><color rgb=\"FFD3DAE4\"/></right>" +
                   "<top style=\"thin\"><color rgb=\"FFD3DAE4\"/></top><bottom style=\"thin\"><color rgb=\"FFD3DAE4\"/></bottom><diagonal/></border>" +
                   "</borders>" +
                   "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                   "<cellXfs count=\"6\">" +
                   "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                   "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\">" +
                   "<alignment horizontal=\"center\" vertical=\"center\"/></xf>" +
                   "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>" +
                   "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\"/>" +
                   "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\">" +
                   "<alignment horizontal=\"center\" vertical=\"center\"/></xf>" +
                   "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\">" +
                   "<alignment horizontal=\"center\" vertical=\"center\"/></xf>" +
                   "</cellXfs>" +
                   "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
                   "</styleSheet>";
        }

        private static string SheetXml(XlsxSheet sheet)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");

            int totalColumns = Math.Max(sheet.Headers.Count, CountColumns(sheet));
            sb.Append("<dimension ref=\"A1:").Append(ColumnName(totalColumns)).Append(sheet.Rows.Count + 1).Append("\"/>");

            if (sheet.ColumnWidths.Count > 0)
            {
                sb.Append("<cols>");
                for (int i = 0; i < sheet.ColumnWidths.Count; i++)
                {
                    sb.Append("<col min=\"").Append(i + 1).Append("\" max=\"").Append(i + 1)
                      .Append("\" width=\"").Append(sheet.ColumnWidths[i].ToString("0.##", CultureInfo.InvariantCulture))
                      .Append("\" customWidth=\"1\"/>");
                }
                sb.Append("</cols>");
            }

            sb.Append("<sheetData>");
            int rowIndex = 1;

            if (!string.IsNullOrEmpty(sheet.Title))
            {
                sb.Append("<row r=\"").Append(rowIndex).Append("\">");
                sb.Append("<c r=\"A").Append(rowIndex).Append("\" s=\"").Append(StyleHeader).Append("\" t=\"inlineStr\"><is><t>")
                  .Append(Escape(sheet.Title)).Append("</t></is></c>");
                sb.Append("</row>");
                rowIndex++;
            }

            if (sheet.Headers.Count > 0)
            {
                sb.Append("<row r=\"").Append(rowIndex).Append("\">");
                for (int c = 0; c < sheet.Headers.Count; c++)
                {
                    sb.Append("<c r=\"").Append(ColumnName(c + 1)).Append(rowIndex).Append("\" s=\"").Append(StyleHeader).Append("\" t=\"inlineStr\"><is><t>")
                      .Append(Escape(sheet.Headers[c])).Append("</t></is></c>");
                }
                sb.Append("</row>");
                rowIndex++;
            }

            foreach (var row in sheet.Rows)
            {
                sb.Append("<row r=\"").Append(rowIndex).Append("\">");
                for (int c = 0; c < row.Length; c++)
                {
                    AppendCell(sb, c + 1, rowIndex, row[c]);
                }
                sb.Append("</row>");
                rowIndex++;
            }

            sb.Append("</sheetData></worksheet>");
            return sb.ToString();
        }

        private static int CountColumns(XlsxSheet sheet)
        {
            int max = 0;
            foreach (var row in sheet.Rows)
            {
                if (row.Length > max) max = row.Length;
            }
            return max;
        }

        private static void AppendCell(StringBuilder sb, int column, int row, object value)
        {
            string reference = ColumnName(column) + row;

            if (value == null)
            {
                sb.Append("<c r=\"").Append(reference).Append("\" s=\"").Append(StyleText).Append("\"/>");
                return;
            }

            if (value is double || value is float || value is decimal || value is int || value is long)
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                sb.Append("<c r=\"").Append(reference).Append("\" s=\"").Append(StyleNumber).Append("\"><v>")
                  .Append(number.ToString("0.####", CultureInfo.InvariantCulture)).Append("</v></c>");
                return;
            }

            string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            int style = StyleText;
            if (string.Equals(text, "Pass", StringComparison.OrdinalIgnoreCase)) style = StylePass;
            else if (string.Equals(text, "Fail", StringComparison.OrdinalIgnoreCase)) style = StyleFail;

            sb.Append("<c r=\"").Append(reference).Append("\" s=\"").Append(style).Append("\" t=\"inlineStr\"><is><t>")
              .Append(Escape(text)).Append("</t></is></c>");
        }

        /// <summary>1 → A、27 → AA。</summary>
        public static string ColumnName(int index)
        {
            var sb = new StringBuilder();
            int value = index;
            while (value > 0)
            {
                int remainder = (value - 1) % 26;
                sb.Insert(0, (char)('A' + remainder));
                value = (value - 1) / 26;
            }
            return sb.ToString();
        }

        private static string Escape(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                       .Replace("\"", "&quot;").Replace("'", "&apos;");
        }
    }
}
