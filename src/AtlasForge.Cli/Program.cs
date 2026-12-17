using AtlasForge.Cli;

if (args.Length > 0 && args[0].Equals("benchmark", StringComparison.OrdinalIgnoreCase))
{
    string docsAssets = args.Length > 1 ? args[1] : Path.Combine(Environment.CurrentDirectory, "docs", "assets");
    string examplesDir = args.Length > 2 ? args[2] : Path.Combine(Environment.CurrentDirectory, "examples");
    BenchmarkRunner.Run(docsAssets, examplesDir);
    return 0;
}

Console.WriteLine("AtlasForge CLI — Universal Block-Aligned, Zero-Bleed Sprite Atlas Compiler");
Console.WriteLine("Usage:");
Console.WriteLine("  atlasforge benchmark [docsAssetsDir] [examplesDir]");
return 0;
