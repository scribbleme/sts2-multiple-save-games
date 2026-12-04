using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultipleSaveGames;

internal static class RunImport
{
    private sealed record Receipt(string Target, long Start, int Schema, string? PrimaryHash, string? BackupHash, string? AliasHash);
    private const string Solo = "MultipleSaveGamesSolo_import_", Multi = "MultipleSaveGames_import_";
    internal static bool IsCopy(string file) => file.StartsWith(Solo, StringComparison.Ordinal) || file.StartsWith(Multi, StringComparison.Ordinal);
    private static string Imports(string dir) => Path.Combine(dir, "MultipleSaveGames", "imports");
    private static Receipt Read(string folder) => JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(Path.Combine(folder,"receipt.json")))
        ?? throw new IOException("Missing import identity.");

    internal static bool Published(string path, long? start, RunFormat format)
    {
        string file = Path.GetFileName(path);
        string prefix = file.StartsWith(Solo, StringComparison.Ordinal) ? Solo : Multi;
        var id = file[prefix.Length..].Split('_')[0];
        if (!Guid.TryParseExact(id, "N", out _)) return false;
        string folder = Path.Combine(Imports(Path.GetDirectoryName(path)!), id);
        if (!File.Exists(Path.Combine(folder,"complete"))) return false;
        var receipt = Read(folder);
        return receipt.Target == file && receipt.Start == start && format.Readable.Contains(receipt.Schema);
    }

    private static long Start(JsonElement data)
    {
        long time = data.GetProperty("start_time").GetInt64();
        return time > 0 ? time : throw new InvalidDataException("Unknown native run identity.");
    }

    // Replace exactly the integer token. All other bytes, including unknown fields, survive.
    private static byte[] Rekey(byte[] bytes, long expected, long target)
    {
        var reader = new Utf8JsonReader(bytes);
        int start = -1, end = -1;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1 || !reader.ValueTextEquals("start_time")) continue;
            if (start >= 0 || !reader.Read() || reader.GetInt64() != expected) throw new InvalidDataException("Conflicting run identity.");
            start = checked((int)reader.TokenStartIndex);
            end = checked((int)reader.BytesConsumed);
        }
        if (start < 0) throw new InvalidDataException("Missing native identity.");
        using var output = new MemoryStream();
        output.Write(bytes.AsSpan(0,start));
        output.Write(Encoding.ASCII.GetBytes(target.ToString(CultureInfo.InvariantCulture)));
        output.Write(bytes.AsSpan(end));
        return output.ToArray();
    }

    private static bool MatchesSource(byte[] candidate, byte[]? source, long sourceStart, ref long? copyStart,
        RunFormat format, Func<JsonDocument,int,int,JsonObject?>? migrate)
    {
        if (source == null) return false;
        try
        {
            using var json = JsonDocument.Parse(candidate);
            long start = Start(json.RootElement);
            if (start == sourceStart || copyStart.HasValue && copyStart.Value != start) return false;
            using var expected = JsonDocument.Parse(Rekey(source, sourceStart, start));
            if (!JsonElement.DeepEquals(json.RootElement, expected.RootElement) &&
                !MatchesMigratedCopy(expected, json, format, migrate)) return false;
            copyStart = start;
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or
            FormatException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static bool MatchesMigratedCopy(JsonDocument source, JsonDocument candidate, RunFormat format,
        Func<JsonDocument,int,int,JsonObject?>? migrate)
    {
        if (migrate == null || !source.RootElement.TryGetProperty("schema_version",out var sourceSchema) ||
            !candidate.RootElement.TryGetProperty("schema_version",out var targetSchema) ||
            !sourceSchema.TryGetInt32(out int from) || !targetSchema.TryGetInt32(out int to) ||
            from >= to || !format.Readable.Contains(from) || !format.Readable.Contains(to)) return false;
        var expected = migrate(source, from, to);
        var actual = migrate(candidate, to, to);
        if (expected == null || actual == null) return false;
        // The native writer emits this default even when the migration leaves it absent.
        if (to is 21 or 22 && !expected.ContainsKey("is_custom_game")) expected["is_custom_game"] = false;
        expected["schema_version"] = to;
        // Resuming alone increments this counter. Every other gameplay field must match.
        if (expected["num_reloads"] is not JsonValue oldReloads || !oldReloads.TryGetValue<int>(out int before) ||
            actual["num_reloads"] is not JsonValue newReloads || !newReloads.TryGetValue<int>(out int after) ||
            before < 0 || after < before) return false;
        expected["num_reloads"] = after;
        return JsonNode.DeepEquals(expected, actual);
    }

    private static bool SameSave(byte[] observed, byte[] staged)
    {
        if (observed.AsSpan().SequenceEqual(staged)) return true;
        try
        {
            using var actual = JsonDocument.Parse(observed);
            using var expected = JsonDocument.Parse(staged);
            return JsonElement.DeepEquals(actual.RootElement, expected.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static (int Imported, int Conflicts) Copy(string dir, bool solo, RunFormat format, Action validate,
        Func<long,bool> historyExists, Func<string,byte[]?> readRemote, Action<string> warn, bool recoverHost = false,
        Func<JsonDocument,int,int,JsonObject?>? migrate = null)
    {
        validate();
        if (!format.PublicBeta) throw new InvalidOperationException("Import requires the public beta.");
        if (!Directory.Exists(dir)) return (0, 0);
        var candidates = recoverHost && !solo ? FutureHost(dir, format, warn).ToArray() : recoverHost ? [] :
            RunFiles.List(dir,solo).Select(slot => (Slot: slot, Primary: Path.Combine(dir, slot.File), Backup: Path.Combine(dir, slot.File + ".backup"))).ToArray();
        if (candidates.Length == 0) return (0, 0);
        var imports = Directory.CreateDirectory(Imports(dir)).FullName;
        using var gate = new FileStream(Path.Combine(imports,"import.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var owners = new Dictionary<long, HashSet<string>>();
        void Reserve(long time, string owner)
        {
            if (!owners.TryGetValue(time, out var names)) owners[time] = names = new(StringComparer.Ordinal);
            names.Add(owner);
        }
        foreach (var path in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(".backup",StringComparison.Ordinal)) name = name[..^7];
            if (!RunFiles.Decode(name,true,out _) && !RunFiles.Decode(name,false,out _)) continue;
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            Reserve(Start(json.RootElement), name);
        }
        foreach (var prior in Directory.EnumerateDirectories(imports))
            if (Guid.TryParseExact(Path.GetFileName(prior),"N",out _))
            {
                var previous = Read(prior);
                Reserve(previous.Start, previous.Target);
            }

        int count = 0, conflicts = 0;
        void Conflict(string id, string reason)
        {
            conflicts++;
            warn($"Import skipped for {(solo ? "solo" : "hosted")} run {id}: {reason}.");
        }
        bool IdentityTaken(long start, string target) =>
            owners.TryGetValue(start, out var names) && !names.SetEquals([target]) || historyExists(start);
        foreach (var (slot, primary, backup) in candidates)
        {
            validate();
            if (IsCopy(slot.File) || slot.Data?.Started is not > 0 || slot.Data.Schema is not int schema ||
                !format.Readable.Contains(schema) || format.RegularSource(slot.File, schema) == recoverHost) continue;
            long sourceTime = slot.Data.Started.Value;
            string sourceKey = (recoverHost ? "future/" : "") + slot.File + "/" + sourceTime.ToString(CultureInfo.InvariantCulture);
            string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceKey)))[..32];
            string folder = Path.Combine(imports,id);
            if (!RunFiles.Missing(Path.Combine(folder,"complete"))) continue;
            if (!Directory.Exists(folder))
            {
                var files = new Dictionary<string,byte[]>();
                string? rejection = null;
                foreach (var (path, key) in new[]{(primary, "primary"),(backup,"backup")})
                {
                    if (RunFiles.Missing(path)) continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    using var data = JsonDocument.Parse(bytes);
                    var run = data.RootElement;
                    if (!run.TryGetProperty("schema_version", out var schemaValue) || schemaValue.ValueKind != JsonValueKind.Number ||
                        !schemaValue.TryGetInt32(out int version) || Start(run) != sourceTime ||
                        !format.Readable.Contains(version) || format.RegularSource(slot.File, version) == recoverHost ||
                        !run.TryGetProperty("players",out var party) || party.ValueKind != JsonValueKind.Array || party.GetArrayLength() < 1 ||
                        solo && party.GetArrayLength() != 1)
                    {
                        rejection = $"incompatible {key} schema, identity or player count";
                        break;
                    }
                    string? mode = run.TryGetProperty("game_mode", out var value) && value.ValueKind == JsonValueKind.String
                        ? value.GetString() : null;
                    if (!recoverHost && (mode == "daily" || run.TryGetProperty("daily_time", out var daily) && daily.ValueKind != JsonValueKind.Null))
                    {
                        rejection = "Daily leaderboard run";
                        break;
                    }
                    if (!recoverHost && mode is not ("standard" or "custom"))
                    {
                        rejection = $"unsupported {key} game mode";
                        break;
                    }
                    files.Add(key,bytes);
                }
                if (rejection != null || files.Count == 0)
                {
                    warn($"Import source {id} excluded: {rejection ?? "source files disappeared"}.");
                    continue;
                }
                string sourceAlias = RunFiles.Alias(dir,slot)!;
                byte[]? alias = RunFiles.Missing(sourceAlias) ? null : File.ReadAllBytes(sourceAlias);
                RunFiles.Decode(slot.File,solo,out var title);
                string encoded = title == null ? "0" : Convert.ToHexString(Encoding.UTF8.GetBytes(title));
                string targetName = (solo ? Solo : Multi) + id + "_" + encoded + ".save";
                long? existingStart = recoverHost ? sourceTime : null;
                string? conflict = null;
                var existing = new Dictionary<string, byte[]>();
                foreach (var (suffix, key) in new[]{("", "primary"),(".backup","backup")})
                {
                    string file = targetName + suffix;
                    string path = Path.Combine(dir, file);
                    files.TryGetValue(key, out var source);
                    if (!RunFiles.Missing(path))
                    {
                        var local = File.ReadAllBytes(path);
                        if (!(recoverHost ? source != null && local.AsSpan().SequenceEqual(source) :
                            MatchesSource(local, source, sourceTime, ref existingStart, format, migrate)))
                        {
                            conflict = $"local {key} differs from the expected import";
                            break;
                        }
                        existing.Add(key, local);
                    }
                    if (readRemote(file) is not { } remote) continue;
                    if (!(recoverHost ? source != null && remote.AsSpan().SequenceEqual(source) :
                        MatchesSource(remote, source, sourceTime, ref existingStart, format, migrate)))
                    {
                        conflict = $"Steam Remote Storage {key} differs from the expected import";
                        break;
                    }
                    existing.TryAdd(key, remote);
                }
                string targetAlias = RunFiles.Alias(dir, new Slot(targetName, null, null))!;
                if (conflict == null && !RunFiles.Missing(targetAlias) && (!existingStart.HasValue || alias == null ||
                    !File.ReadAllBytes(targetAlias).AsSpan().SequenceEqual(alias)))
                    conflict = "local name sidecar already exists";
                if (conflict == null && existingStart is long priorStart && IdentityTaken(priorStart, targetName))
                    conflict = "the existing copy's identity belongs to another run or history entry";
                if (conflict != null)
                {
                    Conflict(id, conflict);
                    continue;
                }
                long stamp = existingStart ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1;
                if (!existingStart.HasValue)
                {
                    long limit = stamp - 1024;
                    while (owners.ContainsKey(stamp) || historyExists(stamp))
                        if (--stamp <= limit) throw new IOException("No free native history identity.");
                }
                var copies = files.ToDictionary(item => item.Key,
                    item => recoverHost ? item.Value :
                        existing.TryGetValue(item.Key, out var saved) ? saved : Rekey(item.Value, sourceTime, stamp));
                if (alias != null) copies.Add("alias",alias);
                string? HashOf(string key) => copies.TryGetValue(key,out var data) ? Convert.ToHexString(SHA256.HashData(data)) : null;
                var receipt = new Receipt(targetName,stamp,format.Readable.Max(),
                    HashOf("primary"),HashOf("backup"),HashOf("alias"));
                Reserve(stamp, receipt.Target);
                string stage = Directory.CreateDirectory(Path.Combine(imports,"stage-"+Guid.NewGuid().ToString("N"))).FullName;
                try
                {
                    foreach (var item in copies) File.WriteAllBytes(Path.Combine(stage,item.Key),item.Value);
                    File.WriteAllText(Path.Combine(stage,"receipt.json"),JsonSerializer.Serialize(receipt));
                    validate();
                    if (recoverHost && (!RunFiles.Missing(Path.Combine(dir, slot.File)) ||
                        !RunFiles.Missing(Path.Combine(dir, slot.File + ".backup")))) throw new IOException("Native host slot reappeared during recovery.");
                    foreach (var (original, key) in new[]{(primary, "primary"),(backup,"backup")})
                    {
                        if (files.TryGetValue(key, out var captured) ? !File.ReadAllBytes(original).AsSpan().SequenceEqual(captured) :
                            !RunFiles.Missing(original)) throw new IOException("Import source changed.");
                    }
                    if (alias == null ? !RunFiles.Missing(sourceAlias) : !File.ReadAllBytes(sourceAlias).AsSpan().SequenceEqual(alias))
                        throw new IOException("Import source name changed.");
                    Directory.Move(stage,folder);
                }
                finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
            }

            validate();
            if (recoverHost && (!RunFiles.Missing(Path.Combine(dir, slot.File)) ||
                !RunFiles.Missing(Path.Combine(dir, slot.File + ".backup")))) throw new IOException("Native host slot reappeared during recovery.");
            var registered = Read(folder);
            if (!registered.Target.StartsWith((solo ? Solo : Multi)+id+"_", StringComparison.Ordinal) ||
                !RunFiles.Decode(registered.Target,solo,out _) || Path.GetFileName(registered.Target) != registered.Target ||
                registered.PrimaryHash == null && registered.BackupHash == null ||
                !format.Readable.Contains(registered.Schema) || !owners[registered.Start].SetEquals([registered.Target]) ||
                historyExists(registered.Start)) throw new IOException("Invalid pending import.");
            bool remoteConflict = false;
            foreach (var (suffix, key, hash) in new[]{("", "primary", registered.PrimaryHash),(".backup", "backup", registered.BackupHash)})
                if (readRemote(registered.Target + suffix) is { } remote &&
                    (hash == null || !SameSave(remote, File.ReadAllBytes(Path.Combine(folder, key)))))
                {
                    Conflict(id, $"Steam Remote Storage {(suffix.Length == 0 ? "primary" : "backup")} differs from the staged import");
                    remoteConflict = true;
                    break;
                }
            if (remoteConflict) continue;
            var target = Path.Combine(dir,registered.Target);
            var sidecar = RunFiles.Alias(dir,new Slot(registered.Target,null,null))!;
            var destinations = new[]{("alias",sidecar,registered.AliasHash),
                ("backup",target+".backup",registered.BackupHash),("primary",target,registered.PrimaryHash)};
            var pendingFiles = new List<(string Input, string Destination)>();
            foreach (var (key,destination,hash) in destinations)
            {
                validate();
                var input = Path.Combine(folder,key);
                if (hash == null)
                {
                    if (!RunFiles.Missing(input) || !RunFiles.Missing(destination)) throw new IOException("Unexpected file at import destination.");
                    continue;
                }
                if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(input))) != hash) throw new IOException("Staged copy changed.");
                if (!RunFiles.Missing(destination))
                {
                    if (!File.ReadAllBytes(input).AsSpan().SequenceEqual(File.ReadAllBytes(destination))) throw new IOException("Import destination changed.");
                    continue;
                }
                pendingFiles.Add((input, destination));
            }
            foreach (var (input, destination) in pendingFiles)
            {
                validate();
                var temporary = Path.Combine(folder,"publish-"+Guid.NewGuid().ToString("N"));
                try { File.Copy(input,temporary); File.Move(temporary,destination); }
                finally { File.Delete(temporary); }
            }
            validate();
            using (File.Open(Path.Combine(folder,"complete"), FileMode.CreateNew)) { }
            foreach (var key in new[]{"primary","backup","alias"}) File.Delete(Path.Combine(folder,key));
            count++;
        }
        return (count, conflicts);
    }

    // Stable removes the last extension when quarantining a future-format file.
    // The primary and backup from the same quarantine event share its timestamp.
    private static IEnumerable<(Slot Slot, string Primary, string Backup)> FutureHost(string dir, RunFormat format, Action<string> warn)
    {
        string native = Path.Combine(dir, RunFiles.Original);
        if (!RunFiles.Missing(native) || !RunFiles.Missing(native + ".backup")) yield break;
        const string prefix = "current_run_mp.", suffix = ".FUT.corrupt";
        var files = Directory.EnumerateFiles(dir, prefix + "*" + suffix)
            .Select(Path.GetFileName).OfType<string>()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal) &&
                long.TryParse(name.AsSpan(prefix.Length, name.Length - prefix.Length - suffix.Length),
                    NumberStyles.None, CultureInfo.InvariantCulture, out _)).ToArray();
        if (files.Length != 1)
        {
            if (files.Length > 1) warn("Multiple Save Games: several quarantined host saves need manual identification.");
            yield break;
        }
        string primary = Path.Combine(dir, files[0]);
        string backup = Path.Combine(dir, RunFiles.Original + files[0][(prefix.Length - 1)..]);
        if (RunFiles.Missing(backup) && Directory.EnumerateFiles(dir, RunFiles.Original + ".*" + suffix).Any())
        {
            warn("Multiple Save Games: quarantined host backup could not be paired with its primary.");
            yield break;
        }
        Preview data = RunFiles.ReadPreview(primary);
        if (data.Schema is int schema && schema > RunFormat.RegularSchema && format.Readable.Contains(schema) &&
            data.Started is > 0 && data.Players.Count > 0)
            yield return (new Slot(RunFiles.Original, null, data), primary, backup);
    }
}
