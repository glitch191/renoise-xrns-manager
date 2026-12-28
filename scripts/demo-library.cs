#:project ../src/renoise-xrns-manager
#:property RestorePackagesWithLockFile=false
#:property PublishAot=false

// Creates a fictional music folder and a matching data folder for screenshots and manual tests.
// Usage: dotnet run scripts/demo-library.cs -- <target folder> [number of songs]
using System.IO.Compression;
using System.Text;
using RenoiseXrnsManager.Data;
using RenoiseXrnsManager.Library;

if (args.Length == 0) { Console.Error.WriteLine("Usage: dotnet run scripts/demo-library.cs -- <target folder> [number of songs]"); return 1; }
var target = Path.GetFullPath(args[0]);
var count = args.Length > 1 ? int.Parse(args[1]) : 36;
if (Directory.Exists(target)) { Console.Error.WriteLine($"The folder already exists: {target}"); return 1; }

string[] first = ["Paper", "Copper", "Night", "Glass", "Harbor", "Velvet", "Static", "Amber", "Low", "Winter", "Hollow", "Signal", "Cedar", "Tidal", "Faded", "Marble", "Dust", "Northern"];
string[] second = ["Lantern", "Arcade", "Bus", "Garden", "Engine", "Letters", "Bloom", "Static", "Orbit", "Machine", "Ferry", "Corridor", "Weather", "Parade", "Circuit", "Meadow"];
string[] folders = ["", "", "Sketches", @"Sketches\2024", "Album drafts", "Remixes"];
string[] tagNames = ["DnB", "Ambient", "Breakcore", "Needs vocals", "Mix issue", "Live set"];
var random = new Random(7);
var music = Directory.CreateDirectory(Path.Combine(target, "Music")).FullName;
var names = new HashSet<string>();
for (var i = 0; names.Count < count; i++)
{
    var name = $"{first[random.Next(first.Length)]} {second[random.Next(second.Length)]}" + (i >= 100 ? $" {i}" : "");
    if (!names.Add(name)) continue;
    var folder = Directory.CreateDirectory(Path.Combine(music, folders[random.Next(folders.Length)])).FullName;
    var modified = new DateTime(2025, 11, 20, 20, 0, 0, DateTimeKind.Utc).AddHours(-random.Next(1, 9000));
    var path = Path.Combine(folder, name + ".xrns");
    WriteSong(path, name, random.Next(70, 180), random.Next(20_000, count > 200 ? 30_000 : 900_000));
    File.SetLastWriteTimeUtc(path, modified);
    if (random.Next(100) >= 55) continue;
    var wav = Path.ChangeExtension(path, ".wav");
    WriteTone(wav, 6 + random.Next(count > 200 ? 1 : 10), 110 * Math.Pow(2, random.Next(24) / 12.0));
    File.SetLastWriteTimeUtc(wav, modified.AddDays(random.Next(100) < 25 ? -3 : 1));
}

var paths = new AppPaths(Path.Combine(target, "Data"));
new Settings { MusicFolder = music }.Save(paths);
var database = new Database(paths.DatabaseFile);
LibrarySync.Run(database, new LibraryScope(music, ["User Library"]), _ => true);
var tags = tagNames.Select(database.GetOrCreateTag).ToArray();
var songs = database.GetSongs();
database.SetStatus(songs.ToDictionary(s => s.Id, _ => (SongStatus)(random.Next(100) switch { < 25 => 0, < 45 => 1, < 62 => 2, < 80 => 3, < 90 => 4, _ => 5 })));
database.SetSongTags(songs.ToDictionary(s => s.Id, _ => (IReadOnlyList<long>)tags.Where(_ => random.Next(100) < 22).ToList()));
foreach (var song in songs.Where(_ => random.Next(100) < 30)) database.SetNote(song.Id, "Fictional note: shorten the intro and check the bass level.");
Console.WriteLine($"Created {count} fictional songs. Start the application with:\nrenoise-xrns-manager.exe --data-dir \"{paths.DataDir}\"");
return 0;

static void WriteSong(string path, string name, int bpm, int padding)
{
    using var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
    using (var writer = new StreamWriter(archive.CreateEntry("Song.xml").Open(), new UTF8Encoding(false)))
        writer.Write($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<RenoiseSong doc_version=\"67\"><GlobalSongData><BeatsPerMin>{bpm}</BeatsPerMin><SongName>{name}</SongName></GlobalSongData></RenoiseSong>");
    // Incompressible content gives the files different sizes.
    var bytes = new byte[padding];
    new Random(padding).NextBytes(bytes);
    using var data = archive.CreateEntry("SampleData/fictional.bin", CompressionLevel.NoCompression).Open();
    data.Write(bytes);
}

static void WriteTone(string path, int seconds, double frequency)
{
    const int rate = 22050;
    var samples = rate * seconds;
    using var writer = new BinaryWriter(File.Create(path));
    writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
    writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
    writer.Write("data"u8); writer.Write(samples * 2);
    for (var i = 0; i < samples; i++) writer.Write((short)(6000 * Math.Sin(2 * Math.PI * frequency * i / rate) * Math.Min(1, (samples - i) / 5000.0)));
}
