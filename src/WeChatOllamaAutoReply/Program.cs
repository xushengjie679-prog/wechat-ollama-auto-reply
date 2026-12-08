using System.Diagnostics;

namespace WeChatOllamaAutoReply;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args.Contains("--pilot-control", StringComparer.Ordinal))
        {
            PilotControlPanel.Run();
            return 0;
        }
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        try
        {
            if (args is ["--queue-pilot-negotiation", var work, var orderPath])
            {
                var contacts = System.Text.Json.JsonSerializer.Deserialize<string[]>(
                    File.ReadAllText(Path.Combine(work, "wechat-approved-contacts.json"))) ?? [];
                var task = PilotNegotiation.Queue(Path.Combine(work, PilotNegotiation.FileName), orderPath, contacts);
                Console.WriteLine($"协商任务已排队：{task.Order.Contact} · {task.Order.Goal} · {task.Id}");
                return 0;
            }

            var ocrCheckOnly = args.Contains("--ocr-check", StringComparer.Ordinal);
            var pilot = args.Contains("--pilot-private", StringComparer.Ordinal);
            var pilotCheck = args.Contains("--pilot-check", StringComparer.Ordinal);
            var enrollCurrent = args.Contains("--pilot-enroll-current", StringComparer.Ordinal);
            var latencyCheck = args.Contains("--latency-check", StringComparer.Ordinal);
            var pendingDraft = args.Contains("--pending-draft", StringComparer.Ordinal);
            var verifyOpenTitle = args.Contains("--verify-open-title", StringComparer.Ordinal);
            var options = AppOptions.Load(args.Where(arg =>
                arg is not "--ocr-check" and not "--pending-draft" and not "--verify-open-title" and not "--latency-check" and not "--pilot-private" and not "--pilot-check" and not "--pilot-enroll-current").ToArray());
            if (verifyOpenTitle && (pendingDraft || options.AllowedContacts.Count != 1))
            {
                throw new InvalidOperationException("验证当前标题需要且只接受一个已核对的私聊名称。");
            }
            if (pendingDraft && (ocrCheckOnly || options.CheckOnly || options.DryRun || options.AllowedContacts.Count != 1))
            {
                throw new InvalidOperationException("单次未读草稿测试需要且只接受一个已核对的私聊名称。");
            }
            if (options.ShowHelp)
            {
                PrintHelp();
                return 0;
            }

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            if (!options.OllamaBaseUri.IsLoopback)
            {
                throw new InvalidOperationException("草稿模式仅连接本机模型。");
            }
            using var httpClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            {
                BaseAddress = options.OllamaBaseUri,
                Timeout = TimeSpan.FromSeconds(options.OllamaTimeoutSeconds)
            };
            var ollama = new OllamaChatClient(httpClient, options);

            if (!ocrCheckOnly && !verifyOpenTitle && !enrollCurrent && (!options.DryRun || latencyCheck || options.CheckOnly))
            {
                Console.WriteLine($"正在检查本地 Ollama 模型 {options.Model}…");
                await ollama.EnsureModelAvailableAsync(cancellation.Token);
                Console.WriteLine("Ollama 模型检查通过。");
            }

            if (latencyCheck)
            {
                var watch = Stopwatch.StartNew();
                await ollama.WarmUpAsync(cancellation.Token);
                Console.WriteLine($"本机模型预加载：{watch.Elapsed.TotalMilliseconds:F0} ms。");
                foreach (var sample in new[] { "2", "我听说下个月规则要改了。", "这次改动的原因我还不太清楚。" })
                {
                    watch.Restart();
                    var reply = await ollama.ReplyAsync(
                        [new("system", options.SystemPrompt), new("user", sample)], cancellation.Token);
                    Console.WriteLine($"模拟私聊草稿：{watch.Elapsed.TotalMilliseconds:F0} ms。{reply}");
                }
            }

            options.EnsureOcrModelsExist();
            Console.WriteLine("正在初始化本地 OCR 并连接可见微信窗口…");
            using var wechat = await VisualWeChatClient.CreateAsync(options, cancellation.Token);
            if (enrollCurrent)
            {
                Console.WriteLine(await wechat.EnrollCurrentPilotContactAsync(cancellation.Token));
                return 0;
            }
            if (pilot || pilotCheck)
            {
                if (!pilotCheck)
                {
                    await ollama.WarmUpAsync(cancellation.Token);
                }
                await wechat.RunPilotAsync(ollama, options, pilotCheck, cancellation.Token);
                return 0;
            }

            var windowProbe = wechat.ProbeWindow();
            Console.WriteLine(
                $"已探测微信窗口：截图位置=({windowProbe.CaptureBounds.Left},{windowProbe.CaptureBounds.Top})，" +
                $"截图大小={windowProbe.CaptureBounds.Width}x{windowProbe.CaptureBounds.Height}，" +
                $"输入位置=({windowProbe.InputBounds.Left},{windowProbe.InputBounds.Top})，" +
                $"输入大小={windowProbe.InputBounds.Width}x{windowProbe.InputBounds.Height}，" +
                $"会话栏={windowProbe.SessionLeft}..{windowProbe.SessionRight}；监测和点击前会重新探测。");

            if (latencyCheck)
            {
                var watch = Stopwatch.StartNew();
                var firstFrame = await wechat.DetectUnreadSessionsAsync(cancellation.Token);
                Console.WriteLine($"首帧未读扫描：{watch.Elapsed.TotalMilliseconds:F0} ms，候选 {firstFrame.Count} 项。");
                var total = 0d;
                for (var frameIndex = 0; frameIndex < 5; frameIndex++)
                {
                    watch.Restart();
                    await wechat.DetectUnreadSessionsAsync(cancellation.Token);
                    total += watch.Elapsed.TotalMilliseconds;
                }
                Console.WriteLine($"后续帧扫描平均 {total / 5:F0} ms。轮询间隔 {options.PollIntervalMilliseconds} ms。未发送。");
                return 0;
            }

            if (verifyOpenTitle)
            {
                var first = await wechat.ReadTitleAsync(cancellation.Token);
                await Task.Delay(300, cancellation.Token);
                var second = await wechat.ReadTitleAsync(cancellation.Token);
                var verified = VisualMessagePolicy.IsApprovedPrivateTitle(first, options.AllowedContacts) &&
                               string.Equals(first, second, StringComparison.Ordinal);
                Console.WriteLine(verified ? "当前私聊标题连续两次核对通过。" : "当前标题无法可靠核对。");
                return verified ? 0 : 1;
            }

            if (options.CheckOnly || ocrCheckOnly)
            {
                var check = await wechat.CheckAsync(cancellation.Token);
                var unread = await wechat.DetectUnreadSessionsAsync(cancellation.Token);
                var badgeText = check.BadgeCandidates.Count == 0
                    ? "无"
                    : string.Join(", ", check.BadgeCandidates.Select(point => $"({point.X},{point.Y})"));
                var mutedText = check.MutedBadgeCandidates.Count == 0
                    ? "无"
                    : string.Join(", ", check.MutedBadgeCandidates.Select(point => $"({point.X},{point.Y})"));
                Console.WriteLine(
                    $"自检完成：窗口 {check.WindowSize.Width}x{check.WindowSize.Height}，" +
                    $"OCR {check.TextBlockCount} 个文本块，红点候选 {badgeText}，" +
                    $"其中免打扰 {mutedText}，映射未读 {unread.Count} 项；未监听、未发送。");
                return 0;
            }

            if (!options.DryRun && options.AllowedContacts.Count == 0)
            {
                throw new InvalidOperationException(
                    "草稿模式要求填写已核对的私聊名单 AICHAT_ALLOWED_CONTACTS。");
            }

            if (!options.DryRun)
            {
                await ollama.WarmUpAsync(cancellation.Token);
            }

            var service = new VisualAutoReplyService(wechat, ollama, options, cancellation.Token);
            if (pendingDraft)
            {
                await service.PreviewPendingAsync();
                return 0;
            }

            Console.WriteLine(options.DryRun
                ? "未读检测已启动（dry-run：零点击、零发送）。按 Ctrl+C 停止。"
                : "指定私聊草稿模式已启动。按 Ctrl+C 停止。");

            try
            {
                await service.RunAsync();
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                Console.WriteLine("正在停止监听…");
            }

            return 0;
        }
        catch (Exception ex)
        {
            var debug = string.Equals(
                Environment.GetEnvironmentVariable("AICHAT_DEBUG"),
                "true",
                StringComparison.OrdinalIgnoreCase);
            Console.Error.WriteLine(debug ? ex.ToString() : $"启动失败：{ex.Message}");
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            微信 Ollama 自动回复

            用法：
              dotnet run --project src/WeChatOllamaAutoReply -- [--check] [--dry-run]

            参数：
              --check     只检查 Ollama、OCR 模型和微信窗口，不监听、不发送
              --ocr-check 只检查 OCR 和微信窗口，无需模型，不监听、不发送
              --dry-run   只验证新红点稳定性，零点击、零发送
              --latency-check 只测模型与未读扫描速度，不点击、不发送
              --verify-open-title 只读核对当前已打开私聊的标题
              --pending-draft 只为指定的一个私聊处理一条当前未读并生成草稿
              --help, -h  显示帮助

            配置请参阅 README.md 中的环境变量表。
            """);
    }
}
