using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Engine;

/// <summary>
/// An interface for classes that can contain datablobs.
/// The interface provides methods for adding, retrieving, and checking for datablobs of specific types.
/// </summary>
/// <remarks>Only one datablob of each type can be contained in a class that implements this interface.</remarks>
public interface IDataBlobContainer
{
    /// <summary>
    /// Sets the data blob for this container.
    /// </summary>
    /// <typeparam name="T">The type of data blob, which must derive from <see cref="BaseDataBlob"/>.</typeparam>
    /// <param name="dataBlob">The data blob to set.</param>
    public void SetDataBlob<T>(T dataBlob) where T : BaseDataBlob;

    /// <summary>
    /// Retrieves the data blob of the specified type.
    /// </summary>
    /// <typeparam name="T">The type of data blob to retrieve.</typeparam>
    /// <returns>The data blob of type <typeparamref name="T"/>.</returns>
    public T GetDataBlob<T>() where T : BaseDataBlob;

    /// <summary>
    /// Attempts to retrieve the data blob of the specified type.
    /// </summary>
    /// <typeparam name="T">The type of data blob to retrieve.</typeparam>
    /// <param name="value">When this method returns, contains the data blob of type <typeparamref name="T"/> if it is found; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the data blob of type <typeparamref name="T"/> is found; otherwise, <see langword="false"/>.</returns>
    public bool TryGetDataBlob<T>([NotNullWhen(true)] out T? value) where T : BaseDataBlob;

    /// <summary>
    /// Determines whether the container has a data blob of the specified type.
    /// </summary>
    /// <typeparam name="T">The type of data blob to check for.</typeparam>
    /// <returns><see langword="true"/> if the container has a data blob of type <typeparamref name="T"/>; otherwise, <see langword="false"/>.</returns>
    public bool HasDataBlob<T>() where T : BaseDataBlob
    {
        return TryGetDataBlob<T>(out _);
    }

    /// <summary>
    /// Gets all data blobs belonging to this container.
    /// </summary>
    /// <returns>A list containing all data blobs.</returns>
    List<BaseDataBlob> GetAllDataBlobs();
}