using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WeChatOllamaAutoReply;

public sealed record OllamaMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

public sealed class OllamaChatClient(HttpClient httpClient, AppOptions options)
{
    private static readonly Regex ThinkBlock = new("<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    public async Task EnsureModelAvailableAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync("api/tags", cancellationToken);
        await EnsureSuccessAsync(response, "读取 Ollama 模型列表");
        var payload = await response.Content.ReadFromJsonAsync<TagsResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Ollama /api/tags 返回了空响应。");

        if (!payload.Models.Any(model => string.Equals(model.Name, options.Model, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"本地 Ollama 中没有模型 {options.Model}。请先运行：ollama pull {options.Model}");
        }
    }

    private const string KeepAlive = "30m";
    internal const string AssistantIntroduction = "我是店主的私人助理。";
    private static readonly Regex IdentityQuestion = new(
        @"^(?:请)?(?:介绍一下你自己|介绍一下自己|自我介绍|你是(?:谁|什么|哪位|什么助手|什么模型|哪个模型|什么AI)|你叫(?:啥|什么|什么名字|什么名称)|你是谁(?:开发|训练|制作|做)的|谁(?:开发|训练|制作|做)的你)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Greeting = new(
        @"^(?:(?:你|您)好[啊呀哇嘛哈]*|嗨|嘿|哈喽|哈啰|哈囉|早[啊呀]?|(?:早上|上午|中午|下午|晚上)好|hi|hey|hello)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex RepeatedGreeting = new(
        @"^(?:(?:你|您)好[啊呀哇嘛哈]*[，,、。.!！?？～~]*){2,}$", RegexOptions.Compiled);
    private static readonly Regex PersonalReminder = new(
        @"^(?:你)?(?:早点(?:坐车(?:回学校|回家)?|上车|出发|回学校|回家|休息|睡觉|睡)|(?:现在|一会儿?)?准备(?:准备|一下)?(?:就)?(?:该|要)?(?:走|出发)(?:了)?|路上(?:小心|慢点|注意安全)|到(?:家|学校)了?(?:说|告诉|发)(?:一声|一下|个消息))[吧啊哈呀哦]?$");
    private static readonly Regex ReplyToneComment = new(
        @"^(?:你这|你这个|这)(?:个)?(?:回复|回答|说话).*(?:机器人|人机|太机械|太生硬)");
    private static readonly Regex PoemRequest = new(
        @"^(?:请)?(?:给我|帮我)?(?:背|念|读|来|推荐|分享)(?:一下|一首|首)?(?<author>李白|孟浩然|王之涣)?的?(?:诗|古诗|唐诗)(?:吧|听听)?$");
    // Public-domain texts checked against Wikisource, including its common modern 静夜思 version.
    private static readonly (string Author, string Title, string Reply)[] ShortPoems =
    [
        ("李白", "静夜思", "《静夜思》床前明月光，疑是地上霜。举头望明月，低头思故乡。"),
        ("李白", "独坐敬亭山", "《独坐敬亭山》众鸟高飞尽，孤云独去闲。相看两不厌，只有敬亭山。"),
        ("孟浩然", "春晓", "《春晓》春眠不觉晓，处处闻啼鸟。夜来风雨声，花落知多少？"),
        ("王之涣", "登鹳雀楼", "《登鹳雀楼》白日依山尽，黄河入海流。欲穷千里目，更上一层楼。")
    ];

    internal static string? ContextualCultureReply(string text, string? previousIncoming, string? previousReply)
    {
        text = VisualMessagePolicy.Normalize(text).TrimEnd('?', '？', '。', '.', '!', '！');
        var request = PoemRequest.Match(text);
        var author = request.Groups["author"].Value;
        if (text is "我想听李白的诗" or "我想听李白的古诗") author = "李白";
        var previousPoem = ShortPoems.FirstOrDefault(poem => previousReply?.Contains(poem.Title, StringComparison.Ordinal) == true);
        var continuePoem = previousPoem.Title is not null && text is "再来一首" or "换一首" or "还有吗" or "再背一首";
        if (continuePoem && previousIncoming?.Contains(previousPoem.Author, StringComparison.Ordinal) == true)
        {
            author = previousPoem.Author;
        }
        if (request.Success || author.Length > 0 || continuePoem)
        {
            return ShortPoems.Where(poem => author.Length == 0 || poem.Author == author)
                .FirstOrDefault(poem => poem.Reply != previousReply).Reply;
        }

        if (previousPoem.Title is not null && text is "你喜欢哪一首" or "你更喜欢哪首" or "你最喜欢哪一首")
        {
            return "《静夜思》很耐读，几句就写尽了乡愁。";
        }
        return text.ToLowerInvariant() switch
        {
            "用英文鼓励我" or "说句鼓励人的英文" or "来句英文鼓励我" => "Take your time. 慢慢来，不必急。",
            "用英文说晚安" or "来句英文晚安" => "Sleep well. 愿你今晚睡得安稳。",
            "takeyourtime是什么意思" => "意思是慢慢来，不用着急。",
            _ => null
        };
    }

    internal static string? QuickPrivateReply(string text, string? previousReply = null)
    {
        text = text.Trim();
        var numericText = VisualMessagePolicy.Normalize(text).TrimEnd('?', '？', '。', '.', '!', '！', '~', '～');
        if (numericText.Length is >= 1 and <= 8 && numericText.All(character => character is '1' or '１'))
        {
            return ChooseQuickReply("在，怎么了？", "在，你说。", previousReply);
        }
        if (numericText.Length is >= 1 and <= 4 && numericText.All(char.IsAsciiDigit))
        {
            return "这个数字是指哪件事呢？";
        }

        text = VisualMessagePolicy.Normalize(text).TrimEnd('?', '？', '。', '.', '!', '！', '~', '～');
        if (PersonalReminder.IsMatch(text))
        {
            return ChooseQuickReply("好，提醒收到了。", "嗯，这条也看到了。", previousReply);
        }
        if (ReplyToneComment.IsMatch(text))
        {
            return previousReply is "好，提醒收到了。" or "嗯，这条也看到了。"
                ? "刚才回得太硬了，提醒收到了。" : "刚才回得有点生硬。";
        }
        if (IdentityQuestion.IsMatch(text))
        {
            return AssistantIntroduction;
        }
        if (RepeatedGreeting.IsMatch(text))
        {
            return ChooseQuickReply("你好，有什么事吗？", "你好，想聊点什么？", previousReply);
        }
        var greetingParts = text.Split([',', '，', '、'], 2, StringSplitOptions.TrimEntries);
        if (Greeting.IsMatch(greetingParts[0]))
        {
            if (greetingParts.Length == 1)
            {
                return text switch
                {
                    "早" or "早啊" or "早呀" or "早上好" => ChooseQuickReply("早上好，有什么事吗？", "早，今天怎么样？", previousReply),
                    "晚上好" => ChooseQuickReply("晚上好，今天怎么样？", "晚上好，想聊点什么？", previousReply),
                    _ => ChooseQuickReply("你好，有什么事吗？", "你好，想聊点什么？", previousReply)
                };
            }
            if (greetingParts[1] is "在吗" or "在不在" or "在不" or "在嘛" or "有人吗")
            {
                return ChooseQuickReply("在，怎么了？", "在，你说。", previousReply);
            }
        }

        var (first, alternate) = text switch
        {
            "在吗" or "在不在" or "在不" or "在嘛" or "有人吗" or "看得到吗" or "收到消息了吗" =>
                ("在，怎么了？", "在，你说。"),
            "你是机器人吗" or "你是本人吗" or "你是人工智能吗" or "你是AI吗" =>
                ("我是店主的私人助理，自动回消息的。", "这是店主的私人助理在回复。"),
            "你是我做的" or "不是你是我做的" or "你是我训练出来的" =>
                ("你配置了我的回复方式，我叫店主的私人助理。", "我的名字是店主的私人助理。"),
            "能回复我的问题吗" or "可以回答我的问题吗" or "问你个事" or "我想问个问题" or "能问你个问题吗" or "请教个问题" or "请教一下" or "咨询个问题" =>
                ("你想问什么？", "什么问题？"),
            "我有事找你" or "有事找你" or "找你有事" or "有点事想跟你说" =>
                ("什么事？", "你说。"),
            "你能干什么" or "你能做什么" or "你会什么" or "你有啥用" =>
                ("能回消息，也能帮你解释一些问题。", "可以聊几句，也能回答常识问题。"),
            "在干啥" or "你在干啥" or "在干嘛" or "你在干嘛" or "在做什么" or "你在做什么" =>
                ("有什么事吗？你请说。", "有什么想聊的吗？"),
            "现在在干什么" or "你现在在干什么" or "现在在做什么" or "你现在在做什么" =>
                ("我在帮忙看消息，有什么事吗？", "我在帮忙回消息，你请说。"),
            "我想你了" or "想你了" or "想你啦" =>
                ("那就聊会儿，今天过得怎么样？", "今天有什么想聊的？"),
            "你在忙吗" or "忙吗" or "现在方便吗" or "方便说话吗" =>
                ("方便，你说吧。", "我在看消息，你说。"),
            "没事" or "没啥事" or "没什么事" or "就问问" or "随便问问" =>
                ("好，那回头聊。", "好，有事再说。"),
            "等一下" or "稍等" or "等我一下" or "我一会儿说" or "等会儿跟你说" =>
                ("好，你先忙。", "行，等你方便了再说。"),
            "不用急" or "不着急" or "慢慢来" =>
                ("好，慢慢说。", "行，你方便了再说。"),
            "我说错了" or "刚才说错了" or "我发错了" or "发错人了" =>
                ("没事，当我没看见。", "好，那条就先放一边。"),
            "我有点着急" or "我有点急" or "这事有点急" =>
                ("明白，最急的是哪一步？", "你说，先看最急的事。"),
            "哈哈" or "哈哈哈" or "哈哈哈哈" or "笑坏了" =>
                ("哈哈，被你带笑了。", "这句把我也逗笑了。"),
            "太好了" or "好消息" or "终于搞定了" =>
                ("真替你高兴。", "这事成了就好。"),
            "谢谢" or "谢谢你" or "谢啦" or "谢了" or "谢啦谢啦" or "多谢" or "谢谢啦" or "感谢" or "辛苦了" or "辛苦你了" or "麻烦你了" or "太感谢了" or "谢谢你的帮助" =>
                ("没事，不用这么客气。", "不客气，能帮上忙就好。"),
            "对不起" or "不好意思" or "抱歉" or "打扰了" or "打扰一下" or "不好意思打扰了" =>
                ("没关系，慢慢说就好。", "没关系，不用在意。"),
            "好的" or "好啊" or "好呀" or "行" or "可以" or "明白了" or "知道了" or "了解了" or "收到" or "ok" or "OK" =>
                ("明白了。", "那就好。"),
            "我到了" or "我到家了" or "到家了" or "刚到家" =>
                ("到家就好，终于可以歇会儿了。", "平安到家就好，先放松一下吧。"),
            "好累" or "太累了" or "我好累" or "今天好累" or "今天太累了" or "今天辛苦了一天" or "忙了一天" =>
                ("今天累坏了吧，先歇一会儿。", "忙了一天真不容易，缓口气吧。"),
            "好开心" or "今天好开心" or "我好开心" or "我太开心了" or "今天心情不错" =>
                ("听着就开心，是什么好事？", "今天的好心情得留住。"),
            "有点烦" or "好烦啊" or "我不太开心" or "今天心情不好" or "今天心情不太好" =>
                ("听起来挺闹心的，想说的话就说说。", "先缓一缓，愿意的话慢慢说。"),
            "我考过了" or "考试过了" or "我成功了" or "终于做到了" =>
                ("总算等到这个好消息了，替你高兴。", "真替你开心，这下能松口气了。"),
            "我先忙了" or "先去忙了" or "我去忙了" or "先不聊了" =>
                ("好的，你先忙，回头聊。", "好，忙完有空再聊。"),
            "吃饭去了" or "我去吃饭了" or "先吃饭了" =>
                ("好，好好吃饭，回头聊。", "好，慢慢吃，吃完再聊。"),
            "晚安" or "晚安啦" or "我先睡了" or "我要睡了" or "睡觉了" =>
                ("晚安，今天辛苦了，好好睡一觉。", "早点休息，祝你做个好梦。"),
            "拜拜" or "拜拜啦" or "再见" or "回头聊" or "下次聊" =>
                ("好的，回头聊。", "好，下次再聊。"),
            _ => ((string?)null, (string?)null)
        };
        return ChooseQuickReply(first, alternate, previousReply);
    }

    private static string? ChooseQuickReply(string? first, string? alternate, string? previousReply) =>
        first == previousReply ? alternate : first;

    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "api/chat", new { model = options.Model, messages = Array.Empty<OllamaMessage>(), stream = false, keep_alive = KeepAlive },
            cancellationToken);
        await EnsureSuccessAsync(response, "预加载 Ollama 模型");
    }

    public async Task<string> ReplyAsync(IReadOnlyList<OllamaMessage> messages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (messages.Count == 2 && messages[0].Role == "system" && messages[1].Role == "user" &&
            QuickPrivateReply(messages[1].Content) is { } quickReply)
        {
            return quickReply;
        }

        var request = new ChatRequest(
            options.Model,
            messages,
            Stream: false,
            Think: false,
            KeepAlive,
            new ChatOptions(Temperature: 0.25, NumPredict: 96));

        Exception? lastError = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var response = await httpClient.PostAsJsonAsync("api/chat", request, cancellationToken);
                await EnsureSuccessAsync(response, "调用 Ollama 对话接口");
                var payload = await response.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken: cancellationToken)
                    ?? throw new InvalidOperationException("Ollama /api/chat 返回了空响应。");
                var reply = CleanReply(payload.Message?.Content);
                if (reply.Length == 0)
                {
                    throw new InvalidOperationException("Ollama 没有生成可发送的回复。");
                }

                return reply;
            }
            catch (Exception ex) when (attempt < 2 && ex is HttpRequestException or TaskCanceledException)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken);
            }
        }

        throw new InvalidOperationException("Ollama 调用失败。", lastError);
    }

    private string CleanReply(string? content)
    {
        var reply = ThinkBlock.Replace(content ?? string.Empty, string.Empty).Trim();
        if (reply.Length > options.MaxReplyCharacters)
        {
            reply = reply[..options.MaxReplyCharacters].TrimEnd() + "…";
        }

        return reply;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = response.StatusCode switch
        {
            HttpStatusCode.NotFound => "接口或模型不存在",
            HttpStatusCode.ServiceUnavailable => "Ollama 服务不可用",
            _ => "HTTP 请求失败"
        };
        await response.Content.LoadIntoBufferAsync();
        throw new HttpRequestException($"{operation}失败：{(int)response.StatusCode} {detail}。", null, response.StatusCode);
    }

    private sealed record TagsResponse([property: JsonPropertyName("models")] IReadOnlyList<ModelInfo> Models);
    private sealed record ModelInfo([property: JsonPropertyName("name")] string Name);
    private sealed record ChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<OllamaMessage> Messages,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("think")] bool Think,
        [property: JsonPropertyName("keep_alive")] string KeepAlive,
        [property: JsonPropertyName("options")] ChatOptions Options);
    private sealed record ChatOptions(
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("num_predict")] int NumPredict);
    private sealed record ChatResponse([property: JsonPropertyName("message")] OllamaMessage? Message);
}
