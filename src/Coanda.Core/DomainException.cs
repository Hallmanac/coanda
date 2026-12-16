namespace Coanda.Core;

/// <summary>
/// A rule of the record was broken. The message quotes the rule so a caller can self-correct, and
/// <paramref name="innerException"/>, when there is one, is the exception that showed the rule broken.
/// </summary>
public sealed class DomainException(string message, Exception? innerException) : Exception(message, innerException)
{
    /// <summary>A rule of the record was broken, as <paramref name="message"/> quotes it, with no inner exception.</summary>
    public DomainException(string message)
        : this(message, null)
    {
    }
}
