using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Client shims for engine fields not yet on combo18. These defaults keep the
/// branch building; swap the accessors when Progex lands the real members.
/// </summary>
[TestFixture]
public class WarehousePhase2StubTests
{
    [Test]
    public void Accessors_ReturnDefaults_UntilTheEngineFieldsLand()
    {
        var rule = new StockRuleView("iron", "Iron", 10, 20);
        var storage = new CargoStorageView(0, 0, 0);

        Assert.That(WarehousePhase2.ReadAdminSet(rule), Is.False);
        Assert.That(WarehousePhase2.ReadAdminSet(null), Is.False);
        Assert.That(WarehousePhase2.ReadMaxAllowedMin(rule), Is.Null);
        Assert.That(WarehousePhase2.ReadMaxAllowedMin(null), Is.Null);
        Assert.That(WarehousePhase2.ReadAdminManagesWarehouse(storage), Is.False);
        Assert.That(WarehousePhase2.ReadAdminManagesWarehouse(null), Is.False);
    }

    [Test]
    public void CreateSetAdminManagesWarehouse_IsANoOp_UntilTheCommandLands()
    {
        WarehousePhase2.LastSetAdminManagesWarehouse = null;
        var command = WarehousePhase2.CreateSetAdminManagesWarehouse(9, true);
        Assert.That(command, Is.Null, "no GameCommand exists yet; the UI must not submit a placeholder");
        Assert.That(WarehousePhase2.LastSetAdminManagesWarehouse, Is.EqualTo((9, true)));

        var off = WarehousePhase2.CreateSetAdminManagesWarehouse(9, false);
        Assert.That(off, Is.Null);
        Assert.That(WarehousePhase2.LastSetAdminManagesWarehouse, Is.EqualTo((9, false)));
    }
}
