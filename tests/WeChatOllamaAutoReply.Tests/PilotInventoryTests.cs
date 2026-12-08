using Xunit;

namespace WeChatOllamaAutoReply.Tests;

public sealed class PilotInventoryTests
{
    private static readonly DateOnly Today = new(2026, 11, 7);
    private static readonly PilotStockItem[] Items =
    [
        new("圆领短袖", "黑色", "M", 0, new(2026, 11, 11)),
        new("圆领短袖", "黑色", "L", 2, null),
        new("圆领短袖", "白色", "M", 3, null),
        new("针织外套", "黑色", "M", 5, null)
    ];

    [Theory]
    [InlineData("圆领短袖黑色M码还有吗", "这个规格暂时没货，预计11月11日（周三）补货。")]
    [InlineData("我想要圆领短袖黑色L码三件", "这个规格目前只剩2件。")]
    [InlineData("针织外套黑色M码还剩几件", "目前还有5件，您要几件？")]
    [InlineData("圆领短袖白色M码有货吗", "这款有现货，您要几件？")]
    [InlineData("帮我买一件黑色M码衣服", null)]
    public void RepliesUseTheExactVariantAndRecordedQuantity(string message, string? expected)
    {
        Assert.Equal(expected, PilotInventory.ReplyTo(Items, message, null, Today)?.Text);
    }

    [Fact]
    public void SeparateQueriesKeepTheirOwnColorSizeAndProduct()
    {
        var first = PilotInventory.ReplyTo(Items, "黑色M码还有吗", null, Today)!;
        var other = PilotInventory.ReplyTo(Items, "圆领短袖白色有货吗", null, Today)!;
        Assert.Equal("您想看哪一款？", first.Text);
        Assert.Equal("您要什么尺码？", other.Text);
        Assert.Contains("周三", PilotInventory.ReplyTo(Items, "圆领短袖", first.FollowUp, Today)!.Text);
        Assert.Equal("这款有现货，您要几件？", PilotInventory.ReplyTo(Items, "M码", other.FollowUp, Today)!.Text);
        Assert.Equal("这个规格目前只剩2件。",
            PilotInventory.ReplyTo(Items, "改成黑色L码三件", other.FollowUp, Today)!.Text);
    }

    [Fact]
    public void MissingDataAndExpiredRestockDatesAreNotGuessed()
    {
        Assert.Equal("这个规格暂时没货，补货时间还没确认。",
            PilotInventory.ReplyTo(Items, "圆领短袖黑色M码有货吗", null, Today.AddDays(7))!.Text);
        Assert.Equal("这个规格的库存还没确认，得请店主看一下。",
            PilotInventory.ReplyTo(Items, "圆领短袖蓝色M码有货吗", null, Today)!.Text);
        Assert.Equal("你问的是哪一款？发个款名我帮你查。",
            PilotInventory.ReplyTo(Items[..1], "牛仔裤黑色M码有货吗", null, Today)!.Text);
    }

    [Fact]
    public void OrderQuantityAddressAndConfirmationUpdateOnePendingOrder()
    {
        PilotStockItem[] inventory = [new("毛衣", "黑", "XL", 10, null)];
        var first = PilotInventory.ReplyTo(inventory, "我要买黑色毛衣。", null, Today)!;
        Assert.Equal("您要什么尺码？", first.Text);
        var size = PilotInventory.ReplyTo(inventory, "XL的。", first.FollowUp, Today)!;
        Assert.Equal("这款有现货，您要几件？", size.Text);
        Assert.Null(size.Order);
        var quantity = PilotInventory.ReplyTo(inventory, "要5件吧。", size.FollowUp, Today)!;
        Assert.Equal("好的，5件记下了。方便发一下详细的收货地址吗？", quantity.Text);
        Assert.Equal(PilotStockReceipt.Quantity, quantity.Receipt);
        Assert.Equal(quantity, PilotInventory.ReplyTo(inventory, "5", size.FollowUp, Today));
        const string address = "测试市测试区测试路8号";
        var shipping = PilotInventory.ReplyTo(inventory, address + "。", quantity.FollowUp, Today)!;
        Assert.Equal(shipping, PilotInventory.ReplyTo(inventory, "收货地址是" + address + "。", quantity.FollowUp, Today));
        Assert.Equal("收货信息记下了。接下来核对收款。", shipping.Text);
        Assert.Equal(address, shipping.Order!.Address);
        Assert.Equal("好的，6件记下了。接下来核对收款。",
            PilotInventory.ReplyTo(inventory, "改成6件", shipping.FollowUp, Today)!.Text);
        var confirmed = PilotInventory.ReplyTo(inventory, "确认。", shipping.FollowUp, Today)!;
        Assert.Equal("收到，接下来核对订单信息。", confirmed.Text);
        Assert.Equal("目前还没有查到发货记录。",
            PilotInventory.ReplyTo(inventory, "发货了吗？", confirmed.FollowUp, Today)!.Text);
        var shortage = PilotInventory.ReplyTo(inventory, "改成15件。", confirmed.FollowUp, Today)!;
        Assert.Equal("这个规格目前只剩10件。", shortage.Text);
        Assert.Null(shortage.Order);

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var stockPath = path + ".inventory";
        try
        {
            PilotInventory.Save(stockPath, inventory);
            foreach (var result in new[] { quantity, shipping })
                PilotInventory.UpdateOrder(path, stockPath, "客户甲", result.Order!, false, DateTimeOffset.Now);
            var directOrder = PilotInventory.ReplyTo(inventory, "我要一件黑色XL毛衣", null, Today)!;
            Assert.Equal("好的，1件记下了。方便发一下详细的收货地址吗？", directOrder.Text);
            PilotInventory.UpdateOrder(path, stockPath, "客户乙", directOrder.Order!, false, DateTimeOffset.Now);
            var orders = PilotInventory.ReadOrders(path);
            Assert.Equal(2, orders.Length);
            var firstOrder = Assert.Single(orders, order => order.Contact == "客户甲");
            Assert.Equal(5, firstOrder.Request.Quantity);
            Assert.Equal(address, firstOrder.Request.Address);
            Assert.Equal(address, PilotInventory.UpdateOrder(path, stockPath, "客户甲", quantity.Order! with { Quantity = 6 }, false, DateTimeOffset.Now)!.Request.Address);
            Assert.False(PilotInventory.RemoveOrder(path, firstOrder));
            Assert.True(PilotInventory.RemoveOrder(path, Assert.Single(PilotInventory.ReadOrders(path), order => order.Contact == "客户乙")));
            var canceled = PilotInventory.ReplyTo(inventory, "不用了", shipping.FollowUp, Today)!;
            Assert.True(canceled.CancelOrder);
            PilotInventory.UpdateOrder(path, stockPath, "客户甲", canceled.Order!, canceled.CancelOrder, DateTimeOffset.Now);
            Assert.Empty(PilotInventory.ReadOrders(path));
        }
        finally { File.Delete(path); File.Delete(stockPath); }
    }

    [Fact]
    public void KeepsTheQuantityWhenTheCustomerAnswersOnlyTheMissingSize()
    {
        PilotStockItem[] inventory = [new("毛衣", "黑", "XL", 10, null)];
        var first = PilotInventory.ReplyTo(inventory, "要两件黑色毛衣。", null, Today)!;
        Assert.Equal("您要什么尺码？", first.Text);
        Assert.Equal(2, first.FollowUp!.Quantity);

        var order = PilotInventory.ReplyTo(inventory, "XL的。", first.FollowUp, Today)!;
        Assert.Equal("好的，2件记下了。方便发一下详细的收货地址吗？", order.Text);
        Assert.Equal(2, order.Order!.Quantity);

        var availability = PilotInventory.ReplyTo(inventory, "XL还有3件吗？", order.FollowUp, Today)!;
        Assert.Equal("有现货，3件够的。", availability.Text);
        Assert.Null(availability.Order);
        Assert.Equal(2, availability.FollowUp!.Quantity);
    }

    [Fact]
    public void HandlesABuyRequestWhenOcrOmitsTheQuantityThenConfusesTheSize()
    {
        PilotStockItem[] inventory = [new("毛衣", "黑", "XL", 10, null)];
        var first = PilotInventory.ReplyTo(inventory, "买 件黑色毛衣", null, Today)!;
        Assert.Equal("您要什么尺码？", first.Text);
        Assert.True(first.FollowUp!.OrderRequested);
        Assert.Null(first.FollowUp.Quantity);
        var size = PilotInventory.ReplyTo(inventory, "XI的。", first.FollowUp, Today)!;
        Assert.Equal("这款有现货，您要几件？", size.Text);
        Assert.Equal("XL", size.FollowUp!.Size);
        Assert.Null(size.Order);
        Assert.Equal(1, PilotInventory.ReplyTo(inventory, "1", size.FollowUp, Today)!.Order!.Quantity);

        var complete = PilotInventory.ReplyTo(inventory, "买一件黑色毛衣", null, Today)!;
        Assert.Equal(1, PilotInventory.ReplyTo(inventory, "xl的", complete.FollowUp, Today)!.Order!.Quantity);
        Assert.Equal("您想要什么颜色？", PilotInventory.ReplyTo(inventory, "XL", null, Today)!.Text);
        Assert.Null(PilotInventory.ReplyTo(inventory, "买瓶水", null, Today));
    }

    [Fact]
    public void ShippingQuestionUsesTheSavedOrderAndOnlyReportsConfirmedProgress()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var now = DateTimeOffset.Now;
        PilotStockItem[] inventory = [new("毛衣", "黑", "XL", 10, null)];
        var stockPath = path + ".inventory";
        try
        {
            PilotInventory.Save(stockPath, inventory);
            var request = new PilotStockQuery("毛衣", "黑", "XL", 5, true, "测试省测试市测试区");
            PilotInventory.UpdateOrder(path, stockPath, "客户甲", request, false, now);
            var areaOnly = Assert.Single(PilotInventory.ReadOrders(path));
            const string shippingQuestion = "什么时候能发货？";
            string Reply(string incoming) => PilotInventory.ReplyWithProgress(
                PilotInventory.ReadOrders(path), "客户甲", incoming, null, Today)!.Text;
            Assert.Equal("地址待补", areaOnly.Status);
            Assert.Equal("发货时间还没定，麻烦再补一下街道和门牌号。", Reply(shippingQuestion));
            Assert.Throws<ArgumentException>(() => PilotInventory.SetFulfillment(path, stockPath, areaOnly, true, Today, null, null, now));

            var details = PilotInventory.ReplyTo(inventory, "测试路18号", request, Today)!;
            Assert.Equal("测试省测试市测试区测试路18号", details.Order!.Address);
            PilotInventory.UpdateOrder(path, stockPath, "客户甲", details.Order, false, now);
            var pending = Assert.Single(PilotInventory.ReadOrders(path));
            Assert.Equal("待核款", pending.Status);
            Assert.Equal("收到，付款信息还在核对。", Reply("我付钱了"));
            Assert.Equal("还在核对收款，发货时间暂未确定。", Reply(shippingQuestion));
            Assert.True(PilotInventory.SetFulfillment(path, stockPath, pending, true, new DateOnly(2026, 11, 9), null, null, now));
            Assert.Equal("预计11月9日发货。", Reply(shippingQuestion));
            var ready = Assert.Single(PilotInventory.ReadOrders(path));
            Assert.Equal("待发货", ready.Status);
            Assert.True(PilotInventory.SetFulfillment(path, stockPath, ready, true, null, "测试快递", "TEST12345", now));
            var shipped = Assert.Single(PilotInventory.ReadOrders(path));
            Assert.Equal("已发货", shipped.Status);
            Assert.Equal("已发货，测试快递，单号 TEST12345。", Reply("物流单号呢？"));
            Assert.Null(PilotInventory.ReplyWithProgress([shipped], "客户乙", shippingQuestion, null, Today));
            Assert.Throws<InvalidOperationException>(() =>
                PilotInventory.UpdateOrder(path, stockPath, "客户甲", details.Order with { Quantity = 6 }, false, now));
        }
        finally { File.Delete(path); File.Delete(stockPath); }
    }

    [Fact]
    public void RequestsOnlyMissingAddressDetailsWhenAStoredOrderIsReused()
    {
        PilotStockItem[] inventory = [new("毛衣", "黑", "XL", 10, null)];
        var request = new PilotStockQuery("毛衣", "黑", "XL", 5, true, "测试市鼓楼区");
        Assert.Equal(PilotInventory.AddressDetailsQuestion, PilotInventory.NextAddressQuestion(request.Address));
        Assert.Equal(PilotInventory.AddressQuestion, PilotInventory.NextAddressQuestion(null));
        var areaOnly = PilotInventory.ReplyTo(inventory, "改成6件", request, Today)!;
        Assert.Equal("好的，6件记下了。方便再补一下街道和门牌号吗？", areaOnly.Text);
        var completed = request with { Address = "测试市鼓楼区测试路18号" };
        Assert.Null(PilotInventory.NextAddressQuestion(completed.Address));
        Assert.Equal("好的，6件记下了。接下来核对收款。",
            PilotInventory.ReplyTo(inventory, "改成6件", completed, Today)!.Text);

        var fresh = PilotInventory.ReplyTo(inventory, "我要6件黑色XL毛衣", null, Today)!;
        Assert.Equal("好的，6件记下了。方便发一下详细的收货地址吗？", fresh.Text);
        var saved = new PilotStockOrder("客户甲", request with { Quantity = 6 }, DateTimeOffset.Now);
        Assert.Equal(areaOnly.Text, fresh.WithSavedOrder(saved, Today).Text);
        saved = saved with { Request = completed with { Quantity = 6 } };
        Assert.Equal("好的，6件记下了。接下来核对收款。", fresh.WithSavedOrder(saved, Today).Text);
        Assert.Equal("好的，6件记下了。订单已进入待发货，时间待安排。",
            fresh.WithSavedOrder(saved with { PaymentVerified = true }, Today).Text);
        Assert.Equal("好的，6件记下了。预计今天稍后发货。",
            fresh.WithSavedOrder(saved with { PaymentVerified = true, PlannedShipDate = Today }, Today).Text);
        Assert.Equal("好的，6件记下了。订单已进入待发货，时间待安排。",
            fresh.WithSavedOrder(saved with { PaymentVerified = true, PlannedShipDate = Today.AddDays(-1) }, Today).Text);
    }

    [Fact]
    public void ANewPurchaseOfTheSameVariantDoesNotInheritThePreviousAddress()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var now = DateTimeOffset.Now;
        var old = new PilotStockQuery("毛衣", "黑", "XL", 5, true, "测试市测试路18号", "old");
        PilotStockItem[] inventory = [new("毛衣", "黑", "XL", 11, null)];
        var stockPath = path + ".inventory";
        try
        {
            PilotInventory.Save(stockPath, inventory);
            PilotInventory.UpdateOrder(path, stockPath, "客户甲", old, false, now);
            var start = PilotInventory.ReplyTo(inventory, "我要再买5件黑色毛衣", old, Today)!;
            var response = PilotInventory.ReplyTo(inventory, "XL", start.FollowUp, Today)!;
            Assert.Contains(PilotInventory.AddressQuestion, response.Text);
            var order = response.Order! with { OrderId = "new" };
            var saved = PilotInventory.UpdateOrder(path, stockPath, "客户甲", order, false, now);
            Assert.Null(saved!.Request.Address);
            PilotInventory.SetAddressQuestionDue(path, "客户甲", "new", true);
            var pending = Assert.Single(PilotInventory.ReadOrders(path), item => item.AddressQuestionDue);
            Assert.Equal("new", pending.Request.OrderId);
            var edited = PilotInventory.ReplyTo(inventory, "改成6件", pending.Request, Today)!;
            PilotInventory.UpdateOrder(path, stockPath, "客户甲", edited.Order!, false, now);
            Assert.Equal(2, PilotInventory.ReadOrders(path).Length);
            PilotInventory.SetAddressQuestionDue(path, "客户甲", "new", false);
            Assert.DoesNotContain(PilotInventory.ReadOrders(path), item => item.AddressQuestionDue);
        }
        finally { File.Delete(path); File.Delete(stockPath); }
    }

    [Theory]
    [InlineData("转人工", "收到，我把这条转给店主处理。")]
    [InlineData("收到的包裹破损", "收到，我先记下售后问题，请店主核对。")]
    public void CustomerServiceRequestsGiveAConcreteNextStep(string text, string expected)
    {
        var response = PilotInventory.CustomerServiceReply(text)!;
        Assert.Equal(expected, response.Reply);
        Assert.NotNull(response.Note);
    }

    [Fact]
    public void OrdersImmediatelyChangeAvailabilityAndShippingDoesNotDeductTwice()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var stockPath = path + ".inventory";
        try
        {
            var item = new PilotStockItem("毛衣", "黑", "XL", 10, null);
            PilotInventory.Save(stockPath, [item]);
            var now = DateTimeOffset.Now;
            var first = new PilotStockQuery("毛衣", "黑", "XL", 10, true, "测试市测试路18号", "first");
            var second = first with { Quantity = 2, OrderId = "second" };
            PilotStockCount Count() => Assert.Single(PilotInventory.ReadCounts(stockPath, path));
            PilotInventory.UpdateOrder(path, stockPath, "客户甲", first, false, now);
            Assert.Equal((10, 10, 0), (Count().OnHand, Count().Reserved, Count().Available));
            var reply = PilotInventory.ReplyTo([item], "我要两件黑色XL毛衣", null, Today,
                (_, _) => Count().Available)!;
            Assert.Contains("暂时没货", reply.Text);
            Assert.Null(reply.Order);
            Assert.Equal(0, Assert.Throws<PilotStockShortageException>(() =>
                PilotInventory.UpdateOrder(path, stockPath, "客户乙", second, false, now)).Available);
            var adjusted = PilotInventory.UpdateOrder(path, stockPath, "客户甲", first with { Quantity = 8 }, false, now)!;
            Assert.Equal(2, Count().Available);
            PilotInventory.UpdateOrder(path, stockPath, "客户乙", second, false, now);
            Assert.Equal(0, Count().Available);
            var beforeShipping = PilotInventory.ReadCounts(stockPath, path);
            Assert.True(PilotInventory.SetFulfillment(path, stockPath, adjusted, true, null, "测试快递", "TEST12345", now));
            Assert.Equal((2, 2, 0), (Count().OnHand, Count().Reserved, Count().Available));
            Assert.Throws<ArgumentException>(() => PilotInventory.SavePhysicalCounts(stockPath, path, [item], beforeShipping));
            PilotInventory.UpdateOrder(path, stockPath, "客户乙", second, true, now);
            Assert.True(PilotInventory.RemoveOrder(path, Assert.Single(PilotInventory.ReadOrders(path))));
            Assert.Equal(2, Count().Available);
            Assert.Empty(PilotInventory.ReadOrders(path));
            PilotInventory.SavePhysicalCounts(stockPath, path, [item with { Quantity = 6 }], PilotInventory.ReadCounts(stockPath, path));
            Assert.Equal(6, Count().Available);
        }
        finally { File.Delete(path); File.Delete(stockPath); }
    }

    [Fact]
    public async Task TwoCustomersCannotReserveTheLastUnit()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var stockPath = path + ".inventory";
        try
        {
            PilotInventory.Save(stockPath, [new("毛衣", "黑", "XL", 1, null)]);
            Task<bool> Buy(string customer) => Task.Run(() =>
            {
                var request = new PilotStockQuery("毛衣", "黑", "XL", 1, true, OrderId: customer);
                try { return PilotInventory.UpdateOrder(path, stockPath, customer, request, false, DateTimeOffset.Now) is not null; }
                catch (PilotStockShortageException) { return false; }
            });
            Assert.Single(await Task.WhenAll(Buy("客户甲"), Buy("客户乙")), result => result);
            Assert.Equal(0, Assert.Single(PilotInventory.ReadCounts(stockPath, path)).Available);
        }
        finally { File.Delete(path); File.Delete(stockPath); }
    }

    [Fact]
    public void SavingIsPersistentAndDuplicateVariantsCannotOverwriteTheInventory()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            Assert.Empty(PilotInventory.Read(path));
            PilotInventory.Save(path, Items);
            Assert.Equal(Items, PilotInventory.Read(path));
            Assert.Throws<ArgumentException>(() =>
                PilotInventory.Save(path, [Items[0], Items[0] with { Color = "黑", Size = "ｍ码" }]));
            Assert.Equal(Items, PilotInventory.Read(path));
        }
        finally { File.Delete(path); }
    }
}
