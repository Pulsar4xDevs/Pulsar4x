using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace GameEngine.People;

/// <summary>What an officer does in a seat. The values are saved in designs: add new roles (flag, science, flight ops) at the end.</summary>
public enum OfficerSeatRole
{
    None = 0,
    Captain = 1,
    Sensors = 2,
    Weapons = 3,
    Engineering = 4,
    /// <summary>A colony's market head (<see cref="MarketSeat"/>), a civilian. Only the Colony Admin templates offer it; it does nothing on a ship.</summary>
    Market = 5,
    /// <summary>A colony's industry head (<see cref="IndustrySeat"/>), a civilian. Only the Colony Admin templates offer it; it does nothing on a ship.</summary>
    Industry = 6,
}

/// <summary>
/// The officer seats of a command or operations room (docs/design/officer-seats.md). The <c>ship-command</c> template carries it
/// beside its <see cref="AdminSpaceAtb"/>, so a room with no Captain seat still counts as a bridge for the wreck rule.
/// </summary>
public class OfficerSeatsAtb : IComponentDesignAttribute
{
    /// <summary>One entry per seat, in the designer's order. Never holds <see cref="OfficerSeatRole.None"/>.</summary>
    [JsonProperty] public List<OfficerSeatRole> Seats { get; private set; } = new();

    [JsonConstructor]
    private OfficerSeatsAtb() { }

    public OfficerSeatsAtb(IEnumerable<OfficerSeatRole> seats)
        => Seats = seats.Where(role => role != OfficerSeatRole.None && Enum.IsDefined(role)).ToList();

    /// <summary>The template's six seat dropdowns, as <see cref="OfficerSeatRole"/> values.</summary>
    public OfficerSeatsAtb(double seat1, double seat2, double seat3, double seat4, double seat5, double seat6)
        : this(new[] { seat1, seat2, seat3, seat4, seat5, seat6 }.Select(seat => (OfficerSeatRole)(int)seat)) { }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (Seats.Count == 0)
            return;
        if (!parentEntity.TryGetDataBlob<OfficerSeatsDB>(out var db))
        {
            db = new OfficerSeatsDB();
            parentEntity.SetDataBlob(db);
        }
        db.AddRoom(componentInstance, Seats);
        OfficerSeatsDB.RefreshCaptain(parentEntity);
    }

    /// <summary>The room is destroyed or refitted out: its officers are unseated, and officers in other rooms keep their seats.</summary>
    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (parentEntity.TryGetDataBlob<OfficerSeatsDB>(out var db))
            db.RemoveRoom(parentEntity, componentInstance);
    }

    public string AtbName() => nameof(OfficerSeatsAtb);

    public string AtbDescription() => Seats.Count == 0 ? "No officer seats" : "Officer seats: " + string.Join(", ", Seats);

    /// <summary>
    /// Closes gaps in a designer's seat dropdowns: a seat set back to None is removed and the later ones move up, so exactly one
    /// empty dropdown follows the filled ones.
    /// </summary>
    public static void CloseGaps(ComponentDesigner designer)
    {
        var dropdowns = designer.ComponentDesignProperties.Values.Where(p => p.EnumType == typeof(OfficerSeatRole)).ToList();
        var filled = dropdowns.Select(p => p.Value).Where(value => value > 0).ToList();
        for (int i = 0; i < dropdowns.Count; i++)
        {
            double value = i < filled.Count ? filled[i] : 0;
            if (dropdowns[i].Value != value)
                dropdowns[i].SetValueFromInput(value);
        }
    }
}
