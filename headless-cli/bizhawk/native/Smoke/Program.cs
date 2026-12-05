using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using AtrapalhanciasBase.Base;
using AtrapalhanciasBase.Tools;
using BizHawk.Emulation.Common;

public class Fake : DispatchProxy
{
    public Func<MethodInfo, object[], object> Call;
    protected override object Invoke(MethodInfo method, object[] args) => Call(method, args);
    public static T New<T>(Func<MethodInfo, object[], object> f) where T : class
    {
        var result = Create<T, Fake>();
        ((Fake)(object)result).Call = f;
        return result;
    }

    public static object Zero(Type t) => t.IsValueType ? Activator.CreateInstance(t) : null;
}

internal sealed class TestWram : MemoryDomain
{
    private readonly byte[] bytes = new byte[0x20000];
    public TestWram()
    {
        Name = "WRAM";
        Size = bytes.Length;
        WordSize = 2;
        Writable = true;
    }
    public override byte PeekByte(long addr) => bytes[addr];
    public override void PokeByte(long addr, byte val) => bytes[addr] = val;
}

internal static class Program
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
    private static (Assembly Assembly, Type Type, MethodInfo[] Rewards) Discover(string path)
    {
        var a = Assembly.Load(System.IO.File.ReadAllBytes(path));
        var game = a.ExportedTypes.Single(t => t.BaseType?.Name.ToUpperInvariant() == "BASEATRAPALHANCIAGAME");
        return (a, game, game.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.ReturnType == typeof(Task)).ToArray());
    }

    private static void Main(string[] args)
    {
        var original = Discover(args[0]);
        var patched = Discover(args[1]);
        Assert(patched.Assembly.GetReferencedAssemblies().Select(x => x.Name).All(x => x != "BananaDamageNative"),
            "The .ATRAPALHANCIA must not need its build-time companion");
        foreach (var m in original.Rewards)
            Assert(patched.Rewards.Count(x => x.Name == m.Name) == 1, "Lost original method: " + m.Name);

        var redeem = patched.Rewards.Single(m => m.Name.ToLowerInvariant() == "bananadamagetoggle");
        var metadata = redeem.CustomAttributes.Single(a => a.AttributeType.Name == "Atrapalhancia").ConstructorArguments;
        Assert(metadata[0].Value is string label && label.StartsWith("Bananas perigosas") && (int)metadata[1].Value == 2, "Bad reward metadata");
        Assert(redeem.GetParameters().Single().ParameterType == typeof(string), "Bad listener signature");

        int frame = 0;
        var wram = new TestWram();
        var domains = Fake.New<IMemoryDomains>((m, x) => m.Name switch
        {
            "Has" => (string)x[0] == "WRAM",
            "get_Item" or "get_MainMemory" => wram,
            _ => Fake.Zero(m.ReturnType)
        });
        var services = Fake.New<IEmulatorServiceProvider>((m, x) => m.Name == "GetService" ? domains : Fake.Zero(m.ReturnType));
        var emulator = Fake.New<IEmulator>((m, x) => m.Name switch
        {
            "get_ServiceProvider" => services,
            "get_Frame" => frame,
            _ => Fake.Zero(m.ReturnType)
        });
        var host = Fake.New<IMainForm>((m, x) => m.Name == "get_Emulator" ? (object)emulator : Fake.Zero(m.ReturnType));

        // No remote startup: the archived constructor downloads assets; this test runs
        // the real exported lifecycle and reward method with a fake local emulator.
        typeof(BaseAtrapalhanciaGame).GetField("MainForm",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).SetValue(null, host);
        var game = (BaseAtrapalhanciaGame)RuntimeHelpers.GetUninitializedObject(patched.Type);
        game.OnLoad();
        void W(int addr, ushort v) => wram.PokeUshort(addr, v, false);
        ushort R(int addr) => wram.PeekUshort(addr, false);
        void Reward() => ((Task)redeem.Invoke(null, new object[] { "LocalTester" })).GetAwaiter().GetResult();
        void Step(ushort bananas, ushort expected)
        {
            W(0x17C6, 0);
            W(0x05D3, bananas);
            frame++;
            BaseAtrapalhanciaGame.BeforeFrameUpdate?.Invoke();
            Assert(R(0x17C6) == expected, "Bad hit on frame " + frame);
            if (expected != 0) Assert(R(0x17C8) == 0x0878, "Wrong target");
        }

        W(0x04F9, 0x0878);
        W(0x08B0, 2);
        W(0x05D5, 5);
        Step(1, 0); Step(2, 0);
        Reward(); Step(3, 0); Step(4, 0x23);
        W(0x08B2, 0x0100); Step(5, 0);
        W(0x08B2, 0); Step(5, 0);
        Reward(); Step(6, 0);
        Reward(); Step(7, 0); Step(8, 0x23);
        game.Dispose();
        Step(9, 0);
        game.OnLoad();
        Step(10, 0); Step(11, 0);
        game.Dispose();
        Console.WriteLine($"PASS: {original.Rewards.Length} existing native methods preserved; .ATRAPALHANCIA discovery, on/off, invulnerability and lifecycle verified.");
    }
}
