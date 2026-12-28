using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 战车本地化名里带 TMP 富文本（如 “猎犬 &lt;size=85%&gt;T-05&lt;/size&gt;”）。
/// 工具按纯文本显示，目录构建必须去掉这些标签，避免 Manager 直接露出 &lt;size=85%&gt;。
/// </summary>
public sealed class VehicleNamePresentationContractTests
{
    private const string BridgeType = "Loopstructor.AutoPlayer.Plugin.CheatRuntimeBridge";

    [Fact]
    public void VehicleCatalog_StripsTmpMarkupFromDisplayName()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition bridge = RequireType(assembly, BridgeType);
        MethodDefinition build = RequireMethod(bridge, "BuildVehicleCatalogItem");
        MethodDefinition generic = RequireMethod(bridge, "BuildCatalogItem");

        Assert.Contains(
            Calls(build),
            call => call.DeclaringType.FullName == BridgeType && call.Name == "StripTmpRichText");
        Assert.DoesNotContain(Calls(generic), call => call.Name == "StripTmpRichText");
    }

    [Fact]
    public void StripTmpRichText_RemovesTagsAndKeepsPlainText()
    {
        Assembly plugin = Assembly.Load("Loopstructor.AutoPlayer.Plugin");
        Type bridge = plugin.GetType(BridgeType, throwOnError: true)!;
        MethodInfo strip = bridge.GetMethod("StripTmpRichText", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(BridgeType, "StripTmpRichText");

        Assert.Equal("猎犬 T-05", strip.Invoke(null, new object?[] { "猎犬 <size=85%>T-05</size>" }));
        Assert.Equal("Hound T-05", strip.Invoke(null, new object?[] { "Hound <size=85%>T-05</size>" }));
        Assert.Equal("甲 乙 丙", strip.Invoke(null, new object?[] { "甲<br>乙<br/>丙" }));
        Assert.Equal("γ C", strip.Invoke(null, new object?[] { "<color=green>γ</color>  C" }));
        Assert.Equal("X", strip.Invoke(null, new object?[] { "<sprite=99>X" }));
        Assert.Equal("A < B", strip.Invoke(null, new object?[] { "A < B" }));
        Assert.Equal("普通名字", strip.Invoke(null, new object?[] { "普通名字" }));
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
        type.Methods.Single(method => method.Name == name && !method.IsConstructor);

    private static IEnumerable<MethodReference> Calls(MethodDefinition method) =>
        method.Body.Instructions
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();
}
