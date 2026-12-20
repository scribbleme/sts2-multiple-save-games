using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace MultipleSaveGames;

internal sealed record Naming(string? Mode, string[] Names, HashSet<string> Used, Action<string> Confirm)
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string[] Parse(byte[] bytes)
    {
        ReadOnlySpan<byte> data = bytes;
        Encoding encoding = data.StartsWith(Encoding.Unicode.Preamble) ? new UnicodeEncoding(false, true, true)
            : data.StartsWith(Encoding.BigEndianUnicode.Preamble) ? new UnicodeEncoding(true, true, true)
            : new UTF8Encoding(true, true);
        if (data.StartsWith(encoding.Preamble)) data = data[encoding.Preamble.Length..];
        using var reader = new StringReader(encoding.GetString(data));
        HashSet<string> names = new(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            string text = line.Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            try
            {
                Utf8.GetByteCount(text);
                names.Add(RunFiles.Validate(text));
            }
            catch (ArgumentException) { }
        }
        return names.ToArray();
    }

    internal static string[] Pool(string locale, bool solo, string pool, string[] custom, Func<string, string[]> read)
    {
        if (pool == "custom" && custom.Length > 0) return custom;
        string[] List(string kind)
        {
            var names = read(locale + "_" + kind);
            return names.Length == 0 && locale != "eng" ? read("eng_" + kind) : names;
        }
        HashSet<string> names = new(List("singleplayer"), StringComparer.Ordinal);
        if (!solo) names.UnionWith(List("multiplayer"));
        if (pool == "combined") names.UnionWith(custom);
        return names.ToArray();
    }

    internal string? Pick(string current = "", Random? random = null)
    {
        if (Names.Length == 0) return null;
        random ??= Random.Shared;
        current = current.Trim();
        var free = Names.Where(n => !Used.Contains(n)).ToArray();
        var alternatives = free.Where(n => n != current).ToArray();
        if (alternatives.Length > 0) return alternatives[random.Next(alternatives.Length)];
        if (free.Length > 0) return free[0];

        string basis = Names[random.Next(Names.Length)];
        var cuts = StringInfo.ParseCombiningCharacters(basis);
        for (long i = 2; i <= (long)Used.Count + 3; i++)
        {
            string suffix = FormattableString.Invariant($" ({i})");
            int limit = RunFiles.MaxNameLength - suffix.Length;
            int length = basis.Length <= limit ? basis.Length : cuts.Last(c => c <= limit);
            // An entire name can be a single oversized grapheme.
            if (length == 0) length = char.IsHighSurrogate(basis[limit - 1]) ? limit - 1 : limit;
            string candidate = RunFiles.Validate(basis[..length].TrimEnd() + suffix);
            if (candidate != current && !Used.Contains(candidate)) return candidate;
        }
        return null;
    }
}

internal sealed class NamingFiles(string directory, Action<string> warn)
{
    private static readonly HashSet<string> Reported = [];
    private readonly string settings = Path.Combine(directory, "settings.json");
    private readonly string custom = Path.Combine(directory, "custom_save_names.txt");
    private const string Initial = """
        {
          "schemaVersion": 1,
          "namingMode": null,
          "namePool": "combined"
        }
        """;
    private const string Header = """
        # Multiple Save Games - Custom save names
        #
        # Add one name per line. Save this file as UTF-8.
        # Blank lines and lines starting with # are ignored.
        # Applies to both singleplayer and multiplayer.
        # Set namePool in settings.json to default, combined or custom.
        # If no valid custom names are available, the default names are used.
        # Names must comply with the game's existing mod name validation.
        # Example:
        # My next run
        """;

    private void Report(string source, Exception error)
    {
        string key = source + " " + error.GetType().Name;
        if (Reported.Add(key)) warn("Multiple Save Games naming: " + key);
    }

    private static void Write(string path, string content, byte[]? previous = null)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (file) file.Write(Naming.Utf8.GetBytes(content));
            if (previous == null) File.Move(temp, path);
            else
            {
                if (!File.ReadAllBytes(path).SequenceEqual(previous)) throw new IOException();
                File.Replace(temp, path, null);
            }
        }
        finally { File.Delete(temp); }
    }

    private static void Ensure(string path, string content)
    {
        if (File.Exists(path)) return;
        try { Write(path, content.ReplaceLineEndings("\n") + "\n"); }
        catch (IOException) when (File.Exists(path)) { }
    }

    private (JsonObject Data, string? Mode, string Pool, byte[] Bytes) Read()
    {
        byte[] bytes = File.ReadAllBytes(settings);
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith(Encoding.UTF8.Preamble)) json = json[3..];
        var data = JsonNode.Parse(Naming.Utf8.GetString(json))?.AsObject() ?? throw new InvalidDataException();
        string? mode = data["namingMode"]?.GetValue<string>();
        string? pool = data.ContainsKey("namePool") ? data["namePool"]?.GetValue<string>() : "combined";
        if (data["schemaVersion"]?.GetValue<int>() != 1 ||
            mode is not (null or "manual" or "suggested" or "automatic") ||
            pool is not ("combined" or "custom" or "default")) throw new InvalidDataException();
        return (data, mode, pool, bytes);
    }

    private void Confirm(string mode)
    {
        try
        {
            var current = Read();
            if (current.Mode != null) return;
            current.Data["namingMode"] = mode;
            Write(settings, current.Data.ToJsonString(new() { WriteIndented = true }), current.Bytes);
        }
        catch (Exception e) { Report("settings update", e); }
    }

    private string[] Resource(string key)
    {
        try
        {
            using var stream = typeof(Naming).Assembly.GetManifestResourceStream("SaveNames." + key + ".txt")
                ?? throw new FileNotFoundException();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Naming.Parse(buffer.ToArray());
        }
        catch (Exception e) { Report(key, e); return []; }
    }

    internal Naming Load(string locale, bool solo, HashSet<string> used)
    {
        string? mode = "manual";
        string pool = "default";
        try
        {
            if (directory.Length == 0) throw new IOException();
            Directory.CreateDirectory(directory);
            try { Ensure(settings, Initial); }
            finally { Ensure(custom, Header); }
            var config = Read();
            mode = config.Mode;
            pool = config.Pool;
        }
        catch (Exception e) { Report("settings", e); }
        string[] extra = [];
        if (pool != "default")
        {
            try { extra = Naming.Parse(File.ReadAllBytes(custom)); }
            catch (Exception e) { Report("custom", e); }
        }
        return new(mode, Naming.Pool(locale, solo, pool, extra, Resource), used, Confirm);
    }
}
