// Derives the plugin's target ABI from the referenced Jellyfin.Controller
// package instead of hardcoding it (issue #13).
//
// Resolves the package's compile assembly (MediaBrowser.Controller.dll) through
// the restore state in project.assets.json and prints its assembly version,
// e.g. 12.4.0.0. The release workflow injects that value into manifest.json
// and build.yaml, so the catalog can never drift from the assembly the plugin
// was actually built against.
//
// Usage: dotnet run .github/scripts/derive_target_abi.cs -- <project.assets.json> <package-id>
// Exit codes: 0 on success, 2 when the ABI cannot be derived.

using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: dotnet run derive_target_abi.cs -- <project.assets.json> <package-id>");
    return 2;
}

var assetsPath = args[0];
var packageId = args[1];

if (!File.Exists(assetsPath))
{
    Console.Error.WriteLine($"restore state not found: {assetsPath}");
    return 2;
}

using var document = JsonDocument.Parse(File.ReadAllText(assetsPath));
var root = document.RootElement;

var folders = root.GetProperty("packageFolders").EnumerateObject();
if (!folders.MoveNext())
{
    Console.Error.WriteLine($"{assetsPath} lists no package folders");
    return 2;
}
var packageRoot = folders.Current.Name;

// Find the package in the resolved target graph and its compile assembly.
string? packageKey = null;
var compileAssemblies = new List<string>();
foreach (var target in root.GetProperty("targets").EnumerateObject())
{
    foreach (var entry in target.Value.EnumerateObject())
    {
        var separator = entry.Name.IndexOf('/');
        var name = separator < 0 ? entry.Name : entry.Name[..separator];
        if (!string.Equals(name, packageId, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }
        if (packageKey is not null && packageKey != entry.Name)
        {
            Console.Error.WriteLine($"package {packageId} resolves to multiple versions ({packageKey}, {entry.Name})");
            return 2;
        }
        packageKey = entry.Name;
        if (entry.Value.TryGetProperty("compile", out var compile))
        {
            foreach (var asset in compile.EnumerateObject())
            {
                if (asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    compileAssemblies.Add(asset.Name);
                }
            }
        }
    }
}

if (packageKey is null)
{
    Console.Error.WriteLine($"package {packageId} not found in {assetsPath}");
    return 2;
}
if (compileAssemblies.Count != 1)
{
    Console.Error.WriteLine($"expected exactly one compile assembly for {packageId}, found {compileAssemblies.Count}");
    return 2;
}

if (!root.TryGetProperty("libraries", out var libraries)
    || !libraries.TryGetProperty(packageKey, out var library)
    || !library.TryGetProperty("path", out var libraryPath))
{
    Console.Error.WriteLine($"library {packageKey} not found in {assetsPath}");
    return 2;
}

var assemblyPath = Path.Combine(packageRoot, libraryPath.GetString()!, compileAssemblies[0]);
if (!File.Exists(assemblyPath))
{
    Console.Error.WriteLine($"compile assembly not found: {assemblyPath}");
    return 2;
}

Console.WriteLine(AssemblyName.GetAssemblyName(assemblyPath).Version);
return 0;