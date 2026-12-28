using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Server.Web;

/// <summary>
/// What of the event stream a browser is sent. The events are already the faction's own projection (rule 1); this only takes away
/// what the browser UI does not use, because a colony's full view is large and is pushed again on every clock advance. It also
/// drops the texture paths, which name folders on the server's disk.
/// </summary>
internal static class BrowserView
{
    private const int LedgerRows = 20;
    private const int CommsRows = 40, ShipLogRows = 20;

    /// <summary>The event with only what the UI reads, or null when it reads nothing of it.</summary>
    public static GameEventEnvelope? Trim(GameEventEnvelope e) => e.Type switch
    {
        GameEventType.ComponentDesignsChanged or GameEventType.ResearchChanged
            or GameEventType.SmConsentPolicyChanged or GameEventType.SmLog
            or GameEventType.SmFactionOverviews => null,
        // The People panel: the roster with its free agents, and the officers' latest messages.
        GameEventType.CommandersChanged => e,
        GameEventType.CommsChanged when e.Comms is { } c => e with { Comms = c with { Messages = c.Messages.TakeLast(CommsRows).ToList() } },
        GameEventType.FactionChanged when e.Faction is { } f => e with
        {
            Faction = f with { Transactions = f.Transactions.Take(LedgerRows).ToList(), EventHaltSettings = null!, AssetsValuation = null },
        },
        _ => e with
        {
            Entity = e.Entity is { } entity ? Trim(entity) : null,
            System = e.System is { } s
                ? new SystemSnapshot { SystemId = s.SystemId, Name = s.Name, DateTime = s.DateTime, Entities = s.Entities.Select(Trim).ToList() }
                : null,
        },
    };

    private static EntitySnapshot Trim(EntitySnapshot e) => new()
    {
        Id = e.Id, FactionId = e.FactionId, Relation = e.Relation, Kind = e.Kind,
        Views = e.Views.Select(Trim).OfType<IComponentView>().ToList(),
    };

    private static IComponentView? Trim(IComponentView view) => view switch
    {
        NameView or PositionView or LinearMotionView or OrbitView or MassVolumeView or BodyView or AtmosphereView
            or NewtonMoveView or NewtonSimpleMoveView or WarpMovingView or WarpAbilityView or ThrustView
            or ColonyView or InfrastructureView or WorkforceView or ColonyNeedsView or ColonizableView
            or GeoSurveyView or GravSurveyView or JumpPointView or MineralDepositsView
            or KineticSalvoView or BeamView => view,
        // The ship inspector and the People panel: power, officer seats, weapons, sensors, towing and salvage, refits, academies.
        ShipPowerView or OfficerSeatsView or FireControlView or EmconView or TowView or SalvageJobView or ShipRefitView
            or NavalAcademyView => view,
        EnergyView en => en with { Histogram = Array.Empty<EnergyHistogramPoint>() },
        ShipLogView l => l with { Lines = l.Lines.TakeLast(ShipLogRows).ToList() },
        StarView s => s with { TexturePath = null },
        ShipView s => s with
        {
            HullOutlineM = null, ExternalParts = null, ArmorBreaches = null, Livery = null,
        },
        ProjectileView p => p with { BodyOutlineM = null, SectionSeamsM = null, ExternalParts = null },
        ContactView c => c with { Spectrum = Array.Empty<SpectrumTriangle>(), BestSensor = null },
        InstallationsView i => i with { Installations = i.Installations.Select(g => g with { Description = "" }).ToList() },
        ColonyPowerView p => p with
        {
            Consumers = Array.Empty<ColonyPowerConsumerRow>(), Plants = Array.Empty<ColonyPowerPlantRow>(),
            History = Array.Empty<ColonyPowerSampleView>(),
        },
        ColonyMiningView m => m with
        {
            MineDesigns = Array.Empty<MineDesignView>(), Minerals = m.Minerals.Select(r => r with { Description = "" }).ToList(),
        },
        CargoStorageView c => c with
        {
            StockRules = Array.Empty<StockRuleView>(),
            Stores = c.Stores.Select(s => s with
            {
                Items = s.Items.Select(i => i with { Description = "", Blend = null }).ToList(),
            }).ToList(),
        },
        IndustryView i => new IndustryView(i.ProductionLines.Select(l => new ProductionLineView(l.Id, l.Name, l.CurrentRatePerDay)
        {
            Jobs = l.Jobs, IsShipyard = l.IsShipyard, IsOrbital = l.IsOrbital, FacilityDesignName = l.FacilityDesignName, Farm = l.Farm,
        }).ToList()) { IndustryHeadName = i.IndustryHeadName },
        _ => null,
    };
}
