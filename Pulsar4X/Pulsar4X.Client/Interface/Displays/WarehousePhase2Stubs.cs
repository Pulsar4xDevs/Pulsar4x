using System.Diagnostics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Temporary client-side shims for warehouse phase-2 engine fields and the
/// <c>SetAdminManagesWarehouse</c> command. Progex is adding
/// <c>StockRuleView.AdminSet</c>, <c>StockRuleView.MaxAllowedMin</c>,
/// <c>CargoStorageView.AdminManagesWarehouse</c>, and
/// <c>SetAdminManagesWarehouse(colonyEntityId, bool)</c> under exactly those names;
/// they are not on combo18.
/// </summary>
/// <remarks>
/// TODO(warehouse-phase2-engine): delete this file after those members ship, and
/// replace every <see cref="WarehousePhase2"/> call as noted on each method.
/// Accessor names are deliberately not the future property names, so a merge
/// cannot silently shadow a real instance member with an extension that always
/// returns the stub default.
/// </remarks>
public static class WarehousePhase2
{
    /// <summary>
    /// Last no-op <c>SetAdminManagesWarehouse</c> the UI asked to send.
    /// Tests can read this; the real command will replace the helper.
    /// </summary>
    public static (int ColonyEntityId, bool Enabled)? LastSetAdminManagesWarehouse { get; set; }

    /// <summary>
    /// TODO(warehouse-phase2-engine): replace call sites with <c>rule?.AdminSet ?? false</c>
    /// and delete this method.
    /// </summary>
    public static bool ReadAdminSet(StockRuleView? rule) => false;

    /// <summary>
    /// TODO(warehouse-phase2-engine): replace call sites with <c>rule?.MaxAllowedMin</c>
    /// and delete this method. Null means unlimited.
    /// </summary>
    public static long? ReadMaxAllowedMin(StockRuleView? rule) => null;

    /// <summary>
    /// TODO(warehouse-phase2-engine): replace call sites with
    /// <c>storage?.AdminManagesWarehouse ?? false</c> and delete this method.
    /// </summary>
    public static bool ReadAdminManagesWarehouse(CargoStorageView? storage) => false;

    /// <summary>
    /// Build the command that sets whether the administrator manages this colony's
    /// warehouse. Returns null and records the request until the engine command exists.
    /// </summary>
    /// <remarks>
    /// TODO(warehouse-phase2-engine): return
    /// <c>new SetAdminManagesWarehouse(colonyEntityId, enabled)</c>
    /// (or <c>SetAdminManagesWarehouseCommand</c> if that is the shipped name),
    /// drop the no-op log, and delete this method.
    /// </remarks>
    public static GameCommand? CreateSetAdminManagesWarehouse(int colonyEntityId, bool enabled)
    {
        LastSetAdminManagesWarehouse = (colonyEntityId, enabled);
        Debug.WriteLine(
            $"TODO(warehouse-phase2-engine): SetAdminManagesWarehouse({colonyEntityId}, {enabled}) is a no-op until the engine command lands.");
        return null;
    }
}
