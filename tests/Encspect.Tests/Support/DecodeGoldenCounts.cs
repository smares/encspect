using System.Text.Json;
using Encspect.Core;
using Encspect.Host;

namespace Encspect.Tests.Support;

// The withheld and gap counts a lossy stream's .decode.json golden holds beside its decoded samples (docs/development.md, "Planned (0.5 item 10)"). The decoders
// report withheld spans through DecodeContext.Withhold and the measurer counts them, so the decode runs of the lossy fixture tests ask for the levels, the
// cheapest measurement, and the golden reads the counts from the stream's measurements. The reasons are named as the report's JSON names them (withheldReasons). Like the report's lostSamples they are written above 0 only, so a stream
// with none reads as before.
internal static class DecodeGoldenCounts
{
    public static MeasureOptions Measure { get; } = new() { Include = MeasurementKinds.Levels };

    public static void Write(Utf8JsonWriter writer, StreamInfo info)
    {
        if (info.Measurements is not { } m)
        {
            return;
        }

        if (m.LostSamples > 0)
        {
            writer.WriteNumber("lostSamples", m.LostSamples);
        }

        if (m.WithheldSamples > 0)
        {
            writer.WriteNumber("withheldSamples", m.WithheldSamples);
            writer.WriteStartObject("withheldReasons");
            for (int i = 0; i < WithholdReasons.Count; i++)
            {
                if (m.WithheldByReason[(WithholdReason)i] > 0)
                {
                    writer.WriteNumber(WithholdReasons.Key((WithholdReason)i), m.WithheldByReason[(WithholdReason)i]);
                }
            }

            writer.WriteEndObject();
        }

        if (m.Gaps > 0)
        {
            writer.WriteNumber("gaps", m.Gaps);
        }

        // The measurer counts withheld and lost positions inside the trimmed range only, while decodedSamples is at the coded stage, so a stream with either states its trims.
        if (m.TrimmedSamples > 0 && (m.WithheldSamples > 0 || m.LostSamples > 0))
        {
            writer.WriteNumber("trimmedSamples", m.TrimmedSamples);
        }
    }
}
