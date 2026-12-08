using System.Collections.Concurrent;
using System.Diagnostics;

namespace WeChatOllamaAutoReply;

public sealed class VisualAutoReplyService(
    VisualWeChatClient wechat,
    OllamaChatClient ollama,
    AppOptions options,
    CancellationToken applicationToken)
{
    private readonly ConcurrentDictionary<string, List<MessageSnapshot>> _history = new(StringComparer.OrdinalIgnoreCase);
    private readonly DuplicateGuard _duplicates = new(TimeSpan.FromMinutes(10));

    public async Task RunAsync()
    {
        if (!options.DryRun && options.AllowedContacts.Count == 0)
        {
            throw new InvalidOperationException(
                "草稿模式要求填写已核对的私聊名单 AICHAT_ALLOWED_CONTACTS。");
        }

        var baseline = await wechat.DetectUnreadSessionsAsync(applicationToken);
        var gate = new UnreadClickGate();
        gate.Initialize(baseline, locked: true);
        var consecutiveDetectionFailures = 0;
        var failureLimit = Math.Max(3, (int)Math.Ceiling(9000d / options.PollIntervalMilliseconds));
        Console.WriteLine($"已建立未读红点基线（{baseline.Count} 项）；启动前已有红点不会被点击。");

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.PollIntervalMilliseconds));
        var modelActivity = Stopwatch.StartNew();
        while (await timer.WaitForNextTickAsync(applicationToken))
        {
            IReadOnlyList<UnreadSession> current;
            try
            {
                current = await wechat.DetectUnreadSessionsAsync(applicationToken);
            }
            catch (Exception ex)
            {
                consecutiveDetectionFailures++;
                if (consecutiveDetectionFailures == 1)
                {
                    Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] 微信视觉检测暂不可用：{ex.Message}");
                }
                if (consecutiveDetectionFailures >= failureLimit)
                {
                    Console.Error.WriteLine("连续检测失败，服务已安全停止；请修复窗口状态后手动重启。");
                    return;
                }

                continue;
            }

            consecutiveDetectionFailures = 0;
            var ready = gate.Observe(current);

            foreach (var session in ready)
            {
                if (options.DryRun)
                {
                    Console.WriteLine(
                        $"[{DateTime.Now:HH:mm:ss}] [dry-run] 稳定检测到新红点：" +
                        $"联系人={session.Contact}，行={session.RowY}；零点击、零发送。");
                    continue;
                }

                await ProcessAsync(session);
            }

            if (!options.DryRun && modelActivity.Elapsed >= TimeSpan.FromMinutes(20))
            {
                await ollama.WarmUpAsync(applicationToken);
                modelActivity.Restart();
            }
        }
    }

    public async Task PreviewPendingAsync()
    {
        var visible = await wechat.DetectUnreadSessionsAsync(applicationToken);
        var candidates = visible.Where(session =>
            VisualMessagePolicy.IsApprovedPrivateTitle(session.Contact, options.AllowedContacts)).ToArray();
        if (candidates.Length != 1)
        {
            throw new InvalidOperationException($"可见会话中没有唯一匹配的目标未读标记（识别到 {candidates.Length} 项）。");
        }

        if (!VisualMessagePolicy.IsPlainTextPreview(candidates[0].Preview))
        {
            throw new InvalidOperationException("检测到了目标未读标记，但消息预览无法可靠识别为文字。");
        }

        await ProcessAsync(candidates[0]);
    }

    private async Task ProcessAsync(UnreadSession session)
    {
        if (session.IsMuted)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 已忽略免打扰会话：{session.Contact}");
            return;
        }

        if (VisualMessagePolicy.IsSystemChat(session.Contact))
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 已忽略系统会话：{session.Contact}");
            return;
        }

        if (!VisualMessagePolicy.IsApprovedPrivateTitle(session.Contact, options.AllowedContacts))
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 已忽略白名单外联系人：{session.Contact}");
            return;
        }

        if (!VisualMessagePolicy.IsPlainTextPreview(session.Preview))
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 已忽略 {session.Contact} 的非文字预览。");
            return;
        }

        var snapshot = new MessageSnapshot(session.Contact, session.Preview, true, DateTime.Now);
        if (!_duplicates.TryAccept(session.Contact, [snapshot], DateTimeOffset.Now))
        {
            return;
        }

        try
        {
            var timing = Stopwatch.StartNew();
            var title = await wechat.OpenAndReadTitleAsync(session, applicationToken);
            var titleVerifiedAt = timing.Elapsed.TotalMilliseconds;
            if (!VisualMessagePolicy.IsApprovedPrivateTitle(title, options.AllowedContacts))
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 已忽略不支持的会话：{title}");
                return;
            }

            if (!string.Equals(session.Contact.Trim(), title.Trim(), StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] 会话标题校验失败，未回复：列表={session.Contact}，标题={title}");
                return;
            }

            var history = _history.GetOrAdd(title, _ => []);
            IReadOnlyList<OllamaMessage> prompt;
            lock (history)
            {
                prompt = ConversationComposer.Build(options.SystemPrompt, history, [snapshot], options.MaxHistoryMessages);
            }

            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 收到 {title} 的文字消息，正在调用 {options.Model}…");
            var reply = await ollama.ReplyAsync(prompt, applicationToken);
            if (reply.Equals("SKIP", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            lock (history)
            {
                history.Add(snapshot);
                if (history.Count > options.MaxHistoryMessages * 2)
                {
                    history.RemoveRange(0, history.Count - options.MaxHistoryMessages);
                }
            }

            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {title} 的草稿（未发送）：{reply} " +
                              $"（打开及核对 {titleVerifiedAt:F0} ms，生成 {timing.Elapsed.TotalMilliseconds - titleVerifiedAt:F0} ms）");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] 本次消息处理失败，未发送回复：{ex.Message}");
        }
    }
}
