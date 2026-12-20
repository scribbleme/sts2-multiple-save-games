using Godot;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using System.Reflection;

namespace MultipleSaveGames;

[ModInitializer(nameof(Initialize))]
public static class Mod
{
    internal sealed record SaveRoute(string Original, string Target, int Profile, string Directory, RunSaveManager Manager, Slot? ConfirmedSlot);
    private static SaveRoute? route;
    private static NativeApi? bindings;
    internal static NativeApi Api => bindings ?? throw new InvalidOperationException("Native bindings unavailable.");
    internal static bool Ready => Volatile.Read(ref bindings) != null;
    private static bool accepting;
    private static readonly List<WeakReference<NSubmenuButton>> archiveEntries = new();
    private static bool operationPending;
    private static int pendingSaves;
    private static readonly object initialization = new();

    public static void Initialize()
    {
        lock (initialization)
        {
            if (Ready) return;
            try
            {
                var api = new NativeApi();
                InstallCore(api);
                accepting = true;
                Volatile.Write(ref bindings, api);
                Console.WriteLine($"Multiple Save Games {typeof(Mod).Assembly.GetName().Version} active: {api.Choices.Count / 2} modes, {api.Portrait}, sts2 {typeof(SaveManager).Module.ModuleVersionId}");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Multiple Save Games disabled during capability validation/registration: {e}");
                return;
            }
            try { AbandonNames.Install(); }
            catch (Exception e) { Console.Error.WriteLine($"Multiple Save Games alias cleanup disabled: {e}"); }
        }
    }

    private static void InstallCore(NativeApi api)
    {
        var group = new PatchGroup("MultipleSaveGames.local.slots");
        void Hook(MethodInfo target, string name, HarmonyPatchType kind) => group.Add(target, typeof(Mod), name, kind);
        const HarmonyPatchType pre = HarmonyPatchType.Prefix, post = HarmonyPatchType.Postfix;
        MethodInfo Target<T>(string name, params Type[] args) => NativeApi.Method(typeof(T), name, typeof(void), args);
        Hook(api.QueuedSave, nameof(TrackSave), post);
        Hook(api.SoloPath, nameof(Route), post);
        Hook(api.MultiPath, nameof(Route), post);
        Hook(Target<NSingleplayerSubmenu>("_Ready"), nameof(AddEntry), post);
        Hook(Target<NMainMenu>("_Ready"), nameof(AfterMainMenuReady), post);
        Hook(Target<NMainMenu>("RefreshButtons"), nameof(CanRefresh), pre);
        Hook(Target<NMainMenu>("RefreshButtons"), nameof(ShowSoloEntry), post);
        Hook(Target<NMainMenu>("SingleplayerButtonPressed", typeof(NButton)), nameof(OpenSoloMenu), pre);
        Hook(Target<NMultiplayerSubmenu>("_Ready"), nameof(AddEntry), post);
        Hook(Target<NMultiplayerSubmenu>("OnSubmenuShown"), nameof(MenuShown), post);
        Hook(api.Refresh, nameof(CanRefresh), pre);
        Hook(api.Refresh, nameof(ShowHostEntry), post);
        Hook(Target<NMultiplayerSubmenu>("OnHostPressed", typeof(NButton)), nameof(OpenHostModes), pre);
        foreach (var target in api.Choices.Keys) Hook((MethodInfo)target, nameof(Choose), pre);
        var confirmation = NativeApi.StateMachine(api.Abandon);
        AbandonNames.GuardConfirmation(NativeApi.Body(confirmation)).ToList();
        group.Add(confirmation, typeof(AbandonNames), nameof(AbandonNames.GuardConfirmation), HarmonyPatchType.Transpiler);
        group.Install();
    }

    // The outer task also covers writes queued behind CurrentRunSaveTask.
    private static void TrackSave(Task __result)
    {
        if (!Ready || __result.IsCompleted) return;
        Interlocked.Increment(ref pendingSaves);
        _ = __result.ContinueWith(_ => Interlocked.Decrement(ref pendingSaves),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static async Task ReleaseWhenIdle(SaveRoute owner)
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        do
        {
            if (!ReferenceEquals(Volatile.Read(ref route), owner)) return;
            if (SaveManager.Instance.CurrentRunSaveTask is { IsCompleted: false } write)
            {
                try { await write; } catch (Exception error) { GD.PushWarning(error.Message); }
            }
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        } while (WritesPending());
        Interlocked.CompareExchange(ref route, null, owner);
    }

    private static async void AfterMainMenuReady(NMainMenu __instance)
    {
        if (!Ready || operationPending || route is not { } pending) return;
        var buttons = __instance.GetNodeOrNull<Control>("MainMenuTextButtons");
        if (buttons == null) { await ReleaseWhenIdle(pending); return; }
        var mode = buttons.ProcessMode;
        buttons.ProcessMode = Node.ProcessModeEnum.Disabled;
        try
        {
            await ReleaseWhenIdle(pending);
            if (GodotObject.IsInstanceValid(__instance)) __instance.RefreshButtons();
        }
        finally { if (GodotObject.IsInstanceValid(buttons)) buttons.ProcessMode = mode; }
    }

    // Refresh can load the default slot. Defer that read until the selected route has drained.
    private static bool CanRefresh() => !Ready || Volatile.Read(ref route) == null;

    private static void ShowSoloEntry(NMainMenu __instance)
    {
        if (Ready && accepting) __instance.GetNodeOrNull<Control>("MainMenuTextButtons/SingleplayerButton")?.Show();
    }

    private static bool OpenSoloMenu(NMainMenu __instance)
    {
        if (!Ready) return true;
        if (!accepting) return !Busy();
        if (!Busy()) __instance.OpenSingleplayerSubmenu();
        return false;
    }

    private static void Route(RunSaveManager __instance, ref string __result)
    {
        if (Volatile.Read(ref route) is { } current && ReferenceEquals(__instance, current.Manager) && __result == current.Original) __result = current.Target;
    }

    private static async void MenuShown(NMultiplayerSubmenu __instance)
    {
        if (!Ready || operationPending || route is not { } pending) return;
        var mode = __instance.ProcessMode;
        __instance.ProcessMode = Node.ProcessModeEnum.Disabled;
        try { await ReleaseWhenIdle(pending); }
        finally
        {
            if (GodotObject.IsInstanceValid(__instance))
            {
                __instance.ProcessMode = mode;
                Api.Refresh.Invoke(__instance, null);
            }
        }
    }

    private static bool WritesPending() => Volatile.Read(ref pendingSaves) != 0 ||
        SaveManager.Instance.CurrentRunSaveTask is { IsCompleted: false };

    private static bool Busy() => operationPending || Volatile.Read(ref route) != null || WritesPending();

    internal static string Text(string key) => new LocString("main_menu_ui", key.StartsWith("native.", StringComparison.Ordinal) ? key[7..] : "MSG." + key).GetRawText();

    private const string ModePickerOnly = "multiple_save_games_mode_picker";

    private static void ShowHostEntry(NSubmenuButton ____hostButton) { if (Ready && accepting) ____hostButton.Show(); }

    private static bool OpenHostModes(NMultiplayerSubmenu __instance)
    {
        if (!Ready) return true;
        if (!accepting) return !Busy();
        var stack = (NSubmenuStack)Api.Stack.GetValue(__instance)!;
        if (stack.Peek() == __instance && !Busy()) stack.PushSubmenuType<NMultiplayerHostSubmenu>();
        return false;
    }

    private static bool Choose(NSubmenu __instance, NButton __0, MethodBase __originalMethod)
    {
        if (!Ready) return true;
        if (!accepting) return !Busy();
        if (__0.IsEnabled && !Busy()) OpenPicker(__instance, __0, Api.Choices[__originalMethod]);
        return false;
    }

    private static void AddEntry(NSubmenu __instance)
    {
        if (!Ready || !accepting || __instance.HasMeta(ModePickerOnly)) return;
        NSubmenuButton? entry = null;
        try { ConfigureEntry(__instance, ref entry); }
        catch (Exception e)
        {
            CloseArchiveAdmission(entry, e);
        }
    }

    private static void CloseArchiveAdmission(NSubmenuButton? failed, Exception error)
    {
        accepting = false;
        foreach (var reference in archiveEntries)
            if (reference.TryGetTarget(out var card) && GodotObject.IsInstanceValid(card)) card.Hide();
        archiveEntries.Clear();
        if (GodotObject.IsInstanceValid(failed)) { failed!.Hide(); failed.QueueFree(); }
        GD.PushError($"Multiple Save Games disabled new archive actions: {error.GetBaseException().Message}");
    }

    private static void ConfigureEntry(NSubmenu menu, ref NSubmenuButton? created)
    {
        bool solo = menu is NSingleplayerSubmenu;
        var host = menu.GetNode<NSubmenuButton>(solo ? Api.SoloTemplate : "ButtonContainer/HostButton");
        var parent = host.GetParent<Control>();
        _ = host.GetNode<Label>("%Title") ?? throw new InvalidOperationException("Missing menu title.");
        _ = host.GetNode<TextureRect>(Api.Portrait) ?? throw new InvalidOperationException("Missing menu portrait.");
        if (parent.HasNode("MultipleSaveGames")) return;
        // Copy the configured host instance, including scene overrides, without its host action.
        var entry = (NSubmenuButton)host.Duplicate((int)(Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation));
        created = entry;
        entry.Name = "MultipleSaveGames";
        entry.Visible = false;
        entry.FocusMode = Control.FocusModeEnum.All;
        entry.CustomMinimumSize = host.CustomMinimumSize;
        entry.SizeFlagsHorizontal = host.SizeFlagsHorizontal;
        entry.SizeFlagsVertical = host.SizeFlagsVertical;
        // Make the stock hover shader unique so this card never tints a sibling.
        var bg = entry.GetNode<Control>("BgPanel");
        if (bg.Material != null) bg.Material = (Material)bg.Material.Duplicate();
        parent.AddChild(entry);
        parent.MoveChild(entry, 0);
        Api.Label(entry, solo ? "MSG.soloEntry" : "MSG.entry");
        var paper = CardArt.Replace(bg, Ui.Texture("MenuPaper"));
        var symbol = CardArt.Replace(entry.GetNode<TextureRect>(Api.Portrait), Ui.Texture("MenuSymbol"));
        // Both text nodes and their locale-aware typography belong to the original scene.
        var outline = CardArt.FocusOutline();
        entry.Focused += _ => paper.Material = outline;
        entry.Unfocused += _ => paper.Material = null;
        entry.MousePressed += _ => symbol.Modulate = new Color(.88f, .88f, .88f);
        entry.MouseReleased += _ => symbol.Modulate = Colors.White;
        entry.MouseExited += () => symbol.Modulate = Colors.White;
        archiveEntries.RemoveAll(item => !item.TryGetTarget(out var card) || !GodotObject.IsInstanceValid(card));
        archiveEntries.Add(new(entry));
        entry.Released += _ => OpenPicker(menu, entry, null);
        // Wait for native sizing before exposing the new entry.
        Callable.From(() =>
        {
            if (!accepting || !GodotObject.IsInstanceValid(parent) || !parent.IsInsideTree()) return;
            try
            {
                MenuCardRow.Install(parent, host, menu.GetNodeOrNull<NBackButton>("BackButton"));
                entry.Visible = true;
            }
            catch (Exception error) { CloseArchiveAdmission(entry, error); }
        }).CallDeferred();
    }

    private static void OpenPicker(NSubmenu menu, NButton entry, SetupChoice? startMode)
    {
        var stack = (NSubmenuStack)Api.Stack.GetValue(menu)!;
        if (!accepting || Busy() || stack.Peek() != menu || NModalContainer.Instance?.OpenModal != null) return;
        bool solo = menu is NSingleplayerSubmenu;
        var screen = new ArchiveScreen { Name = "MultipleSaveGamesArchive", Visible = false };
        screen.DirectionalInput = NControllerManager.Instance?.IsUsingDirectionalNavigation == true ||
            (entry.HasFocus() && !entry.GetGlobalRect().HasPoint(entry.GetGlobalMousePosition()));
        NSingleplayerSubmenu? modes = null;
        try
        {
            stack.AddChild(screen);
            int profile = SaveManager.Instance.CurrentProfileId;
            string dir = ProfileDirectory();
            void SelectMode()
            {
                if (stack.Peek() != screen) return;
                CheckProfile(profile, dir);
                if (!solo) { stack.PushSubmenuType<NMultiplayerHostSubmenu>(); return; }
                // The game's cached solo menu is already underneath the archive on this stack.
                if (modes == null)
                {
                    modes = NSingleplayerSubmenu.Create() ?? throw new InvalidOperationException("Mode menu unavailable.");
                    modes.Visible = false;
                    modes.SetMeta(ModePickerOnly, true);
                    stack.AddChild(modes);
                }
                stack.Push(modes);
            }
            screen.TreeExiting += () =>
            {
                if (GodotObject.IsInstanceValid(modes)) modes!.QueueFree();
                if (GodotObject.IsInstanceValid(menu) && menu.IsVisibleInTree() && NModalContainer.Instance?.OpenModal == null)
                    screen.RestoreFocus(entry);
            };
            try { ActionSkin.Load(); } catch (Exception error) { GD.PushWarning(error.Message); }
            Font font = entry.GetNode<Label>("%Title").GetThemeFont("font");
            bool importAvailable = Api.IndependentRunIdentity && RunFormat.Current().PublicBeta;
            (int Imported, int Conflicts) CopyRuns(bool recoverHost)
                {
                    void Validate()
                    {
                        CheckProfile(profile, dir);
                        if (!accepting || Busy() || stack.Peek() != screen || NModalContainer.Instance?.OpenModal != null)
                            throw new SaveBusyException();
                    }
                    var store = (ISaveStore)Api.Store.GetValue(SaveManager.Instance)!;
                    var cloud = store as CloudSaveStore;
                    if ((cloud?.LocalStore ?? store).GetType() != typeof(GodotFileIo)) throw new IOException("Unknown local save store.");
                    byte[]? ReadRemote(string file)
                    {
                        string path = RunSaveManager.GetRunSavePath(profile, file);
                        VerifyStorePath(store, path, dir, file);
                        if (cloud == null || !cloud.CloudStore.FileExists(path)) return null;
                        string contents = cloud.CloudStore.ReadFile(path) ?? throw new IOException("Steam Remote Storage returned no contents for an occupied import target.");
                        return System.Text.Encoding.UTF8.GetBytes(contents);
                    }
                    bool HasHistory(long start)
                    {
                        string path = RunHistorySaveManager.GetHistoryPath(profile).TrimEnd('/') + "/" + start.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".run";
                        string local = Path.Combine(dir, "history", Path.GetFileName(path));
                        VerifyStorePath(store, path, Path.GetDirectoryName(local)!, Path.GetFileName(local));
                        return !RunFiles.Missing(local) || cloud?.CloudStore.FileExists(path) == true;
                    }
                    return RunImport.Copy(dir, solo, RunFormat.Current(), Validate, HasHistory, ReadRemote,
                        message => GD.PushWarning(message), recoverHost, RunFormat.MigrateForComparison);
                }
            Naming Names(Slot? editing)
            {
                HashSet<string> used = new(StringComparer.Ordinal);
                foreach (bool single in new[] { true, false })
                {
                    try
                    {
                        CheckProfile(profile, dir);
                        foreach (var slot in RunFiles.Discover(dir, single, RunFormat.Current()))
                            if (slot.File != editing?.File)
                                used.Add((slot.Name ?? Text(single ? "solo.original" : "original")).Trim());
                    }
                    catch (Exception) { /* Best effort only. Execute checks identity again. */ }
                }
                string path;
                try { path = ProjectSettings.GlobalizePath("user://MultipleSaveGames"); }
                catch (Exception) { path = ""; }
                return new NamingFiles(Path.IsPathFullyQualified(path) ? path : "", message => GD.PushWarning(message))
                    .Load(LocManager.Instance.Language, solo, used);
            }
            screen.Picker = new Picker(screen, font, key => Text(solo && key is ("empty" or "original" or "players") ? "solo." + key : key),
                LocManager.Instance.CultureInfo, () =>
                {
                    CheckProfile(profile, dir);
                    var format = RunFormat.Current();
                    Action<string>? trace = format.PublicBeta && !solo
                        ? message => GD.Print($"Multiple Save Games hosted archive: {message}")
                        : null;
                    return RunFiles.Discover(dir, solo, format, trace);
                },
                slot => Players(slot, solo), (op, slot, name) => screen.Perform(menu, op,
                    () => Execute(menu, profile, dir, op, slot, name, startMode)), screen.Leave, SelectMode,
                Names, Busy,
                PlatformUtil.PrimaryPlatform == PlatformType.Steam ? PlatformUtil.OpenVirtualKeyboard : null,
                PlatformUtil.CloseVirtualKeyboard, importAvailable ? () => CopyRuns(false) : null);
            stack.Push(screen);
            if (startMode == null && !solo && importAvailable)
            {
                try
                {
                    if (CopyRuns(true).Imported > 0) GD.Print("Multiple Save Games recovered the quarantined hosted run.");
                }
                catch (Exception error) { GD.PushWarning("Hosted run recovery: " + error.Message); }
            }
            if (startMode == null) screen.Picker.Show();
            else if (stack.Peek() == screen && !screen.IsQueuedForDeletion())
            {
                if (NModalContainer.Instance?.OpenModal != null || Busy()) { screen.Leave(); return; }
                CheckProfile(profile, dir);
                screen.Picker.ShowStartPrompt();
            }
        }
        catch (Exception e)
        {
            if (stack.Peek() == screen) stack.Pop();
            screen.QueueFree(); GD.PushError(e.ToString());
        }
    }

    private static PlayerView[] Players(Slot slot, bool solo)
    {
        if (slot.Data is not { } preview) return [];
        var group = new List<PlayerView>();
        foreach (var p in preview.Players)
        {
            string? name = null, character = null;
            Texture2D? portrait = null;
            if (!solo && p.Id.HasValue && Enum.TryParse<PlatformType>(preview.Platform, true, out var platform)
                && platform == PlatformUtil.PrimaryPlatform)
            {
                try
                {
                    string candidate = PlatformUtil.GetPlayerNameRaw(platform, p.Id.Value);
                    if (!string.IsNullOrWhiteSpace(candidate) && candidate != p.Id.Value.ToString()
                        && candidate != "[unknown]") name = candidate;
                }
                catch (Exception e) { GD.PushWarning(e.Message); }
            }
            if (p.Character?.StartsWith("CHARACTER.", StringComparison.Ordinal) == true)
            {
                try
                {
                    var model = ModelDb.GetByIdOrNull<CharacterModel>(ModelId.Deserialize(p.Character));
                    character = model?.Title.GetFormattedText();
                    portrait = model?.IconTexture;
                }
                catch (Exception e) { GD.PushWarning(e.Message); }
            }
            group.Add(new PlayerView((solo ? character : name) ?? $"{Text("player")} {group.Count + 1}", portrait, character));
        }
        return group.ToArray();
    }

    internal static string ProfileDirectory()
    {
        var path = ProjectSettings.GlobalizePath(SaveManager.Instance.GetProfileScopedPath(UserDataPathProvider.SavesDir));
        if (!Path.IsPathFullyQualified(path)) throw new IOException("Unresolved profile directory.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static void CheckProfile(int profile, string dir)
    {
        if (SaveManager.Instance.CurrentProfileId != profile || ProfileDirectory() != dir) throw new IOException("The active profile changed.");
    }

    private static async Task<bool> Execute(NSubmenu menu, int profile, string dir,
        Operation op, Slot? slot, string? name, SetupChoice? startMode)
    {
        CheckProfile(profile, dir);
        var saves = SaveManager.Instance;
        if (!accepting || Busy()) throw new SaveBusyException();
        if (op != Operation.Start && (slot == null || RunFiles.VisiblePreview(Path.Combine(dir, slot.File), RunFormat.Current()) == null || !RunFiles.IsCurrent(dir, slot))) throw new FileNotFoundException();
        if (op == Operation.Rename) { RunFiles.Rename(dir, slot!, name!); return false; }

        bool solo = menu is NSingleplayerSubmenu;
        string file = op == Operation.Start ? RunFiles.NewBranchFile(name!, solo, RunFormat.Current()) : slot!.File;
        var selected = new SaveRoute(RunSaveManager.GetRunSavePath(profile, solo ? RunFiles.SoloOriginal : RunFiles.Original), RunSaveManager.GetRunSavePath(profile, file),
            profile, dir, (RunSaveManager)Api.Manager.GetValue(saves)!, op == Operation.GiveUp ? slot : null);
        var store = (ISaveStore)Api.Store.GetValue(saves)!;
        VerifyStorePath(store, selected.Target, dir, file);
        if (Interlocked.CompareExchange(ref route, selected, null) != null) throw new SaveBusyException();
        operationPending = true;
        bool keep = false;
        try
        {
            if ((string?)(solo ? Api.SoloPath : Api.MultiPath).Invoke(Api.Manager.GetValue(saves), null) != selected.Target)
                throw new IOException("Native getter did not select the requested slot.");
            if (op == Operation.Start && (store.FileExists(selected.Target) || store.FileExists(selected.Target + ".backup")))
                throw new IOException("Slot already exists.");
            if (op == Operation.GiveUp)
            {
                ValidateConfirmation();
                if (NModalContainer.Instance?.OpenModal != null) throw new InvalidOperationException("Another modal is open.");
                bool confirmed = await GiveUp(menu, slot!);
                if (confirmed && !RunFiles.PairAbsent(dir, slot!)) throw new IOException("The selected save is still present.");
                // The native popup finishes removing itself after its completion callback.
                await menu.ToSignal(menu.GetTree(), SceneTree.SignalName.ProcessFrame);
                return false;
            }
            var stack = (NSubmenuStack)Api.Stack.GetValue(menu)!;
            if (op == Operation.Start)
            {
                var mode = startMode ?? throw new InvalidOperationException("No game mode selected.");
                if (solo)
                {
                    mode.OpenSolo(stack);
                }
                else
                {
                    if (saves.HasMultiplayerRunSave) throw new IOException("Slot already exists.");
                    var processMode = menu.ProcessMode;
                    menu.ProcessMode = Node.ProcessModeEnum.Disabled;
                    try { await Api.StartHost(mode, (Control)Api.Overlay.GetValue(menu)!, stack); }
                    finally { if (GodotObject.IsInstanceValid(menu)) menu.ProcessMode = processMode; }
                }
                if (stack.Peek() != menu)
                {
                    // Returning from setup before starting a run discards only its pending route.
                    async void Returned()
                    {
                        if (!menu.IsVisibleInTree()) return;
                        menu.VisibilityChanged -= Returned;
                        await ReleaseWhenIdle(selected);
                    }
                    menu.VisibilityChanged += Returned;
                }
            }
            else if (solo)
            {
                var main = NGame.Instance?.MainMenu ?? throw new InvalidOperationException("Main menu unavailable.");
                var read = saves.LoadRunSave();
                if (!read.Success || read.SaveData == null) throw new IOException("Native load failed.");
                Api.ReadResult.SetValue(main, read);
                await (Task)Api.Continue.Invoke(main, null)!;
                keep = true;
                return true;
            }
            else
            {
                var platform = CommandLineHelper.HasArg("fastmp") ? PlatformType.None : PlatformUtil.PrimaryPlatform;
                var read = saves.LoadAndCanonicalizeMultiplayerRunSave(PlatformUtil.GetLocalPlayerId(platform));
                if (!read.Success || read.SaveData == null) throw new IOException("Native load failed.");
                await (Task)Api.ResumeHost.Invoke(menu, new object[] { read.SaveData })!;
            }
            keep = stack.Peek() != menu && stack.Peek() != null;
            if (!keep && NModalContainer.Instance?.OpenModal == null) throw new IOException("Lobby did not open.");
            // A native network-error modal is visible in the original menu on a failed host.
            return true;
        }
        catch when (NModalContainer.Instance?.OpenModal != null && op == Operation.Start)
        {
            return true;
        }
        finally
        {
            operationPending = false;
            if (!keep && ReferenceEquals(route, selected))
            {
                await ReleaseWhenIdle(selected);
                if (GodotObject.IsInstanceValid(menu))
                {
                    if (solo) NGame.Instance?.MainMenu?.RefreshButtons();
                    else if (menu is NMultiplayerSubmenu) Api.Refresh.Invoke(menu, null);
                }
            }
        }
    }

    private static void VerifyStorePath(ISaveStore store, string target, string dir, string file)
    {
        string local = store.GetFullPath(target);
        if (local.StartsWith("user://", StringComparison.Ordinal)) local = ProjectSettings.GlobalizePath(local);
        if (!Path.IsPathFullyQualified(local) || Path.GetFullPath(local) != Path.Combine(dir, file))
            throw new IOException("Selected path does not match the active store.");
    }

    internal static void ValidateConfirmation()
    {
        if (route is not { ConfirmedSlot: { } slot } owner) return;
        CheckProfile(owner.Profile, owner.Directory);
        var saves = SaveManager.Instance;
        VerifyStorePath((ISaveStore)Api.Store.GetValue(saves)!, owner.Target, owner.Directory, slot.File);
        if (!ReferenceEquals(Api.Manager.GetValue(saves), owner.Manager) ||
            WritesPending() || RunFiles.VisiblePreview(Path.Combine(owner.Directory, slot.File), RunFormat.Current()) == null || !RunFiles.IsCurrent(owner.Directory, slot, strict: true))
            throw new IOException("The confirmed run is no longer available.");
    }

    private static async Task<bool> GiveUp(NSubmenu menu, Slot slot)
    {
        // The game creates a popup synchronously, then awaits its result before
        // loading, recording and deleting the selected run. Keep the route until
        // that entire native task finishes, including popup teardown or failure.
        bool solo = menu is NSingleplayerSubmenu;
        Task nativeTask;
        if (solo)
        {
            var modal = NGenericPopup.Create() ?? throw new InvalidOperationException("Missing confirmation.");
            (NModalContainer.Instance ?? throw new InvalidOperationException("Missing modal container.")).Add(modal);
            LocString Loc(string key) => new("main_menu_ui", "MSG." + key);
            var body = Loc("giveUpBody");
            body.Add("name", (slot.Name ?? Text("solo.original")).EscapeBbcodeTags());
            nativeTask = modal.WaitForConfirmation(body, Loc("giveUpTitle"), Loc("cancel"), Loc("giveUp"));
        }
        else nativeTask = (Task)Api.Abandon.Invoke(menu, null)!;
        if (NModalContainer.Instance?.OpenModal is not NGenericPopup popup)
        {
            await nativeTask;
            throw new InvalidOperationException("Native confirmation did not open.");
        }
        var source = (TaskCompletionSource<bool>)Api.Confirmation.GetValue(popup)!;
        void CancelIfClosed() => source.TrySetResult(false);
        popup.TreeExiting += CancelIfClosed;
        try
        {
            var panel = popup.GetNode<NVerticalPopup>("VerticalPopup");
            var message = new LocString("main_menu_ui", "MSG.giveUpBody");
            message.Add("name", (slot.Name ?? Text(solo ? "solo.original" : "original")).EscapeBbcodeTags());
            panel.SetText(Text("giveUpTitle"), message.GetFormattedText());
            panel.YesButton.SetText(Text("giveUp"));
            panel.NoButton.SetText(Text("cancel"));
            SkinConfirmation(panel);
        }
        catch
        {
            source.TrySetResult(false);
            NModalContainer.Instance.Clear();
            await nativeTask;
            throw;
        }
        await nativeTask;
        bool accepted = await source.Task;
        if (solo && accepted)
        {
            ValidateConfirmation();
            var read = SaveManager.Instance.LoadRunSave();
            if (!read.Success || read.SaveData == null) throw new IOException("Native load failed.");
            var main = NGame.Instance?.MainMenu ?? throw new InvalidOperationException("Main menu unavailable.");
            Api.ReadResult.SetValue(main, read);
            main.AbandonRun();
        }
        return accepted;
    }

    private static void SkinConfirmation(NVerticalPopup panel)
    {
        var title = panel.GetNode<Control>("Header");
        var body = panel.GetNode<Control>("Description");
        foreach (var child in panel.GetChildren().OfType<CanvasItem>())
            if (child != title && child != body && child != panel.YesButton && child != panel.NoButton) child.Hide();
        var art = Ui.ArtRect(Ui.Texture("Dialog"));
        panel.AddChild(art); panel.MoveChild(art, 0);
        art.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var parent = panel.GetParent<Control>();
        void Position()
        {
            var available = parent.GetViewportRect().Size;
            float w = Math.Min(available.X * .88f, available.Y * 1.75f);
            if (w <= 0) return;
            var size = new Vector2(w, w * 622 / 1680);
            panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
            panel.Size = size;
            panel.Position = parent.GetGlobalTransformWithCanvas().AffineInverse() * (available / 2) - size / 2;
            void Place(Control c, float x, float y, float width, float height)
            {
                c.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
                c.Position = new Vector2(x, y) * size; c.Size = new Vector2(width, height) * size;
            }
            Place(title, .08f, .17f, .84f, .16f);
            Place(body, .08f, .35f, .84f, .24f);
            Place(panel.NoButton, .08f, .61f, .25f, .17f);
            Place(panel.YesButton, .67f, .61f, .25f, .17f);
        }
        var viewport = parent.GetViewport();
        viewport.SizeChanged += Position;
        panel.TreeExiting += () => viewport.SizeChanged -= Position;
        Position();
        if (panel.NoButton.FocusMode != Control.FocusModeEnum.None) panel.NoButton.GrabFocus();
    }
}
