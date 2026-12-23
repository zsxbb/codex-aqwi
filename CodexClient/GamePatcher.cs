using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CodexClient;

internal static class GamePatcher
{
    private static readonly string[] EmbeddedDlls =
    {
        "CodexClient.Core.dll",
        "0Harmony.dll",
        "Concentus.dll",
        "System.Memory.dll",
        "System.Buffers.dll",
        "System.Runtime.CompilerServices.Unsafe.dll",
        "System.Numerics.Vectors.dll"
    };

    public static string EnsurePatched(string managedDir, bool forceRepatch = false)
    {
        // Clean up legacy AutoAttackTrainer.dll if present
        string legacyDll = Path.Combine(managedDir, "AutoAttackTrainer.dll");
        if (File.Exists(legacyDll))
        {
            try { File.Delete(legacyDll); } catch { }
        }

        string coreDest = Path.Combine(managedDir, "CodexClient.Core.dll");
        string targetDll = Path.Combine(managedDir, "Assembly-CSharp.dll");
        string backupDll = Path.Combine(managedDir, "Assembly-CSharp.dll.bak");
        string stampPath = Path.Combine(managedDir, "codex_patch.stamp");

        string clientVersion = Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId.ToString("N");
        long asmLen = File.Exists(targetDll) ? new FileInfo(targetDll).Length : -1;
        long asmTicks = File.Exists(targetDll) ? new FileInfo(targetDll).LastWriteTimeUtc.Ticks : -1;
        string expectedStamp = $"{clientVersion}|{asmLen}|{asmTicks}";

        // Fast path: skip both DLL extraction and heavy Mono.Cecil parsing when nothing changed
        if (!forceRepatch && File.Exists(stampPath) && File.Exists(coreDest))
        {
            try
            {
                string savedStamp = File.ReadAllText(stampPath).Trim();
                if (savedStamp == expectedStamp && EmbeddedDlls.All(d => File.Exists(Path.Combine(managedDir, d))))
                {
                    return "Ready (cached)";
                }
            }
            catch { }
        }

        // 1. Deploy all embedded DLLs
        int deployed = 0;
        foreach (string dll in EmbeddedDlls)
        {
            string dest = Path.Combine(managedDir, dll);
            if (ExtractEmbeddedFile(dll, dest))
                deployed++;
        }

        if (!File.Exists(coreDest))
            throw new FileNotFoundException("CodexClient.Core.dll could not be extracted to Managed folder.");

        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(managedDir);
        var readerParams = new ReaderParameters { AssemblyResolver = resolver };

        bool hasNewHook = HasHookType(targetDll, readerParams, "CodexClientCore");
        bool hasLegacyHook = HasHookType(targetDll, readerParams, "AutoAttackTrainer");

        if (hasNewHook && !forceRepatch)
        {
            try { File.WriteAllText(stampPath, expectedStamp); } catch { }
            return $"Patched ({deployed} DLLs synced)";
        }

        string sourceToPatch;
        if (!hasNewHook && !hasLegacyHook)
        {
            File.Copy(targetDll, backupDll, true);
            sourceToPatch = backupDll;
        }
        else
        {
            if (!File.Exists(backupDll))
                throw new InvalidOperationException("Assembly-CSharp.dll.bak missing. Verify game files in Steam first.");
            sourceToPatch = backupDll;
        }

        using (var assemblyCSharp = AssemblyDefinition.ReadAssembly(sourceToPatch, readerParams))
        {
            var module = assemblyCSharp.MainModule;

            string corePath = Path.Combine(managedDir, "UnityEngine.CoreModule.dll");
            using var coreAsm = AssemblyDefinition.ReadAssembly(corePath, readerParams);

            var gameObjectType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.GameObject");
            var addComponent = gameObjectType.Methods.First(m => m.Name == "AddComponent" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "Type");
            var addComponentRef = module.ImportReference(addComponent);

            var componentType = coreAsm.MainModule.Types.First(t => t.FullName == "UnityEngine.Component");
            var getGameObject = componentType.Methods.First(m => m.Name == "get_gameObject");
            var getGameObjectRef = module.ImportReference(getGameObject);

            string corlibPath = Path.Combine(managedDir, "mscorlib.dll");
            if (!File.Exists(corlibPath)) corlibPath = Path.Combine(managedDir, "netstandard.dll");
            using var corlibAsm = AssemblyDefinition.ReadAssembly(corlibPath, readerParams);

            var typeDef = corlibAsm.MainModule.Types.First(t => t.FullName == "System.Type");
            var getTypeFromHandle = typeDef.Methods.First(m => m.Name == "GetTypeFromHandle" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "RuntimeTypeHandle");
            var getTypeFromHandleRef = module.ImportReference(getTypeFromHandle);

            using var corePayloadAsm = AssemblyDefinition.ReadAssembly(coreDest, readerParams);
            var coreType = corePayloadAsm.MainModule.Types.First(t => t.FullName == "CodexClientCore");
            var coreTypeRef = module.ImportReference(coreType);

            var mainType = module.Types.First(t => t.FullName == "Main");
            var startMethod = mainType.Methods.First(m => m.Name == "Start");

            bool hookExists = startMethod.Body.Instructions.Any(inst =>
                inst.OpCode == OpCodes.Ldtoken &&
                inst.Operand is TypeReference tr &&
                tr.Name == "CodexClientCore");

            if (!hookExists)
            {
                var il = startMethod.Body.GetILProcessor();
                var first = startMethod.Body.Instructions[0];
                var instructions = new[]
                {
                    il.Create(OpCodes.Ldarg_0),
                    il.Create(OpCodes.Call, getGameObjectRef),
                    il.Create(OpCodes.Ldtoken, coreTypeRef),
                    il.Create(OpCodes.Call, getTypeFromHandleRef),
                    il.Create(OpCodes.Callvirt, addComponentRef),
                    il.Create(OpCodes.Pop)
                };
                foreach (var inst in instructions)
                    il.InsertBefore(first, inst);
            }

            string tempOut = targetDll + ".tmp";
            assemblyCSharp.Write(tempOut);
            File.Move(tempOut, targetDll, true);
        }

        try
        {
            var patchedFi = new FileInfo(targetDll);
            File.WriteAllText(stampPath, $"{clientVersion}|{patchedFi.Length}|{patchedFi.LastWriteTimeUtc.Ticks}");
        }
        catch { }

        return $"Patched successfully ({deployed} DLLs deployed)";
    }

    public static bool RestoreOriginal(string managedDir)
    {
        string targetDll = Path.Combine(managedDir, "Assembly-CSharp.dll");
        string backupDll = Path.Combine(managedDir, "Assembly-CSharp.dll.bak");
        if (!File.Exists(backupDll)) return false;
        File.Copy(backupDll, targetDll, true);
        return true;
    }

    private static bool HasHookType(string dllPath, ReaderParameters readerParams, string typeName)
    {
        using var asm = AssemblyDefinition.ReadAssembly(dllPath, readerParams);
        var mainType = asm.MainModule.Types.FirstOrDefault(t => t.FullName == "Main");
        var startMethod = mainType?.Methods.FirstOrDefault(m => m.Name == "Start");
        if (startMethod == null) return false;

        return startMethod.Body.Instructions.Any(inst =>
            inst.OpCode == OpCodes.Ldtoken &&
            inst.Operand is TypeReference tr &&
            tr.Name == typeName);
    }

    private static bool ExtractEmbeddedFile(string filename, string outputPath)
    {
        var assembly = Assembly.GetExecutingAssembly();
        string resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("." + filename, StringComparison.OrdinalIgnoreCase)
                                 || name.Equals(filename, StringComparison.OrdinalIgnoreCase));
        if (resourceName == null) return false;

        using Stream stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return false;

        byte[] newBytes;
        using (var ms = new MemoryStream())
        {
            stream.CopyTo(ms);
            newBytes = ms.ToArray();
        }

        // Skip overwrite if identical size & content (faster launch & less SSD wear)
        if (File.Exists(outputPath))
        {
            try
            {
                var fi = new FileInfo(outputPath);
                if (fi.Length == newBytes.Length)
                {
                    byte[] oldBytes = File.ReadAllBytes(outputPath);
                    if (oldBytes.AsSpan().SequenceEqual(newBytes))
                        return true;
                }
            }
            catch
            {
                // Locked by running process
                return false;
            }
        }

        File.WriteAllBytes(outputPath, newBytes);
        return true;
    }
}
