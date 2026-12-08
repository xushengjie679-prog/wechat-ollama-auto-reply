namespace WeChatOllamaAutoReply;

internal sealed class PilotNavigationState
{
    private ulong? _settledList;
    private DateTimeOffset _nextAttempt;
    private enum SweepPhase { Idle, FindTop, ScanDown, ReturnToTop }
    private SweepPhase _sweepPhase;
    private DateTimeOffset _nextSweep;
    private (ulong Unread, string? HiddenContact)? _lastSearchSignal;
    private int _scrollsInPhase;
    private string? _hiddenTarget;
    private bool _scrolledDown;

    internal bool IsReturningToTop => _sweepPhase == SweepPhase.ReturnToTop;

    internal void ObserveSearchSignal(ulong unread, string? hiddenContact, bool hasVisibleUnread, string? visibleContact = null)
    {
        var signal = (unread, hiddenContact);
        var previous = _lastSearchSignal;
        _lastSearchSignal = signal;
        if (_sweepPhase != SweepPhase.Idle &&
            (hasVisibleUnread || _hiddenTarget is not null && _hiddenTarget == visibleContact))
        {
            if (!IsReturningToTop) SetSweepPhase(_scrolledDown ? SweepPhase.ReturnToTop : SweepPhase.Idle);
            return;
        }
        if (!hasVisibleUnread && _sweepPhase == SweepPhase.Idle &&
            ((hiddenContact is not null && hiddenContact != previous?.HiddenContact) ||
             (unread != 0 && unread != previous?.Unread)))
        {
            _hiddenTarget = hiddenContact;
            _scrolledDown = false;
            SetSweepPhase(SweepPhase.FindTop);
        }
    }

    internal int SweepStep(DateTimeOffset now, bool canScroll)
    {
        if (!canScroll || now < _nextSweep || _sweepPhase == SweepPhase.Idle) return 0;
        _nextSweep = now.AddMilliseconds(500);
        return _sweepPhase == SweepPhase.ScanDown ? -1 : 120;
    }

    internal void ObserveSweep(ulong before, ulong after)
    {
        _scrollsInPhase++;
        if (before != after && _scrollsInPhase < 14) return;
        SetSweepPhase(_sweepPhase switch
        {
            SweepPhase.FindTop => before == after ? SweepPhase.ScanDown : SweepPhase.Idle,
            SweepPhase.ScanDown => SweepPhase.ReturnToTop,
            _ => SweepPhase.Idle
        });
    }

    internal void RecordSweepScroll(int step)
    {
        if (step < 0) _scrolledDown = true;
    }

    private void SetSweepPhase(SweepPhase phase)
    {
        _sweepPhase = phase;
        _scrollsInPhase = 0;
        if (phase == SweepPhase.Idle) _hiddenTarget = null;
    }

    internal bool BeginListRepair(ulong listSignature, DateTimeOffset now, bool idle, bool hasDraft, bool enabled)
    {
        if (!enabled || !idle || hasDraft || _settledList == listSignature || now < _nextAttempt) return false;
        _nextAttempt = now.AddSeconds(1);
        return true;
    }

    internal void SettleList(ulong signature) => _settledList = signature;
    internal void ObserveScroll(ulong before, ulong after)
    {
        // WeChat can clamp a large wheel delta to one page. Movement is not proof of reaching the top.
        if (before == after) SettleList(after);
    }
    internal void Reset()
    {
        _settledList = null;
        _nextAttempt = default;
        SetSweepPhase(SweepPhase.Idle);
        _scrolledDown = false;
        _lastSearchSignal = null;
        _nextSweep = default;
    }
}
