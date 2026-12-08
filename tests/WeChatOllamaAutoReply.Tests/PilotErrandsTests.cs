using WeChatOllamaAutoReply;
using Xunit;

namespace WeChatOllamaAutoReply.Tests;

public sealed class PilotErrandsTests
{
    [Fact]
    public void BuyingDialogue_CollectsItemAndExtraRequirements()
    {
        var first = PilotErrands.ReplyTo("一会儿帮我买个东西", null, null)!;
        Assert.Equal("买什么？", first.Reply);
        Assert.Null(first.Note);
        var second = PilotErrands.ReplyTo("买瓶水", "一会儿帮我买个东西", first.Reply)!;
        Assert.Equal("稍后我会转达店主，等他确认。", second.Reply);
        Assert.Equal("买瓶水", second.Note);
        var third = PilotErrands.ReplyTo("不要冰的", "买瓶水", second.Reply)!;
        Assert.Equal(PilotErrands.AddedReply, third.Reply);
        Assert.Contains("买瓶水", third.Note);
        Assert.Contains("不要冰的", third.Note);
        var fourth = PilotErrands.ReplyTo("没有了", "不要冰的", third.Reply)!;
        Assert.Equal("好，先把这些转达店主。", fourth.Reply);
        Assert.Null(fourth.Note);
    }

    [Theory]
    [InlineData("你一会儿帮我买个东西", "买什么？", false)]
    [InlineData("帮我带个东西", "要带什么？", false)]
    [InlineData("帮我带句话", "想带什么话？", false)]
    [InlineData("买瓶水", PilotErrands.RecordedReply, true)]
    [InlineData("一会帮我买瓶水。", PilotErrands.RecordedReply, true)]
    [InlineData("帮我买一瓶水好吗", PilotErrands.RecordedReply, true)]
    [InlineData("稍后给我带瓶水", PilotErrands.RecordedReply, true)]
    [InlineData("一会给我买瓶水。", PilotErrands.RecordedReply, true)]
    [InlineData("一会给我带个米饭", PilotErrands.RecordedReply, true)]
    public void DirectRequests_AskOnlyWhenTheItemIsMissing(string incoming, string expected, bool shouldRecord)
    {
        var result = PilotErrands.ReplyTo(incoming, null, null)!;
        Assert.Equal(expected, result.Reply);
        Assert.Equal(shouldRecord, result.Note is not null);
    }

    [Theory]
    [InlineData("矿泉水", "买什么？")]
    [InlineData("明天记得带伞", "想带什么话？")]
    public void ReplyToQuestion_KeepsTheOriginalRequest(string incoming, string previousReply)
    {
        var result = PilotErrands.ReplyTo(incoming, "帮我带个东西", previousReply)!;
        Assert.Equal(PilotErrands.RecordedReply, result.Reply);
        Assert.Contains(incoming, result.Note);
        Assert.Contains("帮我带个东西", result.Note);
    }

    [Theory]
    [InlineData("你好")]
    [InlineData("几点了")]
    [InlineData("你周六能来吗")]
    [InlineData("帮我转账")]
    [InlineData("帮我买药")]
    [InlineData("买股票")]
    [InlineData("买哪个电脑好")]
    [InlineData("买水在哪里买")]
    public void UnrelatedOrSensitiveRequests_DoNotBecomeErrands(string incoming)
    {
        Assert.Null(PilotErrands.ReplyTo(incoming, "帮我买个东西", "买什么？"));
    }

    [Fact]
    public void Notes_PersistAcrossReadsAndDeduplicateAnImmediateRetry()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var now = DateTimeOffset.Now;
            var id = PilotErrands.NoteId("店主", "买瓶水", "帮我买个东西");
            PilotErrands.Record(path, id, "店主", "买瓶水", now);
            PilotErrands.Record(path, id, "店主", "买瓶水", now.AddSeconds(3));
            var saved = Assert.Single(PilotErrands.Read(path));
            Assert.Equal("店主", saved.Contact);
            Assert.Equal("买瓶水", saved.Content);
            PilotErrands.Record(path, id, "店主", "买瓶水", now.AddMinutes(11));
            Assert.Equal(2, PilotErrands.Read(path).Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Cancellation_RemovesTheRequestAndItsRequirementsButKeepsOtherRequestsAndContacts()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var now = DateTimeOffset.Now;
            PilotErrands.Record(path, "water", "店主", "买瓶水", now);
            PilotErrands.Record(path, "ice", "店主", "不要冰的", now.AddSeconds(1), true);
            PilotErrands.Record(path, "pen", "店主", "买一支笔", now.AddSeconds(2));
            PilotErrands.Record(path, "other-water", "别人", "买瓶水", now.AddSeconds(3));
            var action = PilotErrands.ReplyTo("算了，我不要水了，不用你给我买了。", null, null)!;
            Assert.True(action.Cancel);
            Assert.Equal("水", action.Subject);
            Assert.Equal(1, PilotErrands.Cancel(path, "cancel-water", "店主", action.Subject, false, now.AddSeconds(4)));
            var remaining = PilotErrands.Read(path);
            Assert.Equal(2, remaining.Count);
            Assert.Contains(remaining, note => note.Id == "pen");
            Assert.Contains(remaining, note => note.Contact == "别人");
            Assert.Equal(1, PilotErrands.Cancel(path, "cancel-water", "店主", action.Subject, false, now.AddSeconds(5)));
            Assert.Equal(2, PilotErrands.Read(path).Count);
        }
        finally { File.Delete(path); File.Delete(Path.ChangeExtension(path, ".cancelled.jsonl")); }
    }

    [Theory]
    [InlineData("不用我买了")]
    [InlineData("不用你给我买了")]
    [InlineData("水不用买了")]
    [InlineData("不要水了")]
    [InlineData("不是给我买了。")]
    [InlineData("那个人不让我给他买了")]
    [InlineData("取消")]
    [InlineData("不用了")]
    public void CancellationVariants_EnterThePersistentCancellationRoute(string text)
    {
        Assert.True(PilotErrands.ReplyTo(text, null, null)!.Cancel);
    }

    [Fact]
    public void DismissRemovesOnlyTheSelectedRequestAndChecksForNewDetails()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var now = DateTimeOffset.Now;
            PilotErrands.Record(path, "water", "客户甲", "带瓶水", now);
            var first = Assert.Single(PilotErrands.Read(path));
            PilotErrands.Record(path, "cold", "客户甲", "要冰的", now, append: true);
            PilotErrands.Record(path, "pen", "客户乙", "带支笔", now);
            Assert.False(PilotErrands.Dismiss(path, "客户甲", first.RequestId!, first.Id, now));
            Assert.True(PilotErrands.Dismiss(path, "客户甲", first.RequestId!, "cold", now));
            Assert.Equal("客户乙", Assert.Single(PilotErrands.Read(path)).Contact);
        }
        finally { File.Delete(path); File.Delete(Path.ChangeExtension(path, ".cancelled.jsonl")); }
    }

    [Theory]
    [InlineData("不要冰的")]
    [InlineData("不要买冰的")]
    [InlineData("没有了")]
    public void RequirementsAndNoMoreExtras_DoNotCancelThePurchase(string text)
    {
        Assert.False(PilotErrands.ReplyTo(text, "买瓶水", PilotErrands.RecordedReply)!.Cancel);
    }

    [Theory]
    [InlineData("好的，稍后给你带瓶水。")]
    [InlineData("好的，一会给你带一瓶。")]
    [InlineData("好的，我去买。")]
    [InlineData("店主会帮你买。")]
    [InlineData("已经下单了。")]
    public void GeneratedPhysicalPromises_AreRejected(string text)
    {
        Assert.True(VisualWeChatClient.PilotHasPhysicalPromise(text));
        Assert.Null(VisualWeChatClient.PilotValidateGeneratedReply(text));
    }

    [Fact]
    public void RepeatedGenericCancellation_DoesNotEatAnOlderUnrelatedRequest()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var now = DateTimeOffset.Now;
            PilotErrands.Record(path, "water", "店主", "买瓶水", now);
            PilotErrands.Record(path, "pen", "店主", "买一支笔", now.AddSeconds(1));
            Assert.Equal(1, PilotErrands.Cancel(path, "cancel1", "店主", null, false, now.AddSeconds(2)));
            Assert.Equal(1, PilotErrands.Cancel(path, "cancel2", "店主", null, false, now.AddSeconds(3)));
            Assert.Equal("water", Assert.Single(PilotErrands.Read(path)).Id);
        }
        finally { File.Delete(path); File.Delete(Path.ChangeExtension(path, ".cancelled.jsonl")); }
    }

    [Fact]
    public void CancelWater_DoesNotRemoveFruitOrACupWithASimilarName()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var now = DateTimeOffset.Now;
            PilotErrands.Record(path, "water", "店主", "买瓶水", now);
            PilotErrands.Record(path, "fruit", "店主", "买水果", now.AddSeconds(1));
            PilotErrands.Record(path, "cup", "店主", "买个水杯", now.AddSeconds(2));
            var request = PilotErrands.ReplyTo("取消买水", null, null)!;
            Assert.Equal("水", request.Subject);
            Assert.Equal(1, PilotErrands.Cancel(path, "cancel", "店主", request.Subject, false, now.AddSeconds(3)));
            Assert.DoesNotContain(PilotErrands.Read(path), note => note.Id == "water");
            Assert.Equal(2, PilotErrands.Read(path).Count);
        }
        finally { File.Delete(path); File.Delete(Path.ChangeExtension(path, ".cancelled.jsonl")); }
    }

    [Fact]
    public void CancelAll_AfterOneCancellationStillRemovesTheOtherRequestsOfThatContact()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
        try
        {
            var now = DateTimeOffset.Now;
            PilotErrands.Record(path, "water", "店主", "买瓶水", now);
            PilotErrands.Record(path, "pen", "店主", "买一支笔", now.AddSeconds(1));
            PilotErrands.Record(path, "other", "别人", "买瓶水", now.AddSeconds(2));
            Assert.Equal(1, PilotErrands.Cancel(path, "one", "店主", null, false, now.AddSeconds(3)));
            Assert.Equal(1, PilotErrands.Cancel(path, "all", "店主", null, true, now.AddSeconds(4)));
            Assert.Equal("别人", Assert.Single(PilotErrands.Read(path)).Contact);
        }
        finally { File.Delete(path); File.Delete(Path.ChangeExtension(path, ".cancelled.jsonl")); }
    }

    [Fact]
    public void FailedPersistence_DoesNotReportSuccess()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "missing", "notes.jsonl");
        Assert.Throws<DirectoryNotFoundException>(() => PilotErrands.Record(path, "id", "店主", "买瓶水", DateTimeOffset.Now));
    }
}
