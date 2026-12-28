using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 敌人 Buff 叠加等热路径每 0.5 秒会调用大量反射成员读取；
/// 这里固定线程安全缓存与 Overlay 空闲时的提前返回，防止每次调用重新查找 Type 成员。
/// </summary>
public sealed class CheatRuntimePerformanceContractTests
{
    private const string BridgeTypeName = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";

    [Theory]
    [InlineData("GetMember")]
    [InlineData("GetStaticMember")]
    [InlineData("TryGetSingleton")]
    [InlineData("FindMethod")]
    [InlineData("SetMemberValue")]
    public void ReflectionHotPaths_DoNotRepeatTypeMemberLookupsOnEveryCall(string methodName)
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition method = RequireMethod(RequireType(assembly, BridgeTypeName), methodName);

        Assert.DoesNotContain(
            Calls(method),
            call => call.DeclaringType.FullName == "System.Type"
                    && call.Name is "GetProperty" or "GetField" or "GetMethod");
    }

    [Fact]
    public void ReflectionHelpers_UseThreadSafeConcurrentDictionaries()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeTypeName);
        int cacheCount = bridge.Fields.Count(field =>
            field.FieldType is GenericInstanceType generic
            && generic.ElementType.FullName == "System.Collections.Concurrent.ConcurrentDictionary`2");
        Assert.True(cacheCount >= 5, "预期为成员、静态成员、写入成员、方法和单例分别提供线程安全缓存。");
    }

    [Fact]
    public void ReflectionHelpers_CacheAndPreserveLookupSemantics()
    {
        Assembly plugin = Assembly.Load("Loopstructor.AutoPlayer.Plugin");
        Type bridge = plugin.GetType(BridgeTypeName, throwOnError: true)!;
        MethodInfo getMember = RequireStaticMethod(bridge, "GetMember");
        MethodInfo getStaticMember = RequireStaticMethod(bridge, "GetStaticMember");
        MethodInfo setMember = RequireStaticMethod(bridge, "SetMemberValue");
        MethodInfo findMethod = RequireStaticMethod(bridge, "FindMethod");
        MethodInfo tryGetSingleton = RequireStaticMethod(bridge, "TryGetSingleton");

        ReflectionProbe probe = new();
        ReflectionProbe.Instance = probe;

        Assert.Equal("property", getMember.Invoke(null, new object?[] { probe, "Name" }));
        Assert.Equal("other", getMember.Invoke(null, new object?[] { new OtherProbe(), "Name" }));
        Assert.Equal(7, getMember.Invoke(null, new object?[] { probe, "baseField" }));
        Assert.Null(getMember.Invoke(null, new object?[] { probe, "name" }));
        Assert.Null(getMember.Invoke(null, new object?[] { probe, "Missing" }));
        Assert.Null(getMember.Invoke(null, new object?[] { probe, "Missing" }));
        Assert.Equal("static-value", getStaticMember.Invoke(null, new object?[] { typeof(ReflectionProbe), "StaticName" }));

        setMember.Invoke(null, new object?[] { probe, "Name", "changed" });
        Assert.Equal("changed", getMember.Invoke(null, new object?[] { probe, "Name" }));
        setMember.Invoke(null, new object?[] { probe, "privateField", 11 });
        Assert.Equal(11, getMember.Invoke(null, new object?[] { probe, "privateField" }));

        MethodInfo? intOverload = (MethodInfo?)findMethod.Invoke(
            null,
            new object?[] { typeof(ReflectionProbe), "Overload", new[] { typeof(int) } });
        MethodInfo? stringOverload = (MethodInfo?)findMethod.Invoke(
            null,
            new object?[] { typeof(ReflectionProbe), "Overload", new[] { typeof(string) } });
        Assert.NotNull(intOverload);
        Assert.NotNull(stringOverload);
        Assert.Equal(typeof(int), intOverload!.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(string), stringOverload!.GetParameters()[0].ParameterType);
        Assert.Null(findMethod.Invoke(
            null,
            new object?[] { typeof(ReflectionProbe), "Overload", new[] { typeof(double) } }));
        Assert.Null(findMethod.Invoke(
            null,
            new object?[] { typeof(ReflectionProbe), "overload", new[] { typeof(int) } }));
        Assert.Null(findMethod.Invoke(
            null,
            new object?[] { typeof(ReflectionProbe), "Overload", new[] { typeof(double) } }));
        Assert.Null(findMethod.Invoke(
            null,
            new object?[] { typeof(ReflectionProbe), "Missing", Type.EmptyTypes }));
        Assert.Null(findMethod.Invoke(
            null,
            new object?[] { typeof(OtherProbe), "Overload", new[] { typeof(int) } }));

        Assert.Same(probe, tryGetSingleton.Invoke(null, new object[] { typeof(ReflectionProbe) }));
        Assert.Same(probe, tryGetSingleton.Invoke(null, new object[] { typeof(ReflectionProbe) }));

        // 派生类隐藏基类同名属性时（例如 Mouse.current 与 Pointer.current），
        // Type.GetProperty(FlattenHierarchy) 会抛 AmbiguousMatchException；解析必须采用最近声明。
        Assert.Equal(
            "derived-static",
            getStaticMember.Invoke(null, new object?[] { typeof(HiddenStaticProbe), "Current" }));
        Assert.Equal(
            "derived-instance",
            getMember.Invoke(null, new object?[] { new HiddenInstanceProbe(), "Name" }));
    }

    [Fact]
    public void DrawEnemyOverlays_ReturnsBeforeCameraOrStyleWorkWhenEverythingIsOff()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition draw = RequireMethod(RequireType(assembly, BridgeTypeName), "DrawEnemyOverlays");
        Instruction[] instructions = draw.Body.Instructions.ToArray();
        int cameraLookup = Array.FindIndex(
            instructions,
            instruction => instruction.Operand is MethodReference call
                           && call.DeclaringType.FullName == "UnityEngine.Camera"
                           && call.Name == "get_main");
        Assert.True(cameraLookup > 0);

        Instruction[] beforeCamera = instructions.Take(cameraLookup).ToArray();
        Assert.Contains(beforeCamera, instruction => instruction.Operand is MethodReference call
                                                     && call.Name == "get_EnemyIdsVisible");
        Assert.Contains(beforeCamera, instruction => instruction.Operand is MethodReference call
                                                     && call.Name == "get_EnemyBuffsVisible");
        Assert.Contains(beforeCamera, instruction => instruction.Operand is FieldReference field
                                                     && field.Name == "_spawnPointOverlayVisible");
        Assert.Contains(beforeCamera, instruction => instruction.Operand is FieldReference field
                                                     && field.Name == "_fieldCatapultDeleteMode");
        Assert.Contains(Calls(draw), call => call.Name == "EnsureEnemyOverlayStyles");
    }

    [Fact]
    public void TickEnemyOverlays_OnlyClearsCacheWhenItActuallyHoldsState()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        MethodDefinition tick = RequireMethod(RequireType(assembly, BridgeTypeName), "TickEnemyOverlays");
        Instruction[] instructions = tick.Body.Instructions.ToArray();
        int invalidate = Array.FindIndex(
            instructions,
            instruction => instruction.Operand is MethodReference call
                           && call.Name == "InvalidateEnemyOverlayCache");
        Assert.True(invalidate > 0);
        Assert.Contains(
            instructions.Take(invalidate),
            instruction => instruction.Operand is MethodReference call && call.Name == "get_Count");
    }

    private static MethodInfo RequireStaticMethod(Type type, string name) =>
        type.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(type.FullName, name);

    private class ReflectionProbeBase
    {
        private int baseField = 7;
        public int BaseFieldSnapshot => baseField;
    }

    private sealed class ReflectionProbe : ReflectionProbeBase
    {
        public static ReflectionProbe? Instance { get; set; }
        public static string StaticName => "static-value";

        private int privateField = 3;
        private string nameValue = "property";
        public int PrivateFieldSnapshot => privateField;

        public string Name
        {
            get => nameValue;
            private set => nameValue = value;
        }

        public string Overload(int value) => "int";
        public string Overload(string value) => "string";
    }

    private sealed class OtherProbe
    {
        public string Name => "other";
    }

    private class HiddenStaticProbeBase
    {
        public static string Current => "base-static";
    }

    private sealed class HiddenStaticProbe : HiddenStaticProbeBase
    {
        public static new string Current => "derived-static";
    }

    private class HiddenInstanceProbeBase
    {
        public string Name => "base-instance";
    }

    private sealed class HiddenInstanceProbe : HiddenInstanceProbeBase
    {
        public new string Name => "derived-instance";
    }

    private static AssemblyDefinition ReadPlugin()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Loopstructor.AutoPlayer.Plugin.dll");
        Assert.True(File.Exists(path), "Plugin assembly was not copied to the test output: " + path);
        return AssemblyDefinition.ReadAssembly(path);
    }

    private static TypeDefinition RequireType(AssemblyDefinition assembly, string fullName) =>
        assembly.MainModule.Types.Single(type => type.FullName == fullName);

    private static MethodDefinition RequireMethod(TypeDefinition type, string name) =>
        type.Methods.Single(method => method.Name == name);

    private static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code
                is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();
}
