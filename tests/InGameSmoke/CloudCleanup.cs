using Godot;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace MultipleSaveGames.Tests;

public class CloudProbe : DispatchProxy
{
    internal string Scenario = "";
    internal readonly List<string> Reads = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "DeleteFile") return null;
        if (method.Name != "FileExists") throw new NotSupportedException(method.Name);
        var file = Path.GetFileName((string)args![0]!);
        Reads.Add(file);
        if (Scenario == "error") throw new IOException("Synthetic cloud unavailable");
        return Scenario == (file.EndsWith(".backup", StringComparison.Ordinal) ? "backup" : "primary");
    }
}

internal static class CloudCleanup
{
    internal static void Verify(string dir)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var source = SaveManager.Instance;
        var storeField = typeof(SaveManager).GetField("_saveStore", fields)!;
        var local = (GodotFileIo)storeField.GetValue(source)!;
        var remote = DispatchProxy.Create<ICloudSaveStore,CloudProbe>();
        var recorder = (CloudProbe)(object)remote;
        var cloud = new CloudSaveStore(local, remote);
        // A separate manager shares the disposable local path. Leave the game's singleton alone.
        var clone = (SaveManager)typeof(object).GetMethod("MemberwiseClone", fields)!.Invoke(source, null)!;
        var manager = Activator.CreateInstance(typeof(RunSaveManager), fields | BindingFlags.Public, null,
            [source.CurrentProfileId, cloud, null, true], null)!;
        storeField.SetValue(clone,cloud);
        typeof(SaveManager).GetField("_runSaveManager", fields)!.SetValue(clone,manager);
        var delete = Type.GetType("MultipleSaveGames.AbandonNames, MultipleSaveGames", true)!
            .GetMethod("DeleteSolo", BindingFlags.NonPublic | BindingFlags.Static)!;
        var file = Path.Combine(dir, "current_run.save");
        var native = local.GetFullPath(RunSaveManager.GetRunSavePath(source.CurrentProfileId, "current_run.save"));
        if (native.StartsWith("user://", StringComparison.Ordinal)) native = ProjectSettings.GlobalizePath(native);
        if (Path.GetFullPath(native) != file) throw new IOException("Cloud fixture directory mismatch");
        long start = 84720;
        foreach (var scenario in new[]{"primary", "backup", "error", "absent"})
        {
            recorder.Scenario = scenario;
            recorder.Reads.Clear();
            ++start;
            var key = Encoding.UTF8.GetBytes("current_run.save." + start);
            var alias = Path.Combine(dir, "MultipleSaveGames", Convert.ToHexString(SHA256.HashData(key)) + ".name");
            if (File.Exists(file) || File.Exists(file + ".backup") || File.Exists(alias)) throw new IOException("Cloud fixture collision");
            File.WriteAllText(file, "{\"start_time\":" + start + "}");
            File.Copy(file, file + ".backup");
            File.WriteAllText(alias,"Cloud fixture");
            delete.Invoke(null,[clone]);
            bool expectSidecar = scenario != "absent";
            int expectedReads = scenario is "primary" or "error" ? 1 : 2;
            if (File.Exists(file) || File.Exists(file + ".backup") || File.Exists(alias) != expectSidecar ||
                recorder.Reads.Count != expectedReads || recorder.Reads[0] != "current_run.save" ||
                expectedReads == 2 && recorder.Reads[1] != "current_run.save.backup")
                throw new IOException("Cloud cleanup failed for " + scenario);
        }
    }
}
