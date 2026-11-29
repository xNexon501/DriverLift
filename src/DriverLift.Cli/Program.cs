using DriverLift.Core;

// Stage 0 skeleton: only --version and help. Commands (scan, export-dump, ...) arrive in Stage 1.
if (args is ["--version"])
{
    Console.WriteLine($"{ProductInfo.Name} {ProductInfo.Version}");
    return 0;
}

Console.WriteLine($"{ProductInfo.Name} {ProductInfo.Version} - {ProductInfo.Tagline}");
Console.WriteLine();
Console.WriteLine("Usage: driverlift --version");
Console.WriteLine("No other commands yet.");

return args.Length == 0 || args is ["--help"] || args is ["-h"] ? 0 : 1;
