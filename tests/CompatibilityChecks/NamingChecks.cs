using System.Reflection;
using System.Text;
using System.Text.Json;

internal static class NamingChecks
{
    internal static void Run(Assembly dll, string root)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var naming = dll.GetType("MultipleSaveGames.Naming", true)!;
        var storage = dll.GetType("MultipleSaveGames.NamingFiles", true)!;
        var files = dll.GetType("MultipleSaveGames.RunFiles", true)!;
        List<string> warnings = [];
        var store = Activator.CreateInstance(storage, flags, null, [root, (Action<string>)warnings.Add], null);
        object Load(string locale = "eng", bool solo = true, params string[] used) =>
            storage.GetMethod("Load", flags)!.Invoke(store, [locale, solo, used.ToHashSet()])!;
        string[] Names(object value) => (string[])naming.GetProperty("Names")!.GetValue(value)!;
        string? Mode(object value) => (string?)naming.GetProperty("Mode")!.GetValue(value);
        void Confirm(object value) => ((Action<string>)naming.GetProperty("Confirm")!.GetValue(value)!)("automatic");
        string? Pick(object value, string current = "") =>
            (string?)naming.GetMethod("Pick", flags)!.Invoke(value, [current, new Random(42)]);
        void Check(bool ok, string step)
        {
            if (!ok) throw new Exception("Naming: " + step);
        }
        var initial = Load();
        var settings = Path.Combine(root, "settings.json");
        var custom = Path.Combine(root, "custom_save_names.txt");
        Check(Mode(initial) == null && File.ReadLines(custom).All(s => s.StartsWith('#')), "initial files");
        Check(dll.GetManifestResourceNames().Count(s => s.StartsWith("SaveNames.")) == 32, "embedding");
        foreach (var locale in "deu eng esp fra ind ita jpn kor pol ptb rus spa tha tur zhs zht".Split())
        {
            List<string> expected = [];
            foreach (bool solo in new[] { true, false })
            {
                string key = $"SaveNames.{locale}_{(solo ? "singleplayer" : "multiplayer")}.txt";
                using var reader = new StreamReader(dll.GetManifestResourceStream(key)!, new UTF8Encoding(false,true), false);
                var raw = reader.ReadToEnd();
                var lines = raw.EndsWith('\n') ? raw[..^1].Split('\n') : raw.Split('\n');
                Check(!raw.StartsWith('\uFEFF') && !raw.Contains('\r') && lines.Length == (solo ? 216 : 20), key);
                expected.AddRange(lines);
                Check(Names(Load(locale, solo)).SequenceEqual(expected), "pool " + key);
                foreach (string title in lines)
                {
                    string file = (string)files.GetMethod("NewFile", flags)!.Invoke(null, [title, solo])!;
                    Check((file + ".backup").Length <= 220, "path budget");
                    foreach (string branch in new[] { "regular_", "beta_", "import_" })
                    {
                        object?[] args = [file.Insert(file.IndexOf('_') + 1, branch), solo, null];
                        Check((bool)files.GetMethod("Decode", flags)!.Invoke(null,args)! && (string?)args[2] == title, "roundtrip " + key);
                    }
                }
            }
        }
        Check(warnings.Count == 0 && Names(Load("missing",false)).SequenceEqual(Names(Load("eng",false))), "English fallback");
        File.WriteAllText(settings, """{"schemaVersion":1,"namePool":"custom","extra":5}""", Encoding.UTF8);
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.BigEndianUnicode, Encoding.Unicode, new UTF8Encoding(false) })
        {
            File.WriteAllText(custom, " #comment\r A \r\nA\na\r#\nB#C\nx\ty\n" + new string('x',49), encoding);
            Check(Names(Load()).SequenceEqual(["A","a","B#C"]), "parser");
            Check(Pick(Load("eng",true,"A"),"a") == "B#C", "avoid collisions");
        }
        string basis = new string('a',43) + "😀abc";
        File.WriteAllText(custom, basis);
        Check(Pick(Load("eng",true,basis,new string('a',43)+" (2)")) == new string('a',43)+" (3)", "suffix");
        Confirm(initial);
        using var updated = JsonDocument.Parse(File.ReadAllBytes(settings));
        Check(Mode(Load()) == "automatic" && updated.RootElement.GetProperty("extra").GetInt32() == 5 &&
            Names(Load()).Single() == basis, "merge");
        File.WriteAllText(custom, "");
        Check(Names(Load()).Length == 216 && File.ReadAllText(custom) == "", "empty custom fallback");
        File.WriteAllText(custom, "Unique name\n" + Names(initial)[0]);
        File.WriteAllText(settings, """{"schemaVersion":1,"namingMode":"suggested"}""");
        Check(Names(Load()).Length == 217 && Mode(Load()) == "suggested", "combined deduplication");
        File.WriteAllText(settings, """{"schemaVersion":1,"namePool":"default"}""");
        Check(Names(Load()).Length == 216, "default ignores custom");
        using (var locked = File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Confirm(initial);
            Check(Mode(Load()) == "manual", "locked settings");
        }
        Check(Mode(Load()) == null && !Directory.EnumerateFiles(root,"*.tmp").Any(), "failed confirmation");
        File.WriteAllText(settings, """{"schemaVersion":1,"namePool":"custom"}""");
        File.WriteAllBytes(custom, [65,10,255]);
        Check(Names(Load()).Length == 216, "strict decoder");
        foreach (string invalid in new[] { "{", "[]", "{}", """{"schemaVersion":2}""",
            """{"schemaVersion":1,"namingMode":1}""", """{"schemaVersion":1,"namePool":"unknown"}""" })
        {
            File.WriteAllText(settings, invalid);
            Confirm(initial);
            Check(Mode(Load()) == "manual" && File.ReadAllText(settings) == invalid, "invalid config");
        }
        Check(File.ReadAllBytes(custom).SequenceEqual(new byte[] {65,10,255}), "custom preserved");
        Console.WriteLine("PASS naming, 3776 embedded titles and branch/import round trips");
    }
}
