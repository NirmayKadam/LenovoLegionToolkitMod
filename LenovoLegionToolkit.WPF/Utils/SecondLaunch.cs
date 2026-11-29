namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>
/// What starting Indra again does to the copy already running. It brings the window to the front. Started again while
/// the first copy was still starting (no window yet: autorun at sign-in, then a click on the icon), it used to shut the
/// first copy down; now the window opens once it's ready. The installer doesn't use this: it closes Indra through
/// Windows (the app's mutex and Restart Manager). UI thread only.
/// </summary>
internal sealed class SecondLaunch
{
    internal enum Response
    {
        BringToFront,
        ShowWhenReady,
        Ignore
    }

    private bool _pending;

    internal Response OnStartedAgain(bool windowExists, bool shuttingDown)
    {
        if (shuttingDown)
            return Response.Ignore;

        if (windowExists)
            return Response.BringToFront;

        _pending = true;
        return Response.ShowWhenReady;
    }

    /// <summary>True once if Indra was started again before its window existed; the window should then be shown.</summary>
    internal bool TakePending()
    {
        var pending = _pending;
        _pending = false;
        return pending;
    }
}
