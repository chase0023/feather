namespace Feather.Core;

/// <summary>An expected, user-facing failure. The message is safe to show in the UI.</summary>
public sealed class FeatherException : Exception
{
    public FeatherException(string message, string? hint = null, Exception? inner = null)
        : base(message, inner)
    {
        Hint = hint;
    }

    /// <summary>Optional actionable guidance shown under the message.</summary>
    public string? Hint { get; }
}
