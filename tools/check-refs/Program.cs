// Checks a BUILT mod DLL against a game version: every type, field and method
// it references must exist there with the exact same signature. Compiling
// against that version is not enough: source survives an int becoming an enum,
// the built DLL does not (MissingFieldException at runtime, 2026-12-27).
//
//   dotnet run --project tools/check-refs -- <mod.dll> <Managed dir> [more dirs]
//
// Reflection by name (AccessTools, Harmony string targets) is not covered.
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;

int failures = 0;
foreach (string managed in args.Skip(1))
{
    var resolver = new DefaultAssemblyResolver();
    foreach (string dir in resolver.GetSearchDirectories()) resolver.RemoveSearchDirectory(dir);
    resolver.AddSearchDirectory(managed);
    resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0])));
    using var module = ModuleDefinition.ReadModule(args[0], new ReaderParameters { AssemblyResolver = resolver });
    int bad = 0, count = 0;
    void Check(string kind, string name, Func<object> resolve)
    {
        count++;
        object found = null; string why = "";
        try { found = resolve(); } catch (AssemblyResolutionException e) { why = " (" + e.AssemblyReference.Name + " not found)"; }
        if (found == null) { bad++; Console.WriteLine($"  MISSING {kind} {name}{why}"); }
    }
    Console.WriteLine(managed);
    // our vendored encoder: its assembly is named "merged", its file isn't
    bool Vendored(TypeReference type) => type.GetElementType().Scope.Name == "merged";
    foreach (TypeReference type in module.GetTypeReferences().Where(t => !Vendored(t))) Check("type", type.FullName, () => type.Resolve());
    foreach (MemberReference member in module.GetMemberReferences())
    {
        if (member.DeclaringType is ArrayType || Vendored(member.DeclaringType)) continue;
        if (member is FieldReference field)
            Check("field", field.FullName, () =>
            {
                FieldDefinition found = field.Resolve();
                return found != null && (field.DeclaringType.IsGenericInstance || found.FieldType.FullName == field.FieldType.FullName) ? found : null;
            });
        else if (member is MethodReference method) Check("method", method.FullName, () => method.Resolve());
    }
    Console.WriteLine($"  {count} references, {bad} missing");
    failures += bad;
}
return failures == 0 ? 0 : 1;
