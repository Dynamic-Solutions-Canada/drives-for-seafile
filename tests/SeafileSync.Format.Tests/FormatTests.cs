using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SeafileSync.Http;
using SeafileSync.Objects;

namespace SeafileSync.Tests;

/// <summary>Reads records captured from a Seafile 13.0.32 server.</summary>
internal static class FormatTests
{
    private const string FolderId = "e2909991fe29bacf57b8eaa4e4299f18fc7af6a5";
    private const string FolderRecord = """{"dirents": [{"id": "aab9a78455aaf01c2779ecc7288ca3c500171b50", "mode": 33188, "modifier": "admin@example.com", "mtime": 1798165563, "name": "hello.txt", "size": 11}], "type": 3, "version": 1}""";
    private const string AccentedId = "8464966f7851cca5790005eee833d3c9bd704e29";
    private const string AccentedRecord = """{"dirents": [{"id": "e2909991fe29bacf57b8eaa4e4299f18fc7af6a5", "mode": 16804, "mtime": 1798165563, "name": "Été"}], "type": 3, "version": 1}""";
    private const string FileId = "aab9a78455aaf01c2779ecc7288ca3c500171b50";
    private const string FileRecord = """{"block_ids": ["2aae6c35c94fcfb415dbe95f408b9ce91ee846ed"], "size": 11, "type": 1, "version": 1}""";

    public static readonly (string, Func<Task>)[] All =
    [
        ("a record's ID is the checksum of its contents", Harness.Sync(IdsMatch)),
        ("a stored folder is read, accents included", Harness.Sync(ReadsFolders)),
        ("a stored file is read", Harness.Sync(ReadsFiles)),
        ("a folder is not taken for a file, nor a file for a folder", ChecksTypes),
        ("records are written byte for byte as the server writes them", Harness.Sync(WritesRecords)),
        ("symbolic links are left out, but not lost", Harness.Sync(LeavesOutLinks)),
        ("a commit is read", Harness.Sync(ReadsCommits)),
        ("a bundle of records is unpacked", Harness.Sync(UnpacksBundles)),
        ("a damaged or cut short bundle is refused", RefusesDamagedBundles),
    ];

    private static void IdsMatch()
    {
        Harness.Equal(FolderId, ObjectId.For(Encoding.UTF8.GetBytes(FolderRecord)), "folder");
        Harness.Equal(AccentedId, ObjectId.For(Encoding.UTF8.GetBytes(AccentedRecord)), "folder with an accented name");
        Harness.Equal(FileId, ObjectId.For(Encoding.UTF8.GetBytes(FileRecord)), "file");
        Harness.Check(!ObjectId.IsValid(FileId.ToUpperInvariant()), "capital letters are not a valid ID");
    }

    private static void ReadsFolders()
    {
        Harness.Same(
            [new FolderEntry("hello.txt", FileId, false, 11, 1798165563, "admin@example.com") { Mode = 33188 }],
            FolderObject.Parse(Encoding.UTF8.GetBytes(FolderRecord)).Entries,
            "the file in the folder");
        Harness.Same(
            [new FolderEntry("Été", FolderId, true, 0, 1798165563, string.Empty) { Mode = 16804 }],
            FolderObject.Parse(Encoding.UTF8.GetBytes(AccentedRecord)).Entries,
            "the folder in the folder");
    }

    private static void ReadsFiles()
    {
        FileObject file = FileObject.Parse(Encoding.UTF8.GetBytes(FileRecord));
        Harness.Equal(11, file.Size, "size");
        Harness.Same(["2aae6c35c94fcfb415dbe95f408b9ce91ee846ed"], file.BlockIds, "blocks");
    }

    private static async Task ChecksTypes()
    {
        await Harness.FailsAsync<SeafileException>(() => Task.Run(() => FileObject.Parse(Encoding.UTF8.GetBytes(FolderRecord))), "a folder read as a file");
        await Harness.FailsAsync<SeafileException>(() => Task.Run(() => FolderObject.Parse(Encoding.UTF8.GetBytes(FileRecord))), "a file read as a folder");
        await Harness.FailsAsync<SeafileException>(() => Task.Run(() => FolderObject.Parse("<html>"u8)), "a web page read as a folder");
    }

    private static void LeavesOutLinks()
    {
        const string record = """{"dirents": [{"id": "aab9a78455aaf01c2779ecc7288ca3c500171b50", "mode": 40960, "mtime": 1, "name": "link"}], "type": 3, "version": 1}""";
        FolderObject folder = FolderObject.Parse(Encoding.UTF8.GetBytes(record));
        Harness.Equal(0, folder.Entries.Count, "entries");
        Harness.Same(["link"], FolderObject.Parse(folder.Write().Contents).Others.Select(entry => entry.Name), "links after writing the folder again");
    }

    private static void WritesRecords()
    {
        foreach ((string id, string record) in new[] { (FolderId, FolderRecord), (AccentedId, AccentedRecord) })
        {
            (string written, byte[] contents) = FolderObject.Parse(Encoding.UTF8.GetBytes(record)).Write();
            Harness.Equal(record, Encoding.UTF8.GetString(contents), "folder");
            Harness.Equal(id, written, "folder's ID");
        }

        Harness.Equal(FileRecord, Encoding.UTF8.GetString(FileObject.Parse(Encoding.UTF8.GetBytes(FileRecord)).Write().Contents), "file");
        Harness.Equal(ObjectId.Empty, FolderObject.EmptyFolder.Write().Id, "an empty folder's ID");
        Harness.Equal(ObjectId.Empty, FileObject.EmptyFile.Write().Id, "an empty file's ID");

        // Quotes, backslashes and control characters are all possible in a name made on Linux.
        FolderEntry awkward = new("a\"b\\c\u0001\n.txt", FileId, false, 1, 1, "x");
        Harness.Same([awkward.Name], FolderObject.Parse(new FolderObject([awkward], []).Write().Contents).Entries.Select(entry => entry.Name), "an awkward name");
    }

    private static void ReadsCommits()
    {
        const string record = """{"commit_id": "041611a0468a4d9bc6338d579fbaebdb1ee53a1c", "repo_id": "b5e4f0ef-d787-46c6-b3d8-e0c9bb168601", "root_id": "bdf31d7b8d7202e0637565e8916327bb6f3f6f38", "creator_name": "admin@example.com", "creator": "0000000000000000000000000000000000000000", "description": "Added \"hello.txt\".", "ctime": 1798165563, "parent_id": "07a057e5816af3f261d9a62e98ef7b583accf09b", "second_parent_id": null, "repo_name": "Photos", "repo_desc": "", "repo_category": "", "encrypted": "false", "version": 1}""";
        byte[] contents = Encoding.UTF8.GetBytes(record);
        Harness.Equal(
            new Commit("041611a0468a4d9bc6338d579fbaebdb1ee53a1c", "bdf31d7b8d7202e0637565e8916327bb6f3f6f38", "Photos", "07a057e5816af3f261d9a62e98ef7b583accf09b", 1798165563, contents),
            Commit.Parse(contents) with { Contents = contents },
            "commit");
    }

    private static void UnpacksBundles()
    {
        byte[] bundle = [.. Bundle(FolderId, FolderRecord), .. Bundle(FileId, FileRecord)];
        Dictionary<string, byte[]> records = ObjectPack.Read(bundle);
        Harness.Same([FolderId, FileId], records.Keys, "IDs");
        Harness.Equal(FileRecord, Encoding.UTF8.GetString(records[FileId]), "contents");
        Harness.Equal(0, ObjectPack.Read(ReadOnlyMemory<byte>.Empty).Count, "records in an empty bundle");
    }

    private static async Task RefusesDamagedBundles()
    {
        byte[] bundle = Bundle(FolderId, FolderRecord);
        await Harness.FailsAsync<SeafileException>(() => Task.Run(() => ObjectPack.Read(bundle.AsMemory(0, bundle.Length - 1))), "cut short in the contents");
        await Harness.FailsAsync<SeafileException>(() => Task.Run(() => ObjectPack.Read(bundle.AsMemory(0, 20))), "cut short in the header");
        await Harness.FailsAsync<SeafileException>(() => Task.Run(() => ObjectPack.Read(Bundle(FileId, FolderRecord))), "contents that do not match the ID");
    }

    private static byte[] Bundle(string id, string record)
    {
        using MemoryStream packed = new();

        using (ZLibStream zlib = new(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(Encoding.UTF8.GetBytes(record));
        }

        byte[] length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)packed.Length);
        return [.. Encoding.ASCII.GetBytes(id), .. length, .. packed.ToArray()];
    }
}
