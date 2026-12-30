using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What the globe and the flat map are told of armies, and that they draw them.</summary>
public partial class ArmyTests
{
    [Test]
    public void AMarchingArmy_IsToldWithItsGoal_AndWhatIsLeftOfItsWay()
    {
        var world = new World(_start).War();
        var (server, session) = Client(world, "Red home");
        using var _ = server;
        world.Run(TimeSpan.FromHours(3));
        var army = server.GetGroundForces(session).Armies.Single();
        Assert.That((army.Marching, army.Yours, army.FactionId, army.Mission), Is.EqualTo((true, true, session.FactionId, GroundMission.Attack)), "a hostile colony is at the end of it");
        Assert.That((army.GoalLatitudeDeg, army.GoalLongitudeDeg), Is.EqualTo((BlueSite.LatitudeDeg, BlueSite.LongitudeDeg)));
        Assert.That(army.Route[0], Is.EqualTo(new GroundPlace(army.LatitudeDeg, army.LongitudeDeg)), "from where it is");
        Assert.That(army.Route[^1], Is.EqualTo(new GroundPlace(BlueSite.LatitudeDeg, BlueSite.LongitudeDeg)), "to its goal");
        Assert.That(army.LongitudeDeg, Is.InRange(RedSite.LongitudeDeg + 0.01, BlueSite.LongitudeDeg));

        // The map lets it go on between two answers just as it does in the game.
        var track = new ArmyTrack(army);
        world.Run(TimeSpan.FromHours(9));
        var later = server.GetGroundForces(session).Armies.Single();
        Assert.That(later.LongitudeDeg, Is.GreaterThan(army.LongitudeDeg));
        var (guessed, really) = (track.PlaceAt(later.AsOf), new ArmyTrack(later).PlaceAt(later.AsOf));
        Assert.That(SurfaceLines.Angle(guessed, really) * 6371, Is.LessThan(0.1), "km");
        Assert.That(later.ArrivesAt, Is.EqualTo(army.ArrivesAt));

        var site = server.GetGroundForces(session).Sites.Single(s => s.Name == "Blue home");
        Assert.That((site.LatitudeDeg, site.LongitudeDeg), Is.EqualTo((BlueSite.LatitudeDeg, BlueSite.LongitudeDeg)));
    }

    [Test]
    public void TheMissionOfAnArmy_IsWhatItIsAboutAtItsGoal()
    {
        var world = new World(_start);
        var (server, session) = Client(world, "Red home");
        using var _ = server;
        GroundArmyView Seen() => server.GetGroundForces(session).Armies.Single(a => a.Name == "Red army");
        var army = world.Raise("Red home", "Red army", ArmyPosture.Defend);
        var open = new RoutePoint(2, 21);

        Assert.That((Seen().Mission, Seen().Marching, Seen().Route.Count), Is.EqualTo((GroundMission.Garrison, false, 0)), "at its own colony");
        Assert.That((Seen().GoalLatitudeDeg, Seen().GoalLongitudeDeg), Is.EqualTo((RedSite.LatitudeDeg, RedSite.LongitudeDeg)), "it goes nowhere");
        GroundArmies.SetPosture(army, ArmyPosture.Attack);
        Assert.That(Seen().Mission, Is.EqualTo(GroundMission.Attack), "it stands ready to");
        Assert.That(GroundArmies.March(army, open), Is.True);
        Assert.That(Seen().Mission, Is.EqualTo(GroundMission.March), "it knows of nobody there");
        GroundArmies.SetPosture(army, ArmyPosture.Defend);
        Assert.That(Seen().Mission, Is.EqualTo(GroundMission.Defend));
        StandAt(army, open, ArmyPosture.Defend);
        Assert.That((Seen().Mission, Seen().Marching), Is.EqualTo((GroundMission.Defend, false)));
        GroundArmies.SetPosture(army, ArmyPosture.Withdraw);
        Assert.That(Seen().Mission, Is.EqualTo(GroundMission.Withdraw));

        var db = army.Blob<ArmyDB>();
        db.ReadyAt = world.Now.AddDays(2);
        Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        var mustering = Seen();
        Assert.That((mustering.Mission, mustering.Marching, mustering.Route.Count), Is.EqualTo((GroundMission.Muster, false, 0)));
        Assert.That((mustering.GoalLatitudeDeg, mustering.GoalLongitudeDeg), Is.EqualTo((BlueSite.LatitudeDeg, BlueSite.LongitudeDeg)), "where it goes when it is ready");
        Assert.That((new ArmyTrack(mustering).Planned, new ArmyTrack(mustering).Goes), Is.EqualTo((true, true)));
    }

    [Test]
    public void AnArmyThatFights_HasThatForItsMission()
    {
        var world = new World(_start).War();
        var (server, session) = Client(world, "Red home");
        using var _ = server;
        var (colony, _) = OnTheMoon(world, Company);
        world.Run(TimeSpan.FromSeconds(63));
        Assert.That(Fight(colony).Over, Is.False);
        Assert.That(server.GetGroundForces(session).Armies.Single(a => a.Name == "Moon company").Mission, Is.EqualTo(GroundMission.Assault));
        for (int i = 0; world.Battles.Count == 0 && i < 60; i++)
            world.Run(TimeSpan.FromHours(1));
        var army = server.GetGroundForces(session).Armies.Single(a => a.Name == "Red army");
        Assert.That((army.Mission, army.Marching, new ArmyTrack(army).Goes), Is.EqualTo((GroundMission.Battle, false, false)));
    }

    /// <summary>
    /// The globe of the system map and the Map view, drawn without a display, with armies of every kind on them. With the test run
    /// parameter ArmyMapPictures, a directory, it keeps the pictures there.
    /// </summary>
    [Test]
    public void TheGlobe_AndTheFlatMap_ShowTheArmies()
    {
        var world = new World(_start);
        var home = world.Colony("Red home");
        var earth = home.Blob<ColonyInfoDB>().PlanetEntity;
        Entity Stand(string name, double lat, double lon, ArmyPosture posture) => GroundArmies.Place(home.FactionOwnerID, earth, new RoutePoint(lat, lon), name, TestForce, posture);
        Assert.That(GroundArmies.March(world.Raise("Red home", "First Army", ArmyPosture.Attack), BlueSite), Is.True);
        Assert.That(GroundArmies.March(Stand("Second Army", 28, 2, ArmyPosture.Attack), new RoutePoint(48, 100)), Is.True);
        Stand("Third Army", -20, 25, ArmyPosture.Defend);
        world.Raise("Red home", "Home Guard", ArmyPosture.Defend);
        Stand("Fourth Army", 40, -100, ArmyPosture.Defend);
        var recruits = Stand("Fifth Army", 12, 30, ArmyPosture.Attack);
        recruits.Blob<ArmyDB>().ReadyAt = world.Now.AddDays(2);
        Assert.That(GroundArmies.March(recruits, new RoutePoint(27, 45)), Is.True);
        world.Run(TimeSpan.FromHours(10));

        using var screen = new HeadlessClient(world.Game, home.FactionOwnerID);
        var client = screen.Client;
        var picture = TestContext.Parameters["ArmyMapPictures"];
        var now = client.Galaxy.Time.GameDateTime;
        var snapshot = client.Galaxy.KnownSystems.Select(s => client.Galaxy.GetSystem(s.SystemId)?.GetEntity(earth.Id)).First(e => e != null)!;
        double radius = earth.Blob<MassVolumeDB>().RadiusInM;
        var camera = new Camera(() => new Vector2(1360, 860));
        var body = new SysBodyIcon(snapshot, "sys", new StaticPosition(new Vector3(1.49e11, 0, 0)), Distance.MToAU(radius));
        camera.PinToPositionForTest(earth.Id, new StaticPosition(new Vector3(1.49e11, 0, 0)));
        camera.RenderZoom = 1;
        camera.SetZoomLevel((float)(370 / Distance.MToAU(radius)));
        camera.SnapView();
        // Down to look at the equator, and round to the side that Africa is on.
        camera.Orbit(0, -70);
        for (int i = 0; i < 60 && body.Frame(camera).Site(12, 22).Z < 0.85; i++)
            camera.Orbit(20, 0);

        var layer = new ArmyGlobeLayer();
        var pointer = new System.Numerics.Vector2(-1);
        ArmyTrack? over = null;
        screen.Map = renderer =>
        {
            body.OnFrameUpdate(camera.GetZoomMatrix(), camera);
            body.Draw(renderer, camera);
            over = layer.Draw(ImGui.GetBackgroundDrawList(), body.Frame(camera), earth.Id, GroundForcesSource.Tracks(client), now, pointer);
        };
        // The ground's picture is made in the background.
        void Drawn(int most)
        {
            for (int i = 0; i < most; i++)
            {
                screen.Frame();
                Thread.Sleep(50);
            }
        }
        Drawn(picture == null ? 2 : 100);
        if (picture != null)
            screen.Save(System.IO.Path.Combine(picture, "globe-armies.png"));

        // Over the goal of the first army: its icon is there, below the place.
        var goal = body.Frame(camera).ToScreen(body.Frame(camera).Site(BlueSite.LatitudeDeg, BlueSite.LongitudeDeg));
        pointer = new System.Numerics.Vector2((float)goal.X, (float)goal.Y + 18);
        screen.Frame();
        Assert.That(over?.Army.Name, Is.EqualTo("First Army"));
        Assert.That(ArmyMarks.Tip(over!), Does.Contain("Attack").And.Contain(over!.Army.Doing));
        // On the other side of the globe nothing is there to be pointed at.
        var frame = body.Frame(camera);
        Assert.That(frame.Site(40, -100).Z, Is.LessThan(0));
        var behind = frame.ToScreen(frame.Site(40, -100));
        pointer = new System.Numerics.Vector2((float)behind.X, (float)behind.Y - 18);
        screen.Frame();
        Assert.That(over?.Army.Name, Is.Not.EqualTo("Fourth Army"));

        screen.Map = null;
        FunctionBar.GetInstance().SetActive();
        var window = GroundForcesWindow.GetInstance();
        window.Open(GroundForcesWindow.View.Map);
        Drawn(picture == null ? 3 : 100);
        if (picture != null)
            screen.Save(System.IO.Path.Combine(picture, "flat-map.png"));

        // A click on the badge at the goal of the second army picks it.
        var map = typeof(GroundForcesWindow).GetField("_map", HeadlessClient.Any)!.GetValue(window)!;
        var picked = typeof(GroundFlatMap).GetField("_army", HeadlessClient.Any)!;
        int second = client.GetGroundForces().Armies.Single(a => a.Name == "Second Army").Id;
        Assert.That(picked.GetValue(map), Is.EqualTo(-1));
        var marks = typeof(GroundFlatMap).GetField("_marks", HeadlessClient.Any)!.GetValue(map)!;
        var badge = ((System.Collections.IEnumerable)typeof(ArmyMarks).GetField("_goals", HeadlessClient.Any)!.GetValue(marks)!).Cast<object>()
            .Single(mark => ((ArmyTrack)mark.GetType().GetProperty("Track")!.GetValue(mark)!).Army.Id == second);
        var centre = (System.Numerics.Vector2)badge.GetType().GetProperty("Centre")!.GetValue(badge)!;
        screen.Click(centre.X, centre.Y);
        Assert.That(picked.GetValue(map), Is.EqualTo(second));
        ((GroundFlatMap)map).Show(client.GetGroundForces().Armies.Single(a => a.Name == "First Army"));
        Drawn(3);
        if (picture != null)
            screen.Save(System.IO.Path.Combine(picture, "flat-map-near.png"));
        window.SetActive(false);
    }
}
