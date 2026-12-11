using Pulsar4X.Blueprints;
using Pulsar4X.Engine;

namespace Pulsar4X.Names
{
    public class NameFactory
    {
        public static string GetSystemName(Game game) => GetSystemName(game, game.RNG);

        public static string GetSystemName(Game game, System.Random rng)
        {
            var theme = GetTheme(game);
            return theme.SystemNames[rng.Next(0, theme.SystemNames.Count)];
        }

        public static string GetShipName(Game game) => GetShipName(game, game.RNG);

        /// <summary>A ship name drawn from <paramref name="rng"/>; a ship built inside a system passes that system's stream.</summary>
        public static string GetShipName(Game game, System.Random rng)
        {
            var theme = GetTheme(game);
            return theme.ShipNames[rng.Next(0, theme.ShipNames.Count)];
        }

        public static string GetFleetName(Game game)
        {
            var theme = GetTheme(game);
            return theme.FleetNames[game.RNG.Next(0, theme.FleetNames.Count)];
        }

        public static string GetCommanderName(Game game) => GetCommanderName(game, game.RNG);

        /// <summary>A commander name drawn from <paramref name="rng"/>. Code that runs inside a star system's processors passes that
        /// system's own RNG, so a threaded run never shares the game-wide stream between systems.</summary>
        public static string GetCommanderName(Game game, System.Random rng)
        {
            var theme = GetTheme(game);
            var name = theme.FirstNames[rng.Next(0, theme.FirstNames.Count)] + " " + theme.LastNames[rng.Next(0, theme.LastNames.Count)];
            return name;
        }

        private static ThemeBlueprint GetTheme(Game game)
        {
            return game.Themes[game.Settings.CurrentTheme];
        }
    }
}