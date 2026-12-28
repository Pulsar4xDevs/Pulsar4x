using Pulsar4X.DataStructures;
using Pulsar4X.Orbital;

namespace Pulsar4X.Blueprints
{
	/// <summary>
	/// A star of a main-sequence spectral type that has left the main sequence: a subgiant, giant or supergiant. One entry of
	/// <see cref="SystemGenSettingsBlueprint.EvolvedStars"/>. Its luminosity is not listed: it follows from radius and temperature.
	/// </summary>
	public class EvolvedStarBlueprint
	{
		public SpectralType SpectralType { get; set; }

		public LuminosityClass LuminosityClass { get; set; }

		/// <summary>The share (0 to 1) of generated stars of this spectral type that are of this class, with realistic star systems.</summary>
		public double RealChance { get; set; }

		/// <summary>The same share with the gamey star systems.</summary>
		public double FakeChance { get; set; }

		public MinMaxStruct Mass_kg { get; set; }

		public MinMaxStruct Radius_AU { get; set; }

		public MinMaxStruct Temperature_C { get; set; }

		public MinMaxStruct Age_yr { get; set; }

		/// <summary>Limits of a planet's semi-major axis. The minimum must be outside the largest radius.</summary>
		public MinMaxStruct OrbitalDistance_AU { get; set; }

		/// <summary>As <see cref="SystemGenSettingsBlueprint.StarSpectralTypePlanetGenerationRatio"/>.</summary>
		public double PlanetGenerationRatio { get; set; }
	}
}
