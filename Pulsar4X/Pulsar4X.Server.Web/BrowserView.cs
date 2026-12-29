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
    private const int LedgerRows = 200;
    private const int CommsRows = 40, ShipLogRows = 20, PowerSamples = 60;

    /// <summary>The event with only what the UI reads, or null when it reads nothing of it.</summary>
    public static GameEventEnvelope? Trim(GameEventEnvelope e) => e.Type switch
    {
        GameEventType.SmConsentPolicyChanged or GameEventType.SmLog
            or GameEventType.SmFactionOverviews => null,
        // The People panel: the roster with its free agents, and the officers' latest messages.
        GameEventType.CommandersChanged => e,
        GameEventType.CommsChanged when e.Comms is { } c => e with { Comms = c with { Messages = c.Messages.TakeLast(CommsRows).ToList() } },
        GameEventType.FactionChanged when e.Faction is { } f => e with
        {
            Faction = f with { Transactions = f.Transactions.Take(LedgerRows).ToList() },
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
        // The ship inspector, People, colonies/economy, and Defence: power, officer seats, weapons, sensors, towing, salvage, refits, academies, economy.
        ShipPowerView or OfficerSeatsView or FireControlView or EmconView or TowView or SalvageJobView or ShipRefitView
            or NavalAcademyView
            // Wrecks and what they shed, for the wreck list under a ship (ships-extra.js): inspect, tow, salvage, claim, collect.
            or WreckView or LifeboatView or CrateView
            or ResearcherView or MarketView or MarketHistoryView or ConstructionView => view,
        // The colony's layout grid and passenger ledger (the browser's Layout canvas and Migration card); the side cut is for the 3D view only.
        MigrationView => view,
        ColonyLayoutView l => l with { Side = null },
        EnergyView en => en with { Histogram = Array.Empty<EnergyHistogramPoint>() },
        ShipLogView l => l with { Lines = l.Lines.TakeLast(ShipLogRows).ToList() },
        StarView s => s with { TexturePath = null },
        ShipView s => s with
        {
            HullOutlineM = null, ExternalParts = null, ArmorBreaches = null, Livery = null,
        },
        ProjectileView p => p with { BodyOutlineM = null, SectionSeamsM = null, ExternalParts = null },
        ContactView c => c,   // the contacts window shows its spectrum and the sensor that sees it best
        InstallationsView i => i with { Installations = i.Installations.Select(g => g with { Description = "" }).ToList() },
        ColonyPowerView p => p with { History = p.History.TakeLast(PowerSamples).ToList() },
        ColonyMiningView m => m with { Minerals = m.Minerals.Select(r => r with { Description = "" }).ToList() },
        CargoStorageView c => c with
        {
            Stores = c.Stores.Select(s => s with
            {
                Items = s.Items.Select(i => i with { Description = "", Blend = null }).ToList(),
            }).ToList(),
        },
        IndustryView i => new IndustryView(i.ProductionLines.Select(l => new ProductionLineView(l.Id, l.Name, l.CurrentRatePerDay)
        {
            Jobs = l.Jobs, Constructibles = l.Constructibles.Select(c => c with { Costs = LogisticsAndRefitView.KeptCosts(l, c) }).ToList(),
            IsZeroG = l.IsZeroG, SlipSize = l.SlipSize, RepeatItemName = l.RepeatItemName, RepeatBonus = l.RepeatBonus, IsShipyard = l.IsShipyard, IsOrbital = l.IsOrbital, FacilityDesignName = l.FacilityDesignName, Farm = l.Farm, Hulls = l.Hulls,
        }).ToList()) { IndustryHeadName = i.IndustryHeadName, Pads = i.Pads, SpaceportFuel = i.SpaceportFuel },
        _ => null,
    };
}
