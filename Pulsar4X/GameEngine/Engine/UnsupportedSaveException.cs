using System;

namespace Pulsar4X.Engine;

/// <summary>
/// A save that cannot be loaded, for example a new-format save that is missing the random-number state.
/// The load dialog shows <see cref="Exception.Message"/> as written here, without a stack trace.
/// Pre-seed-tree saves are migrated instead of throwing (see <see cref="EntityManager"/>).
/// </summary>
public sealed class UnsupportedSaveException : InvalidOperationException
{
    public UnsupportedSaveException(string message) : base(message) { }
}
