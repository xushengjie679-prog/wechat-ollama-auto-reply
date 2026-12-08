namespace WeChatOllamaAutoReply;

// Observation is not delivery. Transient UI/OCR/model failures leave the message pending.
internal sealed class PilotDeliveryState
{
    private readonly Dictionary<string, ulong> _completed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ulong Signature, DateTimeOffset Due)> _attempts = new(StringComparer.Ordinal);

    internal void Complete(string contact, ulong signature)
    {
        _completed[contact] = signature;
        _known.Add(contact);
        _attempts.Remove(contact);
    }

    internal void RememberPending(string contact) => _known.Add(contact);

    internal bool BeginAttempt(string contact, ulong signature, bool explicitlyPending, DateTimeOffset now)
    {
        if (_known.Add(contact) && !explicitlyPending)
        {
            Complete(contact, signature); // Do not replay old history on first opening a conversation.
            return false;
        }
        if (!explicitlyPending && _completed.TryGetValue(contact, out var completed) && completed == signature) return false;
        if (_attempts.TryGetValue(contact, out var attempt) && attempt.Signature == signature && now < attempt.Due) return false;
        _attempts[contact] = (signature, now.AddSeconds(1));
        return true;
    }
}
