using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultipleSaveGames;

internal record Member(ulong? Id, string? Character);
internal record Preview(int? Schema, long? Started, DateTimeOffset? Saved, int? Act, int? Floor, int? Ascension,
    string? Mode, bool IsCustom, string? Platform, List<Member> Players);
internal record Slot(string File, string? Name, Preview? Data);

internal static class RunFiles
{
    internal const string Original = "current_run_mp.save";
    internal const string SoloOriginal = "current_run.save";
    private const string SoloPrefix = "MultipleSaveGamesSolo_";
    private const string Prefix = "MultipleSaveGames_";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private const int LegacyLimit = 24;
    internal const int MaxNameLength = 48;
    private static readonly UnicodeEncoding Utf16 = new(false, false, true);
    internal static string Validate(string text)
    {
        string name = text.Trim();
        if (name.Length == 0) throw new ArgumentException("nameEmpty");
        if (name.Length > MaxNameLength || name.Any(char.IsControl)) throw new ArgumentException("nameInvalid");
        try { Utf8.GetByteCount(name); }
        catch (EncoderFallbackException) { throw new ArgumentException("nameInvalid"); }
        return name;
    }

    // Long titles need at most 129 ASCII characters, below the old 144-character
    // worst case. Neither the marker nor the alphabet can split the slot on '_'.
    internal static string EncodeTitle(string text)
    {
        string name = Validate(text);
        if (name.Length <= LegacyLimit) return Convert.ToHexString(Utf8.GetBytes(name));
        return "~" + Convert.ToBase64String(Utf16.GetBytes(name)).Replace('/', '-').Replace('+', '.');
    }

    internal static string NewFile(string text, bool solo = false) =>
        $"{(solo ? SoloPrefix : Prefix)}{Guid.NewGuid():N}_{EncodeTitle(text)}.save";

    internal static string? Origin(string file)
    {
        foreach (var tag in new[] { "regular", "beta" })
            if (file.StartsWith(SoloPrefix + tag + "_", StringComparison.Ordinal) ||
                file.StartsWith(Prefix + tag + "_", StringComparison.Ordinal)) return tag;
        return null;
    }

    internal static string NewBranchFile(string text, bool solo, RunFormat format)
    {
        string file = NewFile(text, solo);
        string? tag = format.Branch switch
        {
            MegaCrit.Sts2.Core.Platform.PlatformBranch.PublicBeta => "beta_",
            MegaCrit.Sts2.Core.Platform.PlatformBranch.Production => "regular_",
            _ => null
        };
        return tag == null ? file : file.Insert(solo ? SoloPrefix.Length : Prefix.Length, tag);
    }

    internal static bool Decode(string file, bool solo, out string? name)
    {
        name = null;
        if (file == (solo ? SoloOriginal : Original)) return true;
        if (file.StartsWith(SoloPrefix, StringComparison.Ordinal) != solo) return false;
        // Historical slots encode the same GUID and UTF-8 title after a single label.
        // Read them in place so backups and previously saved display names stay associated.
        if (!file.EndsWith(".save", StringComparison.Ordinal)) return false;
        bool imported = RunImport.IsCopy(file);
        if (imported) file = file.Remove(solo ? SoloPrefix.Length : Prefix.Length, "import_".Length);
        else if (Origin(file) is { } origin) file = file.Remove(solo ? SoloPrefix.Length : Prefix.Length, origin.Length + 1);
        var parts = file[..^5].Split('_');
        if (parts.Length != 3 || parts[0].Length == 0 || !parts[0].All(char.IsAsciiLetter)
            || !Guid.TryParseExact(parts[1], "N", out _) || parts[2].Length is 0 or > 192) return false;
        // A single zero is outside the even-length hex name encoding. It retains the
        // localized native-slot title without putting the active language into the path.
        if (imported && parts[2] == "0") return true;
        try
        {
            string token = parts[2];
            if (token.StartsWith('~'))
            {
                string decoded = Validate(Utf16.GetString(Convert.FromBase64String(token[1..].Replace('-', '/').Replace('.', '+'))));
                if (EncodeTitle(decoded) != token) return false;
                name = decoded;
            }
            else
            {
                string decoded = Validate(Utf8.GetString(Convert.FromHexString(token)));
                if (decoded.Length > LegacyLimit) return false;
                name = decoded;
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException) { return false; }
        return true;
    }

    private static string? Str(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static long? Number(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n) ? n : null;
    private static int? Count(JsonElement obj, string key) =>
        Number(obj, key) is >= 0 and < int.MaxValue and long n ? (int)n : null;

    internal static Preview ReadPreview(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var players = new List<Member>();
        if (root.TryGetProperty("players", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var p in list.EnumerateArray())
                if (p.ValueKind == JsonValueKind.Object)
                    players.Add(new Member(p.TryGetProperty("net_id", out var id) && id.ValueKind == JsonValueKind.Number
                        && id.TryGetUInt64(out ulong netId) ? netId : null, Str(p, "character_id")));
        int? floor = null;
        if (root.TryGetProperty("map_point_history", out var history) && history.ValueKind == JsonValueKind.Array
            && history.EnumerateArray().All(a => a.ValueKind == JsonValueKind.Array))
            floor = history.EnumerateArray().Sum(a => a.GetArrayLength());
        long? stamp = Number(root, "save_time");
        return new Preview(Count(root, "schema_version"), Number(root, "start_time"), stamp is > 0 and <= 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds(stamp.Value) : null, Count(root, "current_act_index") + 1,
            floor, Count(root, "ascension"), Str(root, "game_mode"),
            root.TryGetProperty("is_custom_game", out var custom) && custom.ValueKind == JsonValueKind.True, Str(root, "platform_type"), players);
    }

    private static Preview? PreviewFor(string path)
    {
        foreach (string candidate in new[] { path, path + ".backup" })
        {
            if (!File.Exists(candidate)) continue;
            try { return ReadPreview(candidate); }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException or OverflowException) { }
        }
        return null;
    }

    // The vanilla slot reuses one filename for successive runs. Include its start time
    // so the next run never inherits the previous run's display name.
    internal static string? Alias(string dir, Slot slot)
    {
        if ((slot.File is Original or SoloOriginal) && slot.Data?.Started is not > 0) return null;
        string key = (slot.File is Original or SoloOriginal) ? $"{slot.File}.{slot.Data!.Started}" : slot.File;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(dir, "MultipleSaveGames", hash + ".name");
    }

    internal static Slot[] List(string dir, bool solo = false) => Discover(dir, solo, null);

    internal static Slot[] Discover(string dir, bool solo, RunFormat? format, Action<string>? trace = null)
    {
        if (!Directory.Exists(dir)) return [];
        var result = new List<Slot>();
        foreach (string file in Directory.EnumerateFiles(dir).Select(Path.GetFileName).OfType<string>()
            .Select(n => n.EndsWith(".backup", StringComparison.Ordinal) ? n[..^7] : n).Distinct(StringComparer.Ordinal))
        {
            if (!Decode(file, solo, out var name)) continue;
            var path = Path.Combine(dir, file);
            Action<string>? report = trace == null ? null : reason =>
                trace($"{Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(file)))[..12]} {reason}");
            var data = format == null ? PreviewFor(path) : VisiblePreview(path, format, report);
            if (format != null && data == null) continue;
            var slot = new Slot(file, name, data);
            if (!solo && file != Original && !file.StartsWith(Prefix, StringComparison.Ordinal)
                && !(slot.Data is { Started: > 0, Platform: not null, Players.Count: > 0 } legacy
                    && legacy.Players.All(p => p.Id.HasValue && p.Character != null)))
            {
                report?.Invoke("missing historical multiplayer metadata");
                continue;
            }
            var alias = Alias(dir, slot);
            if (File.Exists(alias))
                try { slot = slot with { Name = Validate(File.ReadAllText(alias)) }; }
                catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { }
            result.Add(slot);
        }
        trace?.Invoke($"{result.Count} visible local slots");
        return result.OrderByDescending(s => s.Data?.Saved).ThenBy(s => s.File, StringComparer.Ordinal).ToArray();
    }

    internal static Preview? VisiblePreview(string path, RunFormat format, Action<string>? trace = null)
    {
        Preview? Hidden(string reason) { trace?.Invoke(reason); return null; }
        string part = "primary";
        try
        {
            var primary = Missing(path) ? null : ReadPreview(path);
            part = "backup";
            var backup = Missing(path + ".backup") ? null : ReadPreview(path + ".backup");
            var selected = primary ?? backup;
            if (selected?.Schema is not int schema || !format.Readable.Contains(schema))
                return Hidden($"unreadable selected schema ({selected?.Schema?.ToString() ?? "missing"})");
            if (RunImport.IsCopy(Path.GetFileName(path)))
            {
                part = "import journal";
                if (!RunImport.Published(path, selected.Started, format)) return Hidden("missing or incompatible completed import journal");
                if (backup != null && backup.Started != selected.Started) return Hidden("import backup identity differs");
            }
            else if (!format.Visible(Path.GetFileName(path), schema)) return Hidden($"regular source (schema {schema})");
            // Never route a pair with a newer or unidentified fallback into an older reader.
            if (backup != null && (backup.Schema is not int other || !format.Readable.Contains(other)))
                return Hidden($"unreadable backup schema ({backup.Schema?.ToString() ?? "missing"})");
            return selected;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or OverflowException)
        {
            return Hidden($"{part} could not be read ({e.GetType().Name})");
        }
    }

    internal static bool PairAbsent(string dir, Slot slot) =>
        Missing(Path.Combine(dir, slot.File)) && Missing(Path.Combine(dir, slot.File + ".backup"));

    internal static bool IsCurrent(string dir, Slot slot, bool strict = false)
    {
        if (Path.GetFileName(slot.File) != slot.File) return false;
        string path = Path.Combine(dir, slot.File);
        bool primary = !Missing(path), backup = !Missing(path + ".backup");
        if (!primary && !backup) return false;
        bool native = slot.File is Original or SoloOriginal;
        // A named slot can still go through native load/backup repair when its preview is unreadable.
        // When the archive did observe a start time, a different run at the same path is stale.
        if (slot.Data?.Started is not > 0) return !strict && !native;
        if (!strict) return PreviewFor(path)?.Started == slot.Data.Started;
        return (!primary || ReadPreview(path).Started == slot.Data.Started) &&
            (!backup || ReadPreview(path + ".backup").Started == slot.Data.Started);
    }

    internal static void Rename(string dir, Slot slot, string text)
    {
        string name = Validate(text);
        if (!IsCurrent(dir, slot, strict: true))
            throw new IOException("The selected save has changed.");
        var path = Alias(dir, slot) ?? throw new IOException("Missing run identity.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, name, Utf8); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }

    internal sealed record PendingName(string Save, string AliasPath, byte[] Contents);

    // File.Exists also returns false on access errors. Only explicit absence is safe here.
    internal static bool Missing(string path)
    {
        try { File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
    }

    internal static PendingName? CaptureName(string path, bool solo)
    {
        string file = Path.GetFileName(path);
        if (!Decode(file, solo, out _)) return null;
        bool primary = !Missing(path), backup = !Missing(path + ".backup");
        if (!primary && !backup) return null;
        var data = ReadPreview(primary ? path : path + ".backup");
        if (data.Started is not > 0 || primary && backup && ReadPreview(path + ".backup").Started != data.Started) return null;
        var alias = Alias(Path.GetDirectoryName(path)!, new Slot(file, null, data));
        return alias != null && !Missing(alias) ? new PendingName(path, alias, File.ReadAllBytes(alias)) : null;
    }

    internal static void ForgetName(PendingName name)
    {
        if (Missing(name.Save) && Missing(name.Save + ".backup") && !Missing(name.AliasPath) &&
            File.ReadAllBytes(name.AliasPath).AsSpan().SequenceEqual(name.Contents)) File.Delete(name.AliasPath);
    }
}
