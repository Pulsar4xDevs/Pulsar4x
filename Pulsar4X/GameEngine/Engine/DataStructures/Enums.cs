using System.ComponentModel;
using System;

namespace Pulsar4X.DataStructures
{
    public enum BodyType : byte
    {
        [Description("?")]
        Unknown,

        [Description("Terrestrial Planet")]
        Terrestrial,    // Like Earth/Mars/Venus/etc.

        [Description("Gas Giant")]
        GasGiant,       // Like Jupiter/Saturn

        [Description("Ice Giant")]
        IceGiant,       // Like Uranus/Neptune

        [Description("Dwarf Planet")]
        DwarfPlanet,    // Pluto!

        [Description("Gas Dwarf")]
        GasDwarf,       // What you'd get is Jupiter and Saturn ever had a baby.

        /// @TODO: Add more planet types like
        ///     Ice Planets (bigger Plutos),
        ///     carbon planet (http://en.wikipedia.org/wiki/Carbon_planet),
        ///     Iron SystemBody (http://en.wikipedia.org/wiki/Iron_planet) or
        ///     Lava Planets (http://en.wikipedia.org/wiki/Lava_planet).
        ///     (more: http://en.wikipedia.org/wiki/List_of_planet_types).

        [Description("Moon")]
        Moon,

        [Description("Asteroid")]
        Asteroid,

        [Description("Comet")]
        Comet
    }

    public enum TectonicActivity : byte
    {
        [Description("?")]
        Unknown,

        [Description("Dead")]
        Dead,

        [Description("Minor")]
        Minor,

        [Description("Earth-like")]
        EarthLike,

        [Description("Major")]
        Major,

        [Description("Not-Applicable")]
        NA
    }

    public enum SpectralType : byte
    {
        O,
        B,
        A,
        F,
        G,
        K,
        M,
        /// <summary>White dwarf.</summary>
        D,
        /// <summary>Carbon star: a cool, dusty, deep red giant.</summary>
        C,
        // The order is saved and read by the client (StarView.SpectralTypeIndex): add new types at the end.
        /// <summary>Brown dwarf, 1,300 to 2,400 K.</summary>
        L,
        /// <summary>Brown dwarf, 500 to 1,300 K.</summary>
        T,
        /// <summary>Brown dwarf, 300 to 500 K.</summary>
        Y,
        /// <summary>Wolf-Rayet star.</summary>
        W,
        /// <summary>Neutron star, a pulsar when StarInfoDB.IsPulsar.</summary>
        NS,
        /// <summary>Stellar-mass black hole.</summary>
        BH
    }

    public enum LuminosityClass : byte
    {
        [Description("Hypergiant")]
        O,

        [Description("Luminous Supergiant")]
        Ia,

        [Description("Intermediate Supergiant")]
        Iab,

        [Description("Less Luminous Supergiant")]
        Ib,

        [Description("Bright Giant")]
        II,

        [Description("Giant")]
        III,

        [Description("Subgiant")]
        IV,

        [Description("Main-Sequence")]
        V,

        [Description("Sub-Dwarf")]
        sd,

        [Description("White Dwarf")]
        D,

        [Description("Brown Dwarf")]
        Substellar,

        [Description("Stellar Remnant")]
        Remnant,
    }

    public enum SystemBand
    {
        InnerBand,
        HabitableBand,
        OuterBand,
    }

    public enum ConstructableGuiHints
    {
        None,
        CanBeLaunched,
        CanBeInstalled,
        IsOrdinance
    }

    [Flags]
    public enum ComponentMountType
    {
        [Description("None")]
        None                = 0,
        [Description("Ship")]
        ShipComponent       = 1 << 0,
        [Description("Cargo Hold")]
        ShipCargo           = 1 << 1,
        [Description("Colony")]
        PlanetInstallation  = 1 << 2,
        [Description("PDC")]
        PDC                 = 1 << 3,
        [Description("Fighter")]
        Fighter             = 1 << 4,
        [Description("Missle")]
        Missile             = 1 << 5,
    }

    /// <summary>
    /// Which way a template property's value is an improvement, for the designer's upgrade colours
    /// (<c>"Better": "Lower"</c> or <c>"Higher"</c> on the property). Unset falls back to the designer's name table.
    /// </summary>
    public enum BetterWhen
    {
        Unset,
        Lower,
        Higher,
    }

    [Flags]
    public enum GuiHint
    {
        None = 1,
        GuiDisplayBool = 2,
        GuiTechSelectionList = 4,
        GuiSelectionMaxMin = 8,
        GuiTextDisplay = 16,
        GuiEnumSelectionList = 32,
        GuiOrdnanceSelectionList = 64,
        GuiTextSelectionFormula = 128,
        GuiSelectionMaxMinInt = 256,
        GuiFuelTypeSelection = 512,
        GuiTechCategorySelection = 1024,
        GuiSelectionMinMaxRange = 2048,
        /// <summary>An on/off checkbox: the value is 1 or 0 (the missile electronics suite's guidance options).</summary>
        GuiCheckbox = 4096
    }

    public enum PulseActionEnum
    {
        JumpOutProcessor,
        JumpInProcessor,
        EconProcessor,
        OrbitProcessor,
        OrderProcessor,
        BalisticMoveProcessor,
        MoveOnlyProcessor,
        SomeOtherProcessor
    }

    public enum IndustryJobStatus
    {
        Queued,
        MissingResources,
        Processing,
        Completed,
    }

    public enum ComparisonType
    {
        [Description("<")]
        LessThan,
        [Description("<=")]
        LessThanOrEqual,
        [Description("=")]
        EqualTo,
        [Description(">")]
        GreaterThan,
        [Description(">=")]
        GreaterThanOrEqual
    }

    public enum LogicalOperation
    {
        And,
        Or
    }

    public enum ConditionDisplayType
    {
        Comparison,
        Boolean,

    }

    public enum TeamTypes
    {
        Science,
        ArmyCdr,
        SpaceNavyCdr,
        CivAdmin,
    }

    public enum AbilityType
    {
        ShipMaintenance,
        GenericConstruction, //ship parts, installations.
        OrdnanceConstruction,
        FighterConstruction,
        ShipAssembly,
        Refinery,
        Mine,
        AtmosphericModification,
        Research,
        Commercial, //ie aurora "Finance Center"
        Industrial, //intend to use this later on for civ economy and creating random tradegoods.
        Agricultural, //as above.
        MassDriver,
        SpacePort, //loading/unloading speed;
        GeneratesNavalOfficers,
        GeneratesGroundOfficers,
        GeneratesShipCrew,
        GeneratesTroops, //not sure how we're going to do this yet.aurora kind of did toops and crew different.
        GeneratesScientists,
        GeneratesCivilianLeaders,
        DetectionThermal, //radar
        DetectionEM,    //radar
        Terraforming,
        BasicLiving, //ie Auroras infrastructure will have this ability.
        //shipcomponent
        ReducedSize,
        LaunchMissileSize,
        ReloadRateFromMag,
        ReloadRateFromHanger,
        ReloadRateMultiplyer,
        MissileMagazine,

        ComponentSize,
        EnginePower,
        EngineEfficency,
        FuelConsumption,
        ThermalSignature,
        EMSignature,

        Nothing

    }

    public enum CommanderTypes
    {
        Navy,
        Ground,
        Scientist,
        Civilian
    }

    public enum GuidanceTypes
    {
        Dumbfire,
        Parent,
        Passive,
        Active
    }

    public enum TriggerTypes
    {
        Contact,
        Timer,
        Prox,
        Depth,
    }

    public enum PayloadTypes
    {
        Explosive,
        Shaped,
        BombPumpedLaser,
        Submunitions,
        /// <summary>Armour-piercing high explosive: a penetrator whose filler goes off inside the hull after a delay.</summary>
        APHE,
        /// <summary>High explosive squash head: plastic explosive that spreads on the hull and throws spall off its inner face.</summary>
        HESH,
    }

    /// <summary>Liner of a shaped charge. Cone: a fast, thin HEAT jet. EFP: an explosively formed penetrator, a compact slow slug.</summary>
    public enum LinerShapes
    {
        Cone,
        EFP,
    }

    /// <summary>
    /// How a ground attack missile brakes above the air (strike follow-ups 2, item 1). CasingSafe: down to the speed its casing survives
    /// the air at. None: it keeps its speed (a kinetic or penetrator missile).
    /// </summary>
    public enum GroundAttackBrake
    {
        CasingSafe,
        None,
    }

    /// <summary>What a missile's electronics suite will lock onto. Missile: an anti-missile interceptor.</summary>
    public enum MissileTargetClass
    {
        Ship,
        Missile,
        Any,
    }

    /// <summary>What pushes a missile out of a missile launcher. Each needs its own tech (in this order).</summary>
    public enum LauncherDriveTypes
    {
        CompressedAir,
        Coil,
        Rail
    }
}