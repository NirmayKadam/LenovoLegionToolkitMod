namespace LenovoLegionToolkit.Lib.Utils;

/// <summary>
/// For loops that run many times a second: an error that keeps coming back is logged once, and again only when it
/// changes or after the loop has run without it.
/// </summary>
public sealed class RepeatedErrorFilter
{
    private string? _last;

    /// <summary>True the first time <paramref name="message"/> comes up in a row; false while it repeats.</summary>
    public bool ShouldLog(string message)
    {
        if (message == _last)
            return false;

        _last = message;
        return true;
    }

    /// <summary>The loop ran without an error: the next one is logged even if it is the same as before.</summary>
    public void Reset() => _last = null;
}
