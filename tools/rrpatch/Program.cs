// Linux CLI for RoadRash30thEnhancement v2.0.0 (adapted from the .NET Windows patcher).
// Usage:
//   rrpatch <game-dir> status
//   rrpatch <game-dir> apply [--preset hd|enhanced|classic|zh|full] [--options options.json]
//   rrpatch <game-dir> restore
using System;
using System.IO;
using System.Text.Json;

internal static class Cli
{
    private static readonly JsonSerializerOptions JOpt = new JsonSerializerOptions
    {
        IncludeFields = true,
        WriteIndented = true,
    };

    private static int Usage()
    {
        Console.WriteLine("rrpatch <game-dir> <status|apply|restore> [--preset NAME] [--options FILE]");
        Console.WriteLine("presets: hd, enhanced, classic, zh, full");
        return 1;
    }

    private static int Main(string[] args)
    {
        // Linux .NET 不含 GBK(936)，注册 CodePages 提供程序以支持汉化与中文车手名
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        if (args.Length < 2) return Usage();
        string game = args[0];
        string cmd = args[1].ToLowerInvariant();
        string preset = "hd";
        string optFile = null;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--preset" && i + 1 < args.Length) preset = args[++i];
            else if (args[i] == "--options" && i + 1 < args.Length) optFile = args[++i];
        }
        PatchManager pm;
        try { pm = new PatchManager(game); }
        catch (Exception e) { Console.Error.WriteLine("[rrpatch] " + e.Message); return 2; }
        try
        {
            if (cmd == "status")
            {
                bool recovery = false;
                Options o = pm.Inspect(out recovery);
                Console.WriteLine("recovery=" + recovery);
                Console.WriteLine(JsonSerializer.Serialize(o, JOpt));
                return 0;
            }
            Options opt;
            if (cmd == "restore") opt = new Options();
            else if (cmd == "apply")
            {
                opt = optFile != null
                    ? JsonSerializer.Deserialize<Options>(File.ReadAllText(optFile), JOpt)
                    : BuildPreset(preset);
            }
            else return Usage();
            pm.Apply(opt, m => Console.WriteLine("[rrpatch] " + m), offline: true);
            Console.WriteLine("[rrpatch] OK");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("[rrpatch] ERROR: " + e.Message);
            return 2;
        }
    }

    private static Options BuildPreset(string preset)
    {
        Options o = new Options();
        switch (preset.ToLowerInvariant())
        {
            case "restore":
            case "clear":
                break;
            case "hd":
                o.HD = true;
                break;
            case "enhanced":
                o.HD = true;
                o.QuickStart = true;
                o.SkipCutscenes = true;
                o.UnlimitedNitro = true;
                o.NoStun = true;
                o.RearEndProtection = true;
                break;
            case "classic":
                o.HD = true;
                o.ClassicOpponentNames = true;
                break;
            case "zh":
                o.Chinese = true;
                o.HD = true;
                break;
            case "full":
                o.HD = true;
                o.Chinese = true;
                o.ClassicOpponentNames = true;
                o.QuickStart = true;
                o.SkipCutscenes = true;
                o.UnlimitedNitro = true;
                o.NoStun = true;
                o.RearEndProtection = true;
                break;
            default:
                throw new ArgumentException("未知预设: " + preset);
        }
        return o;
    }
}
