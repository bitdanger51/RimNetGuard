using ModGuard;
using RimNetGuard;

// Offline run of the same scan the startup hook performs. Read-only on mod files.
// usage: RimNetGuard.Cli [--game <dir>] [--savedata <dir>]
Console.OutputEncoding = System.Text.Encoding.UTF8;
Edition.Current = RimWorldEdition.Create();
Host.Game = new RimWorldGame();
Lang.Current = RimWorldLang.FromConfig(RimWorldLang.DefaultConfigDir);
string game = null, save = null;
for (int i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--game") game = args[i + 1];
    if (args[i] == "--savedata") save = args[i + 1];
}
var paths = Host.Game.Detect(game ?? @"D:\SteamLibrary\steamapps\common\RimWorld", save);
Log.FilePath = Path.Combine(paths.GuardDir, "cli.log");
if (args.Contains("--protection"))
{
    var s = Protection.Load(paths);
    if (s == null) { Console.WriteLine("not installed for " + paths.GameDir); return; }
    if (args.Contains("--assume-locked")) s.Locked = true;
    var probs = Protection.Check(paths, s, inProcess: false);
    Console.WriteLine($"locked={s.Locked} problems={probs.Count}");
    foreach (var x in probs) Console.WriteLine("  " + x);
    return;
}
bool? advanced = args.Contains("--normal") ? false : args.Contains("--advanced") ? true : null;
var rr = GuardRunner.Run(paths, holdHandles: false, enforce: args.Contains("--enforce"), Enforcer.LoadAllow(paths), advanced);
Console.WriteLine($"mode={(rr.Advanced ? "advanced" : "normal")} off={rr.Mods.Count(m => m.Suspicious) - rr.Flagged.Count - rr.Deferred.Count} kept-flagged={rr.Flagged.Count} deferred={rr.Deferred.Count}");
foreach (var id in rr.Flagged) Console.WriteLine("  flagged " + id + ": " + Notifier.Why(rr.Mods.First(m => m.Mod.PackageId == id)));
foreach (var id in rr.Deferred) Console.WriteLine("  deferred " + id + ": " + Notifier.Why(rr.Mods.First(m => m.Mod.PackageId == id)));
foreach (var id in rr.Disabled) Console.WriteLine("  disabled " + id);
foreach (var id in rr.Deferred)
    Console.WriteLine($"  if {id} were off: {Enforcer.WithDependents(rr, rr.Mods.Where(m => m.Mod.PackageId == id).ToList()).Count - 1} dependents off too");
Console.WriteLine($"  all deferred off: {Enforcer.WithDependents(rr, rr.Mods.Where(m => rr.Deferred.Contains(m.Mod.PackageId)).ToList()).Count} mods off");
if (args.Contains("--notify")) Notifier.Show(paths, rr);
var text = GuardRunner.Format(rr);
Console.WriteLine(string.Join(Environment.NewLine, text.Split('\n').Take(20)));
Console.WriteLine($"... full report: {Path.Combine(paths.GuardDir, "report.txt")}");
