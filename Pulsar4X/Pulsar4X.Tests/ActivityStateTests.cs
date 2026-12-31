using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class ActivityStateTests
    {
        private Game _game = null!;
        private StarSystem[] _distinctSystems = null!;

        [SetUp]
        public void Setup()
        {
            _game = TestingUtilities.CreateTestUniverse(3, new DateTime(2100, 1, 1));
            _game.Settings.EnforceSingleThread = true;
            // CreateTestUniverse double-adds systems (Initialize + explicit Add),
            // so deduplicate to get the actual distinct systems.
            _distinctSystems = _game.Systems.Distinct().ToArray();
        }

        [Test]
        public void StasisSystemsDoNotAdvanceTime()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            var timeBefore = system.StarSysDateTime;

            _game.TimePulse.TimeStep();

            Assert.AreEqual(timeBefore, system.StarSysDateTime,
                "Stasis system should not advance its StarSysDateTime.");
        }

        [Test]
        public void ForegroundSystemsAdvanceTime()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Foreground);
            var timeBefore = system.StarSysDateTime;

            _game.TimePulse.TimeStep();

            Assert.Greater(system.StarSysDateTime, timeBefore,
                "Foreground system should advance its StarSysDateTime.");
        }

        [Test]
        public void BackgroundSystemsAdvanceTime()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Background);
            var timeBefore = system.StarSysDateTime;

            _game.TimePulse.TimeStep();

            Assert.Greater(system.StarSysDateTime, timeBefore,
                "Background system should advance its StarSysDateTime.");
        }

        [Test]
        public void DefaultActivityStateIsStasis()
        {
            var starSystem = new StarSystem();
            Assert.AreEqual(SystemActivityState.Stasis, starSystem.ActivityState);
        }

        [Test]
        public void SetActivityStateSetsFrequencyMultiplier()
        {
            var system = _distinctSystems[0];

            system.SetActivityStateInternal(SystemActivityState.Foreground);
            Assert.AreEqual(1.0, system.ManagerSubpulses.FrequencyMultiplier);

            system.SetActivityStateInternal(SystemActivityState.Background);
            Assert.AreEqual(10.0, system.ManagerSubpulses.FrequencyMultiplier);

            system.SetActivityStateInternal(SystemActivityState.Stasis);
            Assert.AreEqual(1.0, system.ManagerSubpulses.FrequencyMultiplier);
        }

        [Test]
        public void CatchUpFromStasisBringsTimeForward()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Stasis);

            // Advance game time without the stasis system
            _game.TimePulse.TimeStep();
            var globalTime = _game.TimePulse.GameGlobalDateTime;

            Assert.Less(system.StarSysDateTime, globalTime,
                "Stasis system should be behind global time.");

            // Promote to Background — should catch up
            system.SetActivityStateInternal(SystemActivityState.Background);

            Assert.AreEqual(globalTime, system.StarSysDateTime,
                "System should catch up to global time after leaving Stasis.");
        }

        [Test]
        public void TransferPromotesStasisSystem()
        {
            var sourceSystem = _distinctSystems[0];
            var targetSystem = _distinctSystems[1];
            sourceSystem.SetActivityStateInternal(SystemActivityState.Foreground);
            targetSystem.SetActivityStateInternal(SystemActivityState.Stasis);

            Assert.AreEqual(SystemActivityState.Stasis, targetSystem.ActivityState,
                "Pre-condition: target system should be Stasis.");

            // Create an entity in source and transfer to target
            var entity = Entity.Create();
            entity.FactionOwnerID = 1;
            sourceSystem.AddEntity(entity);
            targetSystem.Transfer(entity);

            Assert.AreEqual(SystemActivityState.Background, targetSystem.ActivityState,
                "Target system should be promoted to Background after receiving an entity.");
        }

        [Test]
        public void ExternalObserverPromotesToBackground()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "Pre-condition: system should be Stasis.");

            system.IncrementExternalObserver(false);
            Assert.AreEqual(SystemActivityState.Background, system.ActivityState,
                "System should be promoted to Background after gaining an external observer.");

            system.DecrementExternalObserver(false);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "System should return to Stasis after losing external observer.");
        }

        [Test]
        public void PriorityExternalObserverPromotesToForeground()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "Pre-condition: system should be Stasis.");

            system.IncrementExternalObserver(true);
            Assert.AreEqual(SystemActivityState.Foreground, system.ActivityState,
                "System should be promoted to Foreground after gaining a priority external observer.");

            system.DecrementExternalObserver(true);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "System should return to Stasis after losing priority external observer.");
        }

        [Test]
        public void ExternalObserverPromotionPromotesToForeground()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "Pre-condition: system should be Stasis.");

            system.IncrementExternalObserver(false);
            Assert.AreEqual(SystemActivityState.Background, system.ActivityState,
                "System should be promoted to Background after gaining an external observer.");

            system.PromoteExternalObserver();
            Assert.AreEqual(SystemActivityState.Foreground, system.ActivityState,
                "System should be promoted to Foreground after promoting an external observer.");

            system.DemoteExternalObserver();
            Assert.AreEqual(SystemActivityState.Background, system.ActivityState,
                "System should return to Background after demoting an external observer.");

            system.DecrementExternalObserver(false);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "System should return to Stasis after losing all external observers.");
        }

        [Test]
        public void MultipleExternalObserversMaintainState()
        {
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "Pre-condition: system should be Stasis.");

            system.IncrementExternalObserver(false);
            system.IncrementExternalObserver(false);
            Assert.AreEqual(SystemActivityState.Background, system.ActivityState,
                "System should be Background with multiple external observers.");

            system.IncrementExternalObserver(true);
            Assert.AreEqual(SystemActivityState.Foreground, system.ActivityState,
                "System should be Foreground with a priority external observer.");

            system.DecrementExternalObserver(true);
            Assert.AreEqual(SystemActivityState.Background, system.ActivityState,
                "System should return to Background after losing priority external observer.");

            system.DecrementExternalObserver(false);
            Assert.AreEqual(SystemActivityState.Background, system.ActivityState,
                "System should remain Background with one remaining external observer.");

            system.DecrementExternalObserver(false);
            Assert.AreEqual(SystemActivityState.Stasis, system.ActivityState,
                "System should return to Stasis after losing all external observers.");
        }

        [Test]
        public void BackgroundSystems_RunPlanetaryDefenceAndFixedStepEconomyAtFullRate()
        {
            var processors = _game.ProcessorManager.HotloopProcessors;
            var expectedFullRate = new[]
            {
                typeof(Pulsar4X.Weapons.PlanetaryDefenceProcessor),
                typeof(Pulsar4X.Technology.ResearchProcessor),
                typeof(Pulsar4X.Industry.IndustryProcessor),
                typeof(Pulsar4X.Industry.LocalConstructionProcessor),
                typeof(Pulsar4X.Colonies.PopulationProcessor),
                typeof(Pulsar4X.Colonies.ColonyNeedsProcessor),
                typeof(Pulsar4X.Colonies.WorkforceProcessor),
                typeof(Pulsar4X.Colonies.CrewMarketProcessor),
                typeof(Pulsar4X.Ships.CrewPayProcessor),
                typeof(Pulsar4X.Ships.LaunchComplexProcessor),
                typeof(Pulsar4X.Energy.ColonyPowerHotloopProcessor),
                typeof(Pulsar4X.Salvage.SalvageProcessor),
                typeof(Pulsar4X.Salvage.WreckProcessor),
                typeof(Pulsar4X.GeoSurveys.GroundSurveyProcessor),
                typeof(Pulsar4X.JumpPoints.JPSurveyProcessor),
                typeof(Pulsar4X.Thrumbrood.ThrumbroodProcessor),
            };
            foreach (var t in expectedFullRate)
            {
                var proc = processors.Values.SingleOrDefault(p => p.GetType() == t);
                Assert.That(proc, Is.Not.Null, $"{t.Name} should be registered as a hotloop processor");
                Assert.That(proc, Is.InstanceOf<Pulsar4X.Interfaces.IFullRateHotloopProcessor>(),
                    $"{t.Name} must run at full rate in Background systems");
            }
            // MineResourcesProcessor is internal; verify by name as well.
            var mining = processors.Values.SingleOrDefault(p => p.GetType().Name == "MineResourcesProcessor");
            Assert.That(mining, Is.Not.Null);
            Assert.That(mining, Is.InstanceOf<Pulsar4X.Interfaces.IFullRateHotloopProcessor>(),
                "MineResourcesProcessor must run at full rate in Background systems");

            // Analytical orbit processors keep Background 10x throttling.
            var orbit = processors.Values.Single(p => p.GetType() == typeof(Pulsar4X.Orbits.OrbitProcessor));
            Assert.That(orbit, Is.Not.InstanceOf<Pulsar4X.Interfaces.IFullRateHotloopProcessor>());

            // End-to-end check: in a Background system (FrequencyMultiplier == 10), daily economy runs every 1 day
            // and PlanetaryDefenceProcessor runs every 5 s, not 10x slower.
            var system = _distinctSystems[0];
            system.SetActivityStateInternal(SystemActivityState.Background);
            Assert.That(system.ManagerSubpulses.FrequencyMultiplier, Is.EqualTo(10.0));
            var start = system.ManagerSubpulses.StarSysDateTime;
            var pdpProc = processors.Values.Single(p => p.GetType() == typeof(Pulsar4X.Weapons.PlanetaryDefenceProcessor));
            var indProc = processors.Values.Single(p => p.GetType() == typeof(Pulsar4X.Industry.IndustryProcessor));
            system.ManagerSubpulses.HotLoopProcessorsNextRun[pdpProc.GetParameterType] = start + TimeSpan.FromSeconds(1);
            system.ManagerSubpulses.HotLoopProcessorsNextRun[indProc.GetParameterType] = start + TimeSpan.FromSeconds(1);

            system.ManagerSubpulses.ProcessSystem(start + TimeSpan.FromSeconds(2));

            if (system.ManagerSubpulses.HotLoopProcessorsNextRun[pdpProc.GetParameterType] is DateTime nextPdp)
                Assert.That(nextPdp - (start + TimeSpan.FromSeconds(1)), Is.EqualTo(pdpProc.RunFrequency));
            if (system.ManagerSubpulses.HotLoopProcessorsNextRun[indProc.GetParameterType] is DateTime nextInd)
                Assert.That(nextInd - (start + TimeSpan.FromSeconds(1)), Is.EqualTo(indProc.RunFrequency));
        }
    }
}
