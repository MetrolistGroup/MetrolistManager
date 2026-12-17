namespace MetrolistManager.Core;

/// <summary>An expected failure whose message is shown to the user.</summary>
public class ManagerException : Exception
{
    public ManagerException(string message)
        : base(message)
    {
    }

    public ManagerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Wraps <paramref name="error"/> with a context prefix, like Go's <c>fmt.Errorf("%s: %w")</c>.</summary>
    public static ManagerException Wrap(string context, Exception error) =>
        new($"{context}: {error.Message}", error);

    /// <summary>Joins a primary failure with secondary cleanup failures, keeping every message.</summary>
    public static Exception Join(Exception primary, params Exception?[] others)
    {
        var extra = others.OfType<Exception>().ToArray();
        if (extra.Length == 0)
        {
            return primary;
        }
        var message = string.Join(Environment.NewLine, extra.Select(error => error.Message).Prepend(primary.Message));
        return new ManagerException(message, new AggregateException(extra.Prepend(primary)));
    }
}
