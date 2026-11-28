using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using AtScore = AlphaTab.Model.Score;

namespace Drumpilot.Notation.Import;

/// <summary>
/// The names of a MusicXML file's drum sounds (#177). alphaTab turns a part's unpitched instruments into percussion articulations,
/// one per instrument in the order the notes first use them, but leaves their names out. With the names, Drumpilot's own exports
/// come back exactly ("HiHat Default HalfOpen", "Crash1 Default Choke", "Ride Edge"), which their General MIDI keys cannot say
/// (46, 49 and 59 are also the open hi-hat, the plain crash and a second ride). Other files keep their names too; names that are
/// not Drumpilot's change nothing, the keys decide as before.
/// </summary>
internal static class MusicXmlInstruments
{
    public static void Name(AtScore score, byte[] data, bool compressed)
    {
        XDocument document;
        try
        {
            document = Load(data, compressed);
        }
        catch (Exception e) when (e is XmlException or InvalidDataException or IOException)
        {
            return; // alphaTab read it; without the names it is imported as before
        }
        var names = document.Descendants("score-instrument")
            .Where(e => e.Attribute("id") is not null)
            .GroupBy(e => (string)e.Attribute("id")!)
            .ToDictionary(g => g.Key, g => ((string?)g.First().Element("instrument-name"))?.Trim() ?? "");
        var parts = document.Root?.Elements("part").ToList() ?? [];
        for (var t = 0; t < Math.Min(score.Tracks.Count, parts.Count); t++)
        {
            var articulations = score.Tracks[t].PercussionArticulations;
            if (articulations.Count == 0)
                continue;
            var used = parts[t].Descendants("note").Select(n => (string?)n.Element("instrument")?.Attribute("id")).OfType<string>().Distinct().ToList();
            if (used.Count != articulations.Count)
                continue; // not the order alphaTab is known to use: leave the names out rather than guess
            for (var i = 0; i < used.Count; i++)
                if (string.IsNullOrEmpty(articulations[i].ElementType) && names.TryGetValue(used[i], out var name))
                    articulations[i].ElementType = name;
        }
    }

    private static XDocument Load(byte[] data, bool compressed)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        if (!compressed)
        {
            using var reader = XmlReader.Create(new MemoryStream(data), settings);
            return XDocument.Load(reader);
        }
        // .mxl: a zip whose container names the score (the first XML outside META-INF otherwise).
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        string? root = null;
        if (zip.GetEntry("META-INF/container.xml") is { } container)
        {
            using var reader = XmlReader.Create(container.Open(), settings);
            root = (string?)XDocument.Load(reader).Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path");
        }
        var entry = (root is null ? null : zip.GetEntry(root))
                    ?? zip.Entries.FirstOrDefault(e => !e.FullName.StartsWith("META-INF", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith("xml", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("No score in the archive.");
        using (var reader = XmlReader.Create(entry.Open(), settings))
            return XDocument.Load(reader);
    }
}
