using System.Text.Json;
using WeChatOllamaAutoReply;
using Xunit;

namespace WeChatOllamaAutoReply.Tests;

public sealed class PilotNegotiationTests
{
    [Fact]
    public void ReplyStaysWithinTheAuthorizedStageAndWording()
    {
        var task = new PilotNegotiation("example",
            new("店主", "衣服报价", null, false,
            [
                new("start", ["能便宜点吗？", "还能便宜吗"], "这件最低90元，你看可以吗？", "offered", null),
                new("offered", ["可以", "90元可以"], null, null, "对方接受90元，待确认。"),
                new("offered", ["那算了"], null, null, "对方拒绝报价。")
            ]), DateTimeOffset.Now.AddMinutes(30), "waiting");

        Assert.Equal("这件最低90元，你看可以吗？", task.Respond("能便宜点吗？", true).Reply);
        Assert.Contains("超出", task.Respond("可以", true).Result);
        task = task with { Stage = "offered" };
        Assert.Contains("接受90元", task.Respond("可以。", true).Result);
        Assert.Contains("拒绝", task.Respond("那算了", true).Result);
        Assert.Contains("超出", task.Respond("可以？", true).Result);
        Assert.Contains("超出", task.Respond("80元行不行", true).Result);
    }

    [Fact]
    public void InformationRequestCollectsAnAnswerWithoutPromisingToFulfillIt()
    {
        var task = new PilotNegotiation("example",
            new("店主", "询问要带什么", "我在宿舍楼，需要我带什么吗？", true, []),
            DateTimeOffset.Now.AddMinutes(30), "waiting");

        var answer = task.Respond("带一瓶水", true);
        Assert.Null(answer.Reply);
        Assert.Contains("已收集", answer.Result);
        Assert.Contains("待你确认", task.Respond("先给我转账", false).Result);
    }

    [Fact]
    public void QueueAndUncertainSendAreDurableWithoutDuplicateNotes()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, PilotNegotiation.FileName);
            var orderFile = Path.Combine(directory.FullName, "order.json");
            var notes = Path.Combine(directory.FullName, PilotErrands.NotesFileName);
            File.WriteAllText(orderFile, JsonSerializer.Serialize(new PilotNegotiationOrder(
                "店主", "询问要带什么", "我在宿舍楼，需要我带什么吗？", true, [])));
            Assert.Throws<InvalidOperationException>(() => PilotNegotiation.Queue(path, orderFile, ["妹妹"]));
            var queued = PilotNegotiation.Queue(path, orderFile, ["店主"]);
            Assert.Equal("opening", queued.Phase);
            Assert.Throws<InvalidOperationException>(() => PilotNegotiation.Queue(path, orderFile, ["店主"]));
            (queued with { Phase = "sending" }).Write(path);
            var interrupted = PilotNegotiation.Read(path)!;
            Assert.Equal("sending", interrupted.Phase);
            interrupted.Close(path, notes, "上一条发送状态待核实。");
            interrupted.Close(path, notes, "上一条发送状态待核实。");
            Assert.Equal("closed", PilotNegotiation.Read(path)!.Phase);
            Assert.Contains("待核实", Assert.Single(PilotErrands.Read(notes)).Content);
            Assert.NotEqual(queued.Id, PilotNegotiation.Queue(path, orderFile, ["店主"]).Id);
        }
        finally
        {
            foreach (var file in directory.GetFiles()) file.Delete();
            directory.Delete();
        }
    }
}
