using System.Buffers.Binary;

namespace Headroom.Core;

/// <summary>
/// Estimates a model's triangles from the first bytes of its .mdl file, without loading the model.
/// The header layout is the one Lumina reads (Lumina.Data.Parsing.MdlStructs.ModelFileHeader): Version, StackSize,
/// RuntimeSize (uint each), VertexDeclarationCount, MaterialCount (ushort each), then VertexOffset[3], IndexOffset[3],
/// VertexBufferSize[3] and IndexBufferSize[3] (uint each). IndexBufferSize[0] is the index data of the most detailed
/// level; indices are 16 bit and three make a triangle.
/// </summary>
internal static class ModelHeader
{
    /// <summary>Bytes to read: the header up to and including IndexBufferSize[2].</summary>
    public const int Length = 64;

    private const int IndexBufferSizeOffset = 52;

    /// <summary>Triangles of the most detailed level, or 0 if this doesn't look like a model file.</summary>
    public static long Triangles(ReadOnlySpan<byte> header)
    {
        if (header.Length < Length)
            return 0;
        // Model files start with version 0x0100000X.
        var version = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (version >> 24 != 1)
            return 0;
        var indexBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[IndexBufferSizeOffset..]);
        return indexBytes / 6;
    }

    /// <summary>Reads the header of a model file on disk; 0 if it can't be read.</summary>
    public static long TrianglesOfFile(string path)
    {
        try
        {
            Span<byte> buffer = stackalloc byte[Length];
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
            var read = file.ReadAtLeast(buffer, Length, throwOnEndOfStream: false);
            return Triangles(buffer[..read]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
