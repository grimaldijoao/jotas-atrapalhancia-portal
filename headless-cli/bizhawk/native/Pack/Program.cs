using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ILRepacking;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class Program
{
    private const string ArchiveSha256 = "955bdcb530dca333cf46f3aec4b31426d30fcff99c77bd7cf74c5b86aa1b3cc3";
    private const string GameType = "Atrapalhancias.DonkeyKongCountry3";
    private const string BridgeType = "Atrapalhancias.BananaDamageNativeBridge";

    private static void Main(string[] args)
    {
        if (args.Length != 5)
            throw new ArgumentException("Usage: PackNative <archived .atrapalhancia> <managed companion.dll> <BizHawk dll dir> <net48 reference dir> <new module path>");

        var original = Path.GetFullPath(args[0]);
        var companion = Path.GetFullPath(args[1]);
        var dest = Path.GetFullPath(args[4]);
        if (!Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original))).Equals(ArchiveSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Wrong archived DKC3 module. This packer is pinned to the portal's validated copy.");
        if (File.Exists(dest)) throw new IOException("Will not overwrite " + dest);

        var scratch = Directory.CreateTempSubdirectory("dkc3-native-");
        try
        {
            var merged = Path.Combine(scratch.FullName, "merged.dll");
            var originalDll = Path.Combine(scratch.FullName, "DonkeyKongCountry3.dll");
            File.Copy(original, originalDll);
            var paths = new[] { Path.GetFullPath(args[2]), Path.GetFullPath(args[3]) };
            var options = new RepackOptions
            {
                InputAssemblies = new[] { originalDll, companion },
                OutputFile = merged,
                SearchDirectories = paths,
                TargetPlatformVersion = "v4",
                TargetPlatformDirectory = paths[1],
                DebugInfo = false
            };
            new ILRepack(options).Repack();

            using var resolver = new DefaultAssemblyResolver();
            foreach (var dir in paths) resolver.AddSearchDirectory(dir);
            using var module = ModuleDefinition.ReadModule(merged, new ReaderParameters { AssemblyResolver = resolver });
            var game = module.GetType(GameType) ?? throw new InvalidDataException(GameType);
            var bridge = module.GetType(BridgeType) ?? throw new InvalidDataException(BridgeType);
            var baseType = game.BaseType.Resolve();
            var mainForm = module.ImportReference(baseType.Fields.Single(f => f.Name == "MainForm" && f.IsStatic));
            var onLoad = game.Methods.Single(m => m.Name == "OnLoad" && m.Parameters.Count == 0);
            var install = bridge.Methods.Single(m => m.Name == "Install");
            var body = onLoad.Body.GetILProcessor();
            var end = onLoad.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
            // Keep all existing OnLoad logic, then append the native frame subscriber.
            end.OpCode = OpCodes.Ldsfld;
            end.Operand = mainForm;
            var call = body.Create(OpCodes.Call, install);
            body.InsertAfter(end, call);
            body.InsertAfter(call, body.Create(OpCodes.Ret));
            onLoad.Body.MaxStackSize = Math.Max(1, onLoad.Body.MaxStackSize);

            if (game.Methods.Any(m => m.Name == "Dispose" || m.Name == "BananaDamageToggle"))
                throw new InvalidDataException("Unexpected DKC3 lifecycle or reward surface.");
            var oldDispose = baseType.Methods.Single(m => m.Name == "Dispose" && m.Parameters.Count == 0);
            var dispose = new MethodDefinition("Dispose",
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual,
                module.TypeSystem.Void);
            game.Methods.Add(dispose);
            var clean = dispose.Body.GetILProcessor();
            clean.Emit(OpCodes.Call, bridge.Methods.Single(m => m.Name == "Uninstall"));
            clean.Emit(OpCodes.Ldarg_0);
            clean.Emit(OpCodes.Call, module.ImportReference(oldDispose));
            clean.Emit(OpCodes.Ret);

            var target = bridge.Methods.Single(m => m.Name == "ToggleReward");
            var reward = new MethodDefinition("BananaDamageToggle",
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, target.ReturnType);
            reward.Parameters.Add(new ParameterDefinition("username", ParameterAttributes.None, module.TypeSystem.String));
            game.Methods.Add(reward);
            var metadata = target.CustomAttributes.Single(a => a.AttributeType.Name == "Atrapalhancia");
            var attribute = new CustomAttribute(metadata.Constructor);
            foreach (var argument in metadata.ConstructorArguments) attribute.ConstructorArguments.Add(argument);
            reward.CustomAttributes.Add(attribute);
            var trigger = reward.Body.GetILProcessor();
            trigger.Emit(OpCodes.Ldarg_0);
            trigger.Emit(OpCodes.Call, target);
            trigger.Emit(OpCodes.Ret);

            using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
            module.Write(output);
        }
        finally { scratch.Delete(recursive: true); }
    }
}
