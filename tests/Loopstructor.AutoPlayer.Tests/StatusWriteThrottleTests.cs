using Loopstructor.AutoPlayer.Core;
using Loopstructor.AutoPlayer.Plugin;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Loopstructor.AutoPlayer.Tests;

/// <summary>
/// 回归覆盖：运行时每 5 秒写一次 status.json，而 Snapshot 里的 FPS/帧统计每次都不同，
/// 导致必然原子写盘。修复为“有意义状态变化立即写；仅帧统计变化时限频（20 秒）”。
/// QA 脚本通过本地控制通道读取 runState/stage/error，不依赖 status.json 的 5 秒刷新。
/// </summary>
public sealed class StatusWriteThrottleTests
{
    [Fact]
    public void Gate_WritesFirstStateImmediatelyAndForceAlwaysWrites()
    {
        StatusWriteGate gate = new(20f);

        Assert.True(gate.ShouldWrite("state-a", 1f, force: false));
        Assert.False(gate.ShouldWrite("state-a", 5f, force: false));
        Assert.True(gate.ShouldWrite("state-b", 6f, force: false));
        Assert.False(gate.ShouldWrite("state-b", 25.9f, force: false));
        Assert.True(gate.ShouldWrite("state-b", 26f, force: false));
        Assert.True(gate.ShouldWrite("state-b", 27f, force: true));
    }

    [Fact]
    public void Gate_ThrottlesFrameOnlyChangesToTwentySeconds()
    {
        StatusWriteGate gate = new(20f);

        Assert.True(gate.ShouldWrite("stable", 0f, force: false));
        for (float elapsed = 1f; elapsed < 20f; elapsed += 1f)
        {
            Assert.False(gate.ShouldWrite("stable", elapsed, force: false));
        }

        Assert.True(gate.ShouldWrite("stable", 20f, force: false));
        Assert.False(gate.ShouldWrite("stable", 39.9f, force: false));
        Assert.True(gate.ShouldWrite("stable", 40f, force: false));
    }

    [Fact]
    public void Signature_IgnoresFrameTelemetryAndHighFrequencyActionEntries()
    {
        AutoPlayerStatus status = new()
        {
            RunState = AutoPlayerRunState.Running,
            Stage = AutomationStage.Battle,
            StageDetail = "wave",
            CurrentFps = 60d
        };
        string baseline = AutoPlayerStatusSignature.Build(status);

        status.CurrentFps = 55d;
        status.OnePercentLowFps = 30d;
        status.FrameTimeP99Ms = 21d;
        status.FrameSampleCount = 1234;
        status.FrameTelemetryWindowSeconds = 10d;
        status.LastRuntimeCommand = "queryWave";
        status.LastRuntimeCommandDurationMs = 12.5d;
        status.MaxRuntimeCommand = "queryWave";
        status.MaxRuntimeCommandDurationMs = 19.5d;
        status.SlowRuntimeCommandCount = 7;
        status.LastCommand = "queryWave";
        status.LastMessage = "ok";
        status.LastActionAtUtc = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        status.Timeline = new[]
        {
            new TimelineEvent { Kind = "action", Message = "action 1" },
            new TimelineEvent { Kind = "battle-action", Message = "hit" }
        };

        Assert.Equal(baseline, AutoPlayerStatusSignature.Build(status));
    }

    [Fact]
    public void Signature_ChangesOnMeaningfulRunStateStageErrorAndTimelineEvents()
    {
        AutoPlayerStatus status = new();
        string baseline = AutoPlayerStatusSignature.Build(status);

        status.RunState = AutoPlayerRunState.Faulted;
        string faulted = AutoPlayerStatusSignature.Build(status);
        Assert.NotEqual(baseline, faulted);

        status.Stage = AutomationStage.Recovery;
        string recovery = AutoPlayerStatusSignature.Build(status);
        Assert.NotEqual(faulted, recovery);

        status.StageDetail = "boom";
        string detail = AutoPlayerStatusSignature.Build(status);
        Assert.NotEqual(recovery, detail);

        status.CompatibilityError = "bad build";
        string incompatible = AutoPlayerStatusSignature.Build(status);
        Assert.NotEqual(detail, incompatible);

        status.Timeline = new[]
        {
            new TimelineEvent
            {
                Kind = "error",
                Message = "boom",
                TimestampUtc = new DateTime(2026, 12, 22, 0, 0, 1, DateTimeKind.Utc)
            }
        };
        Assert.NotEqual(incompatible, AutoPlayerStatusSignature.Build(status));
    }

    [Fact]
    public void RuntimeSession_StatusFileUsesSignificantStateGateAndFiveSecondPoll()
    {
        using AssemblyDefinition assembly = ReadPlugin();
        TypeDefinition session = RequireType(assembly, "Loopstructor.AutoPlayer.Plugin.AutoPlayerRuntimeSession");

        Assert.Contains(
            session.Fields,
            field => field.Name == "_statusWriteGate"
                     && field.FieldType.FullName == "Loopstructor.AutoPlayer.Plugin.StatusWriteGate");

        MethodDefinition write = RequireMethod(session, "WriteStatus");
        Assert.Contains(Calls(write), IsCall("Loopstructor.AutoPlayer.Plugin.StatusWriteGate", "ShouldWrite"));
        Assert.Contains(Calls(write), IsCall("Loopstructor.AutoPlayer.Plugin.AutoPlayerStatusSignature", "Build"));
        Assert.Contains(Calls(write), IsCall("Loopstructor.AutoPlayer.Plugin.EvidenceRecorder", "AtomicWrite"));

        MethodDefinition pump = RequireMethod(session, "PumpFrame");
        Assert.Contains(Calls(pump), IsCall("Loopstructor.AutoPlayer.Plugin.AutoPlayerRuntimeSession", "WriteStatus"));

        FieldDefinition pollInterval = session.Fields.Single(field => field.Name == "StatusPollIntervalSeconds");
        Assert.True(pollInterval.HasConstant);
        Assert.Equal(5f, Convert.ToSingle(pollInterval.Constant));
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
            .Where(instruction => instruction.OpCode.Code is Code.Call or Code.Callvirt)
            .Select(instruction => instruction.Operand)
            .OfType<MethodReference>();

    private static Predicate<MethodReference> IsCall(string declaringType, string methodName) =>
        call => call.DeclaringType.FullName == declaringType && call.Name == methodName;
}
