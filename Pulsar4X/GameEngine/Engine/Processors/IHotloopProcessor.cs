using System;
using Pulsar4X.Engine;

namespace Pulsar4X.Interfaces
{
    /// <summary>
    /// Hotloop processor - this proccessor is fired at a specific regular time interval
    /// </summary>
    public interface IHotloopProcessor
    {
        /// <summary>
        /// used to initialize processors that need access to static data etc, used to construct a derived class's concrete object.
        /// </summary>
        /// <param name="game"></param>
        void Init(Game game);

        /// <summary>
        /// used when a specific entity should be processed.
        /// </summary>
        /// <param name="entity">Entity.</param>
        /// <param name="deltaSeconds">Delta seconds.</param>
        void ProcessEntity(Entity entity, int deltaSeconds);

        /// <summary>
        /// used to process all entities that have the GetParameterType type of datablob in a specific manager.
        /// </summary>
        /// <param name="manager">Manager.</param>
        /// <param name="deltaSeconds">Delta seconds.</param>
        /// <returns>Number of entites processed</returns>
        int ProcessManager(EntityManager manager, int deltaSeconds);

        /// <summary>
        /// How Often this processor should run.
        /// </summary>
        /// <value>The run frequency.</value>
        TimeSpan RunFrequency { get; }
        /// <summary>
        /// This is so that each processor can be offset a bit, so they are spaced apart a bit.
        /// In the case of short quick turns this should help prevent a lag spike as the game tries to process all economy etc on a single tick.
        /// </summary>
        /// <value>The first run offset.</value>
        TimeSpan FirstRunOffset { get; }
        /// <summary>
        /// this should return the specific Datablob that a derived class is accociated with.
        /// </summary>
        /// <value>The type of the get parameter.</value>
        Type GetParameterType { get; }
    }

    /// <summary>
    /// A hotloop processor that runs at its own <see cref="IHotloopProcessor.RunFrequency"/> whatever the system's
    /// activity state: the Background <see cref="Pulsar4X.Engine.ManagerSubPulse.FrequencyMultiplier"/> (10x) is not
    /// applied to it. For the one-second combat passes (Newtonian movement, missile guidance and fuzes, ships in combat
    /// moving along their orbit, weapons firing), whose maths assumes one-second steps: at ten seconds a missile's fuze
    /// checked a straight line across ten seconds of terminal steering, and missiles flew past their targets. They sleep
    /// while nothing of their datablob type is set, so a quiet Background system costs nothing extra.
    /// </summary>
    public interface IFullRateHotloopProcessor : IHotloopProcessor
    {
    }
}