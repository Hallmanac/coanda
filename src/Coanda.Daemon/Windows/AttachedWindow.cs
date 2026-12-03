namespace Coanda.Daemon.Windows;

/// <summary>
/// The window attached to one project: the inbox a person's live session exports, when it was attached,
/// which entries of the project's attention it has been sent, and how its latest deliveries went. One
/// document per project in the node tenant, whose id is the project's name, so the inbox's address and
/// token are never written to a project's events or to the ledger, and a restart keeps all of it.
/// </summary>
public sealed class AttachedWindow
{
    /// <summary>The name of the project the window is attached to.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The absolute path the window's inbox listens at.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>The token a sender authenticates to the window's inbox with; a secret.</summary>
    public string Token { get; set; } = string.Empty;

    public DateTimeOffset AttachedAt { get; set; }

    /// <summary>
    /// The entries this window has been sent (<see cref="WindowEntries.KeyOf"/>) that the attention query
    /// still answered when they were last checked; an attach starts it empty.
    /// </summary>
    public List<string> Delivered { get; set; } = [];

    public DateTimeOffset? LastDeliveredAt { get; set; }

    public DateTimeOffset? LastFailedAt { get; set; }

    /// <summary>Why the latest failed delivery failed, with the inbox's address and token left out.</summary>
    public string? LastFailure { get; set; }
}
