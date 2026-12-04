using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Runs;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultipleSaveGames;

internal sealed record RunFormat(HashSet<int> Readable, PlatformBranch Branch)
{
    // Last run schema produced by the supplied regular branch. This is format evidence,
    // independent of the installed assembly version and Steam build number.
    internal const int RegularSchema = 20;
    internal bool PublicBeta => Branch == PlatformBranch.PublicBeta;

    internal static RunFormat Current()
    {
        var saves = SaveManager.Instance;
        var migrations = (MigrationManager)Mod.Api.Migrations.GetValue(saves)!;
        int latest = saves.GetLatestSchemaVersion<SerializableRun>();
        int minimum = Mod.Api.MinimumRunSchema(migrations);
        if (minimum <= 0 || latest < minimum) throw new InvalidDataException("Invalid native run schema range.");
        var paths = migrations.GetMigrationsForType(typeof(SerializableRun)).ToLookup(m => m.FromVersion, m => m.ToVersion);
        var readable = new HashSet<int> { latest };
        foreach (var group in paths.OrderByDescending(g => g.Key))
            if (group.Key >= minimum && group.Count() == 1 && group.First() > group.Key && readable.Contains(group.First()))
                readable.Add(group.Key);
        return new(readable, PlatformUtil.GetPlatformBranch());
    }

    internal bool RegularSource(string file, int schema) => RunFiles.Origin(file) switch
    {
        "regular" => true,
        "beta" => false,
        _ => schema <= RegularSchema
    };

    internal bool Visible(string file, int schema) => Readable.Contains(schema) &&
        (Branch == PlatformBranch.Production || Branch == PlatformBranch.None && Readable.Max() <= RegularSchema ||
         !RegularSource(file, schema));

    // The native migration registry operates on detached JSON here. No load or store
    // call is involved, so it cannot quarantine or rewrite one of the source files.
    internal static JsonObject? MigrateForComparison(JsonDocument input, int version, int target)
    {
        var manager = (MigrationManager)Mod.Api.Migrations.GetValue(SaveManager.Instance)!;
        var migrations = manager.GetMigrationsForType(typeof(SerializableRun)).ToLookup(m => m.FromVersion);
        var data = new MigratingData(input);
        while (version < target)
        {
            var steps = migrations[version].ToArray();
            if (steps.Length != 1 || steps[0].ToVersion <= version || steps[0].ToVersion > target) return null;
            data = steps[0].Migrate(data);
            version = steps[0].ToVersion;
        }
        var result = data.GetRawNode();
        // Both readers construct omitted map-point CanBeModified values with the
        // native default. Compare that effective value with an explicitly saved one.
        if (result["acts"] is JsonArray acts)
            foreach (var act in acts.OfType<JsonObject>())
                if (act["saved_map"] is JsonObject map && map["points"] is JsonArray points)
                    foreach (var point in points.OfType<JsonObject>())
                        if (!point.ContainsKey("can_modify"))
                            point["can_modify"] = new SerializableMapPoint().CanBeModified;
        return result;
    }
}
