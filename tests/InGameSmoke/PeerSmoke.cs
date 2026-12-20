using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using System.Text.Json;

namespace MultipleSaveGames.Tests;

internal static class PeerSmoke
{
    private static int port;
    private static void BindLoopback(ref string __0, ref int __1) { __0 = "127.0.0.1"; __1 = 0; }
    private static void Bound(ENetConnection __instance, Error __result)
    {
        if (__result == Error.Ok) port = __instance.GetLocalPort();
    }

    // Smoke.Initialize has already required the disposable executable, data path and disabled Steam.
    internal static async void Run(string root, string role)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        var exchange = Path.GetFullPath(System.Environment.GetEnvironmentVariable("MSG_PEER_EXCHANGE") ?? "");
        if (!exchange.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(exchange)) return;
        var phase = System.Environment.GetEnvironmentVariable("MSG_PEER_PHASE");
        if (role is not ("host" or "guest") || phase is not ("new" or "resume" or "abandon") || phase == "abandon" && role != "host") return;
        bool host = role == "host";
        string other = host ? "guest" : "host";
        string Mark(string peer, string name) => Path.Combine(exchange, phase + "-" + peer + "-" + name);
        void Signal(string name, string value = "OK")
        {
            string file = Mark(role,name);
            File.WriteAllText(file+".tmp",value);
            File.Move(file+".tmp",file,true);
        }
        async Task Frame() => await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        async Task Wait(Func<bool> ready, string step)
        {
            Signal("step", step);
            var until = DateTime.UtcNow.AddSeconds(65);
            while (!ready())
            {
                if (File.Exists(Mark(other, "error"))) throw new IOException("Other peer failed during " + step);
                if (DateTime.UtcNow > until) throw new TimeoutException(step);
                await Frame();
            }
        }
        try
        {
            await Wait(() => NGame.Instance?.MainMenu?.IsNodeReady() == true, "main menu");
            for (int i = 0; i < 10; i++) await Frame();
            var main = NGame.Instance!.MainMenu!;
            var stack = main.SubmenuStack;
            var dir = Path.GetFullPath(ProjectSettings.GlobalizePath(SaveManager.Instance.GetProfileScopedPath(UserDataPathProvider.SavesDir)));
            if (!dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Peer profile escaped fixture");
            Directory.CreateDirectory(dir);
            NModalContainer.Instance?.Clear();
            var multi = main.OpenMultiplayerSubmenu();
            await Frame();
            NModalContainer.Instance?.Clear();
            await Frame();
            var expectedScreen = phase == "new" ? "NCharacterSelectScreen" : "NMultiplayerLoadGameScreen";
            Button Action(string key)
            {
                var label = new LocString("main_menu_ui", "MSG." + key).GetRawText();
                return stack.Peek()!.FindChildren("*","Button",true,false).OfType<Button>().Single(b => b.IsVisibleInTree() && b.Text == label);
            }
            if (phase == "abandon")
            {
                string selected = Directory.GetFiles(dir,"MultipleSaveGames_*.save").Single();
                if (Path.GetFileName(selected) != File.ReadAllText(Path.Combine(exchange,"new-host-identity")).Split('/')[0])
                    throw new IOException("Wrong party before abandonment");
                string otherSlot = Path.Combine(dir, "MultipleSaveGames_" + Guid.NewGuid().ToString("N") + "_4F74686572.save");
                File.Copy(selected,otherSlot);
                var otherBytes = File.ReadAllBytes(otherSlot);
                var archive = (NSubmenuButton)multi.FindChild("MultipleSaveGames",true,false);
                archive.EmitSignal(NClickableControl.SignalName.Released,archive);
                await Wait(() => stack.Peek()?.GetType().Name == "ArchiveScreen","archive after host restart");
                var row = stack.Peek()!.FindChildren("*","Button",true,false).OfType<Button>()
                    .Single(b => b.AccessibilityName.StartsWith("Peer run",StringComparison.Ordinal));
                row.EmitSignal(Button.SignalName.Pressed);
                Action("rename").EmitSignal(Button.SignalName.Pressed);
                ((LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single()).Text = "Retired party";
                Action("save").EmitSignal(Button.SignalName.Pressed);
                var aliases = Path.Combine(dir,"MultipleSaveGames");
                await Wait(() => Directory.Exists(aliases) && Directory.GetFiles(aliases,"*.name").Length == 1,"renamed hosted run");
                Action("giveUp").EmitSignal(Button.SignalName.Pressed);
                await Wait(() => NModalContainer.Instance?.OpenModal is MegaCrit.Sts2.Core.Nodes.Multiplayer.NGenericPopup,"host confirmation");
                var popup = (MegaCrit.Sts2.Core.Nodes.Multiplayer.NGenericPopup)NModalContainer.Instance!.OpenModal!;
                var yes = popup.GetNode<NVerticalPopup>("VerticalPopup").YesButton;
                yes.EmitSignal(NClickableControl.SignalName.Released,yes);
                await Wait(() => !File.Exists(selected) && !File.Exists(selected+".backup") &&
                    Directory.GetFiles(aliases,"*.name").Length == 0, "native MP abandonment");
                if (!File.ReadAllBytes(otherSlot).AsSpan().SequenceEqual(otherBytes)) throw new IOException("Unrelated party was changed");
                Signal("pass");
                tree.Quit();
                return;
            }
            if (host)
            {
                var bind = typeof(ENetConnection).GetMethod(nameof(ENetConnection.CreateHostBound))!;
                new Harmony("msg.tests.peer.loopback").Patch(bind, new HarmonyMethod(typeof(PeerSmoke),nameof(BindLoopback)),
                    new HarmonyMethod(typeof(PeerSmoke),nameof(Bound)));
                var card = (NSubmenuButton)multi.FindChild(phase == "new" ? "HostButton" : "MultipleSaveGames", true, false);
                card.EmitSignal(NClickableControl.SignalName.Released, card);
                if (phase == "new")
                {
                    await Wait(() => stack.Peek() is NMultiplayerHostSubmenu, "mode menu");
                    var standard = (NSubmenuButton)stack.Peek()!.FindChild("StandardButton",true,false);
                    await Frame();
                    NModalContainer.Instance?.Clear();
                    await Frame();
                    standard.EmitSignal(NClickableControl.SignalName.Released, standard);
                    await Wait(() => stack.Peek()?.GetType().Name == "ArchiveScreen","host name prompt");
                    ((LineEdit)stack.Peek()!.FindChildren("*","LineEdit",true,false).Single()).Text = "Peer run with a long party name";
                    Action("start").EmitSignal(Button.SignalName.Pressed);
                }
                else
                {
                    await Wait(() => stack.Peek()?.GetType().Name == "ArchiveScreen","host archive");
                    Action("resume").EmitSignal(Button.SignalName.Pressed);
                }
                await Wait(() => port > 0 && stack.Peek()?.GetType().Name == expectedScreen,"host lobby");
                Signal("port",port.ToString());
            }
            else
            {
                if (AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="MultipleSaveGames"))
                    throw new Exception("Guest unexpectedly loaded the candidate");
                await Wait(() => File.Exists(Mark("host","port")),"waiting for host");
                var join = multi.OnJoinFriendsPressed();
                await Frame();
                NModalContainer.Instance?.Clear();
                await join.JoinGameAsync(new ENetClientConnectionInitializer(1000,"127.0.0.1",ushort.Parse(File.ReadAllText(Mark("host","port")))));
                await Wait(() => stack.Peek()?.GetType().Name == expectedScreen,"guest lobby");
            }
            Signal("lobby");
            await Wait(() => File.Exists(Mark(other,"lobby")),"both joined");
            var confirm = stack.Peek()!.GetNode<NConfirmButton>("ConfirmButton");
            await Wait(() => confirm.IsEnabled,"embark enabled");
            confirm.EmitSignal(NClickableControl.SignalName.Released, confirm);
            if (NModalContainer.Instance?.OpenModal is Node tutorial && tutorial.GetType().Name == "NAcceptTutorialsFtue")
            {
                var no = tutorial.GetNode<NVerticalPopup>("VerticalPopup").NoButton;
                no.EmitSignal(NClickableControl.SignalName.Released,no);
            }
            await Wait(() => NGame.Instance.CurrentRunNode != null && RunManager.Instance.DebugOnlyGetState()?.Players.Count == 2,"two-player run");
            for (int i = 0; i < 120; i++) await Frame();
            await SaveManager.Instance.SaveRun(null,true);
            var slots = Directory.GetFiles(dir,"MultipleSaveGames_*.save");
            bool importedHost = host && System.Environment.GetEnvironmentVariable("MSG_PEER_IMPORTED") == "1";
            if (!importedHost && (File.Exists(Path.Combine(dir,"current_run_mp.save")) || File.Exists(Path.Combine(dir,"current_run.save"))))
                throw new IOException("Unexpected default run");
            if (host)
            {
                var path = slots.Single();
                using var data = JsonDocument.Parse(File.ReadAllBytes(path));
                var players = data.RootElement.GetProperty("players").EnumerateArray().Select(p => p.GetProperty("net_id").GetUInt64()).Order().ToArray();
                if (!players.SequenceEqual(new ulong[]{1,1000})) throw new IOException("Saved party mismatch");
                var identity = Path.GetFileName(path) + "/" + data.RootElement.GetProperty("start_time").GetInt64();
                if (phase == "new") Signal("identity",identity);
                else if (identity != File.ReadAllText(Path.Combine(exchange,"new-host-identity"))) throw new IOException("Resumed another party");
            }
            else if (slots.Length > 0) throw new IOException("Guest created a host slot");
            Signal("saved");
            await Wait(() => File.Exists(Mark(other,"saved")),"both writes checked");
            Signal("pass");
            tree.Quit();
        }
        catch (Exception error)
        {
            Signal("error",error.ToString());
            tree.Quit(1);
        }
    }
}
