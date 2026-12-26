using Pulsar4X.Api;

namespace Pulsar4X.Comms;

/// <summary>What each <see cref="TutorialTrigger"/> waits for and which side sees it, in words for the dev tools.</summary>
public static class TutorialTriggers
{
    /// <summary>
    /// True when the engine checks it (<see cref="TutorialDirector.Check"/>); false when the client reports it with
    /// <see cref="AdvanceTutorialCommand"/>, as it does for the Next button. Only an engine-checked step can be passed over.
    /// </summary>
    public static bool IsEngineChecked(TutorialTrigger trigger)
        => trigger is not (TutorialTrigger.Acknowledge or TutorialTrigger.ColonyWindowOpened or TutorialTrigger.FocusSelected
            or TutorialTrigger.CameraPinned or TutorialTrigger.TargetClicked);

    /// <summary>What the trigger checks. Empty for a trigger with no description yet (a test fails on one).</summary>
    public static string Describe(TutorialTrigger trigger)
        => trigger switch
        {
            TutorialTrigger.Acknowledge => "Only the Next button finishes it.",
            TutorialTrigger.ColonyWindowOpened => "The last thing the player clicked is a colony (any colony).",
            TutorialTrigger.FocusSelected => "The step's Focus entity is the selected one. Met at once when it is selected already.",
            TutorialTrigger.TimeAdvanced => "The clock has moved past the time the step was posted. Never passed over.",
            TutorialTrigger.CameraPinned => "The map camera is pinned to the step's Focus entity (Zoom to this, or Pin).",
            TutorialTrigger.TargetClicked => "The player clicked one of the targets on the last level of the Targets chain.",
            TutorialTrigger.SurveyOrdered => "The tutorial ship or its fleet has a geo survey order (a goal or a plotted one) on the home planet's moon, or the moon is surveyed already.",
            TutorialTrigger.JobQueued => "The home colony has a production job for the tutorial facility (Passive Sensor S50).",
            TutorialTrigger.IndustryHeadSeated => "The home colony's industry seat is filled.",
            TutorialTrigger.MakeTargetSet => $"The home colony's Make target for the tutorial item (Plastic) is exactly {TutorialDirector.TutorialMakeTarget}.",
            TutorialTrigger.MarketHeadSeated => "The home colony's market seat is filled.",
            TutorialTrigger.SurveyFinished => "The faction has the first survey level of the home planet's moon.",
            TutorialTrigger.CaptainSeated => "The tutorial ship has a captain.",
            TutorialTrigger.ColonyFounded => "The faction has a colony on the home planet's moon.",
            TutorialTrigger.RefuelOrdered => "One of the faction's ships has a Refuel order at the home colony.",
            TutorialTrigger.CargoDesignSaved => "The faction has a current ship design with a general cargo hold or a shuttle bay.",
            TutorialTrigger.CargoShipReady => "One of the faction's ships has a general cargo hold or a shuttle bay (built, or a finished refit).",
            TutorialTrigger.PrefabQueued => "The home colony has a production job for a Prefab Warehouse, the stock design or the player's own.",
            TutorialTrigger.ColonyDesignSaved => "The faction has a Prefab Warehouse design of its own, besides the stock one.",
            _ => "",
        };
}
