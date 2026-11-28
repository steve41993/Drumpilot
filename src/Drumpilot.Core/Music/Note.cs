using System.Text.Json.Serialization;

namespace Drumpilot.Core.Music;

/// <summary>
/// One hit, positioned by its onset inside the measure. The model is onset-based: notated durations and the split into
/// hand/feet voices are derived by the notation adapter, not stored.
/// </summary>
/// <param name="Offset">Ticks from the start of the measure.</param>
/// <param name="Instrument">Always stored in JSON, even for the first enum value, so files stay readable and robust against enum reordering.</param>
public sealed record Note(
    long Offset,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DrumInstrument Instrument,
    Zone Zone = Zone.Default,
    Dynamic Dynamic = Dynamic.Normal,
    Articulation Articulation = Articulation.None,
    Sticking Sticking = Sticking.None);
