using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Migrations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultipleSaveGames.Tests;

[ModInitializer(nameof(Initialize))]
public static class Smoke
{
    // Test mod only. Refuse even to navigate unless both the executable and user data
    // are under the explicitly supplied disposable directory, with Steam disabled.
    public static void Initialize()
    {
        string? fixture = System.Environment.GetEnvironmentVariable("MSG_SMOKE_ROOT");
        if (string.IsNullOrEmpty(fixture)) return;
        var root = Path.GetFullPath(fixture) + Path.DirectorySeparatorChar;
        if (!root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFullPath(OS.GetExecutablePath()).StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFullPath(OS.GetUserDataDir()).StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
            !OS.GetCmdlineArgs().Contains("--force-steam=off")) return;
        var role = System.Environment.GetEnvironmentVariable("MSG_PEER_ROLE");
        if (role != null) PeerSmoke.Run(root, role);
        else Run(root);
    }

    // Restrict the disposable native host to loopback and an OS-assigned port.
    private static void Loopback(ref string __0, ref int __1)
    {
        __0 = "127.0.0.1";
        __1 = 0;
    }

    // The test executable runs without Steam. Only this test mod supplies the branch signal.
    private static void PublicBeta(ref PlatformBranch __result) => __result = PlatformBranch.PublicBeta;

    private static async void Run(string root)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        async Task Frame() => await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        async Task Until(Func<bool> condition, string step)
        {
            for (int i = 0; i < 1800; i++) { if (condition()) return; await Frame(); }
            throw new TimeoutException(step);
        }
        try
        {
            await Until(() => NGame.Instance?.MainMenu?.IsNodeReady() == true, "startup");
            for (int i = 0; i < 5; i++) await Frame();
            var main = NGame.Instance!.MainMenu!;
            var stack = main.SubmenuStack;
            var dir = Path.GetFullPath(ProjectSettings.GlobalizePath(SaveManager.Instance.GetProfileScopedPath(UserDataPathProvider.SavesDir)));
            if (!dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("fixture profile boundary");
            Directory.CreateDirectory(dir);
            NModalContainer.Instance?.Clear();
            var solo = main.OpenSingleplayerSubmenu();
            await Frame();
            string SentinelData(int id) => System.Text.Json.JsonSerializer.Serialize(new
            {
                schema_version = SaveManager.Instance.GetLatestSchemaVersion<SerializableRun>(),
                start_time = id, game_mode = "standard", players = Array.Empty<object>()
            });
            string Seed(string prefix)
            {
                string file = prefix + "_" + Guid.NewGuid().ToString("N") + "_536D6F6B65.save";
                File.WriteAllText(Path.Combine(dir,file), SentinelData(81234));
                return file;
            }
            var phase = System.Environment.GetEnvironmentVariable("MSG_SMOKE_PHASE");
            string Sentinel(string prefix) => phase == "resume"
                ? Path.GetFileName(Directory.EnumerateFiles(dir, prefix + "_*_536D6F6B65.save").Single())
                : Seed(prefix);
            bool legacyImport = phase == "import-legacy";
            bool isolatedPhase = phase is "import" or "import-legacy" or "regular-return" or "recover-host";
            var sp = isolatedPhase ? "" : Sentinel("MultipleSaveGamesSolo");
            var mp = isolatedPhase ? "" : Sentinel("MultipleSaveGames");
            string? StartedSave() => Directory.EnumerateFiles(dir, phase == "naming"
                ? "MultipleSaveGamesSolo_*_~*.save" : "MultipleSaveGamesSolo_*_536D6F6B6520706C6179.save").SingleOrDefault();
            async Task Archive(NSubmenu menu)
            {
                var card = menu.FindChild("MultipleSaveGames", true, false) as NSubmenuButton ?? throw new Exception("archive card missing");
                NModalContainer.Instance?.Clear();
                var mod = Type.GetType("MultipleSaveGames.Mod, MultipleSaveGames", true)!;
                var busy = mod.GetMethod("Busy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                await Until(() => !(bool)busy.Invoke(null,null)! && stack.Peek() == menu &&
                    NModalContainer.Instance?.OpenModal == null, "archive ready in " + menu.Name);
                await Frame();
                card.EmitSignal(NClickableControl.SignalName.Released, card);
                await Until(() => stack.Peek()?.GetType().Name == "ArchiveScreen", "open archive");
            }
            Button Action(string key)
            {
                string label = new LocString("main_menu_ui", "MSG." + (key == "random" ? "randomHint" : key)).GetRawText();
                return stack.Peek()!.FindChildren("*", "Button", true, false).OfType<Button>()
                    .Single(b => b.IsVisibleInTree() && (b.Text == label || b.AccessibilityName == label));
            }
            if (phase == "recover-host")
            {
                new Harmony("msg.tests.import.branch").Patch(typeof(PlatformUtil).GetMethod(nameof(PlatformUtil.GetPlatformBranch))!,
                    postfix: new HarmonyMethod(typeof(Smoke), nameof(PublicBeta)));
                string primary = Directory.GetFiles(dir,"current_run_mp.*.FUT.corrupt")
                    .Single(file=>!Path.GetFileName(file).StartsWith("current_run_mp.save.",StringComparison.Ordinal));
                string backup = Path.Combine(dir, "current_run_mp.save." + Path.GetFileName(primary)["current_run_mp.".Length..]);
                byte[] original = File.ReadAllBytes(primary), originalBackup = File.ReadAllBytes(backup);
                string remoteDir = Path.Combine(root,"recovery-remote");
                var remote = Directory.Exists(remoteDir)
                    ? Directory.GetFiles(remoteDir,"MultipleSaveGamesSolo_import_*.save").SingleOrDefault() : null;
                if (remote != null)
                {
                    var assembly = Type.GetType("MultipleSaveGames.Mod, MultipleSaveGames", true)!.Assembly;
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                    var policy = assembly.GetType("MultipleSaveGames.RunFormat")!;
                    var copy = assembly.GetType("MultipleSaveGames.RunImport")!.GetMethod("Copy",flags)!;
                    var migration = policy.GetMethod("MigrateForComparison",flags)!
                        .CreateDelegate<Func<JsonDocument,int,int,System.Text.Json.Nodes.JsonObject?>>();
                    object format = policy.GetMethod("Current",flags)!.Invoke(null,null)!;
                    string target = Path.GetFileName(remote);
                    byte[] saved = File.ReadAllBytes(remote);
                    var changed = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(saved)!;
                    changed["run_time"] = changed["run_time"]!.GetValue<long>() + 1;
                    byte[] observed = JsonSerializer.SerializeToUtf8Bytes(changed);
                    var originals = Directory.GetFiles(dir,"MultipleSaveGamesSolo_*.save*").Where(p=>!Path.GetFileName(p).Contains("_import_"))
                        .ToDictionary(p=>p,File.ReadAllBytes);
                    (int,int) Restore() => ((int,int))copy.Invoke(null,[dir,true,format,(Action)(()=>{}),
                        (Func<long,bool>)(id=>File.Exists(Path.Combine(dir,"history",id+".run"))),
                        (Func<string,byte[]?>)(name=>name==target ? observed : null),(Action<string>)(message=>GD.Print(message)),false,migration])!;
                    if (Restore() != (0,1) || File.Exists(Path.Combine(dir,target)))
                        throw new IOException("changed gameplay was incorrectly accepted as a prior import");
                    observed = saved;
                    if (Restore() != (1,0) || Restore() != (0,0) || !File.ReadAllBytes(Path.Combine(dir,target)).SequenceEqual(saved) ||
                        originals.Any(item=>!File.ReadAllBytes(item.Key).SequenceEqual(item.Value)))
                        throw new IOException("actual migrated Solo Run was not recovered exactly once");
                }
                stack.Pop();
                await Frame();
                for (int attempt=0;attempt<2;attempt++)
                {
                    NSubmenu multi = main.OpenMultiplayerSubmenu();
                    await Frame();
                    await Archive(multi);
                    if (!Action("resume").IsVisibleInTree()) throw new IOException("recovered host not selectable");
                    string target = Directory.GetFiles(dir,"MultipleSaveGames_import_*.save").Single();
                    var migrations = (MigrationManager)AccessTools.Field(typeof(SaveManager),"_migrationManager").GetValue(SaveManager.Instance)!;
                    var loaded = migrations.LoadSave<SerializableRun>(RunSaveManager.GetRunSavePath(SaveManager.Instance.CurrentProfileId, Path.GetFileName(target)));
                    if (!loaded.Success || loaded.SaveData?.Players.Count != 2 || !File.ReadAllBytes(target).SequenceEqual(original) ||
                        !File.ReadAllBytes(target+".backup").SequenceEqual(originalBackup) ||
                        !File.ReadAllBytes(primary).SequenceEqual(original) || !File.ReadAllBytes(backup).SequenceEqual(originalBackup))
                        throw new IOException("quarantined host pair was not re-exposed byte-for-byte");
                    Action("back").EmitSignal(Button.SignalName.Pressed);
                    await Until(()=>stack.Peek()==multi,"leave recovered host archive");
                    stack.Pop();
                    await Frame();
                }
                File.WriteAllText(Path.Combine(root,"smoke-result.txt"),remote == null
                    ? "PASS host archive restored quarantined pair once and native loader accepted both players"
                    : "PASS real Solo Run and quarantined hosted pair restored once, original saves unchanged");
                tree.Quit(); return;
            }
            if (phase == "regular-return")
            {
                if (SaveManager.Instance.GetLatestSchemaVersion<SerializableRun>() != 20) throw new Exception("Expected regular fixture");
                foreach (bool single in new[] {true,false})
                {
                    NSubmenu menu = single ? solo : main.OpenMultiplayerSubmenu();
                    await Frame(); await Archive(menu);
                    var buttons = stack.Peek()!.FindChildren("*","Button",true,false).OfType<Button>().Where(b=>b.IsVisibleInTree()).ToArray();
                    if (buttons.Count(b=>b.Name.ToString().StartsWith("Slot",StringComparison.Ordinal)) != 1 ||
                        buttons.Any(b=>b.Text == new LocString("main_menu_ui","MSG.import").GetRawText()) ||
                        !buttons.Any(b=>b.AccessibilityName.StartsWith("Imported alias",StringComparison.Ordinal)))
                        throw new IOException("unexpected regular archive after beta import");
                    Action("back").EmitSignal(Button.SignalName.Pressed); await Until(()=>stack.Peek()==menu,"return");
                    stack.Pop(); await Frame();
                }
                solo = main.OpenSingleplayerSubmenu(); await Frame(); await Archive(solo);
                Action("resume").EmitSignal(Button.SignalName.Pressed);
                await Until(()=>NGame.Instance.CurrentRunNode != null,"regular original resumes");
                File.WriteAllText(Path.Combine(root,"smoke-result.txt"),"PASS regular archive original aliases, filtering, absent Import and solo resume after beta");
                tree.Quit(); return;
            }
            if (phase == "import" || legacyImport)
            {
                new Harmony("msg.tests.import.branch").Patch(typeof(PlatformUtil).GetMethod(nameof(PlatformUtil.GetPlatformBranch))!,
                    postfix: new HarmonyMethod(typeof(Smoke), nameof(PublicBeta)));
                var sources = new Dictionary<string,byte[]>();
                long soloStart = 0;
                foreach (bool single in new[] {true,false})
                {
                    string native = single ? "current_run.save" : "current_run_mp.save";
                    string prefix = single ? "MultipleSaveGamesSolo_" : "MultipleSaveGames_";
                    string file = legacyImport ? prefix + Guid.NewGuid().ToString("N") + "_536D6F6B65.save" : native;
                    var bytes = File.ReadAllBytes(Path.Combine(root, single ? "filter-solo.json" : "filter-host.json"));
                    using var data = JsonDocument.Parse(bytes);
                    var old = data.RootElement.GetProperty("start_time").GetInt64();
                    if (single) soloStart = old;
                    string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacyImport ? file : file + "." + old)));
                    Directory.CreateDirectory(Path.Combine(dir,"MultipleSaveGames"));
                    sources.Add(Path.Combine(dir,file),bytes);
                    sources.Add(Path.Combine(dir,file+".backup"),bytes);
                    sources.Add(Path.Combine(dir,"MultipleSaveGames",key+".name"),Encoding.UTF8.GetBytes("Imported alias"));
                }
                foreach (var item in sources) { using var f = File.Open(item.Key,FileMode.CreateNew); f.Write(item.Value); }
                string? importedSolo = null;
                long importedTime = 0;
                foreach (bool single in new[] {true,false})
                {
                    NSubmenu menu = single ? solo : main.OpenMultiplayerSubmenu();
                    await Frame();
                    await Archive(menu);
                    if (stack.Peek()!.FindChildren("*","Button",true,false).OfType<Button>().Any(b=>b.Name=="Slot0"))
                        throw new IOException("original visible in beta archive");
                    void Press(string key) => Action(key).EmitSignal(Button.SignalName.Pressed);
                    Press("import"); Press("back");
                    if (Directory.EnumerateFiles(dir,"*import*.save").Count() != (single ? 0 : 1)) throw new IOException("cancelled import");
                    Press("import"); Press("import");
                    string target = Directory.GetFiles(dir, single ? "MultipleSaveGamesSolo_import_*.save" : "MultipleSaveGames_import_*.save").Single();
                    if (!stack.Peek()!.FindChildren("*","Label",true,false).OfType<Label>().Any(l=>l.Text=="Imported alias"))
                        throw new IOException("missing imported alias");
                    Press("import"); Press("import");
                    var migrations = (MigrationManager)AccessTools.Field(typeof(SaveManager),"_migrationManager").GetValue(SaveManager.Instance)!;
                    var loaded = migrations.LoadSave<SerializableRun>(RunSaveManager.GetRunSavePath(SaveManager.Instance.CurrentProfileId, Path.GetFileName(target)));
                    if (!loaded.Success || loaded.SaveData == null || loaded.SaveData.Players.Count != (single ? 1 : 2) ||
                        loaded.SaveData.SchemaVersion != SaveManager.Instance.GetLatestSchemaVersion<SerializableRun>())
                        throw new IOException("native migration of imported run");
                    if (single) { importedSolo = target; importedTime = loaded.SaveData.StartTime; }
                    Press("back"); await Until(()=> stack.Peek()==menu,"leave archive");
                    stack.Pop(); await Frame();
                }
                solo = main.OpenSingleplayerSubmenu(); await Frame(); await Archive(solo);
                Action("resume").EmitSignal(Button.SignalName.Pressed);
                await Until(()=>NGame.Instance.CurrentRunNode != null,"resume migrated solo");
                for (int i=0;i<120;i++) await Frame();
                await SaveManager.Instance.SaveRun(null,true);
                await NGame.Instance.ReturnToMainMenu(); main=NGame.Instance.MainMenu!; stack=main.SubmenuStack;
                await Frame(); solo=main.OpenSingleplayerSubmenu(); await Frame(); await Archive(solo);
                Action("giveUp").EmitSignal(Button.SignalName.Pressed);
                await Until(()=>NModalContainer.Instance?.OpenModal is NGenericPopup,"import abandon");
                var popup=(NGenericPopup)NModalContainer.Instance!.OpenModal!;
                popup.GetNode<NVerticalPopup>("VerticalPopup").YesButton.EmitSignal(NClickableControl.SignalName.Released,popup.GetNode<NVerticalPopup>("VerticalPopup").YesButton);
                await Until(()=>!File.Exists(importedSolo) && !File.Exists(importedSolo+".backup"),"only copy deleted");
                if (soloStart == importedTime || !File.Exists(Path.Combine(dir,"history",importedTime+".run")) ||
                    File.Exists(Path.Combine(dir,"history",soloStart+".run")) || sources.Any(item=>!File.ReadAllBytes(item.Key).SequenceEqual(item.Value)))
                    throw new IOException("history or original identity changed");
                File.WriteAllText(Path.Combine(root,"smoke-result.txt"),"PASS beta import dialog, both native migrations, solo resume/write/abandon, independent history and unchanged source pairs and aliases");
                tree.Quit(); return;
            }
            bool naming = phase == "naming";
            async Task Capture(string file)
            {
                if (!naming) return;
                if (DisplayServer.GetName() == "headless") return;
                await tree.ToSignal(tree.CreateTimer(2.5), SceneTreeTimer.SignalName.Timeout);
                tree.Root.GetTexture().GetImage().SavePng(Path.Combine(root, file + ".png"));
            }
            if (phase != "resume")
            {
                await Archive(solo);
                Action("rename").EmitSignal(Button.SignalName.Pressed);
                var field = (LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single();
                if (naming)
                {
                    await Capture("regular");
                    Action("random").EmitSignal(Button.SignalName.Pressed);
                    if (field.Text is "" or "Smoke") throw new Exception("rename random");
                }
                field.Text = "Smoke renamed";
                Action("save").EmitSignal(Button.SignalName.Pressed);
                await Until(() => Directory.Exists(Path.Combine(dir,"MultipleSaveGames")) && Directory.EnumerateFiles(Path.Combine(dir,"MultipleSaveGames"),"*.name").Any(), "rename");
                if (!File.Exists(Path.Combine(dir,sp)) || !File.Exists(Path.Combine(dir,mp))) throw new IOException("rename isolation");
                Action("giveUp").EmitSignal(Button.SignalName.Pressed);
                await Until(() => NModalContainer.Instance?.OpenModal != null, "confirmation");
                NModalContainer.Instance!.Clear();
                await Until(() => NModalContainer.Instance?.OpenModal == null && !Action("back").Disabled, "cancel give up");
                for (int i = 0; i < 5; i++) await Frame();
                if (!File.Exists(Path.Combine(dir,sp))) throw new IOException("cancelled delete");
                Action("back").EmitSignal(Button.SignalName.Pressed);
                await Until(() => stack.Peek() == solo, "return to solo");
                var standard = (NSubmenuButton)solo.FindChild("StandardButton", true, false);
                await Until(() => standard.IsEnabled && NModalContainer.Instance?.OpenModal == null, "standard button enabled");
                await Frame();
                standard.EmitSignal(NClickableControl.SignalName.Released, standard);
                await Until(() => stack.Peek()?.GetType().Name == "ArchiveScreen", "standard name prompt");
                var setup = (LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single();
                var settings = ProjectSettings.GlobalizePath("user://MultipleSaveGames/settings.json");
                if (naming)
                {
                    if (setup.Text != "") throw new Exception("manual default");
                    Action("cancel").EmitSignal(Button.SignalName.Pressed);
                    await Until(() => stack.Peek() == solo && standard.IsEnabled, "setup cancellation");
                    await Frame();
                    standard.EmitSignal(NClickableControl.SignalName.Released, standard);
                    await Until(() => stack.Peek()?.GetType().Name == "ArchiveScreen", "reopen setup");
                    setup = (LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single();
                    Action("suggested").ButtonPressed = true;
                    Action("suggested").EmitSignal(Button.SignalName.Pressed);
                    if (setup.Text == "") throw new Exception("missing suggestion");
                    Action("manual").ButtonPressed = true;
                    Action("manual").EmitSignal(Button.SignalName.Pressed);
                    if (setup.Text != "") throw new Exception("manual reset");
                    Action("start").EmitSignal(Button.SignalName.Pressed);
                    if (JsonDocument.Parse(File.ReadAllText(settings)).RootElement.GetProperty("namingMode").ValueKind != JsonValueKind.Null)
                        throw new Exception("premature preference");
                    Action("automatic").ButtonPressed = true;
                    Action("automatic").EmitSignal(Button.SignalName.Pressed);
                    await Capture("setup");
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(settings)!, "custom_save_names.txt"), new string('ก', 48));
                    File.WriteAllText(settings, """{"schemaVersion":1,"namePool":"custom"}""");
                }
                setup.Text = "Smoke new";
                Action("start").EmitSignal(Button.SignalName.Pressed);
                await Until(() => stack.Peek()?.GetType().Name == "NCharacterSelectScreen", "native character select");
                stack.Pop();
                await Frame(); await Frame();
                stack.Pop();
                var multi = main.OpenMultiplayerSubmenu();
                await Frame();
                NModalContainer.Instance?.Clear();
                await Frame();
                await Archive(multi);
                Action("giveUp").EmitSignal(Button.SignalName.Pressed);
                await Until(() => NModalContainer.Instance?.OpenModal is NGenericPopup, "MP confirmation");
                var replacement = SentinelData(81235);
                File.WriteAllText(Path.Combine(dir,mp), replacement);
                var staleYes = ((NGenericPopup)NModalContainer.Instance!.OpenModal!).GetNode<NVerticalPopup>("VerticalPopup").YesButton;
                staleYes.EmitSignal(NClickableControl.SignalName.Released, staleYes);
                await Until(() => NModalContainer.Instance?.OpenModal == null && !Action("back").Disabled, "stale MP confirmation returned");
                if (File.ReadAllText(Path.Combine(dir,mp)) != replacement) throw new IOException("stale confirmation modified replacement");
                Action("back").EmitSignal(Button.SignalName.Pressed);
                await Until(() => stack.Peek() == multi, "return to multiplayer");
                var connection = typeof(ENetConnection).GetMethod(nameof(ENetConnection.CreateHostBound),
                    [typeof(string), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int)])!;
                new Harmony("msg.tests.loopback").Patch(connection, new HarmonyMethod(typeof(Smoke), nameof(Loopback)));
                stack.PushSubmenuType<NMultiplayerHostSubmenu>();
                var hostMenu = stack.Peek()!;
                var hostMode = (NSubmenuButton)hostMenu.FindChild("StandardButton", true, false);
                await Frame();
                NModalContainer.Instance?.Clear();
                await Until(() => hostMode.IsEnabled && NModalContainer.Instance?.OpenModal == null, "native host mode ready");
                hostMode.EmitSignal(NClickableControl.SignalName.Released, hostMode);
                if (!naming)
                {
                    await Until(() => stack.Peek()?.GetType().Name == "ArchiveScreen", "host name");
                    ((LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single()).Text = "Smoke host";
                    Action("start").EmitSignal(Button.SignalName.Pressed);
                }
                await Until(() => stack.Peek()?.GetType().Name == "NCharacterSelectScreen", "native host lobby");
                stack.Pop();
                await Frame(); await Frame();
                stack.Pop();
                await Frame();
                stack.Pop();
                solo = main.OpenSingleplayerSubmenu();
                await Frame();
                var newStandard = (NSubmenuButton)solo.FindChild("StandardButton", true, false);
                NModalContainer.Instance?.Clear();
                await Until(() => stack.Peek() == solo && newStandard.IsEnabled &&
                    NModalContainer.Instance?.OpenModal == null, "standard ready after cancellation");
                for (int i = 0; i < 5; i++) await Frame();
                newStandard.EmitSignal(NClickableControl.SignalName.Released, newStandard);
                if (!naming && stack.Peek()?.GetType().Name != "ArchiveScreen")
                {
                    var mod = Type.GetType("MultipleSaveGames.Mod, MultipleSaveGames", true)!;
                    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                    throw new Exception($"Second setup failed: screen {stack.Peek()?.GetType().Name}, modal {NModalContainer.Instance?.OpenModal?.GetType().Name}, busy {mod.GetMethod("Busy",flags)!.Invoke(null,null)}, accepting {mod.GetField("accepting",flags)!.GetValue(null)}, connections {newStandard.GetSignalConnectionList(NClickableControl.SignalName.Released).Count}");
                }
                if (!naming)
                {
                    ((LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single()).Text = "Smoke play";
                    Action("start").EmitSignal(Button.SignalName.Pressed);
                }
                await Until(() => stack.Peek()?.GetType().Name == "NCharacterSelectScreen", "second character select");
                var embark = stack.Peek()!.GetNode<NConfirmButton>("ConfirmButton");
                await Until(() => embark.IsEnabled, "embark enabled");
                embark.EmitSignal(NClickableControl.SignalName.Released, embark);
                if (NModalContainer.Instance?.OpenModal is Node tutorial && tutorial.GetType().Name == "NAcceptTutorialsFtue")
                {
                    var skip = tutorial.GetNode<NVerticalPopup>("VerticalPopup").NoButton;
                    skip.EmitSignal(NClickableControl.SignalName.Released, skip);
                }
                await Until(() => NGame.Instance.CurrentRunNode != null, "entered native run");
                for (int i = 0; i < 120; i++) await Frame();
                await SaveManager.Instance.SaveRun(null, true);
                await Until(() => StartedSave() != null && SaveManager.Instance.CurrentRunSaveTask is not {IsCompleted:false}, "native run write");
                for (int i = 0; i < 120; i++) await Frame();
                await NGame.Instance.ReturnToMainMenu();
                main = NGame.Instance.MainMenu!;
                stack = main.SubmenuStack;
                await Frame(); await Frame();
                solo = main.OpenSingleplayerSubmenu();
                await Frame();
                if (phase == "create")
                {
                    File.WriteAllText(Path.Combine(root,"smoke-result.txt"), "PASS create phase");
                    tree.Quit();
                    return;
                }
            }
            var real = StartedSave() ?? throw new IOException("missing saved run");
            await Archive(solo);
            Action("resume").EmitSignal(Button.SignalName.Pressed);
            await Until(() => NGame.Instance.CurrentRunNode != null, "native resume");
            for (int i = 0; i < 120; i++) await Frame();
            await NGame.Instance.ReturnToMainMenu();
            main = NGame.Instance.MainMenu!;
            stack = main.SubmenuStack;
            await Frame(); await Frame();
            solo = main.OpenSingleplayerSubmenu();
            await Frame();
            await Archive(solo);
            Action("rename").EmitSignal(Button.SignalName.Pressed);
            var resumed = (LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single();
            if (naming && resumed.Text != new string('ก', 48)) throw new Exception("long title lost");
            resumed.Text = "About to abandon";
            Action("save").EmitSignal(Button.SignalName.Pressed);
            string aliases = Path.Combine(dir, "MultipleSaveGames");
            await Until(() => Directory.EnumerateFiles(aliases,"*.name").Count() == 2, "rename confirmed slot");
            Action("giveUp").EmitSignal(Button.SignalName.Pressed);
            await Until(() => NModalContainer.Instance?.OpenModal is NGenericPopup, "confirm actual run");
            var yes = ((NGenericPopup)NModalContainer.Instance!.OpenModal!).GetNode<NVerticalPopup>("VerticalPopup").YesButton;
            yes.EmitSignal(NClickableControl.SignalName.Released, yes);
            await Until(() => !File.Exists(real) && !File.Exists(real+".backup"), "confirmed native deletion");
            if (Directory.EnumerateFiles(aliases, "*.name").Select(File.ReadAllText).Single() != "Smoke renamed")
                throw new IOException("wrong alias after abandon");
            if (!File.Exists(Path.Combine(dir,sp)) || !File.Exists(Path.Combine(dir,mp)) ||
                File.Exists(Path.Combine(dir,"current_run.save"))) throw new IOException("unrelated run or wrong route");
            CloudCleanup.Verify(dir);
            File.WriteAllText(Path.Combine(root,"smoke-result.txt"), "PASS simulated cloud guards, solo/MP archive, rename, cancel Give Up, named Standard setup, loopback host lobby and cancellation, native write/resume/confirmed abandonment");
            tree.Quit();
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(root,"smoke-result.txt"), e.ToString());
            tree.Quit(1);
        }
    }
}
