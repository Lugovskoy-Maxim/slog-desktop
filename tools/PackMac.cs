#:property PublishAot=false

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;

if (args.Length != 4)
{
    Console.Error.WriteLine("Usage: dotnet run tools/PackMac.cs -- <publish directory> <Slog.png> <NOTICE.txt> <output zip>");
    return 1;
}

string root = Path.GetFullPath(args[0]);
string native = Path.Combine(root, "Slog");
string assembly = Path.Combine(root, "Slog.dll");
if (!File.Exists(native) || !File.Exists(assembly))
    throw new InvalidDataException("The macOS apphost and managed assembly are required.");
string version = Version.Parse(FileVersionInfo.GetVersionInfo(assembly).FileVersion!).ToString(3);
using var reader = new BinaryReader(File.OpenRead(native));
if (reader.ReadUInt32() != 0xFEEDFACF) throw new InvalidDataException("The apphost is not a 64-bit Mach-O binary.");
uint architecture = reader.ReadUInt32();
if (architecture is not (0x01000007 or 0x0100000C)) throw new InvalidDataException("Unknown macOS CPU architecture.");
reader.BaseStream.Position = 16;
uint commands = reader.ReadUInt32();
reader.BaseStream.Position = 32;
bool hasSignature = false;
for (int index = 0; index < commands; index++)
{
    long start = reader.BaseStream.Position;
    uint command = reader.ReadUInt32();
    uint bytes = reader.ReadUInt32();
    if (bytes < 8 || start + bytes > reader.BaseStream.Length) throw new InvalidDataException("Invalid Mach-O command.");
    if (command == 0x1D) hasSignature = reader.ReadUInt32() > 0 && reader.ReadUInt32() > 0;
    reader.BaseStream.Position = start + bytes;
}
if (!hasSignature)
    throw new InvalidDataException("The apphost is missing its ad-hoc Mach-O signature. On a Mac run `codesign --sign - --force <publish>/Slog` and pack again. A publish from Linux does not sign the apphost.");

using (var zip = new ZipArchive(File.Create(args[3]), ZipArchiveMode.Create))
{
const string bundle = "Slog.app/Contents/";
foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
    var entry = zip.CreateEntryFromFile(file, bundle + "MacOS/" + relative, CompressionLevel.Optimal);
    entry.ExternalAttributes = (relative is "Slog" or "createdump" || file.EndsWith(".dylib", StringComparison.Ordinal) ? 0x81ED : 0x81A4) << 16;
}

var licenses = Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[2]))!, "licenses"));
foreach (string file in licenses.Append(args[2]).Order(StringComparer.Ordinal))
    zip.CreateEntryFromFile(file, bundle + "Resources/" + Path.GetFileName(file)).ExternalAttributes = 0x81A4 << 16;

var png = File.ReadAllBytes(args[1]);
var iconEntry = zip.CreateEntry(bundle + "Resources/Slog.icns");
iconEntry.ExternalAttributes = 0x81A4 << 16;
using (var icon = iconEntry.Open())
{
    Span<byte> size = stackalloc byte[4];
    icon.Write("icns"u8);
    BinaryPrimitives.WriteInt32BigEndian(size, png.Length + 16);
    icon.Write(size);
    icon.Write("ic08"u8);
    BinaryPrimitives.WriteInt32BigEndian(size, png.Length + 8);
    icon.Write(size);
    icon.Write(png);
}

var plist = zip.CreateEntry(bundle + "Info.plist");
plist.ExternalAttributes = 0x81A4 << 16;
using (var writer = new StreamWriter(plist.Open()))
    writer.Write($"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><dict>
          <key>CFBundleIdentifier</key><string>local.slog.desktop</string>
          <key>CFBundleName</key><string>Slog</string>
          <key>CFBundleDisplayName</key><string>Слог</string>
          <key>CFBundleExecutable</key><string>Slog</string>
          <key>CFBundlePackageType</key><string>APPL</string>
          <key>CFBundleIconFile</key><string>Slog.icns</string>
          <key>CFBundleShortVersionString</key><string>{version}</string>
          <key>CFBundleVersion</key><string>{version}</string>
          <key>LSMinimumSystemVersion</key><string>14.0</string>
          <key>LSMultipleInstancesProhibited</key><true/>
          <key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
          <key>NSHighResolutionCapable</key><true/>
        </dict></plist>
        """);
}

// A ZIP made on Windows must explicitly identify its mode bits as Unix permissions.
using (var archive = File.Open(args[3], FileMode.Open, FileAccess.ReadWrite))
{
    Span<byte> end = stackalloc byte[22];
    archive.Position = archive.Length - end.Length;
    archive.ReadExactly(end);
    if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054B50)
        throw new InvalidDataException("Missing ZIP directory record.");
    int entryCount = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
    archive.Position = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
    Span<byte> record = stackalloc byte[46];
    for (int index = 0; index < entryCount; index++)
    {
        long start = archive.Position;
        archive.ReadExactly(record);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x02014B50)
            throw new InvalidDataException("Invalid ZIP directory entry.");
        archive.Position = start + 5;
        archive.WriteByte(3);
        archive.Position = start + record.Length + BinaryPrimitives.ReadUInt16LittleEndian(record[28..]) +
            BinaryPrimitives.ReadUInt16LittleEndian(record[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(record[32..]);
    }
}

Console.WriteLine($"{(architecture == 0x0100000C ? "Apple Silicon" : "Intel")} Mach-O with ad-hoc apphost signature: {args[3]}");
return 0;
