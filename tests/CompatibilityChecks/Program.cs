using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

try
{
    Run(args);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"FAIL: {error.GetBaseException().Message}");
    return 1;
}

static void Run(string[] args)
{
    if (args.Length == 5 && args[0] == "--fixture")
    {
        // Only the private test copy is written. Keep the two original reference sets read-only.
        string output = Path.GetFullPath(args[2]);
        if (!output.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetTempPath()) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase)) throw new IOException("Fixture output must be a temporary directory");
        Directory.CreateDirectory(output);
        var bytes = File.ReadAllBytes(Path.Combine(args[1], "sts2.dll"));
        using var pe = new PEReader(new MemoryStream(bytes));
        var metadata = pe.GetMetadataReader();
        var guid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid).ToByteArray();
        int position = bytes.AsSpan().IndexOf(guid);
        if (position < 0 || bytes.AsSpan(position + 16).IndexOf(guid) >= 0) throw new Exception("MVID is not unique");
        Guid.NewGuid().ToByteArray().CopyTo(bytes, position);
        int ILStart(MethodDefinition method)
        {
            int rva = method.RelativeVirtualAddress;
            var section = pe.PEHeaders.SectionHeaders.Single(h => rva >= h.VirtualAddress && rva < h.VirtualAddress + h.VirtualSize);
            int start = section.PointerToRawData + rva - section.VirtualAddress;
            int header = (bytes[start] & 3) == 2 ? 1 : (bytes[start+1] >> 4) * 4;
            return start + header;
        }
        if (args[3] is "mode" or "dispatch")
        {
            var host = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                .Single(t => metadata.GetString(t.Name) == "NMultiplayerHostSubmenu");
            if (args[3] == "mode")
            {
                var handler = host.GetMethods().Select(metadata.GetMethodDefinition)
                    .Single(m => metadata.GetString(m.Name) == "OnCustomPressed");
                int flag = ILStart(handler) + 2;
                if (bytes[flag] != 0x17) throw new Exception("expected beta Custom true");
                bytes[flag] = 0x16;
            }
            else
            {
                var machine = host.GetNestedTypes().Select(metadata.GetTypeDefinition)
                    .Single(t => metadata.GetString(t.Name).StartsWith("<StartHostAsync>", StringComparison.Ordinal));
                var moveNext = machine.GetMethods().Select(metadata.GetMethodDefinition).Single(m => metadata.GetString(m.Name) == "MoveNext");
                var il = pe.GetMethodBody(moveNext.RelativeVirtualAddress).GetILBytes()!;
                byte[] switchHeader = [0x17, 0x59, 0x45, 4, 0, 0, 0]; // ldc.i4.1, sub, switch(4)
                int offset = il.AsSpan().IndexOf(switchHeader);
                if (offset < 0 || il.AsSpan(offset+1).IndexOf(switchHeader) >= 0) throw new Exception("expected unique beta switch");
                int first = ILStart(moveNext) + offset + switchHeader.Length;
                // Exchange Standard and Daily targets without changing handlers, enums or signatures.
                for (int i = first; i < first+4; i++) (bytes[i], bytes[i+4]) = (bytes[i+4], bytes[i]);
            }
        }
        else if (args[3] == "missing")
        {
            var key = Encoding.UTF8.GetBytes(args[4] + "\0");
            position = bytes.AsSpan().IndexOf(key);
            if (position < 0) throw new Exception("missing control symbol");
            bytes[position] = (byte)'X';
        }
        else if (args[3] != "identity") throw new Exception("unknown fixture mutation");
        using var target = new FileStream(Path.Combine(output, "sts2.dll"), FileMode.CreateNew);
        target.Write(bytes);
        return;
    }

    if (args.Length != 4) throw new ArgumentException("Expected candidate.dll, host refs, game dependency directory, and expected mode count (0 for rejection).");
    var dll = Path.GetFullPath(args[0]);
    var refs = Path.GetFullPath(args[1]);
    var dependencies = Path.GetFullPath(args[2]);
    var counts = args[3].Split(':');
    int expected = int.Parse(counts[0]);
    int expectedAliases = counts.Length == 2 ? int.Parse(counts[1]) : expected == 0 ? 0 : 3;
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        foreach (var dir in new[] { refs, dependencies })
        {
            string path = Path.Combine(dir, name.Name + ".dll");
            if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
        }
        return null;
    };
    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
    var game = Assembly.Load("sts2");
    var harmony = Assembly.Load("0Harmony").GetType("HarmonyLib.Harmony", true)!;
    var mod = assembly.GetType("MultipleSaveGames.Mod", true)!;
    const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    object? Invoke(Type type, string name, params object?[] values) => type.GetMethod(name, all)!.Invoke(null, values);
    void Require(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }
    Require(Path.GetFullPath(game.Location) == Path.Combine(refs, "sts2.dll"), "wrong game module");
    Console.WriteLine($"candidate {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dll)))} / sts2 {game.ManifestModule.ModuleVersionId}");
    // Eagerly prepare the actual closed IL bodies, including generated Godot bridges
    // and async continuations, without invoking UI, network or save operations.
    int prepared = 0;
    foreach (var type in assembly.GetTypes().Where(t => !t.ContainsGenericParameters))
    {
        foreach (var method in type.GetMethods(all | BindingFlags.DeclaredOnly).Cast<MethodBase>()
            .Concat(type.GetConstructors(all | BindingFlags.DeclaredOnly)))
        {
            if (method.ContainsGenericParameters || method.IsAbstract || method.GetMethodBody() == null) continue;
            // Deliberately incompatible host fixtures exercise the startup gate independently.
            if (expected != 0 && expectedAliases == 3)
            {
                System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                prepared++;
            }
        }
    }
    Console.WriteLine($"Prepared {prepared} closed mod methods");
    Invoke(mod, "Initialize");
    bool active = (bool)mod.GetProperty("Ready", all)!.GetValue(null)!;
    Require(active == (expected != 0), "unexpected activation decision");
    int Owned(string owner)
    {
        var allMethods = (IEnumerable<MethodBase>)harmony.GetMethod("GetAllPatchedMethods")!.Invoke(null, null)!;
        return allMethods.Count(method =>
        {
            var info = harmony.GetMethod("GetPatchInfo")!.Invoke(null, [method])!;
            return ((IEnumerable<string>)info.GetType().GetProperty("Owners")!.GetValue(info)!).Contains(owner);
        });
    }
    var coreCount = Owned("MultipleSaveGames.local.slots");
    var aliases = Owned("MultipleSaveGames.local.aliases");
    Require(coreCount == (expected == 0 ? 0 : 12 + expected * 2), $"core originals {coreCount}");
    Require(aliases == expectedAliases, $"cleanup originals {aliases}");
    if (!active) { Console.WriteLine("PASS closed gate and no partial hooks"); return; }
    Invoke(mod, "Initialize");
    Require(Owned("MultipleSaveGames.local.slots") == coreCount, "duplicate registration");
    // Fail registration on the second original after a foreign owner patched the first.
    var patchType = assembly.GetType("MultipleSaveGames.PatchGroup", true)!;
    var prefix = Enum.Parse(harmony.Assembly.GetType("HarmonyLib.HarmonyPatchType", true)!, "Prefix");
    object Group(string owner) => Activator.CreateInstance(patchType, all, null, [owner], null)!;
    void Add(object group, string target, string callback) => patchType.GetMethod("Add", all)!.Invoke(group,
        [typeof(PatchFixture).GetMethod(target), typeof(PatchFixture), callback, prefix]);
    var foreign = Group("msg.tests.foreign");
    Add(foreign, "First", "Good");
    patchType.GetMethod("Install", all)!.Invoke(foreign, null);
    var bad = Group("msg.tests.rollback");
    Add(bad, "First", "Good");
    Add(bad, "Second", "Invalid");
    bool threw = false;
    try { patchType.GetMethod("Install", all)!.Invoke(bad, null); }
    catch (TargetInvocationException) { threw = true; }
    Require(threw && Owned("msg.tests.rollback") == 0 && Owned("msg.tests.foreign") == 1, "rollback ownership");

    var queuedA = new TaskCompletionSource();
    var queuedB = new TaskCompletionSource();
    Invoke(mod, "TrackSave", queuedA.Task);
    Invoke(mod, "TrackSave", queuedB.Task);
    int InFlight() => (int)mod.GetField("pendingSaves", all)!.GetValue(null)!;
    Require(InFlight() == 2, "queued saves not retained");
    queuedB.SetResult();
    Require(InFlight() == 1, "early queued write release");
    queuedA.SetCanceled();
    Require(InFlight() == 0, "cancelled write never drained");
    var api = mod.GetProperty("Api", all)!.GetValue(null)!;
    if (expected == 5)
        Require((bool)api.GetType().GetField("IndependentRunIdentity", all)!.GetValue(api)!,
            "beta history writer preserves the independent import identity");
    var choices = (System.Collections.IDictionary)api.GetType().GetField("Choices", all)!.GetValue(api)!;
    Require(choices.Count == expected * 2, "mode patch count");
    foreach (System.Collections.DictionaryEntry e in choices)
    {
        var c = e.Value!;
        var intent = (string)c.GetType().GetProperty("Name")!.GetValue(c)!;
        var native = c.GetType().GetProperty("Mode")!.GetValue(c)!.ToString();
        Require(native == (intent == "Custom" && expected == 5 ? "Standard" : intent), "mode mapping " + intent);
    }
    // Call the patched native path getter through a real native manager, then invoke a native
    // delete through its normal entry. The game's own mock store records all operations in memory.
    var runManager = game.GetType("MegaCrit.Sts2.Core.Saves.Managers.RunSaveManager", true)!;
    var memoryStore = game.GetType("MegaCrit.Sts2.Core.Saves.Test.MockGodotFileIo", true)!;
    var store = Activator.CreateInstance(memoryStore, all, null, ["scratch"], null)!;
    object Manager(int profile) => Activator.CreateInstance(runManager, all, null, [profile, store, null, true], null)!;
    var manager = Manager(1);
    var other = Manager(1);
    string PathOf(object owner, string property) => (string)runManager.GetProperty(property, all)!.GetValue(owner)!;
    var routeField = mod.GetField("route", all)!;
    foreach (bool solo in new[] {true, false})
    {
        string getter = solo ? "CurrentRunSavePath" : "CurrentMultiplayerRunSavePath";
        string opposite = solo ? "CurrentMultiplayerRunSavePath" : "CurrentRunSavePath";
        string original = PathOf(manager, getter), target = original + ".slot";
        string otherRole = PathOf(manager, opposite);
        var write = memoryStore.GetMethod("WriteFile", [typeof(string), typeof(string)])!;
        var exists = memoryStore.GetMethod("FileExists")!;
        bool Present(string file) => (bool)exists.Invoke(store, [file])!;
        foreach (string file in new[]{original, original + ".backup", target, target + ".backup", otherRole})
            write.Invoke(store, [file, "{}"]);
        routeField.SetValue(null, Activator.CreateInstance(routeField.FieldType, all, null,
            [original,target,1,"scratch",manager,null],null));
        Require(PathOf(manager,getter) == target && PathOf(other,getter) == original && PathOf(manager,opposite) == otherRole,
            "getter bypassed hook or redirected different owner/role");
        var payloadType = game.GetType("MegaCrit.Sts2.Core.Saves.SerializableRun", true)!;
        var payload = Activator.CreateInstance(payloadType)!;
        payloadType.GetProperty("StartTime")!.SetValue(payload, 46789L);
        var save = runManager.GetMethod("SaveRun", all, null, [payloadType, typeof(bool)], null)!;
        ((Task)save.Invoke(manager, [payload, !solo])!).GetAwaiter().GetResult();
        var read = memoryStore.GetMethod("ReadFile", [typeof(string)])!;
        string Contents(string file) => (string)read.Invoke(store, [file])!;
        using (var serialized = JsonDocument.Parse(Contents(target)))
            Require(serialized.RootElement.GetProperty("start_time").GetInt64() == 46789L &&
                Contents(original) == "{}" && Contents(otherRole) == "{}", "serialized write bypassed the selected slot");
        runManager.GetMethod(solo ? "DeleteCurrentRun" : "DeleteCurrentMultiplayerRun", all)!.Invoke(manager, null);
        Require(!Present(target) && !Present(target + ".backup") && Present(original) && Present(original + ".backup") &&
            Present(otherRole), "native delete affected wrong pair");
        routeField.SetValue(null, null);
        Require(PathOf(manager,getter) == original, "route not released");
    }
    var root = Path.Combine(Path.GetTempPath(), "MultipleSaveGames-check-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        NamingChecks.Run(assembly, Path.Combine(root, "naming"));
        ImportChecks.Run(assembly, game, Path.Combine(root, "import-profile"));
        var files = assembly.GetType("MultipleSaveGames.RunFiles", true)!;
        string Json(long start, string mode = "standard", bool custom = false) => JsonSerializer.Serialize(new {
            start_time = start, save_time = 100, game_mode = mode, is_custom_game = custom, platform_type = "steam",
            players = new[] {new {net_id = 1UL, character_id = "CHARACTER.IRONCLAD"}}
        });
        string solo = (string)Invoke(files, "NewFile", "Ärger", true)!;
        string mp = (string)Invoke(files, "NewFile", "Mirror", false)!;
        string legacy = mp.Replace("MultipleSaveGames_", "cooprun_");
        string native = "current_run.save";
        File.WriteAllText(Path.Combine(root, solo), Json(11, "custom"));
        File.WriteAllText(Path.Combine(root, mp), Json(12, "standard", true));
        File.WriteAllText(Path.Combine(root, legacy + ".backup"), Json(13));
        string primary = Path.Combine(root, native), backup = primary + ".backup";
        File.WriteAllText(primary, Json(14));
        File.Copy(primary, backup);
        object[] List(bool sp) => (object[])Invoke(files, "List", root, sp)!;
        string FileOf(object slot) => (string)slot.GetType().GetProperty("File")!.GetValue(slot)!;
        Require(List(true).Length == 2 && List(false).Length == 2, "role and legacy/backup discovery");
        var mpSlot = List(false).Single(s => FileOf(s) == mp);
        File.WriteAllText(Path.Combine(root, mp), Json(99, "standard"));
        Require(!(bool)Invoke(files, "IsCurrent", root, mpSlot, false)!, "stale named selection");
        File.WriteAllText(Path.Combine(root, mp), Json(12, "standard", true));
        File.WriteAllText(Path.Combine(root, mp + ".backup"), Json(99));
        bool renameRejected = false;
        try { Invoke(files, "Rename", root, mpSlot, "Wrong party"); }
        catch (TargetInvocationException error) when (error.InnerException is IOException) { renameRejected = true; }
        Require(renameRejected && Invoke(files,"CaptureName",Path.Combine(root,mp),false) == null, "conflicting named backup identity");
        File.Delete(Path.Combine(root, mp + ".backup"));
        var preview = mpSlot.GetType().GetProperty("Data")!.GetValue(mpSlot)!;
        Require((bool)preview.GetType().GetProperty("IsCustom")!.GetValue(preview)!, "custom preview");
        var slot = List(true).Single(s => FileOf(s) == native);
        Invoke(files, "Rename", root, slot, "Alias");
        string alias = Path.Combine(root, "MultipleSaveGames", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(native + ".14"))) + ".name");
        Require(File.ReadAllText(alias) == "Alias" && File.ReadAllText(primary) == Json(14) && File.ReadAllText(backup) == Json(14), "rename identity or bytes");
        var captured = Invoke(files, "CaptureName", primary, true)!;
        File.WriteAllText(backup, Json(15));
        Require(!(bool)Invoke(files, "IsCurrent", root, slot, true)! && Invoke(files, "CaptureName", primary, true) == null, "conflicting pair");
        File.Delete(primary);
        Invoke(files, "ForgetName", captured);
        Require(File.Exists(alias), "surviving backup");
        File.Delete(backup);
        File.WriteAllText(alias, "Replacement");
        Invoke(files, "ForgetName", captured);
        Require(File.ReadAllText(alias) == "Replacement", "replacement alias was removed");
        File.WriteAllText(alias,"Alias");
        Invoke(files, "ForgetName", captured);
        Require(!File.Exists(alias), "verified alias survived completed deletion");
        File.WriteAllText(primary, Json(16));
        var replacement = List(true).Single(s => FileOf(s) == native);
        Require(replacement.GetType().GetProperty("Name")!.GetValue(replacement) == null, "inherited native alias");
        File.WriteAllText(primary, "{}");
        var unknown = List(true).Single(s => FileOf(s) == native);
        Require(!(bool)Invoke(files, "IsCurrent", root, unknown, true)!, "missing identity");
        Require(File.Exists(Path.Combine(root, mp)) && File.Exists(Path.Combine(root, legacy + ".backup")), "unrelated slot changed");
    }
    finally { Directory.Delete(root, true); }
    Console.WriteLine($"PASS {coreCount} core and {aliases} cleanup targets, setup mappings, isolated filesystem fixtures");
}

public static class PatchFixture
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static int First(int value) => value + 1;
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static int Second(int value) => value + 2;
    public static void Good() { }
    public static void Invalid(int absentParameter) { }
}
