using Coanda.Core.Registry;
using Coanda.Core.Triggers;
using Coanda.Core.Triggers.Events;
using Fisher;

namespace Coanda.Tests.Daemon.Triggers;

/// <summary>
/// Writes an external event straight into a project's tenant, past the service's checks, as one imported from
/// a peer reads: the event recording refuses a project this node holds no record for, but a tenant can still
/// hold an event the node never recorded.
/// </summary>
public static class StoredExternalEvents
{
    public static async Task<ExternalEvent> RecordAsync(
        IDocumentStore store, string project, Principal recordedBy, string kind, string externalId, IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken)
    {
        ExternalEventRecorded recorded = TriggerDecider.RecordExternalEvent(project, kind, externalId, null, fields, recordedBy, DateTimeOffset.UtcNow);
        await using IDocumentSession session = store.LightweightSession(project);
        session.Events.StartStream<ExternalEvent>(recorded.EventId, recorded);
        await session.SaveChangesAsync(cancellationToken);
        return ExternalEvent.Create(recorded);
    }
}
