using System.Text;
using SeafileSync.Local;

namespace SeafileSync.Tests;

/// <summary>Which shortcuts lead to a program. The Windows tests ask the same about shortcuts that Windows made.</summary>
internal static class ShortcutTests
{
    /// <summary>What a shortcut to a file has, beside where it leads.</summary>
    private const uint ItemList = 0x1;
    private const uint Place = 0x2;
    private const uint Name = 0x4;
    private const uint RelativePath = 0x8;
    private const uint Arguments = 0x20;
    private const uint WideText = 0x80;
    private const uint InstalledProgram = 0x1000;

    public static readonly (string, Func<Task>)[] All =
    [
        ("shortcuts to programs are told from those to documents, folders and websites", Harness.Sync(TellsProgramsApart)),
        ("a shortcut that is cut short or no shortcut at all is taken for no program", Harness.Sync(ForgivesNonsense)),
    ];

    /// <summary>A shortcut as Windows writes it.</summary>
    /// <param name="has">Which parts it has.</param>
    /// <param name="path">Where it leads on a disk.</param>
    /// <param name="end">The rest of that, which Windows splits off for something in a network.</param>
    /// <param name="relative">Where it leads from where it is.</param>
    /// <param name="variables">The same with a variable in it.</param>
    /// <param name="isFolder">Whether it leads to a folder.</param>
    public static byte[] Make(uint has, string path = "", string end = "", string relative = "", string variables = "", bool isFolder = false)
    {
        using MemoryStream file = new();
        using BinaryWriter writer = new(file);
        writer.Write(0x4C);
        writer.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
        writer.Write(has);
        writer.Write(isFolder ? 0x10 : 0x20);
        writer.Write(new byte[0x4C - 0x1C]);

        if ((has & ItemList) != 0)
        {
            writer.Write((ushort)5);
            writer.Write(new byte[5]);
        }

        if ((has & Place) != 0)
        {
            const int header = 0x1C;
            writer.Write(header + path.Length + 1 + end.Length + 1);
            writer.Write(header);
            writer.Write(1);
            writer.Write(0);
            writer.Write(path.Length > 0 ? header : 0);
            writer.Write(0);
            writer.Write(header + path.Length + 1);
            writer.Write(Encoding.Latin1.GetBytes(path + "\0" + end + "\0"));
        }

        foreach ((uint part, string text) in new[] { (Name, "What it is"), (RelativePath, relative), (Arguments, "/new something.exe") })
        {
            if ((has & part) != 0)
            {
                writer.Write((ushort)text.Length);
                writer.Write((has & WideText) != 0 ? Encoding.Unicode.GetBytes(text) : Encoding.Latin1.GetBytes(text));
            }
        }

        if (variables.Length > 0)
        {
            // Another block comes first, which has to be passed over.
            writer.Write(12);
            writer.Write(0xA0000005);
            writer.Write(0);
            writer.Write(0x314);
            writer.Write(0xA0000001);
            writer.Write(Encoding.Latin1.GetBytes(variables.PadRight(260, '\0')));
            writer.Write(new byte[520]);
        }

        writer.Write(0);
        return file.ToArray();
    }

    private static void TellsProgramsApart()
    {
        (string What, string Name, byte[] Contents, bool IsProgram)[] cases =
        [
            ("a program", "App.lnk", Make(ItemList | Place | WideText, @"C:\Program Files\App\App.exe"), true),
            ("a program in capitals", "APP.LNK", Make(Place, @"C:\APP.EXE"), true),
            ("a program in a network", "App.lnk", Make(ItemList | Place, end: @"Tools\App.exe"), true),
            ("an installed program", "Office.lnk", Make(ItemList | InstalledProgram), true),
            ("an app from the Store", "Photos.lnk", Make(ItemList | WideText), true),
            ("a program by a variable", "Explorer.lnk", Make(ItemList | Name | Arguments | WideText, variables: @"%windir%\explorer.exe"), true),
            ("a program by where it is from here", "App.lnk", Make(Name | RelativePath | Arguments | WideText, relative: @"..\App\App.exe"), true),
            ("a document", "Letter.lnk", Make(ItemList | Place | Name | RelativePath | WideText, @"C:\Letters\Letter.docx", relative: @"..\Letters\Letter.docx"), false),
            ("a document with a program's name in it", "Letter.lnk", Make(Place, @"C:\App.exe\Letter.docx"), false),
            ("a document in a network", "Plan.lnk", Make(ItemList | Place, end: @"Plans\Plan.pdf"), false),
            ("a document by a variable", "Letter.lnk", Make(ItemList, variables: @"%USERPROFILE%\Letter.docx"), false),
            ("a folder", "Letters.lnk", Make(ItemList | Place, @"C:\Letters", isFolder: true), false),
            ("a folder that is called like a program", "Tools.lnk", Make(ItemList | Place, @"C:\Tools.com", isFolder: true), false),
            ("a website", "News.url", Address("https://example.com/setup.exe"), false),
            ("a file by its address", "Letter.url", Address("file:///C:/Letters/Letter.docx"), false),
            ("a file by its path", "Letter.url", Address(@"C:\Letters\Letter.docx"), false),
            ("a game", "Game.url", Address("steam://rungameid/10"), true),
            ("a program from a website", "Tool.appref-ms", [1, 2, 3], true),
            ("another file", "App.exe", Make(Place, @"C:\App.exe"), false),
        ];

        foreach ((string what, string name, byte[] contents, bool isProgram) in cases)
        {
            Harness.Equal(isProgram, ProgramShortcut.CanBe(name) && ProgramShortcut.Is(name, contents), $"whether {what} counts as one");
        }

        static byte[] Address(string address) => Encoding.UTF8.GetBytes($"[{{000214A0-0000-0000-C000-000000000046}}]\r\nProp3=19,11\r\n[InternetShortcut]\r\nIDList=\r\nURL={address}\r\nIconIndex=0\r\n");
    }

    private static void ForgivesNonsense()
    {
        byte[] whole = Make(ItemList | Place | Name | RelativePath | WideText, relative: "a.txt", variables: "%x%");

        for (int length = 0; length < whole.Length; length++)
        {
            ProgramShortcut.Is("a.lnk", whole.AsSpan(0, length));
        }

        Random random = new(1);

        for (int i = 0; i < 20_000; i++)
        {
            byte[] damaged = [.. whole];
            damaged[random.Next(0x14, 0x80)] = (byte)random.Next(256);
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            ProgramShortcut.Is("a.lnk", damaged);
        }

        Harness.Check(!ProgramShortcut.Is("a.lnk", []), "an empty file to be taken for none");
        Harness.Check(!ProgramShortcut.Is("a.lnk", "MZ, a program that someone gave the wrong name"u8), "something else to be taken for none");
        Harness.Check(!ProgramShortcut.Is("a.url", []), "an empty address to be taken for none");
    }
}
