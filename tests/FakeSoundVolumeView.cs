// Stands in for SoundVolumeView.exe in the tests. Everything lives in files next to the executable:
//   devices.txt   one output per line: endpoint ID|name|adapter|state|default|spatial format GUID  (/SetSpatial edits it)
//   calls.txt     every /SetSpatial call
//   failnext.txt  number of /scomma calls that fail
//   mono.txt      while it exists, spatial formats are silently refused (like Windows does with mono audio on)
//   force.txt     format GUID that /SetSpatial sets, whatever was asked for
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

[assembly: AssemblyFileVersion("2.53")]

static class FakeSoundVolumeView
{
    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
    static string At(string file) { return Path.Combine(Dir, file); }
    static string FriendlyId(string[] r) { return r[2] + "\\Device\\" + r[1] + "\\Render"; }

    static int Main(string[] args)
    {
        var rows = File.ReadAllLines(At("devices.txt")).Where(l => l.Trim().Length > 0).Select(l => l.Split('|')).ToList();
        if (args[0] == "/scomma")
        {
            if (File.Exists(At("failnext.txt")))
            {
                int left = int.Parse(File.ReadAllText(At("failnext.txt")));
                if (left > 1) File.WriteAllText(At("failnext.txt"), (left - 1).ToString()); else File.Delete(At("failnext.txt"));
                return 1;
            }
            var csv = new List<string> { "Name,Type,Direction,Device Name,Default,Device State,Item ID,Command-Line Friendly ID,Spatial Guid" };
            csv.AddRange(rows.Select(r => string.Join(",", new[] { r[1], "Device", "Render", r[2], r[4], r[3], r[0], FriendlyId(r), r[5] }.Select(v => "\"" + v + "\""))));
            File.WriteAllLines(args[1], csv, new System.Text.UTF8Encoding(true));
            return 0;
        }
        if (args[0] == "/SetSpatial")
        {
            File.AppendAllText(At("calls.txt"), args[1] + " -> '" + args[2] + "'" + Environment.NewLine);
            var target = rows.FirstOrDefault(r => r[0] == args[1] || FriendlyId(r) == args[1]);
            if (target == null || (File.Exists(At("mono.txt")) && args[2] != "")) return 0;   // like the real one: "success" although nothing happened
            target[5] = File.Exists(At("force.txt")) ? File.ReadAllText(At("force.txt")).Trim()
                : args[2] == "" || args[2].StartsWith("{") ? args[2]
                : args[2].StartsWith("Dolby Atmos") ? "{1459AC38-3875-49BF-BB59-0FE80F4D395D}"
                : args[2].StartsWith("DTS") ? "{D75D5D75-0000-4000-8000-000000000001}" : "{B53D940C-B846-4831-9F76-D102B9B725A0}";
            File.WriteAllLines(At("devices.txt"), rows.Select(r => string.Join("|", r)));
            return 0;
        }
        return 1;
    }
}
