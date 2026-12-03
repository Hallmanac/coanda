namespace Coanda.Daemon.Windows;

/// <summary>
/// The result the deliver-to-window step answered one dispatch with, kept in the node tenant so a dispatch
/// made again under the same id answers the same and delivers nothing a second time. The result holds
/// neither the inbox's address nor its token.
/// </summary>
public sealed class WindowDeliveryAnswer
{
    /// <summary>The dispatch id the step answered.</summary>
    public Guid Id { get; set; }

    public string Project { get; set; } = string.Empty;

    /// <summary>The result document, as JSON text.</summary>
    public string Result { get; set; } = string.Empty;
}
