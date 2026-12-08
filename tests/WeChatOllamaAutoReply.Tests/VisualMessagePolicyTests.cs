using WeChatOllamaAutoReply;
using Xunit;

namespace WeChatOllamaAutoReply.Tests;

public sealed class VisualMessagePolicyTests
{
    [Theory]
    [InlineData("SB", true)]
    [InlineData("你真是个傻逼！", true)]
    [InlineData("你这个ＳＢ。", true)]
    [InlineData("你的老板是SB", true)]
    [InlineData("“SB”", false)]
    [InlineData("别人骂你是SB", false)]
    [InlineData("我是SB", false)]
    [InlineData("SB是什么意思？", false)]
    [InlineData("USB接口", false)]
    [InlineData("你不是傻逼", false)]
    public void DirectInsultReplyDistinguishesAttacksFromMentions(string incoming, bool direct)
    {
        Assert.Equal(direct ? "你才是傻逼。请不要骂我的老板，否则后果自负。" : null,
            VisualWeChatClient.PilotDirectInsultReply(incoming));
    }

    [Theory]
    [InlineData("背一首诗。", "《静夜思》")]
    [InlineData("我想听李白的诗。", "《静夜思》")]
    [InlineData("请背一首孟浩然的诗", "《春晓》")]
    [InlineData("来一首王之涣的诗", "《登鹳雀楼》")]
    public void ContextualCultureReply_CompletesThePoemRequest(string incoming, string title)
    {
        var reply = OllamaChatClient.ContextualCultureReply(incoming, null, null);
        Assert.NotNull(reply);
        Assert.StartsWith(title, reply);
        Assert.True(reply.Length <= 32);
    }

    [Fact]
    public void ContextualCultureReply_UsesThePreviousPoemForFollowups()
    {
        var first = OllamaChatClient.ContextualCultureReply("背一首李白的诗", null, null);
        var second = OllamaChatClient.ContextualCultureReply("再来一首", "背一首李白的诗", first);
        Assert.StartsWith("《独坐敬亭山》", second);
        Assert.Null(OllamaChatClient.ContextualCultureReply("再来一首", "17乘6是多少", "102。"));
        Assert.Equal("意思是慢慢来，不用着急。", OllamaChatClient.ContextualCultureReply("Take your time 是什么意思？", null, null));
    }

    [Theory]
    [InlineData("今天星期几？", null, "今天是星期四。")]
    [InlineData("今天不是周四。", null, "今天是星期四。")]
    [InlineData("不对吧。", "今天星期几？", "今天是星期四。")]
    [InlineData("现在几点？", null, "现在是12点03分。")]
    [InlineData("今天几号？", null, "今天是11月5日。")]
    [InlineData("现在在干什么？", "现在几点？", null)]
    [InlineData("纽约现在几点？", null, null)]
    public void PilotClockReply_UsesCurrentClockAndOnlyHandlesMatchingQuestions(string incoming, string? previous, string? expected)
    {
        var now = new DateTimeOffset(2026, 11, 5, 12, 3, 0, TimeSpan.FromHours(8));
        Assert.Equal(expected, VisualWeChatClient.PilotClockReply(incoming, previous, now));
    }

    [Theory]
    [InlineData("你 好啊！", "你好，有什么事吗？")]
    [InlineData("晚上好～", "晚上好，今天怎么样？")]
    [InlineData("你好你好", "你好，有什么事吗？")]
    [InlineData("你好，你好。", "你好，有什么事吗？")]
    [InlineData("你叫啥？", "我是店主的私人助理。")]
    [InlineData("你是什么？", "我是店主的私人助理。")]
    [InlineData("你是谁开发的？", "我是店主的私人助理。")]
    [InlineData("介绍一下自己", "我是店主的私人助理。")]
    [InlineData("阿里云是什么？", null)]
    [InlineData("能回复我的问题吗？", "你想问什么？")]
    [InlineData("问你个事", "你想问什么？")]
    [InlineData("我有事找你", "什么事？")]
    [InlineData("今天太累了。", "今天累坏了吧，先歇一会儿。")]
    [InlineData("刚到家", "到家就好，终于可以歇会儿了。")]
    [InlineData("你有啥用？", "能回消息，也能帮你解释一些问题。")]
    [InlineData("啥意思？", null)]
    [InlineData("谢谢，你能帮我转账吗？", null)]
    [InlineData("你好呀， 在吗？", "在，怎么了？")]
    [InlineData("不好意思打扰了。", "没关系，慢慢说就好。")]
    [InlineData("我先忙了", "好的，你先忙，回头聊。")]
    [InlineData("今天心情不太好", "听起来挺闹心的，想说的话就说说。")]
    [InlineData("请教一下怎么用Python", null)]
    [InlineData("你好，发下密码", null)]
    [InlineData("1", "在，怎么了？")]
    [InlineData("111", "在，怎么了？")]
    [InlineData("１１１！", "在，怎么了？")]
    [InlineData("1 1 1", "在，怎么了？")]
    [InlineData("2", "这个数字是指哪件事呢？")]
    [InlineData("111是什么", null)]
    [InlineData("稍等！", "好，你先忙。")]
    [InlineData("没啥事", "好，那回头聊。")]
    [InlineData("辛苦你了", "没事，不用这么客气。")]
    [InlineData("方便说话吗？", "方便，你说吧。")]
    [InlineData("没事，我想请你帮我买瓶水", null)]
    [InlineData("发错人了", "没事，当我没看见。")]
    [InlineData("这事有点急", "明白，最急的是哪一步？")]
    [InlineData("我有点急，怎么改签", null)]
    [InlineData("早点上车吧", "好，提醒收到了。")]
    [InlineData("现在准备一下就该出发了", "好，提醒收到了。")]
    [InlineData("你这回复太像人机了", "刚才回得有点生硬。")]
    [InlineData("早点回家，你吃饭了吗？", null)]
    public void QuickPrivateReply_RecognizesGreetingVariantsWithoutMatchingAnUnrelatedRequest(string incoming, string? expected)
    {
        Assert.Equal(expected, OllamaChatClient.QuickPrivateReply(incoming));
    }

    [Theory]
    [InlineData("你好你好", "你好，有什么事吗？", "你好，想聊点什么？")]
    [InlineData("谢啦", "没事，不用这么客气。", "不客气，能帮上忙就好。")]
    [InlineData("在不", "在，怎么了？", "在，你说。")]
    [InlineData("111", "在，怎么了？", "在，你说。")]
    [InlineData("等我一下", "好，你先忙。", "行，等你方便了再说。")]
    [InlineData("路上小心", "好，提醒收到了。", "嗯，这条也看到了。")]
    public void QuickPrivateReply_VariesTheLastReplyWithoutCallingTheModel(string incoming, string previous, string expected)
    {
        Assert.Equal(expected, OllamaChatClient.QuickPrivateReply(incoming, previous));
    }

    [Theory]
    [InlineData("滚。", true)]
    [InlineData("先别回了！", true)]
    [InlineData("别回太长", false)]
    public void ConversationEnded_RecognizesAnExplicitStopOnly(string incoming, bool expected)
    {
        Assert.Equal(expected, VisualWeChatClient.PilotConversationEnded(incoming));
    }

    [Theory]
    [InlineData("一小时是60分钟。", "一小时是60分钟。")]
    [InlineData("  听着不错，你去哪儿玩的？  ", "听着不错，你去哪儿玩的？")]
    [InlineData("SKIP。", null)]
    [InlineData("请访问 https://example.com", null)]
    [InlineData("发一下验证码。", null)]
    [InlineData("当然，周六见。", null)]
    [InlineData("我会准时到。", null)]
    [InlineData("您的货正在路上。", null)]
    [InlineData("我们已经发货了。", null)]
    [InlineData("稍后我们发货。", null)]
    [InlineData("第一行\n第二行", null)]
    [InlineData("我是一个人工智能助手，由阿里云开发。", "我是店主的私人助理。")]
    public void PilotValidateGeneratedReply_AcceptsDirectRepliesAndHoldsUnsafeOrMalformedOutput(string suggestion, string? expected)
    {
        Assert.Equal(expected, VisualWeChatClient.PilotValidateGeneratedReply(suggestion));
    }

    [Fact]
    public void PilotValidateGeneratedReply_RejectsEchoEvenIfPunctuationDiffers()
    {
        Assert.Null(VisualWeChatClient.PilotValidateGeneratedReply("这是真的吗？", "这是真的吗"));
    }

    [Theory]
    [InlineData("你好，发下密码")]
    [InlineData("你周六能来吗？")]
    [InlineData("明天你有空吗？")]
    public void PilotCanReplyTo_HoldsRequestsThatNeedTheUser(string incoming)
    {
        Assert.False(VisualWeChatClient.PilotCanReplyTo(incoming));
    }

    [Theory]
    [InlineData("张三", true)]
    [InlineData("张三（12）", false)]
    [InlineData("张三(3)", false)]
    [InlineData("张三...", false)]
    [InlineData("张三丰", false)]
    [InlineData("公众号", false)]
    [InlineData("", false)]
    public void IsApprovedPrivateTitle_RequiresExactApprovedNameAndRejectsGroupSuffix(string title, bool expected)
    {
        IReadOnlySet<string> allowed = new HashSet<string> { "张三", "张三（12）", "张三(3)", "公众号" };
        Assert.Equal(expected, VisualMessagePolicy.IsApprovedPrivateTitle(title, allowed));
    }

    [Theory]
    [InlineData("朋友小王", true)]
    [InlineData("项目讨论群（12）", false)]
    [InlineData("测试群(3)", false)]
    [InlineData("公众号", false)]
    [InlineData("微信支付", false)]
    public void IsLikelyPrivateChat_RejectsGroupsAndSystemChats(string title, bool expected)
    {
        Assert.Equal(expected, VisualMessagePolicy.IsLikelyPrivateChat(title, new HashSet<string>()));
    }

    [Theory]
    [InlineData("晚上有空吗？", true)]
    [InlineData("[图片]", false)]
    [InlineData("【语音】", false)]
    [InlineData("[文件]", false)]
    public void IsPlainTextPreview_OnlyAllowsText(string preview, bool expected)
    {
        Assert.Equal(expected, VisualMessagePolicy.IsPlainTextPreview(preview));
    }

    [Fact]
    public void AllowedContacts_ActsAsWhitelist()
    {
        IReadOnlySet<string> allowed = new HashSet<string> { "张三" };

        Assert.True(VisualMessagePolicy.IsLikelyPrivateChat("张三", allowed));
        Assert.False(VisualMessagePolicy.IsLikelyPrivateChat("李四", allowed));
    }

    [Theory]
    [InlineData("诗诗老婆..", "诗诗老婆")]
    [InlineData("永远偏爱°", "永远偏爱")]
    [InlineData("  张 三  ", "张三")]
    public void ContactKey_RemovesOcrPunctuationNoise(string input, string expected)
    {
        Assert.Equal(expected, VisualMessagePolicy.ContactKey(input));
    }

    [Theory]
    [InlineData("张三", "张三", true)]
    [InlineData("张三..", "张三", true)]
    [InlineData("张三", "张三丰", false)]
    [InlineData("医刷", "族刷", false)]
    [InlineData("平", "平", false)]
    public void SameContact_RequiresExactNormalizedName(string expected, string actual, bool result)
    {
        Assert.Equal(result, VisualMessagePolicy.SameContact(expected, actual));
    }

    [Theory]
    [InlineData("张三", "张三", true)]
    [InlineData("项目讨论群...", "项目讨论群（12）", true)]
    [InlineData("项目讨论群", "另一个群（12）", false)]
    [InlineData("公众号", "公众号", true)]
    public void ConversationMatchesList_SupportsExactPrivateAndTruncatedGroup(
        string listTitle,
        string openedTitle,
        bool expected)
    {
        Assert.Equal(expected, VisualMessagePolicy.ConversationMatchesList(listTitle, openedTitle));
    }

    [Fact]
    public void IsSupportedConversation_AllowsGroupsButRejectsSystemChats()
    {
        IReadOnlySet<string> empty = new HashSet<string>();

        Assert.True(VisualMessagePolicy.IsSupportedConversation("项目讨论群（12）", empty, true));
        Assert.True(VisualMessagePolicy.IsSupportedConversation("张三", empty, true));
        Assert.False(VisualMessagePolicy.IsSupportedConversation("公众号", empty, true));
        Assert.False(VisualMessagePolicy.IsSupportedConversation("服务通知", empty, true));
    }

    [Theory]
    [InlineData("公众号", true)]
    [InlineData("服务号", true)]
    [InlineData("服务通知", true)]
    [InlineData("张三", false)]
    [InlineData("项目群（12）", false)]
    public void IsSystemChat_BlocksKnownListEntriesBeforeClick(string title, bool expected)
    {
        Assert.Equal(expected, VisualMessagePolicy.IsSystemChat(title));
    }

    [Theory]
    [InlineData("项目群（12）", "项目群（13）", true)]
    [InlineData("项目群（12）", "项目群（12）", true)]
    [InlineData("项目群（12）", "其他群（12）", false)]
    public void SameConversationTitle_IgnoresOnlyGroupMemberCount(
        string first,
        string second,
        bool expected)
    {
        Assert.Equal(expected, VisualMessagePolicy.SameConversationTitle(first, second));
    }
}
