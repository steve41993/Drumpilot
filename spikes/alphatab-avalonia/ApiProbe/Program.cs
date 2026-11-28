// Lists the public API surface of interest so the spike can be written against exact signatures.
// Usage: dotnet run -- <type-name-filter> [members]   |   dotnet run -- --resources
using System.Reflection;

var asm = typeof(AlphaTab.Settings).Assembly;

if (args is ["--resources"])
{
    Console.WriteLine("alphaTab resources: " + string.Join(", ", asm.GetManifestResourceNames()));
    var sk = typeof(AlphaSkia.AlphaSkiaImage).Assembly;
    Console.WriteLine("alphaSkia resources: " + string.Join(", ", sk.GetManifestResourceNames()));
    Dump(typeof(AlphaSkia.AlphaSkiaImage));
    Dump(typeof(AlphaSkia.AlphaSkiaCanvas));
    foreach (var t in asm.GetExportedTypes().Where(t => t.Name is "CoreSettings" or "DisplaySettings" or "NotationSettings"))
    {
        Console.WriteLine("== " + t.FullName);
        foreach (var p in t.GetProperties()) Console.WriteLine("   " + p.PropertyType.Name + " " + p.Name);
    }
    return;
}

var filter = args.Length > 0 ? args[0] : "";
foreach (var t in asm.GetExportedTypes().Where(t => t.FullName!.Contains(filter)).OrderBy(t => t.FullName))
{
    Console.WriteLine($"{(t.IsEnum ? "enum" : t.IsInterface ? "interface" : "class")} {t.FullName}");
    if (args.Length > 1) Dump(t, header: false);
}

static void Dump(Type t, bool header = true)
{
    if (header) Console.WriteLine("== " + t.FullName);
    if (t.IsEnum)
    {
        Console.WriteLine("    values: " + string.Join(", ", Enum.GetNames(t)));
        return;
    }
    foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        if (m is not MethodInfo { IsSpecialName: true })
            Console.WriteLine(m is MethodBase mb
                ? $"    {m.MemberType} {m.Name}(" + string.Join(", ", mb.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}")) + ")"
                : $"    {m.MemberType} {m}");
}
