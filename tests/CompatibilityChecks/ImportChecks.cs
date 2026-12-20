using System.Reflection;
using System.Text.Json;

internal static class ImportChecks
{
    internal static void Run(Assembly mod, Assembly game, string directory)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var files = mod.GetType("MultipleSaveGames.RunFiles", true)!;
        var importer = mod.GetType("MultipleSaveGames.RunImport", true)!;
        var format = mod.GetType("MultipleSaveGames.RunFormat", true)!;
        var branch = game.GetType("MegaCrit.Sts2.Core.Platform.PlatformBranch", true)!;
        object Policy(int latest, string name) => Activator.CreateInstance(format, all, null,
            [Enumerable.Range(13, latest - 12).ToHashSet(), Enum.Parse(branch, name)], null)!;
        object stable = Policy(20, "Production"), beta = Policy(22, "PublicBeta"), updated = Policy(22, "Production");
        Directory.CreateDirectory(directory);
        const string native = "current_run.save", multi = "current_run_mp.save";
        string PathOf(string name) => Path.Combine(directory, name);
        string Payload(long id, int schema, string mode = "standard") => JsonSerializer.Serialize(new
        {
            schema_version = schema, start_time = id, game_mode = mode, run_time = 7821,
            players = new[] { new { net_id = 7, character_id = "CHARACTER.IRONCLAD" } },
            extra = new { start_time = 881L }
        });
        static void Check(bool success, string why) { if (!success) throw new Exception("Import: " + why); }
        string Named(string name, bool solo = true) => (string)files.GetMethod("NewFile", all)!.Invoke(null,[name,solo])!;
        string FileOf(object slot) => (string)slot.GetType().GetProperty("File")!.GetValue(slot)!;
        object[] Slots(object policy, bool solo = true, Action<string>? trace = null) =>
            (object[])files.GetMethod("Discover",all)!.Invoke(null,[directory,solo,policy,trace])!;
        string original = Payload(345,20), backup = Payload(345,19);
        File.WriteAllText(PathOf(native),original);
        File.WriteAllText(PathOf(native+".backup"),backup);
        File.WriteAllText(PathOf(multi+".backup"),Payload(346,20,"custom"));
        string betaSlot = Named("beta"), daily = Named("daily"), broken = Named("unknown"), future = Named("later");
        File.WriteAllText(PathOf(betaSlot),Payload(411,22));
        File.WriteAllText(PathOf(daily),Payload(412,20,"daily"));
        File.WriteAllText(PathOf(broken),Payload(413,20));
        File.WriteAllText(PathOf(broken+".backup"),Payload(413,24));
        File.WriteAllText(PathOf(future),Payload(414,24));
        var regular = Slots(stable);
        Check(regular.Length == 2 && Slots(beta).Select(FileOf).SequenceEqual([betaSlot]) && Slots(updated).Length == 3, "format filtering");
        files.GetMethod("Rename",all)!.Invoke(null,[directory,regular.Single(s => FileOf(s)==native),"Renamed ★"]);
        string originalAlias = Directory.GetFiles(PathOf("MultipleSaveGames"),"*.name").Single();
        byte[] alias = File.ReadAllBytes(originalAlias);
        Func<long,bool> history = _ => false;
        var warnings = new List<string>();
        (int Imported, int Conflicts) Import(bool solo, Action? check = null, Func<string,byte[]?>? remote = null, bool recover = false) =>
            ((int,int))importer.GetMethod("Copy",all)!.Invoke(null,[directory,solo,beta,check ?? (()=>{}),history,remote ?? (_=>null),(Action<string>)warnings.Add,recover,null])!;
        int Copy(bool solo, Action? check = null) => Import(solo,check).Imported;
        bool Failed(Action action)
        {
            try { action(); return false; }
            catch (TargetInvocationException e) when (e.InnerException is IOException) { return true; }
        }
        string blocked = Named("Blocked");
        string longName = new string('界', 48);
        string free = Named(longName);
        File.WriteAllText(PathOf(blocked), Payload(781,20));
        File.WriteAllText(PathOf(free), Payload(782,20));
        string Id(string file, int started) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(file + "/" + started.ToString(System.Globalization.CultureInfo.InvariantCulture))))[..32];
        string occupied = "MultipleSaveGamesSolo_import_" + Id(blocked,781) + "_" +
            Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes("Blocked")) + ".save.backup";
        File.WriteAllText(PathOf(occupied), Payload(783,22));
        byte[]? CloudBackup(string file) => file == "MultipleSaveGamesSolo_import_" + Id(native,345) + "_0.save.backup" ? [0] : null;
        Check(Import(true,remote:CloudBackup)==(1,2) && Import(true,remote:CloudBackup)==(0,2),
            "continue batch with local and remote backup conflicts, without duplicate");
        Check(warnings.Any(w=>w.Contains("local backup")) && warnings.Any(w=>w.Contains("Steam Remote Storage backup")) &&
            File.ReadAllText(PathOf(occupied)) == Payload(783,22) && File.ReadAllText(PathOf(blocked)) == Payload(781,20),
            "report and preserve conflicting files");
        File.Delete(PathOf(occupied));
        File.Delete(PathOf(blocked));
        File.Delete(PathOf(free));
        string importedLong = Directory.GetFiles(directory,"*"+Id(free,782)+"*.save").Single();
        var copied = Slots(beta).Single(s => FileOf(s) == Path.GetFileName(importedLong));
        Check((string?)copied.GetType().GetProperty("Name")!.GetValue(copied) == longName, "long imported title");
        File.Delete(importedLong);
        int historyCalls = 0;
        history = _ => ++historyCalls == 1;
        Check(Failed(()=>Copy(true,()=> {
            if (Directory.EnumerateFiles(directory,"*import*.save.backup").Any()) throw new IOException("interrupted");
        })), "interrupt publication after backup");
        Check(!Slots(beta).Any(s=>FileOf(s).Contains("_import_")), "partial copy was visible");
        Check(Copy(true)==1 && Copy(true)==0 && historyCalls >= 3, "retry, history collision and repeat");
        var copy = Slots(beta).Single(s=>FileOf(s).Contains("_import_"));
        string target = FileOf(copy);
        var timestamp = JsonDocument.Parse(File.ReadAllBytes(PathOf(target))).RootElement.GetProperty("start_time").GetInt64();
        Check(timestamp != 345 && timestamp != 346 && File.ReadAllText(PathOf(target)) == original.Replace("\"start_time\":345", "\"start_time\":"+timestamp) &&
            File.ReadAllText(PathOf(target+".backup")) == backup.Replace("\"start_time\":345", "\"start_time\":"+timestamp), "only root identity may change");
        Check((string?)copy.GetType().GetProperty("Name")!.GetValue(copy) == "Renamed ★" && !Slots(stable).Any(s=>FileOf(s)==target) &&
            Slots(updated).Any(s=>FileOf(s)==target), "alias and compatible Stable promotion");
        Check(!Slots(beta,false).Any() && Copy(false)==1 && Copy(false)==0 && Slots(beta,false).Length==1, "host backup-only import");
        var mpTarget = PathOf(FileOf(Slots(beta,false).Single()));
        Check(!File.Exists(mpTarget) && File.Exists(mpTarget+".backup"), "preserve backup-only shape");
        File.WriteAllText(PathOf(target),Payload(timestamp,22));
        Check(Copy(true)==0 && File.ReadAllText(PathOf(target))==Payload(timestamp,22), "never overwrite continued import");
        File.Delete(PathOf(target)); File.Delete(PathOf(target+".backup"));
        Check(Copy(true)==0 && !File.Exists(PathOf(target)), "do not resurrect a completed copy");
        Check(File.ReadAllText(PathOf(native))==original && File.ReadAllText(PathOf(native+".backup"))==backup &&
            File.ReadAllBytes(originalAlias).SequenceEqual(alias), "source bytes and alias");
        foreach (var (policy, visible) in new[]{(updated,false),(beta,true)})
        {
            string shared = (string)files.GetMethod("NewBranchFile",all)!.Invoke(null,["Shared schema",true,policy])!;
            File.WriteAllText(PathOf(shared),Payload(500,22));
            Check(Slots(beta).Any(s=>FileOf(s)==shared)==visible && Slots(updated).Any(s=>FileOf(s)==shared), "same schema with known origin");
        }
        Check(Copy(true)==1 && Copy(true)==0, "regular named save with a shared schema imports once");
        const string oldSolo = "MultipleSaveGamesSolo_bf933bb08be2433996d8ee7bb1f37661_536F6C6F2052756E.save";
        File.WriteAllText(PathOf(oldSolo),Payload(618,20));
        File.WriteAllText(PathOf(oldSolo+".backup"),Payload(618,19));
        files.GetMethod("Rename",all)!.Invoke(null,[directory,Slots(stable).Single(s=>FileOf(s)==oldSolo),"Renamed in 1.0.0"]);
        string oldTarget = "MultipleSaveGamesSolo_import_" + Id(oldSolo,618) + "_536F6C6F2052756E.save";
        string betaParty = (string)files.GetMethod("NewBranchFile",all)!.Invoke(null,["Existing beta party",false,beta])!;
        File.WriteAllText(PathOf(betaParty),Payload(621,22));
        File.WriteAllText(PathOf(betaParty+".backup"),Payload(621,21));
        var hostedBefore = Slots(beta,false).Select(FileOf).ToArray();
        Check(hostedBefore.Contains(betaParty), "pre-existing beta party must be visible");
        using var remoteDocument = JsonDocument.Parse(Payload(620,20));
        byte[] cloudCopy = JsonSerializer.SerializeToUtf8Bytes(remoteDocument.RootElement, new JsonSerializerOptions { WriteIndented = true });
        byte[]? CloudCopy(string file) => file == oldTarget ? cloudCopy : null;
        history = start => start == 620;
        Check(Import(true,remote:CloudCopy)==(0,1) && !File.Exists(PathOf(oldTarget)), "remote copy collides with existing history");
        history = _ => false;
        Check(Import(true,remote:CloudCopy)==(1,0) && Import(true,remote:CloudCopy)==(0,0), "restore verifiable remote copy once");
        Check(File.ReadAllBytes(PathOf(oldTarget)).SequenceEqual(cloudCopy) &&
            File.ReadAllText(PathOf(oldTarget+".backup"))==Payload(620,19) && File.ReadAllText(PathOf(oldSolo))==Payload(618,20) &&
            File.ReadAllText(PathOf(oldSolo+".backup"))==Payload(618,19) &&
            Slots(beta).Any(s=>FileOf(s)==oldTarget && (string?)s.GetType().GetProperty("Name")!.GetValue(s)=="Renamed in 1.0.0"),
            "restore legacy name, original pair and history identity");
        Check(Slots(beta,false).Select(FileOf).SequenceEqual(hostedBefore) &&
            File.ReadAllText(PathOf(betaParty))==Payload(621,22) && File.ReadAllText(PathOf(betaParty+".backup"))==Payload(621,21),
            "solo recovery must leave beta hosted runs and backups unchanged and visible");
        Check(warnings.Any(w=>w.Contains("Daily leaderboard")) && File.ReadAllText(PathOf(daily)) == Payload(412,20,"daily"),
            "Daily exclusion is diagnosable and source is retained");
        string legacy = Named("Legacy party",false).Replace("MultipleSaveGames_", "cooprun_");
        File.WriteAllText(PathOf(legacy),Payload(640,20).Replace("\"run_time\":7821", "\"platform_type\":\"steam\",\"run_time\":7821"));
        var archive = Slots(stable,false).Single(s=>FileOf(s)==legacy);
        files.GetMethod("Rename",all)!.Invoke(null,[directory,archive,"New party name"]);
        Check(Copy(false)==1 && Slots(beta,false).Any(s=>(string?)s.GetType().GetProperty("Name")!.GetValue(s)=="New party name"),
            "historical host filename and renamed alias");
        var sibling = Path.Combine(directory,"other-profile");
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(sibling,native),original);
        Check(Copy(true)==0 && Directory.GetFileSystemEntries(sibling).Length==1, "active profile boundary");
        byte[] hostedPrimary = System.Text.Encoding.UTF8.GetBytes(Payload(2112,22));
        byte[] hostedBackup = System.Text.Encoding.UTF8.GetBytes(Payload(2112,22).Replace("7821","7800"));
        string quarantined = PathOf("current_run_mp.1796231294.FUT.corrupt");
        string quarantinedBackup = PathOf("current_run_mp.save.1796231294.FUT.corrupt");
        File.WriteAllBytes(quarantined,hostedPrimary);
        File.WriteAllBytes(quarantinedBackup,hostedBackup);
        var parties = Slots(beta,false).Select(FileOf).ToHashSet();
        Check(Import(false,recover:true)==(0,0), "never recover while native slot or backup still exists");
        File.Delete(PathOf(multi+".backup"));
        Check(Import(false,recover:true)==(1,0) && Import(false,recover:true)==(0,0), "recover native quarantined host pair once");
        string recovered = Slots(beta,false).Select(FileOf).Single(file=>!parties.Contains(file));
        Check(File.ReadAllBytes(PathOf(recovered)).SequenceEqual(hostedPrimary) &&
            File.ReadAllBytes(PathOf(recovered+".backup")).SequenceEqual(hostedBackup) &&
            File.ReadAllBytes(quarantined).SequenceEqual(hostedPrimary) &&
            File.ReadAllBytes(quarantinedBackup).SequenceEqual(hostedBackup) &&
            !Slots(stable,false).Any(slot=>FileOf(slot)==recovered), "preserve quarantined identity and bytes, and guard Stable");
        File.Delete(PathOf(recovered));
        File.Delete(PathOf(recovered+".backup"));
        Check(Import(false,recover:true)==(0,0), "do not resurrect recovered host run after Give Up");
        Console.WriteLine("PASS format, history reservation, role isolation, native and backup-only sources, alias, recovery, dedup and promotion");
    }
}
