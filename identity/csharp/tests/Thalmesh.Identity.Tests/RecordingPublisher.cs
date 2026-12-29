using Thalmesh.Identity.Epoch;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

/// <summary>An <see cref="IEpochPublisher"/> that keeps what it is given, or fails.</summary>
internal sealed class RecordingPublisher : IEpochPublisher
{
    internal List<SignedRecord> Published { get; } = [];

    internal bool Fail { get; set; }

    public void PublishEpochKey(SignedRecord record)
    {
        if (Fail)
        {
            throw new IOException("hub unreachable");
        }

        Published.Add(record);
    }
}
