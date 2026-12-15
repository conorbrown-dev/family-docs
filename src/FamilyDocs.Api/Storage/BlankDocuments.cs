using System.IO.Compression;
using System.Text;

namespace FamilyDocs.Api.Storage;

/// <summary>
/// Makes empty Word, Excel and PowerPoint files. They are written out here, with only
/// the parts the formats need, so the app ships no one else's template files.
/// </summary>
public static class BlankDocuments
{
    private const string XmlHeader = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""";
    private const string Office = "application/vnd.openxmlformats-officedocument";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Slides = "http://schemas.openxmlformats.org/presentationml/2006/main";

    /// <summary>The bytes of an empty document, or null for a type that can't be made.</summary>
    public static byte[]? Create(string extension) => extension switch
    {
        "docx" => Zip(Docx()),
        "xlsx" => Zip(Xlsx()),
        "pptx" => Zip(Pptx()),
        _ => null,
    };

    private static IEnumerable<(string, string)> Docx() =>
    [
        Types(
            ("/word/document.xml", $"{Office}.wordprocessingml.document.main+xml"),
            ("/word/styles.xml", $"{Office}.wordprocessingml.styles+xml")),
        Rels("_rels/.rels", ("officeDocument", "word/document.xml")),
        Rels("word/_rels/document.xml.rels", ("styles", "styles.xml")),
        // Letter paper with one inch margins.
        ("word/document.xml", $"""<w:document xmlns:w="{Word}"><w:body><w:p/><w:sectPr><w:pgSz w:w="12240" w:h="15840"/><w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="720" w:footer="720" w:gutter="0"/></w:sectPr></w:body></w:document>"""),
        ("word/styles.xml", $"""<w:styles xmlns:w="{Word}"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:cs="Calibri" w:eastAsia="Calibri"/><w:sz w:val="22"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after="160" w:line="259" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults><w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/></w:style></w:styles>"""),
    ];

    private static IEnumerable<(string, string)> Xlsx() =>
    [
        Types(
            ("/xl/workbook.xml", $"{Office}.spreadsheetml.sheet.main+xml"),
            ("/xl/worksheets/sheet1.xml", $"{Office}.spreadsheetml.worksheet+xml"),
            ("/xl/styles.xml", $"{Office}.spreadsheetml.styles+xml")),
        Rels("_rels/.rels", ("officeDocument", "xl/workbook.xml")),
        Rels("xl/_rels/workbook.xml.rels", ("worksheet", "worksheets/sheet1.xml"), ("styles", "styles.xml")),
        ("xl/workbook.xml", $"""<workbook xmlns="{Sheet}" xmlns:r="{Rel}"><sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets></workbook>"""),
        ("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{Sheet}"><sheetData/></worksheet>"""),
        ("xl/styles.xml", $"""<styleSheet xmlns="{Sheet}"><fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="1"><xf xfId="0"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>"""),
    ];

    private static IEnumerable<(string, string)> Pptx()
    {
        var names = $"""xmlns:a="{Drawing}" xmlns:r="{Rel}" xmlns:p="{Slides}" """;
        const string emptyTree = """<p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/></p:spTree>""";
        return
        [
            Types(
                ("/ppt/presentation.xml", $"{Office}.presentationml.presentation.main+xml"),
                ("/ppt/slideMasters/slideMaster1.xml", $"{Office}.presentationml.slideMaster+xml"),
                ("/ppt/slideLayouts/slideLayout1.xml", $"{Office}.presentationml.slideLayout+xml"),
                ("/ppt/slides/slide1.xml", $"{Office}.presentationml.slide+xml"),
                ("/ppt/theme/theme1.xml", $"{Office}.theme+xml")),
            Rels("_rels/.rels", ("officeDocument", "ppt/presentation.xml")),
            Rels("ppt/_rels/presentation.xml.rels",
                ("slideMaster", "slideMasters/slideMaster1.xml"), ("slide", "slides/slide1.xml"), ("theme", "theme/theme1.xml")),
            ("ppt/presentation.xml", $"""<p:presentation {names}><p:sldMasterIdLst><p:sldMasterId id="2147483648" r:id="rId1"/></p:sldMasterIdLst><p:sldIdLst><p:sldId id="256" r:id="rId2"/></p:sldIdLst><p:sldSz cx="12192000" cy="6858000"/><p:notesSz cx="6858000" cy="9144000"/></p:presentation>"""),
            ("ppt/slideMasters/slideMaster1.xml", $"""<p:sldMaster {names}><p:cSld>{emptyTree}</p:cSld><p:clrMap bg1="lt1" tx1="dk1" bg2="lt2" tx2="dk2" accent1="accent1" accent2="accent2" accent3="accent3" accent4="accent4" accent5="accent5" accent6="accent6" hlink="hlink" folHlink="folHlink"/><p:sldLayoutIdLst><p:sldLayoutId id="2147483649" r:id="rId1"/></p:sldLayoutIdLst></p:sldMaster>"""),
            Rels("ppt/slideMasters/_rels/slideMaster1.xml.rels",
                ("slideLayout", "../slideLayouts/slideLayout1.xml"), ("theme", "../theme/theme1.xml")),
            ("ppt/slideLayouts/slideLayout1.xml", $"""<p:sldLayout {names} type="blank"><p:cSld name="Blank">{emptyTree}</p:cSld></p:sldLayout>"""),
            Rels("ppt/slideLayouts/_rels/slideLayout1.xml.rels", ("slideMaster", "../slideMasters/slideMaster1.xml")),
            ("ppt/slides/slide1.xml", $"""<p:sld {names}><p:cSld>{emptyTree}</p:cSld></p:sld>"""),
            Rels("ppt/slides/_rels/slide1.xml.rels", ("slideLayout", "../slideLayouts/slideLayout1.xml")),
            ("ppt/theme/theme1.xml", Theme()),
        ];
    }

    private static string Theme()
    {
        static string Color(string name, string rgb) => $"""<a:{name}><a:srgbClr val="{rgb}"/></a:{name}>""";
        var colors = string.Concat(
            Color("dk1", "000000"), Color("lt1", "FFFFFF"), Color("dk2", "1F2937"), Color("lt2", "F3F4F6"),
            Color("accent1", "2563EB"), Color("accent2", "EA580C"), Color("accent3", "16A34A"),
            Color("accent4", "DC2626"), Color("accent5", "7C3AED"), Color("accent6", "0891B2"),
            Color("hlink", "1D4ED8"), Color("folHlink", "6D28D9"));
        const string font = """<a:latin typeface="Calibri"/><a:ea typeface=""/><a:cs typeface=""/>""";
        const string fill = """<a:solidFill><a:schemeClr val="phClr"/></a:solidFill>""";
        var line = $"""<a:ln w="9525">{fill}</a:ln>""";
        const string effect = """<a:effectStyle><a:effectLst/></a:effectStyle>""";
        static string Three(string item) => item + item + item;

        return $"""<a:theme xmlns:a="{Drawing}" name="Family"><a:themeElements><a:clrScheme name="Family">{colors}</a:clrScheme><a:fontScheme name="Family"><a:majorFont>{font}</a:majorFont><a:minorFont>{font}</a:minorFont></a:fontScheme><a:fmtScheme name="Family"><a:fillStyleLst>{Three(fill)}</a:fillStyleLst><a:lnStyleLst>{Three(line)}</a:lnStyleLst><a:effectStyleLst>{Three(effect)}</a:effectStyleLst><a:bgFillStyleLst>{Three(fill)}</a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>""";
    }

    private static (string, string) Types(params (string Part, string Type)[] parts) =>
        ("[Content_Types].xml",
            """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">"""
            + """<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>"""
            + """<Default Extension="xml" ContentType="application/xml"/>"""
            + string.Concat(parts.Select(p => $"""<Override PartName="{p.Part}" ContentType="{p.Type}"/>"""))
            + "</Types>");

    // Ids are rId1, rId2, ... in the order given.
    private static (string, string) Rels(string path, params (string Type, string Target)[] links) =>
        (path,
            """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">"""
            + string.Concat(links.Select((l, i) => $"""<Relationship Id="rId{i + 1}" Type="{Rel}/{l.Type}" Target="{l.Target}"/>"""))
            + "</Relationships>");

    private static byte[] Zip(IEnumerable<(string Path, string Body)> parts)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, body) in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(XmlHeader);
                writer.Write(body);
            }
        }
        return buffer.ToArray();
    }
}
