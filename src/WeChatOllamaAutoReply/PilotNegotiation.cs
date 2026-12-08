using System.Text.Json;

namespace WeChatOllamaAutoReply;

internal sealed record PilotNegotiationRule(string Stage, string[] Matches, string? Reply, string? Next, string? Result);
internal sealed record PilotNegotiationOrder(string Contact, string Goal, string? Opening,
    bool CaptureAnswer, PilotNegotiationRule[] Rules, int Minutes = 60);
internal sealed record PilotNegotiationDecision(string? Reply, string? Next = null, string? Result = null);

internal sealed record PilotNegotiation(string Id, PilotNegotiationOrder Order, DateTimeOffset Deadline,
    string Phase, string Stage = "start", int Rounds = 0, ulong? LastFrame = null, string History = "")
{
    internal const string FileName = "wechat-negotiation.json";
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    internal static PilotNegotiation? Read(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<PilotNegotiation>(File.ReadAllText(path), Json) : null;

    internal static PilotNegotiation Queue(string path, string orderPath, IReadOnlyCollection<string> allowed)
    {
        var order = JsonSerializer.Deserialize<PilotNegotiationOrder>(File.ReadAllText(orderPath), Json)
            ?? throw new InvalidOperationException("协商指令为空。");
        if (!allowed.Contains(order.Contact, StringComparer.Ordinal) || !ShortText(order.Goal, 120) ||
            (order.Opening is not null && !ShortText(order.Opening, 36)) ||
            order.Minutes is < 1 or > 1440 || order.Rules is null || order.Rules.Length > 24 ||
            (!order.CaptureAnswer && order.Rules.Length == 0) ||
            (order.CaptureAnswer && order.Opening is null))
            throw new InvalidOperationException("协商指令需要已登记联系人、简短目标和可执行的话术或信息收集条件。");

        var stages = order.Rules.Where(rule => rule is not null).Select(rule => rule.Stage).ToHashSet(StringComparer.Ordinal);
        var matches = new HashSet<(string Stage, string Text)>();
        foreach (var rule in order.Rules)
        {
            if (rule is null || !ShortText(rule.Stage, 24) || rule.Matches is null || rule.Matches.Length is < 1 or > 12 ||
                (rule.Reply is not null && !ShortText(rule.Reply, 36)) ||
                (rule.Result is not null && !ShortText(rule.Result, 120)) ||
                ((rule.Result is null) == (rule.Next is null)) ||
                (rule.Next is not null && (!stages.Contains(rule.Next) || rule.Reply is null)) ||
                rule.Matches.Any(match => !ShortText(match, 42) || Key(match).Length == 0 || !matches.Add((rule.Stage, Key(match)))))
                throw new InvalidOperationException("协商规则需指定唯一匹配，以及下一轮或结束结果。");
        }
        if (order.Rules.Length > 0 && !stages.Contains("start"))
            throw new InvalidOperationException("协商规则缺少 start 阶段。");

        using var queueLock = new FileStream(path + ".queue.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Read(path) is { Phase: not "closed" })
            throw new InvalidOperationException("当前已有协商任务，请等该任务结束。");
        var task = new PilotNegotiation(Guid.NewGuid().ToString("N"), order,
            DateTimeOffset.Now.AddMinutes(order.Minutes), order.Opening is null ? "waiting" : "opening");
        task.Write(path);
        return task;
    }

    internal PilotNegotiationDecision Respond(string incoming, bool safeToCollect)
    {
        if (Rounds >= 8) return new(null, Result: "达到协商轮数上限，待你确认。");
        var rule = Order.Rules.FirstOrDefault(rule => rule.Stage == Stage &&
            rule.Matches.Any(match => Key(match) == Key(incoming)));
        if (rule is not null) return new(rule.Reply, rule.Next, rule.Result);
        if (Order.CaptureAnswer && safeToCollect)
            return new(null, Result: "已收集对方答复，待你处理。");
        return new(null, Result: "对方回复超出已设条件，待你确认。");
    }

    internal PilotNegotiation AddExchange(string? incoming, string? outgoing) => this with
    {
        History = History + (incoming is null ? "" : $"对方：{incoming}\n") +
                  (outgoing is null ? "" : $"助理：{outgoing}\n")
    };

    internal void Close(string path, string notesPath, string result)
    {
        PilotErrands.Record(notesPath, Id, Order.Contact,
            $"协商任务 · {Order.Goal}\n结果：{result}\n{History.TrimEnd()}",
            DateTimeOffset.Now, once: true);
        (this with { Phase = "closed" }).Write(path);
    }

    internal void Write(string path)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(stream, this, Json);
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool ShortText(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);

    private static string Key(string text) =>
        string.Concat(text.Where(character => !char.IsWhiteSpace(character))).TrimEnd('。', '.');
}
