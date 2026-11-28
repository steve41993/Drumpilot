using Drumpilot.Core.Music;
using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>A remembered voice for an imported sound without a voice of its own (table <c>ImportChoices</c>, #122).</summary>
public sealed class ImportChoiceItem
{
    public int Id { get; set; }
    public int ProfileId { get; set; } = 1;

    /// <summary>The sound's General MIDI key.</summary>
    public int Key { get; set; }

    /// <summary>The voice; null = ignore the sound.</summary>
    public DrumInstrument? Instrument { get; set; }

    public Zone Zone { get; set; }
    public Articulation Articulation { get; set; }
}

/// <summary>What the player chose for a sound (key): a voice, or <see cref="Instrument"/> null to ignore it.</summary>
public sealed record RememberedSound(int Key, DrumInstrument? Instrument, Zone Zone = Zone.Default, Articulation Articulation = Articulation.None);

/// <summary>The import review's remembered choices (#122): one per sound key, the latest choice wins.</summary>
public sealed class ImportChoiceRepository(string databasePath)
{
    public IReadOnlyList<RememberedSound> List()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.ImportChoices.AsNoTracking().OrderBy(c => c.Key).Select(c => new RememberedSound(c.Key, c.Instrument, c.Zone, c.Articulation)).ToList();
    }

    public void Remember(IEnumerable<RememberedSound> choices)
    {
        using var db = DrumpilotDb.Open(databasePath);
        foreach (var choice in choices)
        {
            var item = db.ImportChoices.FirstOrDefault(c => c.Key == choice.Key);
            if (item is null)
                db.ImportChoices.Add(item = new ImportChoiceItem { Key = choice.Key });
            (item.Instrument, item.Zone, item.Articulation) = (choice.Instrument, choice.Zone, choice.Articulation);
        }
        db.SaveChanges();
    }

    public int Forget()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.ImportChoices.ExecuteDelete();
    }
}
