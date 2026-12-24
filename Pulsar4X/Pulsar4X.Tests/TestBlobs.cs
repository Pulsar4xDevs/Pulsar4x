using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

static class TestBlobs
{
    /// <summary>The datablob a test expects to be there; throws when it is not.</summary>
    internal static T Blob<T>(this IDataBlobContainer container) where T : BaseDataBlob
        => container.TryGetDataBlob<T>(out var blob) ? blob : throw new KeyNotFoundException(typeof(T).Name);
}
