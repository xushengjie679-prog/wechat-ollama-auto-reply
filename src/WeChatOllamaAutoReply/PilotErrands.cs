using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WeChatOllamaAutoReply;

internal sealed record PilotErrandReply(string Reply, string? Note = null, bool Append = false,
    bool Cancel = false, string? Subject = null, bool CancelAll = false);
internal sealed record PilotErrandNote(string Id, DateTimeOffset Received, string Contact, string Content, string? RequestId = null);
internal sealed record PilotErrandCancellation(string Id, DateTimeOffset Received, string Contact, string[] RequestIds, string? Subject = null, bool All = false);

internal static class PilotErrands
{
    internal const string RecordedReply = "稍后我会转达店主，等他确认。";
    internal const string AddedReply = "补充要求记下了，稍后一起转达。";
    internal const string NotesFileName = "wechat-pending-requests.jsonl";

    // This route only collects a request. It never agrees to make a purchase or pay.
    internal static PilotErrandReply? ReplyTo(string incoming, string? previousIncoming, string? previousReply)
    {
        if (!VisualWeChatClient.PilotCanReplyTo(incoming)) return null;
        var text = VisualMessagePolicy.Normalize(incoming).TrimEnd('?', '？', '。', '.', '!', '！');
        if (Regex.IsMatch(text, @"药|香烟|烟草|酒|股票|基金|彩票|赌博|枪|毒品|付款|支付|借款|贷款")) return null;

        if (IsCancellation(text))
            return new("", Cancel: true, Subject: CancellationSubject(text), CancelAll: Regex.IsMatch(text, "全部|都取消|都不用|全取消"));

        var request = Regex.Match(text, @"^(?:那|请|麻烦)?(?:你|您)?(?:稍后|过会儿?|一会儿?|等会儿?|待会儿?|回头|顺便|顺路)?(?:能不能|能|可以)?(?:帮我|给我|替我|帮忙|帮|给|替)?(?:再|顺便)?(?<verb>买|带|拿|取|送)(?<item>.+?)(?:好吗|行吗|可以吗|吧|呗|吗)?$");
        if (request.Success)
        {
            var verb = request.Groups["verb"].Value;
            var item = request.Groups["item"].Value;
            // Questions about shopping/knowledge belong to the normal conversation route.
            if (Regex.IsMatch(item, @"怎么买|在哪里买|哪里买|怎么|为什么|是什么|多少钱|哪个|哪种|推荐|意思|什么叫")) return null;
            if (Regex.IsMatch(item, @"^(?:一下|点|个|一个|些|一些)?(?:东西|什么|点东西|个东西|一个东西)$"))
                return new(verb == "买" ? "买什么？" : "要带什么？");
            if (Regex.IsMatch(item, @"^(?:个|一句|句|一下)?话$")) return new("想带什么话？");
            return new(RecordedReply, incoming);
        }

        if (Regex.IsMatch(text, @"^(?:请|麻烦)?(?:你)?(?:帮我|替我)(?:跟|和)?店主(?:说|讲)(?:一下|一声)?$"))
            return new("想让我转告什么？");

        if (previousReply is "买什么？" or "要带什么？" or "想带什么话？" or "想让我转告什么？")
        {
            // A greeting or unrelated question must not become an errand just because it follows one.
            if (OllamaChatClient.QuickPrivateReply(incoming) is not null || Regex.IsMatch(text, @"[?？]|为什么|怎么|什么|几点|几号|星期|天气")) return null;
            return new(RecordedReply, $"{previousIncoming} → {incoming}");
        }

        if (previousReply is RecordedReply or AddedReply)
        {
            if (text is "没了" or "没有了" or "没有" or "就这些" or "就这个" or "没别的了")
                return new("好，先把这些转达店主。");
            if (Regex.IsMatch(text, @"^(?:要|不要|别|不加|少|多|常温|冰的|热的|无糖|有糖|矿泉水|纯净水|顺便|另外|再|还有|跟他说|告诉他|让他|记得)"))
                return new(AddedReply, $"补充要求（接上文：{previousIncoming}）：{incoming}", Append: true);
        }
        return null;
    }

    internal static string NoteId(string contact, string incoming, string? previousIncoming) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{contact}\n{previousIncoming}\n{incoming}")));

    private static bool IsCancellation(string text)
    {
        if (Regex.IsMatch(text, @"^(?:不要|别)(?:买)?(?:冰的|热的|含糖的|有糖的)(?:了)?$")) return false;
        return text is "不用了" or "不要了" or "不需要了" or "取消" or "取消了" or "算了" or "算了吧" ||
            Regex.IsMatch(text, @"^(?:请|那|帮我)?(?:取消|撤销|作废)|(?:取消|撤销|作废)(?:这|那|全部|所有|待转达|代买|订单|记录|了|吧|$)|(?:不用|不需要|不要|别)(?:你|您|他|她|我|再|帮我|给我|替我|帮|给|替|给他|给她)*(?:买|带|拿|取|送|卖|转达|提醒)|(?:不|先不)(?:买|带|拿|取|送|卖)了|不让(?:我|你|他|她)(?:再|给他|给她|给你)?(?:买|带|拿|取|送|卖)|(?:不要了|不需要了)$|^(?:我)?(?:不要|不需要).+了$|^(?:不是|不必)(?:给我|帮我|替我)(?:买|带|送)了$");
    }

    private static string? CancellationSubject(string text)
    {
        var prefix = Regex.Match(text, @"^(?<item>.+?)(?:不用|不需要|不买了|不带了|不要了|取消了)");
        var objectMatch = Regex.Match(text, @"(?:不想要|不要|不需要)(?<item>[^，,。]+?)(?:了|啦)(?:[，,。]|$)");
        var cancelledObject = Regex.Match(text, @"^(?:请|那|帮我)?(?:取消|撤销|作废)(?<item>.*?)(?:了|吧)?$");
        var suffix = Regex.Match(text, @"(?:不用|不需要|不要|别)(?:你|我|再|帮我|给我|替我|帮|给|替)*(?:买|带|拿|取|送)(?<item>.+?)(?:了|啦|吧)?$");
        var item = objectMatch.Success ? objectMatch.Groups["item"].Value : cancelledObject.Success ? cancelledObject.Groups["item"].Value : prefix.Success ? prefix.Groups["item"].Value : suffix.Success ? suffix.Groups["item"].Value : "";
        item = Regex.Replace(item, @"^(?:那|这)(?:个|瓶|杯)?|[\s，,。！!？?]", "");
        item = Regex.Replace(item, @"^(?:帮我|给我|替我)?(?:代买|买|带|拿|取|送)", "");
        return item is "" or "那" or "这" or "现在" or "暂时" or "先" or "算了" or "全" or "全部" or "都" or "东西" or "这个东西" or "那个东西" or "这件事" or "那件事" or "了" ? null : item;
    }

    internal static void Record(string path, string id, string contact, string content, DateTimeOffset now, bool append = false, bool once = false)
        => EditJournal(() => { RecordCore(path, id, contact, content, now, append, once); return true; });

    private static void RecordCore(string path, string id, string contact, string content, DateTimeOffset now, bool append, bool once)
    {
        if (once && ReadLines<PilotErrandNote>(path).Any(note => note.Id == id)) return;
        var notes = Read(path);
        if (notes.Any(note => note.Id == id && now - note.Received < TimeSpan.FromMinutes(10))) return;
        var latest = append ? notes.LastOrDefault(note => note.Contact == contact) : null;
        var group = latest is not null && now - latest.Received < TimeSpan.FromMinutes(10)
            ? latest.RequestId ?? latest.Id : id + "-" + now.UtcTicks;
        Append(path, new PilotErrandNote(id, now, contact, content, group));
    }

    internal static int Cancel(string path, string id, string contact, string? subject, bool all, DateTimeOffset now)
        => EditJournal(() => CancelCore(path, id, contact, subject, all, now));

    private static int CancelCore(string path, string id, string contact, string? subject, bool all, DateTimeOffset now)
    {
        var journalPath = Path.ChangeExtension(path, ".cancelled.jsonl");
        var journal = ReadLines<PilotErrandCancellation>(journalPath);
        var prior = journal.LastOrDefault(item => item.Id == id && item.Contact == contact && now - item.Received < TimeSpan.FromMinutes(10));
        if (prior is not null) return prior.RequestIds.Length;
        var groups = Read(path).Where(note => note.Contact == contact)
            .GroupBy(note => note.RequestId ?? note.Id).ToArray();
        if (!string.IsNullOrWhiteSpace(subject))
        {
            groups = groups.Where(group => group.Any(note => MatchesSubject(note.Content, subject))).ToArray();
        }
        if (!all) groups = groups.TakeLast(1).ToArray();
        var lastSameCancellation = journal.LastOrDefault(item => item.Contact == contact && item.Subject == subject && item.All == all && now - item.Received < TimeSpan.FromMinutes(10));
        if (lastSameCancellation is not null && groups.All(group => group.Max(note => note.Received) <= lastSameCancellation.Received))
            return lastSameCancellation.RequestIds.Length;
        if (groups.Length == 0) return 0;
        Append(journalPath, new PilotErrandCancellation(id, now, contact, groups.Select(group => group.Key).ToArray(), subject, all));
        return groups.Length;
    }

    private static bool MatchesSubject(string content, string subject)
    {
        var key = VisualMessagePolicy.ContactKey(subject);
        var text = Regex.Replace(content, @"\s+", "");
        // "水" must not cancel "水果" or "水杯", and "笔" must not cancel "笔记本".
        return key.Length > 0 && Regex.IsMatch(text, Regex.Escape(key) + @"(?=$|[，,。！!？?；;：:]|不要|不加|常温|给|吧|了|的|就)");
    }

    private static void Append<T>(string path, T entry)
    {
        var line = JsonSerializer.Serialize(entry);
        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(file, new UTF8Encoding(false));
        writer.WriteLine(line);
        writer.Flush();
        file.Flush(true);
    }

    internal static IReadOnlyList<PilotErrandNote> Read(string path)
    {
        var cancelled = ReadLines<PilotErrandCancellation>(Path.ChangeExtension(path, ".cancelled.jsonl"))
            .SelectMany(item => item.RequestIds).ToHashSet(StringComparer.Ordinal);
        return ReadLines<PilotErrandNote>(path).Where(note => !cancelled.Contains(note.RequestId ?? note.Id)).ToArray();
    }

    internal static bool Dismiss(string path, string contact, string requestId, string latestNoteId, DateTimeOffset now) =>
        EditJournal(() =>
        {
            var latest = Read(path).LastOrDefault(note => note.Contact == contact && (note.RequestId ?? note.Id) == requestId);
            if (latest?.Id != latestNoteId) return false;
            Append(Path.ChangeExtension(path, ".cancelled.jsonl"),
                new PilotErrandCancellation(Guid.NewGuid().ToString("N"), now, contact, [requestId]));
            return true;
        });

    private static T EditJournal<T>(Func<T> edit)
    {
        using var mutex = new Mutex(false, @"Local\XuAssistantErrands");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("待转达正在更新，请稍后重试。");
        }
        catch (AbandonedMutexException) { }
        try { return edit(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static IReadOnlyList<T> ReadLines<T>(string path)
    {
        if (!File.Exists(path)) return [];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file, Encoding.UTF8);
        var notes = new List<T>();
        while (reader.ReadLine() is { } line)
        {
            // A panel read may catch an append in progress. A later refresh reads the complete line.
            try { if (JsonSerializer.Deserialize<T>(line) is { } note) notes.Add(note); }
            catch (JsonException) { }
        }
        return notes;
    }
}
