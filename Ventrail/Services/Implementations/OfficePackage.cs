using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Ventrail.Services.Implementations;

/// <summary>
/// Reads the parts of an Office file (.xlsx, .pptx), which is a zip of XML files. Parts name each
/// other through ".rels" files. Sizes are limited because files can come from other computers.
/// </summary>
internal sealed class OfficePackage : IDisposable
{
    private const long MaxPartCharacters = 200_000_000;

    private readonly ZipArchive _zip;

    public OfficePackage(byte[] file) => _zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);

    public void Dispose() => _zip.Dispose();

    public XmlReader? Open(string part)
    {
        ZipArchiveEntry? entry = _zip.GetEntry(part);
        return entry is null ? null : XmlReader.Create(entry.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = MaxPartCharacters,
            CloseInput = true
        });
    }

    public XDocument? Load(string part)
    {
        using XmlReader? reader = Open(part);
        return reader is null ? null : XDocument.Load(reader);
    }

    /// <summary>
    /// The r:id of an element. Found by its short name, because "Strict" Office files use another
    /// namespace for it (an element can also have a plain id, which is something else).
    /// </summary>
    public static string? LinkId(XElement element) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Length > 0)?.Value;

    /// <summary>The parts this part refers to: id, the last word of its type, and its full path.</summary>
    public List<(string Id, string Type, string Path)> Related(string part)
    {
        int slash = part.LastIndexOf('/');
        string folder = part[..(slash + 1)];
        XDocument? rels = Load($"{folder}_rels/{part[(slash + 1)..]}.rels");
        return rels?.Root?.Elements()
            .Where(r => (string?)r.Attribute("TargetMode") != "External")
            .Select(r => ((string?)r.Attribute("Id") ?? "", ((string?)r.Attribute("Type") ?? "").Split('/')[^1],
                          FullPath(folder, (string?)r.Attribute("Target") ?? "")))
            .ToList() ?? new();
    }

    // "../notesSlides/notesSlide1.xml" next to "ppt/slides/" → "ppt/notesSlides/notesSlide1.xml"
    private static string FullPath(string folder, string target)
    {
        var parts = new List<string>();
        foreach (string step in (target.StartsWith('/') ? target : folder + target).Split('/'))
        {
            if (step == ".." && parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
            else if (step.Length > 0 && step != "." && step != "..")
            {
                parts.Add(step);
            }
        }
        return string.Join('/', parts);
    }
}
