using Encspect.Core;

namespace Encspect.Formats.Mp4;

// What tells tracks apart and groups them: the extended language tag, track kinds and labels, track references, and entity groups with their preselections (ISO/IEC 14496-12 8.3.3,
// 8.4.6, 8.10.4, 8.10.5 and 8.15).
public sealed partial class Mp4Parser
{
    // The flags of a preselection group box (8.15.4.1.3).
    private const uint HasPreselectionTag = 0x1000;
    private const uint HasSelectionPriority = 0x2000;
    private const uint HasInterleavingTag = 0x4000;

    // 8.4.6: a BCP 47 language tag, which counts over the code of the mdhd box.
    private static void ExtendedLanguage(Node node, BoxFields f)
    {
        FullBox(node, f);
        node.Value = f.CString(node, "Language Tag", Explain.ExtendedLanguage);
    }

    // 8.10.4: a scheme that names kinds and, where the scheme has values, one of them.
    private static void TrackKind(Node node, BoxFields f)
    {
        FullBox(node, f);
        string scheme = f.CString(node, "Scheme URI", Explain.KindScheme);
        string value = f.Remaining > 0 ? f.CString(node, "Value", Explain.KindValue) : "";
        node.Value = value.Length > 0 ? value : scheme;
    }

    // 8.10.5.
    private static void Label(Node node, BoxFields f)
    {
        uint flags = FullBox(node, f).Flags;
        node.Add(Node.FromBits("IsGroupLabel", node.Children[^1].Offset + 2, 7, 8, NodeValue.Boolean((flags & 1) != 0), description: Explain.IsGroupLabel));
        f.U16(node, "Label ID", Explain.LabelId);
        f.CString(node, "Language Tag", Explain.LabelLanguage);
        node.Value = f.CString(node, "Text", Explain.LabelText);
    }

    // 8.3.3: a box for each type of reference, which lists track IDs (or track group IDs).
    private static void TrackReferences(State state, Node node, BoxFields f)
    {
        var ids = new List<uint>();
        var seen = new HashSet<uint>();
        bool isInvalid = false;
        long start = f.Position;
        long count = 0;
        while (f.Remaining >= 4)
        {
            if (count++ % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            long at = f.Position;
            uint id = (uint)f.Take(4);
            // Apple's QuickTime File Format ("Finding an original media track from a hint track") allows track ID 0 as an empty reference, in any number.
            isInvalid |= id == 0 ? !state.HasQuickTimeBrand && !state.IsQuickTime : ids.Count < MaxListedEntries && !seen.Add(id);
            if (ids.Count < MaxListedEntries)
            {
                ids.Add(id);
                node.Add(new Node("Track ID", at, 4, NodeValue.Integer(id)) { Description = Explain.ReferencedTrack });
            }
        }

        MoreEntries(node, (uint)Math.Min(count, uint.MaxValue), start + (MaxListedEntries * 4L), f.Position);
        node.Value = ids.Count == 0 ? "no track" : $"{(ids.Count == 1 ? "track" : "tracks")} {string.Join(", ", ids.Take(8))}{(count > 8 ? ", ..." : "")}";
        if (isInvalid)
        {
            state.Findings.Add(Severity.Warning, "mp4.track-reference-invalid", node,
                boxes => $"The {node.Name} reference at 0x{node.Offset:X} names track ID 0 or one track twice, which ISO/IEC 14496-12 8.3.3.3 does not allow{(boxes > 1 ? $"; {Counts.Number(boxes)} references do so" : "")}.");
        }
    }

    // 8.15.3: a group's ID and the IDs of its tracks or items; a preselection (8.15.4.1) adds what its flags say and boxes that describe it.
    private static void EntityGroup(State state, Node node, BoxHeader header, BoxFields f, int depth)
    {
        uint flags = FullBox(node, f).Flags;
        uint group = f.U32(node, "Group ID", Explain.EntityGroupId);
        uint count = f.Count32(node, "Entities", Explain.EntityCount);
        var ids = new List<uint>();
        long start = f.Position;
        for (uint i = 0; i < count && f.Remaining >= 4; i++)
        {
            if (i % 4096 == 0)
            {
                state.Context.CancellationToken.ThrowIfCancellationRequested();
            }

            long at = f.Position;
            uint id = (uint)f.Take(4);
            if (ids.Count < MaxListedEntries)
            {
                ids.Add(id);
                node.Add(new Node("Entity ID", at, 4, NodeValue.Integer(id)) { Description = Explain.EntityId });
            }
        }

        MoreEntries(node, count, start + (MaxListedEntries * 4L), Math.Min(f.End, start + (count * 4L)));
        node.Value = $"group {group} of {string.Join(", ", ids.Take(8))}{(count > 8 ? ", ..." : "")}";
        if (header.Type != "prsl")
        {
            return;
        }

        if ((flags & HasPreselectionTag) != 0)
        {
            f.CString(node, "Preselection Tag", Explain.PreselectionTag);
        }

        if ((flags & HasSelectionPriority) != 0)
        {
            f.U8(node, "Selection Priority", Explain.SelectionPriority);
        }

        if ((flags & HasInterleavingTag) != 0)
        {
            f.CString(node, "Interleaving Tag", Explain.InterleavingTag);
        }

        ReadChildren(state, node, f.Position, header.End, depth + 1);
    }
}
