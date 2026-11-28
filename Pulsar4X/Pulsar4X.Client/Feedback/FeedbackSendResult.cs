namespace Pulsar4X.Client.Feedback;

/// <summary>What happened to a feedback package.</summary>
public enum FeedbackSendStatus
{
    /// <summary>The zip is in the outbox and no endpoint is set (or this is an exit submit): it stays there for later.</summary>
    Queued,
    /// <summary>The zip was uploaded (2xx) and removed from the outbox.</summary>
    Uploaded,
    /// <summary>The upload failed with 429, 5xx or a network error; the zip stays in the outbox and is retried next launch.</summary>
    UploadFailed,
    /// <summary>
    /// The relay refused the package (4xx other than 429): it is moved to the outbox's <c>failed</c> folder, kept but
    /// never retried.
    /// </summary>
    Rejected,
    /// <summary>The package could not be written (see <see cref="FeedbackSendResult.Message"/>).</summary>
    Failed,
}

/// <summary>
/// The result of one submit (or one outbox retry of a package). <see cref="ZipPath"/> is where the package is (or was)
/// in the outbox; <see cref="HttpStatus"/> is set when an upload was tried and got a response.
/// </summary>
public sealed record FeedbackSendResult(FeedbackSendStatus Status, string? ZipPath, string Message, int? HttpStatus = null)
{
    /// <summary>True when the report is safe: on disk in the outbox, or uploaded.</summary>
    public bool Saved => Status != FeedbackSendStatus.Failed;
}
