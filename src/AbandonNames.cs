using System.Reflection;
using System.Reflection.Emit;
using Label = System.Reflection.Emit.Label;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace MultipleSaveGames;

internal static class AbandonNames
{
    private static volatile bool cleanupActive;

    internal static void Install()
    {
        var group = new PatchGroup("MultipleSaveGames.local.aliases");
        var solo = NativeApi.Method(typeof(NMainMenu), "AbandonRun", typeof(void));
        var multi = NativeApi.StateMachine(Mod.Api.Abandon);
        var end = typeof(RunManager).GetMethod(nameof(RunManager.OnEnded), BindingFlags.Instance | BindingFlags.Public |
            BindingFlags.DeclaredOnly, null, [typeof(bool)], null) ?? throw new MissingMethodException("RunManager.OnEnded(bool)");
        // Validate clean originals before applying any member of the group. Transpilers recheck the effective stream.
        Solo(NativeApi.Body(solo)).ToArray();
        Multi(NativeApi.Body(multi)).ToArray();
        InGame(NativeApi.Body(end)).ToArray();
        group.Add(solo, typeof(AbandonNames), nameof(Solo), HarmonyPatchType.Transpiler);
        group.Add(multi, typeof(AbandonNames), nameof(Multi), HarmonyPatchType.Transpiler);
        group.Add(end, typeof(AbandonNames), nameof(InGame), HarmonyPatchType.Transpiler);
        group.Install();
        cleanupActive = true;
    }

    // Revalidate synchronously in the native continuation, before it loads the run or records progress.
    internal static IEnumerable<CodeInstruction> GuardConfirmation(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        NativeApi.ValidateAbandonOrder(body, true);
        var result = NativeApi.Method(typeof(TaskAwaiter<bool>), "GetResult", typeof(bool));
        var index = body.FindIndex(i => i.Calls(result));
        var load = NativeApi.Method(typeof(SaveManager), "LoadAndCanonicalizeMultiplayerRunSave",
            typeof(ReadSaveResult<SerializableRun>), typeof(ulong));
        var deletion = NativeApi.Method(typeof(SaveManager), "DeleteCurrentMultiplayerRun", typeof(void));
        NativeApi.Require(index >= 0 && body.Count(i => i.Calls(result)) == 1 &&
            body.Count(i => i.Calls(load)) == 1 && body.FindIndex(i => i.Calls(load)) > index &&
            body.Count(i => i.Calls(deletion)) == 1 && body.FindIndex(i => i.Calls(deletion)) > body.FindIndex(i => i.Calls(load)),
            "MP confirmation -> native load -> delete");
        var branch = body.Skip(index + 1).TakeWhile(i => i.opcode.FlowControl == FlowControl.Next).Count() + index + 1;
        NativeApi.Require(branch + 2 < body.Count &&
            (body[branch].opcode == OpCodes.Brtrue || body[branch].opcode == OpCodes.Brtrue_S) &&
            (body[branch + 1].opcode == OpCodes.Leave || body[branch + 1].opcode == OpCodes.Leave_S) &&
            body[branch + 2].labels.Contains((Label)body[branch].operand) &&
            body.FindIndex(i => i.labels.Contains((Label)body[branch + 1].operand)) > body.FindIndex(i => i.Calls(deletion)),
            "cancelled MP confirmation skips load, bookkeeping and delete");
        body.Insert(index + 1, CodeInstruction.Call(typeof(AbandonNames), nameof(Confirm)));
        return body;
    }

    private static bool Confirm(bool answer)
    {
        if (answer && Mod.Ready) Mod.ValidateConfirmation();
        return answer;
    }

    private static IEnumerable<CodeInstruction> Solo(IEnumerable<CodeInstruction> instructions) =>
        Wrap(instructions, nameof(SaveManager.DeleteCurrentRun), nameof(DeleteSolo));

    private static IEnumerable<CodeInstruction> Multi(IEnumerable<CodeInstruction> instructions) =>
        Wrap(instructions, nameof(SaveManager.DeleteCurrentMultiplayerRun), nameof(DeleteMulti));

    private static IEnumerable<CodeInstruction> Wrap(IEnumerable<CodeInstruction> instructions, string original, string replacement)
    {
        var body = instructions.ToList();
        var call = body.Single(i => i.Calls(NativeApi.Method(typeof(SaveManager), original, typeof(void))));
        call.opcode = OpCodes.Call;
        call.operand = AccessTools.DeclaredMethod(typeof(AbandonNames), replacement);
        return body;
    }

    private static IEnumerable<CodeInstruction> InGame(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        foreach (var (method, wrapper) in new[] {
            (nameof(SaveManager.DeleteCurrentRun), nameof(EndSolo)),
            (nameof(SaveManager.DeleteCurrentMultiplayerRun), nameof(EndMulti)) })
        {
            var original = NativeApi.Method(typeof(SaveManager), method, typeof(void));
            var call = body.Single(i => i.Calls(original));
            int index = body.IndexOf(call);
            NativeApi.Require(index >= 4 && body[index - 4].operand is MethodInfo role &&
                role.Name == "get_Type" && role.ReturnType.IsEnum &&
                body[index - 3].LoadsConstant((Enum)Enum.Parse(role.ReturnType, wrapper == nameof(EndSolo) ? "Singleplayer" : "Host")) &&
                (body[index - 2].opcode == OpCodes.Bne_Un || body[index - 2].opcode == OpCodes.Bne_Un_S) &&
                body.FindIndex(i => i.labels.Contains((Label)body[index - 2].operand)) > index,
                method + " end-of-run role");
            // Keep the native branch target and pass the RunManager that is ending this run.
            call.opcode = OpCodes.Ldarg_0;
            call.operand = null;
            body.Insert(body.IndexOf(call) + 1, CodeInstruction.Call(typeof(AbandonNames), wrapper));
        }
        return body;
    }

    private static void EndSolo(SaveManager saves, RunManager run)
    {
        if (run.IsAbandoned) DeleteSolo(saves);
        else saves.DeleteCurrentRun();
    }

    private static void EndMulti(SaveManager saves, RunManager run)
    {
        if (run.IsAbandoned) DeleteMulti(saves);
        else saves.DeleteCurrentMultiplayerRun();
    }

    private static void DeleteSolo(SaveManager saves) => Delete(saves, true);
    private static void DeleteMulti(SaveManager saves) => Delete(saves, false);

    private static void Delete(SaveManager saves, bool solo)
    {
        if (!cleanupActive)
        {
            if (solo) saves.DeleteCurrentRun(); else saves.DeleteCurrentMultiplayerRun();
            return;
        }
        RunFiles.PendingName? pending = null;
        ISaveStore? store = null;
        string? routed = null;
        try
        {
            var manager = Mod.Api.Manager.GetValue(saves);
            // Read the same getter used by the native deleter, including the selected mod slot.
            routed = (string)(solo ? Mod.Api.SoloPath : Mod.Api.MultiPath).Invoke(manager, null)!;
            var file = Path.GetFileName(routed);
            if (routed == RunSaveManager.GetRunSavePath(saves.CurrentProfileId, file))
            {
                store = (ISaveStore)Mod.Api.Store.GetValue(saves)!;
                var path = store.GetFullPath(routed);
                if (path.StartsWith("user://", StringComparison.Ordinal)) path = ProjectSettings.GlobalizePath(path);
                bool local = store.GetType() == typeof(GodotFileIo) || (store.GetType() == typeof(CloudSaveStore) &&
                    ((CloudSaveStore)store).LocalStore.GetType() == typeof(GodotFileIo));
                if (local && Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == Path.Combine(Mod.ProfileDirectory(), file))
                    pending = RunFiles.CaptureName(path, solo);
            }
        }
        catch (Exception e) { GD.PushWarning(e.Message); }

        // Preserve native errors and skip cleanup if the delete throws.
        if (solo) saves.DeleteCurrentRun();
        else saves.DeleteCurrentMultiplayerRun();

        if (pending == null) return;
        try
        {
            if (store is CloudSaveStore cloud &&
                (cloud.CloudStore.FileExists(routed!) || cloud.CloudStore.FileExists(routed + ".backup"))) return;
            RunFiles.ForgetName(pending);
        }
        catch (Exception e) { GD.PushWarning(e.Message); }
    }
}
