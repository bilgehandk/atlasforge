using AtlasForge.Cli;
using AtlasForge.Core.Abstractions;
using AtlasForge.Core.Exporters;
using AtlasForge.Core.Imaging;
using AtlasForge.Core.Models;
using AtlasForge.Core.Pipeline;
using AtlasForge.Core.Profiling;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    PrintUsage();
    return 0;
}

if (args[0].Equals("benchmark", StringComparison.OrdinalIgnoreCase))
{
    string docsAssets = args.Length > 1 ? args[1] : Path.Combine(Environment.CurrentDirectory, "docs", "assets");
    string examplesDir = args.Length > 2 ? args[2] : Path.Combine(Environment.CurrentDirectory, "examples");
    BenchmarkRunner.Run(docsAssets, examplesDir);
    return 0;
}

if (args[0].Equals("pack", StringComparison.OrdinalIgnoreCase))
{
    return RunPackCommand(args[1..]);
}

Console.Error.WriteLine($"Unknown command '{args[0]}'.");
PrintUsage();
return 1;

static void PrintUsage()
{
    Console.WriteLine("AtlasForge CLI v2.0 — Zero-Bleed, GPU Block-Aligned Sprite Atlas Compiler");
    Console.WriteLine("Usage:");
    Console.WriteLine("  atlasforge benchmark [docsAssetsDir] [examplesDir]");
    Console.WriteLine("  atlasforge pack --input <dir> --output <dir> [options]");
    Console.WriteLine("Options for pack:");
    Console.WriteLine("  --name <atlasName>          Atlas base name (default: atlas)");
    Console.WriteLine("  --block-size <4|6|8|1>      GPU compression block alignment (default: 4)");
    Console.WriteLine("  --padding <int>             Gutter padding in pixels (default: 4)");
    Console.WriteLine("  --max-size <int>            Maximum page dimension (default: 2048)");
    Console.WriteLine("  --mips <int>                Isolated mip levels to generate (default: 4)");
    Console.WriteLine("  --engines <csv>             Exporters: unity,stride,godot,unreal,json (default: all)");
    Console.WriteLine("  --pma                       Enable Premultiplied Alpha output");
    Console.WriteLine("  --no-dedupe                 Disable SHA-256 duplicate sprite deduplication");
    Console.WriteLine("  --no-hull                   Disable tight convex hull generation");
    Console.WriteLine("  --no-rotate                 Disable 90-degree sprite rotation");
}

static int RunPackCommand(string[] packArgs)
{
    string? inputDir = null;
    string? outputDir = null;
    string atlasName = "atlas";
    int blockSize = 4, padding = 4, maxSize = 2048, mips = 4;
    string enginesCsv = "unity,stride,godot,unreal,json";
    bool pma = false, dedupe = true, hulls = true, rotate = true;

    for (int i = 0; i < packArgs.Length; i++)
    {
        switch (packArgs[i])
        {
            case "--input" when i + 1 < packArgs.Length: inputDir = packArgs[++i]; break;
            case "--output" when i + 1 < packArgs.Length: outputDir = packArgs[++i]; break;
            case "--name" when i + 1 < packArgs.Length: atlasName = packArgs[++i]; break;
            case "--block-size" when i + 1 < packArgs.Length && int.TryParse(packArgs[++i], out blockSize): break;
            case "--padding" when i + 1 < packArgs.Length && int.TryParse(packArgs[++i], out padding): break;
            case "--max-size" when i + 1 < packArgs.Length && int.TryParse(packArgs[++i], out maxSize): break;
            case "--mips" when i + 1 < packArgs.Length && int.TryParse(packArgs[++i], out mips): break;
            case "--engines" when i + 1 < packArgs.Length: enginesCsv = packArgs[++i]; break;
            case "--pma": pma = true; break;
            case "--no-dedupe": dedupe = false; break;
            case "--no-hull": hulls = false; break;
            case "--no-rotate": rotate = false; break;
            default:
                Console.Error.WriteLine($"Unknown or incomplete option '{packArgs[i]}'.");
                return 1;
        }
    }

    if (string.IsNullOrWhiteSpace(inputDir) || string.IsNullOrWhiteSpace(outputDir) || !Directory.Exists(inputDir))
    {
        Console.Error.WriteLine("Valid --input directory and --output directory are required.");
        return 1;
    }

    var pngFiles = Directory.GetFiles(inputDir, "*.png", SearchOption.AllDirectories)
        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    if (pngFiles.Length == 0)
    {
        Console.Error.WriteLine($"No .png files found in '{inputDir}'.");
        return 1;
    }

    var inputs = pngFiles.Select(file =>
    {
        string rel = Path.GetRelativePath(inputDir, file);
        string name = Path.ChangeExtension(rel, null).Replace('\\', '/');
        return new SpriteInput(name, PngCodec.Load(file));
    }).ToList();

    var options = new AtlasOptions
    {
        AtlasName = atlasName,
        MaxPageSize = maxSize,
        BlockSize = blockSize,
        Padding = padding,
        MipLevels = mips,
        PremultiplyAlpha = pma,
        EnableDeduplication = dedupe,
        EnablePolygonHulls = hulls,
        AllowRotation = rotate
    };

    var pipeline = AtlasPipelineFactory.CreateDefault();
    var result = pipeline.Build(inputs, options);

    Directory.CreateDirectory(outputDir);
    foreach (var page in result.Pages)
    {
        for (int m = 0; m < page.MipChain.Count; m++)
        {
            string fileName = m == 0 ? $"{atlasName}_{page.PageIndex}.png" : $"{atlasName}_{page.PageIndex}_mip{m}.png";
            PngCodec.Save(Path.Combine(outputDir, fileName), page.MipChain[m]);
        }
    }

    var requestedEngines = enginesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(e => e.ToLowerInvariant())
        .ToHashSet();

    var allExporters = new Dictionary<string, IAtlasExporter>
    {
        ["json"] = new JsonAtlasExporter(),
        ["unity"] = new UnityAtlasExporter(),
        ["stride"] = new StrideAtlasExporter(),
        ["godot"] = new GodotAtlasExporter(),
        ["unreal"] = new UnrealPaper2DExporter()
    };

    foreach (var req in requestedEngines)
    {
        if (!allExporters.ContainsKey(req))
        {
            Console.Error.WriteLine($"Unknown exporter '{req}'. Valid exporters: {string.Join(", ", allExporters.Keys)}.");
            return 1;
        }
    }

    foreach (var (key, exporter) in allExporters)
    {
        if (!requestedEngines.Contains(key)) continue;
        foreach (var (relPath, content) in exporter.ExportFiles(result))
        {
            var fullPath = Path.Combine(outputDir, relPath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, content);
        }
    }

    var profiler = new AtlasQualityProfiler();
    var report = profiler.Profile(atlasName, result, Math.Max(4, blockSize));
    Console.WriteLine($"Packed {result.InputSpriteCount} sprites ({result.DeduplicatedAliasCount} deduplicated) into {result.Pages.Count} page(s) in {report.BuildTimeMs:F1} ms.");
    Console.WriteLine($"PSNR: {report.BlockCompressedPsnrDb:F2} dB | SSIM: {report.BlockCompressedSsim:F4} | Cross-Blocks: {report.CrossContaminatedBlocks} | Fringe MSE: {report.AlphaFringeHaloMse:F2} | Mip1/2/3 Bleed: {report.Mip1BleedMse:F2}/{report.Mip2BleedMse:F2}/{report.Mip3BleedMse:F2} | Avg Overdraw Saved: {report.AverageOverdrawReductionPercent:F1}%");
    return 0;
}
