using Loopstructor.AutoPlayer.Core;
using Newtonsoft.Json.Linq;

namespace Loopstructor.AutoPlayer.Tests;

public sealed class OpeningDefensePlacementReadBackoffTests
{
    [Fact]
    public void SuccessfulPlacementInventoryRead_ResetsSharedCatapultBackoff()
    {
        OpeningDefensePreparationPlanner planner = new(new FoundGridProbe());

        OpeningDefensePreparationDecision catapults = planner.Decide();
        Assert.Equal("queryCatapults", catapults.Action?.Command);
        planner.Observe(catapults.Action!, new JObject { ["catapults"] = new JArray() }, accepted: true);

        // Fill the shared pre-write backoff to one short of failure while reading the backpack.
        for (int attempt = 0; attempt < 11; attempt++)
        {
            OpeningDefensePreparationDecision inventory = planner.Decide();
            Assert.Equal("queryDisposable", inventory.Action?.Command);
            planner.Observe(inventory.Action!, new JObject(), accepted: false);
        }

        Assert.Equal(OpeningDefensePreparationPhase.QueryPlacementDisposable, planner.Phase);

        OpeningDefensePreparationDecision successfulInventory = planner.Decide();
        Assert.Equal("queryDisposable", successfulInventory.Action?.Command);
        planner.Observe(
            successfulInventory.Action!,
            DisposableInventory("FreePoint_Attribute", count: 1, instanceId: 701),
            accepted: true);

        Assert.Equal(OpeningDefensePreparationPhase.ProbeStationGrid, planner.Phase);

        // Finish the placement transaction and come back to the common backpack query.
        OpeningDefensePreparationDecision guard = planner.Decide();
        Assert.Equal("queryOpeningDefenseInteractionGuard", guard.Action?.Command);
        planner.Observe(guard.Action!, IdleInteractionGuard(), accepted: true);

        OpeningDefensePreparationDecision confirm = planner.Decide();
        Assert.Equal("confirmDisposableGrid", confirm.Action?.Command);
        planner.Observe(confirm.Action!, new JObject
        {
            ["success"] = true,
            ["data"] = new JObject { ["state"] = new JObject { ["isInPreview"] = false } }
        }, accepted: true);
        planner.MarkPlacementPreviewReleased();

        OpeningDefensePreparationDecision verify = planner.Decide();
        Assert.Equal("queryCatapults", verify.Action?.Command);
        planner.Observe(verify.Action!, new JObject
        {
            ["catapults"] = new JArray(Point(101, true, 4, -2, "FreePoint_Attribute"))
        }, accepted: true);

        Assert.Equal(OpeningDefensePreparationPhase.QueryCatapults, planner.Phase);
        OpeningDefensePreparationDecision nextCatapults = planner.Decide();
        Assert.Equal("queryCatapults", nextCatapults.Action?.Command);

        // One failed read must stay a retry. The shared counter was 11 before the successful
        // inventory read; without a reset this single failure reaches the 12-attempt hard stop.
        planner.Observe(nextCatapults.Action!, new JObject(), accepted: false);

        Assert.Equal(OpeningDefensePreparationPhase.QueryCatapults, planner.Phase);
        Assert.NotEqual(OpeningDefensePreparationPhase.PlacementVerificationFailed, planner.Phase);
    }

    private static JObject DisposableInventory(string disposableEnum, int count, int instanceId) => new()
    {
        ["state"] = new JObject
        {
            ["isInPreview"] = false,
            ["items"] = new JArray(new JObject
            {
                ["index"] = 0,
                ["instanceId"] = instanceId,
                ["itemInstanceId"] = instanceId,
                ["active"] = true,
                ["buttonActive"] = true,
                ["disposableEnum"] = disposableEnum,
                ["count"] = count,
                ["interactionType"] = "GridChooseInteraction"
            })
        }
    };

    private static JObject IdleInteractionGuard() => new()
    {
        ["state"] = new JObject
        {
            ["noActiveInteraction"] = true,
            ["observationConsistent"] = true,
            ["isInPreview"] = false,
            ["hasLastInteraction"] = false
        }
    };

    private static JObject Point(
        int instanceId,
        bool isAttribute,
        int x,
        int y,
        string? recycleDisposableEnum = null) => new()
    {
        ["linePointInstanceId"] = instanceId,
        ["isAttribute"] = isAttribute,
        ["recycleDisposableEnum"] = recycleDisposableEnum,
        ["active"] = true,
        ["canUseForNewRail"] = true,
        ["canPickLine"] = true,
        ["railMembershipCount"] = 0,
        ["grid"] = new JObject
        {
            ["x"] = x,
            ["y"] = y
        }
    };

    private sealed class FoundGridProbe : IOpeningDefenseGridProbe
    {
        public bool TryInitialize(
            string disposableEnum,
            JObject? catapultResult,
            bool placementIsAttribute,
            out string error)
        {
            error = string.Empty;
            return true;
        }

        public OpeningDefenseGridProbeResult ProbeNext() =>
            new(OpeningDefenseGridProbeStatus.Found, new OpeningDefenseGrid(4, -2), totalProbed: 1);

        public void Reset()
        {
        }
    }
}
