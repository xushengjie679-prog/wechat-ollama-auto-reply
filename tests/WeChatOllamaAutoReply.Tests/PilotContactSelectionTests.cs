using System.Drawing;
using WeChatOllamaAutoReply;
using Xunit;

namespace WeChatOllamaAutoReply.Tests;

public sealed class PilotContactSelectionTests
{
    [Fact]
    public void SelectionPersistsAndCanBeCleared()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            PilotContactSelection.Save(path, ["测试客户", ".", "测试客户"]);
            Assert.Equal(new[] { "测试客户", "." }, PilotContactSelection.Read(path));
            Assert.Throws<ArgumentException>(() => PilotContactSelection.Save(path, ["测试群（6）"]));
            Assert.Equal(2, PilotContactSelection.Read(path).Length);
            PilotContactSelection.Save(path, []);
            Assert.Empty(PilotContactSelection.Read(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("测试群（6）")]
    [InlineData("服务通知")]
    [InlineData("新的朋友")]
    [InlineData("../测试客户")]
    public void EnrollmentRejectsGroupSystemAndInvalidProfileNames(string name) =>
        Assert.False(PilotContactSelection.IsValidName(name));

    [Fact]
    public void SelectedRowCanBeBetweenTheOldFixedSlots()
    {
        using var image = new Bitmap(960, 991);
        using var graphics = Graphics.FromImage(image);
        using var selection = new SolidBrush(Color.FromArgb(7, 193, 96));
        graphics.FillRectangle(selection, 75, 137, 199, 74);
        Assert.Equal(137, VisualWeChatClient.PilotSelectedRow(image));
    }
}
