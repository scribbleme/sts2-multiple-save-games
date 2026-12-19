using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace MultipleSaveGames;

internal sealed record SetupChoice(string Name, GameMode Mode, bool Custom, MethodInfo InitializeSolo)
{
    internal void OpenSolo(NSubmenuStack stack)
    {
        var screen = stack.GetSubmenuType(InitializeSolo.DeclaringType!);
        InitializeSolo.Invoke(screen, null);
        stack.Push(screen);
    }
}

internal sealed class NativeApi
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    internal static MethodInfo Method(Type owner, string name, Type result, params Type[] args) =>
        Find(owner, name, result, false, args) ?? throw new MissingMethodException(owner.FullName, name + "(" + string.Join(", ", args.Select(t => t.Name)) + ") -> " + result.Name);

    private static MethodInfo? Find(Type owner, string name, Type result, bool isStatic, params Type[] args) =>
        owner.GetMethods(Declared | (isStatic ? BindingFlags.Static : BindingFlags.Instance))
            .SingleOrDefault(m => m.Name == name && !m.IsGenericMethod && m.ReturnType == result &&
                m.GetParameters().Select(p => p.ParameterType).SequenceEqual(args));

    private static FieldInfo Field(Type owner, string name, Type type)
    {
        var field = owner.GetField(name, Declared | BindingFlags.Instance);
        return field?.FieldType == type ? field : throw new MissingFieldException(owner.FullName, name);
    }

    internal static MethodInfo StateMachine(MethodInfo entry) =>
        Method(entry.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType
            ?? throw new InvalidOperationException($"Missing async state machine on {entry}"), "MoveNext", typeof(void));

    internal static List<CodeInstruction> Body(MethodInfo method) => PatchProcessor.GetOriginalInstructions(method);
    internal static void Require(bool condition, string contract)
    {
        if (!condition) throw new InvalidOperationException($"Unsupported native contract: {contract}");
    }

    internal readonly MethodInfo ResumeHost = Method(typeof(NMultiplayerSubmenu), "StartHostAsync", typeof(Task), typeof(SerializableRun));
    internal readonly MethodInfo Abandon = Method(typeof(NMultiplayerSubmenu), "TryAbandonMultiplayerRun", typeof(Task));
    internal readonly MethodInfo Refresh = Method(typeof(NMultiplayerSubmenu), "UpdateButtons", typeof(void));
    internal readonly MethodInfo Continue = Method(typeof(NMainMenu), "OnContinueButtonPressedAsync", typeof(Task));
    internal readonly FieldInfo ReadResult = Field(typeof(NMainMenu), "_readRunSaveResult", typeof(ReadSaveResult<SerializableRun>));
    internal readonly FieldInfo Confirmation = Field(typeof(NGenericPopup), "_confirmationCompletionSource", typeof(TaskCompletionSource<bool>));
    internal readonly FieldInfo Stack = Field(typeof(NSubmenu), "_stack", typeof(NSubmenuStack));
    internal readonly FieldInfo Manager = Field(typeof(SaveManager), "_runSaveManager", typeof(RunSaveManager));
    internal readonly FieldInfo Migrations = Field(typeof(SaveManager), "_migrationManager", typeof(MegaCrit.Sts2.Core.Saves.Migrations.MigrationManager));
    internal readonly Func<MegaCrit.Sts2.Core.Saves.Migrations.MigrationManager, int> MinimumRunSchema =
        typeof(MegaCrit.Sts2.Core.Saves.Migrations.MigrationManager).GetMethods(Declared | BindingFlags.Instance)
            .Single(m => m.Name == "GetMinimumSupportedVersion" && m.IsGenericMethodDefinition &&
                m.GetGenericArguments().Length == 1 && m.ReturnType == typeof(int) && m.GetParameters().Length == 0)
            .MakeGenericMethod(typeof(SerializableRun)).CreateDelegate<Func<MegaCrit.Sts2.Core.Saves.Migrations.MigrationManager, int>>();
    internal readonly FieldInfo Store = Field(typeof(SaveManager), "_saveStore", typeof(ISaveStore));
    internal readonly MethodInfo QueuedSave = Method(typeof(SaveManager), "SaveRun", typeof(Task), typeof(AbstractRoom), typeof(bool));
    internal readonly FieldInfo Overlay = Field(typeof(NMultiplayerHostSubmenu), "_loadingOverlay", typeof(Control));
    internal readonly MethodInfo SoloPath = Method(typeof(RunSaveManager), "get_CurrentRunSavePath", typeof(string));
    internal readonly MethodInfo MultiPath = Method(typeof(RunSaveManager), "get_CurrentMultiplayerRunSavePath", typeof(string));
    internal readonly Dictionary<MethodBase, SetupChoice> Choices = new();
    internal readonly Action<NSubmenuButton,string> Label;
    internal readonly string Portrait;
    internal readonly string SoloTemplate;
    internal readonly bool IndependentRunIdentity;
    private readonly Func<SetupChoice,Control,NSubmenuStack,Task> host;

    internal NativeApi()
    {
        ValidateBinaryReferences();
        Field(typeof(NMultiplayerSubmenu), "_hostButton", typeof(NSubmenuButton));
        var button = typeof(NSubmenuButton);
        var labelMethod = SelectUsedMethod(typeof(NSingleplayerSubmenu), "_Ready", button,
            new[] { "SetLocalization", "SetIconAndLocalization" }, typeof(string));
        Label = labelMethod.CreateDelegate<Action<NSubmenuButton,string>>();
        Portrait = ScenePath(Method(button, "ConnectSignals", typeof(void)), "Icon", "%SubmenuPortrait");
        SoloTemplate = ScenePath(Method(typeof(NSingleplayerSubmenu), "_Ready", typeof(void)), "StandardButton", "%StandardButton");

        var hostType = typeof(NMultiplayerHostSubmenu);
        var standard = Method(hostType, "OnStandardPressed", typeof(void), typeof(NButton));
        var forward = Body(standard).Select(i => i.operand).OfType<MethodInfo>()
            .Single(m => m.DeclaringType == hostType && m.Name == "StartHost");
        var start = Body(forward).Select(i => i.operand).OfType<MethodInfo>()
            .Single(m => m.DeclaringType == hostType && m.Name == "StartHostAsync" && m.IsStatic);
        bool hasFlag = start.GetParameters().Length == 4;
        Type[] hostArgs = hasFlag ? [typeof(GameMode),typeof(bool),typeof(Control),typeof(NSubmenuStack)] :
            [typeof(GameMode),typeof(Control),typeof(NSubmenuStack)];
        Require(start == Find(hostType, "StartHostAsync", typeof(Task), true, hostArgs), "host-new signature");
        if (hasFlag)
        {
            var call = start.CreateDelegate<Func<GameMode,bool,Control,NSubmenuStack,Task>>();
            host = (choice, overlay, stack) => call(choice.Mode, choice.Custom, overlay, stack);
        }
        else
        {
            var call = start.CreateDelegate<Func<GameMode,Control,NSubmenuStack,Task>>();
            host = (choice, overlay, stack) => call(choice.Mode, overlay, stack);
        }

        string[] names = hasFlag ? ["Standard","Daily","Custom","Blitz","Dread"] : ["Standard","Daily","Custom"];
        var enumNames = names.Where(n => !hasFlag || n != "Custom").Append("None").ToHashSet();
        Require(enumNames.SetEquals(Enum.GetNames<GameMode>()) && Enum.GetValues<GameMode>().Distinct().Count() == enumNames.Count, "GameMode names and native setup coverage");
        foreach (var name in names)
        {
            bool custom = name == "Custom";
            var mode = Enum.Parse<GameMode>(hasFlag && custom ? "Standard" : name);
            var mp = Method(hostType, "On" + name + "Pressed", typeof(void), typeof(NButton));
            var body = Body(mp).Where(i => i.opcode != OpCodes.Nop).ToArray();
            Require(body.Length == (hasFlag ? 5 : 4) && body[0].opcode == OpCodes.Ldarg_0 &&
                body[1].LoadsConstant(mode) && (!hasFlag || body[2].LoadsConstant(custom ? 1L : 0L)) &&
                body[^2].Calls(forward) && body[^1].opcode == OpCodes.Ret, mp.ToString()!);
            var solo = Method(typeof(NSingleplayerSubmenu), name == "Standard" ? "OpenCharacterSelect" : "Open" + name + "Screen",
                typeof(void), typeof(NButton));
            var setup = Body(solo);
            if (name == "Daily")
            {
                var daily = Method(typeof(NSingleplayerSubmenu), solo.Name, typeof(void));
                Require(setup.Count(i => i.Calls(daily)) == 1, solo.Name);
                setup = Body(daily);
            }
            var calls = setup.Select(i => i.operand).OfType<MethodInfo>().ToArray();
            var get = calls.Single(m => m.DeclaringType == typeof(NSubmenuStack) && m.Name == "GetSubmenuType" && m.IsGenericMethod);
            var screen = get.GetGenericArguments().Single();
            var init = Method(screen, "InitializeSingleplayer", typeof(void));
            var push = Method(typeof(NSubmenuStack), "Push", typeof(void), typeof(NSubmenu));
            Require(screen.IsSubclassOf(typeof(NSubmenu)) && calls.SequenceEqual(new[] {get, init, push}), solo.Name + " screen setup");
            var choice = new SetupChoice(name, mode, custom, init);
            Choices.Add(mp, choice);
            Choices.Add(solo, choice);
        }

        foreach (var menu in new[] {typeof(NSingleplayerSubmenu), hostType})
        {
            var connected = Body(Method(menu, "_Ready", typeof(void)))
                .Where(i => i.opcode == OpCodes.Ldftn || i.opcode == OpCodes.Ldvirtftn)
                .Select(i => (MethodBase)i.operand).Where(m => m.DeclaringType == menu).ToHashSet();
            Require(connected.SetEquals(Choices.Keys.Where(m => m.DeclaringType == menu)), menu.Name + " mode button connections");
        }
        var forwarding = Body(forward);
        int overlay = hasFlag ? 2 : 1;
        Require(forwarding.Count == overlay + 8 && forwarding[0].opcode == OpCodes.Ldarg_1 &&
            (!hasFlag || forwarding[1].opcode == OpCodes.Ldarg_2) &&
            forwarding[overlay].opcode == OpCodes.Ldarg_0 && forwarding[overlay+1].LoadsField(Overlay) &&
            forwarding[overlay+2].opcode == OpCodes.Ldarg_0 && forwarding[overlay+3].LoadsField(Stack) &&
            forwarding[overlay+4].Calls(start), "host mode, overlay and stack forwarding");
        ValidateHostScreens(Body(StateMachine(start)), hasFlag);

        var soloAbandon = Body(Method(typeof(NMainMenu), "AbandonRun", typeof(void)));
        Require(soloAbandon.Any(i => i.LoadsField(ReadResult)), "solo abandon uses selected native read result");
        var soloHistory = ValidateAbandonOrder(soloAbandon, false);
        var hostHistory = ValidateAbandonOrder(Body(StateMachine(Abandon)), true);
        CheckRouting(SoloPath, false);
        CheckRouting(MultiPath, true);
        var queue = Body(StateMachine(QueuedSave));
        var setter = Method(typeof(SaveManager), "set_CurrentRunSaveTask", typeof(void), typeof(Task));
        var tracked = Method(typeof(RunSaveManager), "SaveRun", typeof(Task), typeof(AbstractRoom));
        int scheduled = queue.FindIndex(i => i.Calls(tracked));
        Require(scheduled > 0 && queue[scheduled+1].Calls(setter) && queue.Count(i => i.Calls(setter)) == 2 &&
            queue.Take(scheduled).Any(i => i.Calls(typeof(Task).GetMethod(nameof(Task.GetAwaiter))!)),
            "outer SaveRun queue and native write task");
        ValidateWriteRoles(tracked);

        try
        {
            IndependentRunIdentity = CheckIndependentRunIdentity(soloHistory) &&
                (soloHistory == hostHistory || CheckIndependentRunIdentity(hostHistory));
            if (!IndependentRunIdentity)
                Console.Error.WriteLine("Multiple Save Games import disabled: native history identity or run timer contract is unsupported.");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Multiple Save Games import disabled during native identity validation: {error}");
        }
    }

    private void ValidateHostScreens(List<CodeInstruction> body, bool hasCustomFlag)
    {
        var choices = Choices.Values.Distinct().ToDictionary(c => c.Name);
        int BranchTarget(object label) => body.FindIndex(i => i.labels.Contains((System.Reflection.Emit.Label)label));
        int ModeField(int start) => body.FindIndex(start, i => i.opcode == OpCodes.Ldfld &&
            i.operand is FieldInfo f && f.Name == "gameMode" && f.FieldType == typeof(GameMode));
        void ScreenAt(int index, SetupChoice choice)
        {
            Require(index >= 0 && body[index].opcode == OpCodes.Ldarg_0 &&
                body[index+1].operand is FieldInfo stack && stack.FieldType == typeof(NSubmenuStack) &&
                body[index+2].operand is MethodInfo get && get.DeclaringType == typeof(NSubmenuStack) &&
                get.Name == "GetSubmenuType" && get.IsGenericMethod &&
                get.GetGenericArguments().Single() == choice.InitializeSolo.DeclaringType,
                choice.Name + " host dispatch target");
            var calls = body.Skip(index+3).TakeWhile(i => i.opcode.FlowControl != FlowControl.Branch)
                .Select(i => i.operand).OfType<MethodInfo>().ToArray();
            Require(calls.Length == 2 && calls[0].Name == "InitializeMultiplayerAsHost" &&
                calls[0].DeclaringType == choice.InitializeSolo.DeclaringType &&
                calls[1] == Method(typeof(NSubmenuStack), "Push", typeof(void), typeof(NSubmenu)),
                choice.Name + " native host initialization");
        }
        int mode = ModeField(0);
        if (!hasCustomFlag)
        {
            foreach (string name in new[] {"Standard", "Daily"})
            {
                Require(mode >= 0 && body[mode+1].LoadsConstant(choices[name].Mode) &&
                    (body[mode+2].opcode == OpCodes.Bne_Un_S || body[mode+2].opcode == OpCodes.Bne_Un),
                    name + " host comparison");
                ScreenAt(mode+3, choices[name]);
                int next = BranchTarget(body[mode+2].operand);
                if (name == "Daily") ScreenAt(next, choices["Custom"]);
                else { mode = ModeField(next); Require(mode == next+1, "next host mode test"); }
            }
            return;
        }
        int custom = body.FindIndex(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo f &&
            f.Name == "isCustom" && f.FieldType == typeof(bool));
        Require(custom >= 0 && (body[custom+1].opcode == OpCodes.Brfalse_S || body[custom+1].opcode == OpCodes.Brfalse) &&
            BranchTarget(body[custom+1].operand) == mode-1, "host custom flag or underlying mode");
        ScreenAt(custom+2, choices["Custom"]);
        Require(mode >= 0 && body[mode+1].IsStloc() && body[mode+2].IsLdloc() &&
            Equals(body[mode+1].operand, body[mode+2].operand) && body[mode+3].LoadsConstant(1) &&
            body[mode+4].opcode == OpCodes.Sub && body[mode+5].opcode == OpCodes.Switch, "host mode switch");
        var cases = (System.Reflection.Emit.Label[])body[mode+5].operand;
        foreach (var choice in choices.Values.Where(c => !c.Custom))
        {
            int index = (int)choice.Mode - 1;
            Require(index >= 0 && index < cases.Length, choice.Name + " host switch index");
            ScreenAt(BranchTarget(cases[index]), choice);
        }
    }

    private static bool CheckIndependentRunIdentity(MethodInfo historyWriter)
    {
        var create = Body(historyWriter);
        var start = typeof(SerializableRun).GetProperty(nameof(SerializableRun.StartTime))!;
        int index = create.FindIndex(i => i.Calls(start.GetMethod!));
        var history = typeof(RunHistory).GetProperty(nameof(RunHistory.StartTime))!;
        var write = Body(Method(typeof(RunHistorySaveManager), "SaveHistory", typeof(void), typeof(RunHistory)));
        var timer = Body(Method(typeof(RunManager), "get_RunTime", typeof(long)));
        return start.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name == "start_time" &&
            index >= 0 && create[index + 1].Calls(history.SetMethod!) && write.Any(i => i.Calls(history.GetMethod!)) &&
            write.Any(i => i.LoadsConstant(".run")) &&
            timer.Any(i => i.operand is FieldInfo { Name: "_startOfCurrentActiveRunTime" }) &&
            !timer.Any(i => i.operand is MemberInfo m && m.Name.Contains("StartTime", StringComparison.OrdinalIgnoreCase));
    }

    private void ValidateWriteRoles(MethodInfo saveRoom)
    {
        var saveData = Method(typeof(RunSaveManager), "SaveRun", typeof(Task), typeof(SerializableRun), typeof(bool));
        var entry = Body(StateMachine(saveRoom));
        var role = Method(typeof(INetGameService), "get_Type", typeof(NetGameType));
        var guards = entry.Select((i, index) => (i, index)).Where(x => x.i.Calls(role)).Select(x => x.index).ToArray();
        var hostRole = Enum.Parse<NetGameType>("Host");
        Require(guards.Length == 3 && entry[guards[0]+1].LoadsConstant(Enum.Parse<NetGameType>("Singleplayer")) &&
            entry[guards[1]+1].LoadsConstant(hostRole) &&
            (entry[guards[0]+2].opcode == OpCodes.Beq_S || entry[guards[0]+2].opcode == OpCodes.Beq) &&
            (entry[guards[1]+2].opcode == OpCodes.Beq_S || entry[guards[1]+2].opcode == OpCodes.Beq) &&
            entry[guards[1]+4].labels.Contains((System.Reflection.Emit.Label)entry[guards[0]+2].operand) &&
            (entry[guards[1]+3].opcode == OpCodes.Leave_S || entry[guards[1]+3].opcode == OpCodes.Leave) &&
            entry[guards[1]+4].labels.Contains((System.Reflection.Emit.Label)entry[guards[1]+2].operand) &&
            entry[guards[2]+1].LoadsConstant(hostRole) && entry[guards[2]+2].opcode == OpCodes.Ceq &&
            entry[guards[2]+3].Calls(saveData), "only solo and host may serialize a run");

        var write = Body(StateMachine(saveData));
        int solo = write.FindIndex(i => i.Calls(SoloPath)), multi = write.FindIndex(i => i.Calls(MultiPath));
        Require(solo >= 3 && multi == solo + 3 && write.Count(i => i.Calls(SoloPath)) == 1 &&
            write.Count(i => i.Calls(MultiPath)) == 1 &&
            write[solo-3].operand is FieldInfo flag && flag.FieldType == typeof(bool) && flag.Name == "isMultiplayer" &&
            (write[solo-2].opcode == OpCodes.Brtrue_S || write[solo-2].opcode == OpCodes.Brtrue) &&
            write[multi-1].labels.Contains((System.Reflection.Emit.Label)write[solo-2].operand) &&
            (write[solo+1].opcode == OpCodes.Br_S || write[solo+1].opcode == OpCodes.Br) &&
            write[multi+1].labels.Contains((System.Reflection.Emit.Label)write[solo+1].operand) &&
            write[multi+1].opcode == OpCodes.Stfld &&
            write.Any(i => i.Calls(Method(typeof(ISaveStore), "WriteFileAsync", typeof(Task), typeof(string), typeof(byte[])))),
            "async write selects the matching solo or host path");
    }

    internal static MethodInfo ValidateAbandonOrder(List<CodeInstruction> body, bool multi)
    {
        var progress = typeof(SaveManager).GetMethod("UpdateProgressWithRunData", Declared | BindingFlags.Instance, null,
            [typeof(SerializableRun), typeof(bool)], null) ?? throw new MissingMethodException("UpdateProgressWithRunData");
        Require(progress.ReturnType == typeof(void) ||
            (progress.ReturnType.Assembly == typeof(SaveManager).Assembly &&
             progress.ReturnType.FullName == "MegaCrit.Sts2.Core.Entities.Save.PostRunProgressUpdateResult"),
            "native progress update return type");
        var historyType = typeof(RunHistoryUtilities);
        var legacyHistory = Find(historyType, "CreateRunHistoryEntry", typeof(void), true,
            typeof(SerializableRun), typeof(bool), typeof(bool), typeof(PlatformType));
        var dreadHistory = Find(historyType, "CreateRunHistoryEntry", typeof(void), true,
            typeof(SerializableRun), typeof(bool), typeof(bool), typeof(int), typeof(PlatformType));
        var history = body
            .Select((instruction, index) => (instruction, index))
            .Where(item => (legacyHistory != null && item.instruction.Calls(legacyHistory)) ||
                           (dreadHistory != null && item.instruction.Calls(dreadHistory)))
            .ToArray();
        var delete = Method(typeof(SaveManager), multi ? "DeleteCurrentMultiplayerRun" : "DeleteCurrentRun", typeof(void));
        int commit = body.FindIndex(i => i.Calls(progress));
        string role = multi ? "host" : "solo";
        Require(history.Length == 1, $"{role} abandon calls exactly one supported CreateRunHistoryEntry overload");
        Require(commit >= 0 && body.Count(i => i.Calls(progress)) == 1 && history[0].index > commit &&
            body.Count(i => i.Calls(delete)) == 1 && body.FindIndex(i => i.Calls(delete)) > history[0].index,
            $"{role} abandon updates native progress and history before deletion");
        if (multi)
        {
            var load = Method(typeof(SaveManager), "LoadAndCanonicalizeMultiplayerRunSave",
                typeof(ReadSaveResult<SerializableRun>), typeof(ulong));
            int loadIndex = body.FindIndex(i => i.Calls(load));
            Require(loadIndex >= 0 && loadIndex < commit, "MP canonical load precedes progress");
        }
        return (MethodInfo)history[0].instruction.operand;
    }

    internal Task StartHost(SetupChoice choice, Control overlay, NSubmenuStack stack) => host(choice, overlay, stack);

    private static MethodInfo SelectUsedMethod(Type caller, string method, Type owner, string[] names, params Type[] args)
    {
        var calls = Body(Method(caller, method, typeof(void)));
        return names.Select(n => Find(owner, n, typeof(void), false, args)).OfType<MethodInfo>()
            .Single(m => calls.Any(i => i.Calls(m)));
    }

    private static string ScenePath(MethodInfo method, params string[] paths)
    {
        var body = Body(method);
        return paths.Single(p => body.Any(i => i.LoadsConstant(p)));
    }

    private static void CheckRouting(MethodInfo path, bool multi)
    {
        var owner = typeof(RunSaveManager);
        var builder = Find(owner, "GetRunSavePath", typeof(string), true, typeof(int), typeof(string), typeof(bool?))!;
        var getter = Body(path);
        Require(getter.Count(i => i.LoadsConstant(multi ? RunFiles.Original : RunFiles.SoloOriginal)) == 1 &&
            getter[^2].Calls(builder) && getter.Any(i => i.operand is MethodInfo m && m.Name == "get_CurrentProfileId"),
            path.Name + " profile and default name");
        var delete = Method(owner, multi ? "DeleteCurrentMultiplayerRun" : "DeleteCurrentRun", typeof(void));
        var storeDelete = Method(typeof(ISaveStore), "DeleteFile", typeof(void), typeof(string));
        var il = Body(delete);
        Require(il.Count == 13 && il[3].Calls(path) && il[4].Calls(storeDelete) && il[8].Calls(path) &&
            il[9].LoadsConstant(".backup") && il[10].Calls(typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!) &&
            il[11].Calls(storeDelete) && il[^1].opcode == OpCodes.Ret, delete.Name + " primary/backup routing");
        var outer = Body(Method(typeof(SaveManager), delete.Name, typeof(void)));
        Require(outer.Count == 4 && outer[1].operand is FieldInfo manager && manager.FieldType == owner && outer[2].Calls(delete),
            "SaveManager." + delete.Name + " delegation");
        var load = Method(owner, multi ? "LoadMultiplayerRunSave" : "LoadRunSave", typeof(ReadSaveResult<SerializableRun>));
        Require(Body(load).Any(i => i.Calls(path)), load.Name + " route");
        var exists = Method(owner, multi ? "get_HasMultiplayerRunSave" : "get_HasRunSave", typeof(bool));
        Require(Body(exists).Count(i => i.Calls(path)) == 2, exists.Name + " route");
    }

    // Resolve the compiled mod's host references, including members only reached on first action.
    private static void ValidateBinaryReferences()
    {
        var module = typeof(Mod).Module;
        using var file = File.OpenRead(module.Assembly.Location);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        var hosts = new[] {typeof(SaveManager).Assembly, typeof(Control).Assembly, typeof(Harmony).Assembly};
        var localTypes = module.Assembly.GetTypes();
        foreach (var handle in metadata.TypeReferences)
        {
            var type = module.ResolveType(MetadataTokens.GetToken(handle));
            if (hosts.Contains(type.Assembly)) Require(type.IsVisible || type.IsNestedFamily &&
                localTypes.Any(t => t.IsSubclassOf(type.DeclaringType!)), "host type visibility " + type.FullName);
        }
        foreach (var handle in metadata.MemberReferences)
        {
            var parent = metadata.GetMemberReference(handle).Parent;
            if (parent.Kind is not (HandleKind.TypeReference or HandleKind.TypeSpecification)) continue;
            Type declaring;
            try { declaring = module.ResolveType(MetadataTokens.GetToken(parent)); }
            catch (ArgumentException) when (parent.Kind == HandleKind.TypeSpecification) { continue; } // open compiler generic context
            if (!hosts.Contains(declaring.Assembly)) continue;
            var member = module.ResolveMember(MetadataTokens.GetToken(handle))!;
            var (isPublic, inherited) = member switch {
                MethodBase m => (m.IsPublic, m.IsFamily || m.IsFamilyOrAssembly),
                FieldInfo f => (f.IsPublic, f.IsFamily || f.IsFamilyOrAssembly),
                _ => (false, false)
            };
            Require(isPublic || inherited && localTypes.Any(t => t.IsSubclassOf(member.DeclaringType!)),
                "host member visibility " + member);
        }
    }
}
