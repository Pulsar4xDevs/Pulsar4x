using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

static class GroundBlobs
{
    /// <summary>The datablob an army, a battle or what they stand on always has; throws when it is not there.</summary>
    internal static T Need<T>(this Entity entity) where T : BaseDataBlob
        => entity.TryGetDataBlob<T>(out var blob) ? blob : throw new KeyNotFoundException(typeof(T).Name);
}
