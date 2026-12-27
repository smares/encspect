using Encspect.Core;

namespace Encspect.Host;

// The names a reader sees for tag formats in messages. A parser's own name stays its identifier ("APE",
// "Lyrics3"); the text names the version where the parsed tag states one, else both.
internal static class TagNames
{
    public static string Of(string parserName, Node? tag = null)
    {
        string? version = tag?.Value?.ToString();
        char major = version is { Length: > 0 } ? version[0] : ' ';
        return parserName switch
        {
            "APE" => major switch { '1' => "APEv1", '2' => "APEv2", _ => "APEv1 or APEv2" },
            "Lyrics3" => major switch { '1' => "Lyrics3 v1", '2' => "Lyrics3 v2", _ => "Lyrics3 v1 or v2" },
            "Tags" => "Matroska Tags",
            "Content Description Object" or "Extended Content Description Object" or "Metadata Object" or "Metadata Library Object" or "Content Branding Object" => "ASF Metadata",
            _ => parserName,
        };
    }

    // Whether the column lists a tag node of this name once for the file: ASF's metadata objects are one entry.
    public static bool IsOnePerFile(string nodeName) => Of(nodeName) == "ASF Metadata";

    // The entry for a chunk of WAV or AIFF that holds the file's own metadata, or null.
    public static string? OfChunk(Node chunk) => chunk.Name switch
    {
        "List Chunk" => chunk.Value?.ToString() == "INFO" ? "INFO" : null,
        "Broadcast Extension Chunk" => "bext",
        "iXML Chunk" => "iXML",
        "Name Chunk" or "Author Chunk" or "Copyright Chunk" or "Annotation Chunk" or "Comments Chunk" => "AIFF Text Chunks",
        _ => null,
    };

    // Whether the node's children are the chunks of the file: the chunk that holds a WAV or AIFF file, and the group its later chunks
    // are under. The WAV header another format stores is not one, so its chunks are none of the file's metadata.
    public static bool HoldsChunks(Node node, int depth, bool parentHoldsChunks) =>
        depth == 1 ? node.Name is "RIFF" or "RIFX" or "RF64" or "BW64" or "Wave64" or "FORM" : parentHoldsChunks && node.Name == "Further Chunks";
}
