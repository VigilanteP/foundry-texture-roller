using System;
using System.Linq;
using Mono.Cecil;

class Retarget
{
    static void Main(string[] args)
    {
        string path = args[0];
        var module = ModuleDefinition.ReadModule(path, new ReaderParameters { ReadWrite = false });
        var vectors = new AssemblyNameReference("System.Numerics.Vectors", new Version(4, 1, 4, 0))
        {
            PublicKeyToken = new byte[] { 0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a }
        };
        module.AssemblyReferences.Add(vectors);
        int moved = 0;
        foreach (var tr in module.GetTypeReferences())
        {
            if (tr.Namespace == "System.Numerics" && tr.Scope is AssemblyNameReference a && a.Name == "netstandard")
            {
                tr.Scope = vectors;
                moved++;
                Console.WriteLine($"  retargeted {tr.FullName}");
            }
        }
        module.Write(args[1]);
        Console.WriteLine($"{moved} typerefs moved to System.Numerics.Vectors");
    }
}
