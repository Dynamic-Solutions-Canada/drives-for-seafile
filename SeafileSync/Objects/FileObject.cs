using SeafileSync.Http;

namespace SeafileSync.Objects;

/// <summary>A stored file: its size and the blocks its contents were cut into, in order.</summary>
public sealed record FileObject(long Size, IReadOnlyList<string> BlockIds)
{
    private const int FileType = 1;

    public static readonly FileObject EmptyFile = new(0, []);

    /// <exception cref="SeafileException">The contents are not a file.</exception>
    public static FileObject Parse(ReadOnlySpan<byte> json)
    {
        FileJson file = SeafileHttp.ParseJson(json, ObjectJson.Default.FileJson);
        string[] blocks = file.BlockIds ?? [];

        if (file.Type != FileType || file.Size < 0 || !blocks.All(ObjectId.IsValid))
        {
            throw new SeafileException(SeafileError.UnexpectedAnswer, "A stored file cannot be read.");
        }

        return new FileObject(file.Size, blocks);
    }

    /// <summary>Writes the file's record the way Seafile stores it.</summary>
    /// <returns>The record and its ID. An empty file has <see cref="ObjectId.Empty"/> and is not to be stored.</returns>
    public (string Id, byte[] Contents) Write()
    {
        if (Size == 0)
        {
            return (ObjectId.Empty, []);
        }

        RecordText text = new();
        text.Raw("{\"block_ids\": [");

        for (int i = 0; i < BlockIds.Count; i++)
        {
            text.Raw(i == 0 ? string.Empty : ", ").Quoted(BlockIds[i]);
        }

        byte[] contents = text.Raw("], \"size\": ").Number(Size).Raw(", \"type\": 1, \"version\": 1}").ToBytes();
        return (ObjectId.For(contents), contents);
    }
}
