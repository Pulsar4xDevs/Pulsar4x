using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// The missile designer tests build component and ordnance designs by hand; each takes an id from the current game.
/// One basemod game, made once, gives them that id source.
/// </summary>
static class MissileDesignerTestGame
{
    static Game? _game;

    public static Game.Scope Enter()
    {
        if (_game == null)
        {
            var store = new ModDataStore();
            new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
            _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        }
        return _game.EnterScope();
    }
}
