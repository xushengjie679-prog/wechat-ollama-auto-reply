using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WeChatOllamaAutoReply;

internal sealed record PilotStockItem(string Product, string Color, string Size, int Quantity, DateOnly? Restock);
internal sealed record PilotStockCount(PilotStockItem Item, int OnHand, int Reserved, int Available);
internal sealed class PilotStockShortageException(int available) : InvalidOperationException
{
    internal int Available { get; } = available;
}
internal sealed record PilotStockQuery(string? Product, string? Color, string? Size, int? Quantity,
    bool OrderRequested = false, string? Address = null, string? OrderId = null);
internal enum PilotStockReceipt { None, Quantity, Address }
internal sealed record PilotStockReply(string Text, PilotStockQuery? FollowUp = null,
    PilotStockQuery? Order = null, bool CancelOrder = false, PilotStockReceipt Receipt = PilotStockReceipt.None)
{
    internal PilotStockReply WithSavedOrder(PilotStockOrder saved, DateOnly today) => this with
    {
        FollowUp = saved.Request,
        Text = Receipt switch
        {
            PilotStockReceipt.Quantity => PilotInventory.ConfirmQuantityAndAddress(saved.Request, saved, today),
            PilotStockReceipt.Address => PilotInventory.ConfirmAddress(saved.Request, saved, today),
            _ => Text
        }
    };
}
internal sealed record PilotStockOrder(string Contact, PilotStockQuery Request, DateTimeOffset Updated,
    bool PaymentVerified = false, DateOnly? PlannedShipDate = null, string? Carrier = null, string? TrackingNumber = null,
    bool AddressQuestionDue = false, int? ReservedQuantity = null, bool Archived = false)
{
    // Older unshipped orders are counted conservatively. Older shipped orders predate automatic stock tracking.
    internal int StockUsed => ReservedQuantity ?? (TrackingNumber is null ? Math.Max(0, Request.Quantity ?? 0) : 0);
    internal string Status => TrackingNumber is not null ? "已发货" :
        !PilotInventory.HasDetailedAddress(Request.Address) ? "地址待补" : PaymentVerified ? "待发货" : "待核款";
}

internal static class PilotInventory
{
    internal const string FileName = "wechat-inventory.json";
    internal const string OrdersFileName = "wechat-stock-orders.json";
    internal const string AddressQuestion = "方便发一下详细的收货地址吗？";
    internal const string AddressDetailsQuestion = "方便再补一下街道和门牌号吗？";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly Regex Sizes = new(@"(?<![A-Z0-9])(?:XXXL|XXL|XL|XS|[SML]|均码|\d{2,3}(?=码))(?![A-Z0-9])");
    private static readonly Regex Colors = new(@"(?:黑|白|红|粉|蓝|灰|绿|黄|紫|棕|米白|卡其|咖啡)色|(?:黑|白|红|粉|蓝|灰|绿|黄|紫|棕)(?=(?:XXXL|XXL|XL|XS|[SML])码?|$)");
    private static readonly Regex StockWords = new(@"库存|现货|有货|到货|补货|缺货|还有吗|还有没有|有没有货|有(?:\d{1,5}|[一二两三四五六七八九十])件(?:吗|么|没)|剩(?:多少|几件)|还剩");
    private static readonly Regex OtherQuestion = new(@"多少钱|什么价|价格|便宜|折扣|包邮|运费|退换|能到吗|送到|发货");
    private static readonly Regex OrderQuantity = new(@"(?<count>\d{1,5}|[一二两三四五六七八九十])件");
    private static readonly Regex Purchase = new(@"想要|我要|想买|给我(?:来|要|留|订)|^(?:那就|那)?(?:再|另|重新)?(?:要|买|来|留|订|改成|换成)");
    private static readonly Regex QuantityOnly = new(@"^(?:(?:就|那|那就)?(?:改成|换成|要|来))?(?:\d{1,5}|[一二两三四五六七八九十])件(?:吧|就行|就好)?$");
    private static readonly Regex BareQuantity = new(@"^(?:[1-9]\d{0,4}|[一二两三四五六七八九十])$");
    private static readonly Regex ShippingProgress = new(@"^(?:请问)?(?:发货了[吗没么]|发货没|发出了吗|(?:预计)?(?:什么(?:时候|时间)|多久|几时)(?:能|会|可以)?发货|发货时间|物流到哪(?:了|儿了)?|在路上了吗|(?:快递|物流|运单)(?:单)?号(?:是多少|呢)?)$");
    private static readonly Regex PaymentClaim = new(@"^(?:我)?(?:已经|刚刚|刚)?(?:付款了|付过款了|付好款了|付钱了|付过钱了|已付款|已支付|支付了|支付成功了?)$");
    private static readonly Regex ShippingAddress = new(@"^(?:我的)?(?:收货|送货|寄货)?地址(?:是|在|[:：])?(?<address>.+)$");
    private static readonly Regex StandaloneAddress = new(@"^(?!(?:请问|你|您|能|可以|怎么|发|送|寄))[^?？]*(?:(?:省|自治区|市|区|县|镇|乡|街道)[^?？]*){2,}$|^(?!(?:请问|你|您|能|可以|怎么|发|送|寄))[^?？]*(?:路|街|巷|村)\S*\d+\s*(?:号|栋|室)[^?？]*$");

    internal static PilotStockItem[] Read(string path)
    {
        try
        {
            return Validate(JsonSerializer.Deserialize<PilotStockItem[]>(File.ReadAllText(path))
                ?? throw new JsonException("库存表内容为空。"));
        }
        catch (FileNotFoundException) { return []; }
        catch (ArgumentException ex) { throw new JsonException("库存表格式无效。", ex); }
    }

    internal static void Save(string path, IEnumerable<PilotStockItem> items)
        => WriteSnapshot(path, Validate(items));

    internal static PilotStockOrder[] ReadOrders(string path) => ReadAllOrders(path).Where(order => !order.Archived).ToArray();

    private static PilotStockOrder[] ReadAllOrders(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return (JsonSerializer.Deserialize<PilotStockOrder[]>(file) ?? []).Select(order =>
                order.Request.OrderId is not null ? order : order with
                {
                    Request = order.Request with { OrderId = PilotErrands.NoteId(order.Contact,
                        $"{order.Request.Product}/{order.Request.Color}/{order.Request.Size}", null) }
                }).ToArray();
        }
        catch (FileNotFoundException) { return []; }
    }

    internal static PilotStockOrder? UpdateOrder(string path, string inventoryPath, string contact, PilotStockQuery query, bool cancel, DateTimeOffset now)
    {
        return ChangeOrders<PilotStockOrder?>(path, orders =>
        {
            var index = orders.FindIndex(order => !order.Archived && order.Contact == contact &&
                (query.OrderId is not null ? order.Request.OrderId == query.OrderId :
                    order.Request.Product == query.Product && order.Request.Color == query.Color && order.Request.Size == query.Size));
            if (index >= 0 && orders[index].TrackingNumber is not null && (cancel || orders[index].Request != query))
                throw new InvalidOperationException("该单已登记发货。");
            if (cancel)
            {
                if (index < 0) return (null, false);
                orders.RemoveAt(index);
                return (null, true);
            }
            var quantity = query.Quantity.GetValueOrDefault();
            var existingOrder = index >= 0 ? orders[index] : null;
            if (existingOrder?.TrackingNumber is not null) return (existingOrder, false);
            var item = Read(inventoryPath).SingleOrDefault(item => Matches(item, query));
            var held = item is not null && existingOrder is not null && Matches(item, existingOrder.Request)
                ? existingOrder.StockUsed : 0;
            var available = item is null ? 0 : Count(item, orders.Where(order => !ReferenceEquals(order, existingOrder))).Available;
            if (quantity <= 0 || quantity > Math.Max(available, held))
                throw new PilotStockShortageException(available);
            if (index < 0)
            {
                var created = new PilotStockOrder(contact, query, now, ReservedQuantity: quantity);
                orders.Add(created);
                return (created, true);
            }
            else
            {
                query = query with { Address = query.Address ?? orders[index].Request.Address, OrderId = orders[index].Request.OrderId };
                if (orders[index].Request == query) return (orders[index], false);
                var existing = orders[index];
                var sameQuantity = existing.Request.Quantity == query.Quantity;
                orders[index] = existing with
                {
                    Request = query, Updated = now, PaymentVerified = sameQuantity && existing.PaymentVerified,
                    PlannedShipDate = sameQuantity ? existing.PlannedShipDate : null,
                    AddressQuestionDue = existing.AddressQuestionDue && NextAddressQuestion(query.Address) is not null,
                    ReservedQuantity = quantity
                };
            }
            return (orders[index], true);
        });
    }

    private static bool Matches(PilotStockItem item, PilotStockQuery order) =>
        order.Product is not null && order.Color is not null && order.Size is not null &&
        Key(item.Product) == Key(order.Product) && ColorKey(item.Color) == ColorKey(order.Color) && Key(item.Size) == Key(order.Size);

    private static PilotStockCount Count(PilotStockItem item, IEnumerable<PilotStockOrder> orders, string? exceptOrderId = null)
    {
        var matching = orders.Where(order => Matches(item, order.Request));
        var shipped = matching.Where(order => order.Archived || order.TrackingNumber is not null).Sum(order => (long)order.StockUsed);
        var reserved = matching.Where(order => !order.Archived && order.TrackingNumber is null &&
                (exceptOrderId is null || order.Request.OrderId != exceptOrderId))
            .Sum(order => (long)order.StockUsed);
        var onHand = (int)Math.Max(0, item.Quantity - shipped);
        return new(item, onHand, (int)Math.Min(int.MaxValue, reserved), (int)Math.Max(0, onHand - reserved));
    }

    internal static PilotStockCount[] ReadCounts(string inventoryPath, string ordersPath, string? exceptOrderId = null)
    {
        return ChangeOrders(ordersPath, orders =>
            (Read(inventoryPath).Select(item => Count(item, orders, exceptOrderId)).ToArray(), false));
    }

    internal static void SavePhysicalCounts(string inventoryPath, string ordersPath, IEnumerable<PilotStockItem> items,
        IReadOnlyList<PilotStockCount> expected)
    {
        var entered = Validate(items);
        ChangeOrders(ordersPath, orders =>
        {
            var current = Read(inventoryPath).Select(item => Count(item, orders));
            if (!current.Select(count => (count.Item, count.OnHand)).SequenceEqual(expected.Select(count => (count.Item, count.OnHand))))
                throw new ArgumentException("实物库存已更新。请重新打开库存面板核对后再保存。");
            var totals = entered.Select(item =>
            {
                var shipped = orders.Where(order => (order.Archived || order.TrackingNumber is not null) && Matches(item, order.Request))
                    .Sum(order => (long)order.StockUsed);
                if (shipped + item.Quantity > int.MaxValue) throw new ArgumentException("库存数量过大。");
                return item with { Quantity = (int)(shipped + item.Quantity) };
            });
            Save(inventoryPath, totals);
            return (true, false);
        });
    }

    internal static string StockShortageReply(int available) => available > 0
        ? $"这个规格目前只剩{available}件。" : "这个规格暂时没货。";

    internal static void SetAddressQuestionDue(string path, string contact, string orderId, bool due)
        => ChangeOrders(path, orders =>
        {
            var index = orders.FindIndex(order => order.Contact == contact && order.Request.OrderId == orderId);
            if (index < 0 || orders[index].AddressQuestionDue == due) return (false, false);
            orders[index] = orders[index] with { AddressQuestionDue = due };
            return (true, true);
        });

    internal static bool SetFulfillment(string path, string inventoryPath, PilotStockOrder expected, bool paymentVerified,
        DateOnly? plannedShipDate, string? carrier, string? tracking, DateTimeOffset now)
    {
        carrier = string.IsNullOrWhiteSpace(carrier) ? null : carrier.Trim();
        tracking = string.IsNullOrWhiteSpace(tracking) ? null : tracking.Trim();
        if ((carrier is null) != (tracking is null)) throw new ArgumentException("请同时填写快递公司和运单号。");
        if (carrier is { Length: > 15 } || carrier?.Any(char.IsControl) == true ||
            tracking is not null && !Regex.IsMatch(tracking, @"^[A-Za-z0-9-]{5,30}$"))
            throw new ArgumentException("请核对快递公司和运单号格式。");
        if ((tracking is not null || plannedShipDate is not null) &&
            (!paymentVerified || !HasDetailedAddress(expected.Request.Address)))
            throw new ArgumentException("请先核对收款，并补齐收货地址。");
        return ChangeOrders(path, orders =>
        {
            var index = orders.IndexOf(expected);
            if (index < 0) return (false, false);
            if (expected.TrackingNumber is not null && tracking is null)
                throw new ArgumentException("已发货的订单不能清除运单。");
            if (tracking is not null && expected.TrackingNumber is null)
            {
                var item = Read(inventoryPath).SingleOrDefault(item => Matches(item, expected.Request));
                if (item is null || Count(item, orders.Where((_, orderIndex) => orderIndex != index)).Available < expected.StockUsed)
                    throw new ArgumentException("可用于这笔订单的实物库存不足，请先核对库存。");
            }
            orders[index] = expected with
            {
                Updated = now, PaymentVerified = paymentVerified, PlannedShipDate = plannedShipDate,
                Carrier = carrier, TrackingNumber = tracking,
                ReservedQuantity = tracking is not null ? expected.StockUsed : expected.ReservedQuantity
            };
            return (true, true);
        });
    }

    internal static bool IsProgressQuestion(string incoming) => ShippingProgress.IsMatch(MessageKey(incoming)) ||
        PaymentClaim.IsMatch(MessageKey(incoming));

    internal static bool IsOrderConfirmation(string incoming, PilotStockQuery? prior) =>
        prior is { OrderRequested: true, Quantity: > 0 } && MessageKey(incoming) is "确认" or "确认了" or "对" or "没错";

    internal static PilotStockReply? ReplyWithProgress(IEnumerable<PilotStockOrder> orders, string contact,
        string incoming, PilotStockQuery? prior, DateOnly today)
    {
        var text = MessageKey(incoming);
        var shipping = ShippingProgress.IsMatch(text);
        if (!shipping && !PaymentClaim.IsMatch(text) && !IsOrderConfirmation(incoming, prior)) return null;
        var matches = orders.Where(order => order.Contact == contact).ToArray();
        var order = prior?.OrderId is { } orderId ? matches.SingleOrDefault(item => item.Request.OrderId == orderId) :
            prior is { Product: not null, Color: not null, Size: not null }
            ? matches.Where(item => item.Request.Product == prior.Product &&
                item.Request.Color == prior.Color && item.Request.Size == prior.Size)
                .OrderByDescending(item => item.Updated).FirstOrDefault()
            : matches.Length == 1 ? matches[0] : null;
        if (order is null)
            return matches.Length > 0 ? new("您想查哪一款订单？", prior) : null;
        var request = order.Request;
        if (!HasDetailedAddress(request.Address))
            return new((shipping ? "发货时间还没定，" : "收到，") +
                (request.Address is null ? "方便先发下详细地址吗？" : "麻烦再补一下街道和门牌号。"), request);
        if (!order.PaymentVerified && order.TrackingNumber is null)
            return new(shipping ? "还在核对收款，发货时间暂未确定。" :
                PaymentClaim.IsMatch(text) ? "收到，付款信息还在核对。" : FulfillmentReply(order, today), request);
        return new(FulfillmentReply(order, today), request);
    }

    private static string FulfillmentReply(PilotStockOrder? order, DateOnly today)
    {
        if (order?.TrackingNumber is { } tracking) return $"已发货，{order.Carrier}，单号 {tracking}。";
        if (order?.PaymentVerified != true) return "接下来核对收款。";
        if (order.PlannedShipDate is { } date && date >= today)
            return date == today ? "预计今天稍后发货。" : $"预计{date.Month}月{date.Day}日发货。";
        return "订单已进入待发货，时间待安排。";
    }

    internal static bool HasDetailedAddress(string? address) => address is not null &&
        !Regex.IsMatch(address.Trim(), @"(?:省|市|(?<!小)(?<!园)区|县|镇|乡|街道)$") &&
        Regex.IsMatch(address, @"路|街|巷|村|小区|大厦|园区|楼|栋|号|室|驿站");

    internal static string QuantityConfirmation(int? quantity) => $"好的，{quantity}件给您记下了，您稍等一下。";

    internal static string? NextAddressQuestion(string? address) => HasDetailedAddress(address) ? null :
        string.IsNullOrWhiteSpace(address) ? AddressQuestion : AddressDetailsQuestion;

    internal static string ConfirmQuantityAndAddress(PilotStockQuery order, PilotStockOrder? saved, DateOnly today) =>
        NextAddressQuestion(order.Address) is { } question
            ? $"好的，{order.Quantity}件记下了。{question}"
            : $"好的，{order.Quantity}件记下了。{FulfillmentReply(saved, today)}";

    internal static string ConfirmAddress(PilotStockQuery order, PilotStockOrder? saved, DateOnly today) =>
        HasDetailedAddress(order.Address) ? $"收货信息记下了。{FulfillmentReply(saved, today)}" :
            "地区收到了，方便再补一下街道和门牌号吗？";

    internal static PilotErrandReply? CustomerServiceReply(string incoming)
    {
        var text = MessageKey(incoming);
        if (Regex.IsMatch(text, @"^(?:转人工|找人工|人工客服|找店主|麻烦转人工)$"))
            return new("收到，我把这条转给店主处理。", "客服接手请求");
        if (Regex.IsMatch(text, @"^(?:想|我要|申请|可以|能不能)?(?:退货|换货|退款|售后)(?:吗|怎么处理|了|一下)?$|收到(?:的)?(?:货|商品|包裹).*(?:破损|少件|错发)|^(?:漏发|错发|破损|少件)了?$"))
            return new("收到，我先记下售后问题，请店主核对。", $"售后待核对：{incoming}");
        return null;
    }

    internal static bool RemoveOrder(string path, PilotStockOrder expected) =>
        ChangeOrders(path, orders =>
        {
            var index = orders.IndexOf(expected);
            if (index < 0) return (false, false);
            if (expected.TrackingNumber is not null && expected.StockUsed > 0)
                orders[index] = new("", new(expected.Request.Product, expected.Request.Color, expected.Request.Size, null),
                    default, ReservedQuantity: expected.StockUsed, Archived: true);
            else orders.RemoveAt(index);
            return (true, true);
        });

    private static T ChangeOrders<T>(string path, Func<List<PilotStockOrder>, (T Result, bool Changed)> edit)
    {
        using var mutex = new Mutex(false, @"Local\XuAssistantStockOrders");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("待办正在更新，请稍后重试。");
        }
        catch (AbandonedMutexException) { }
        try
        {
            var orders = ReadAllOrders(path).ToList();
            var (result, changed) = edit(orders);
            if (changed) WriteSnapshot(path, orders);
            return result;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void WriteSnapshot<T>(string path, T value)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static PilotStockItem[] Validate(IEnumerable<PilotStockItem> items)
    {
        var seen = new HashSet<(string, string, string)>();
        var result = new List<PilotStockItem>();
        foreach (var item in items)
        {
            if (item is null) throw new ArgumentException("库存表含有空行记录。");
            var product = item.Product?.Trim();
            var color = item.Color?.Trim();
            var size = item.Size?.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            if (size is not null && size.EndsWith('码') && size != "均码") size = size[..^1];
            if (product is not { Length: > 0 and <= 32 } || color is not { Length: > 0 and <= 12 } ||
                size is not { Length: > 0 and <= 8 } || item.Quantity < 0 ||
                new[] { product, color, size }.Any(value => value.Any(char.IsControl)))
                throw new ArgumentException("每行需要填写款式、颜色、尺码和非负整数库存。");
            if (!seen.Add((Key(product), ColorKey(color), Key(size))))
                throw new ArgumentException($"重复规格：{product} / {color} / {size}。");
            result.Add(new(product, color, size, item.Quantity, item.Restock));
        }
        return result.ToArray();
    }

    internal static bool IsExplicitCancellation(string incoming) => MessageKey(incoming) is "取消订单" or "取消这单";

    internal static PilotStockReply? ReplyTo(IReadOnlyList<PilotStockItem> items, string incoming, PilotStockQuery? prior, DateOnly today,
        Func<PilotStockItem, string?, int>? availableQuantity = null)
    {
        var text = MessageKey(incoming);
        if (prior is not null && (text is "算了" or "不用了" or "不要了" or "取消吧" || IsExplicitCancellation(incoming)))
            return new("好，这次先取消。", Order: prior.OrderRequested ? prior : null, CancelOrder: true);
        var address = ReadAddress(incoming, prior is { OrderRequested: true, Quantity: > 0 });
        var hasAddress = address is not null;
        if (hasAddress && prior is not { OrderRequested: true, Quantity: > 0 })
            return new("收到，请问这是哪一款的收货地址？");
        if (ShippingProgress.IsMatch(text))
            return new("目前还没有查到发货记录。", prior);
        if (PaymentClaim.IsMatch(text))
            return new("收到，付款信息需要核对。", prior);
        if (IsOrderConfirmation(incoming, prior))
            return new(NextAddressQuestion(prior!.Address) ?? "收到，接下来核对订单信息。", prior);
        if (hasAddress)
        {
            if (prior?.Address is { } area && !HasDetailedAddress(area) && HasDetailedAddress(address) &&
                !Regex.IsMatch(address!, @"省|自治区|市|县|(?<!小)区"))
                address = area + address;
            text = "";
        }
        if (Regex.IsMatch(text, @"帮我买|替我买|帮我带|给我带|不要|不买|不是")) return null;

        var products = MatchingNames(items.Select(item => Key(item.Product)), text);
        var colors = MatchingNames(items.Select(item => Key(item.Color)), text)
            .Concat(Colors.Matches(text).Select(match => match.Value)).Select(ColorKey).Distinct().ToArray();
        var sizeOnly = ReadSizeReply(items, incoming, prior);
        string[] sizes = sizeOnly is not null ? [sizeOnly] : Sizes.Matches(text).Select(match => match.Value)
            .Concat(items.Select(item => Key(item.Size)).Distinct().Where(size =>
                Regex.IsMatch(text, $@"(?<![A-Z0-9]){Regex.Escape(size)}(?![A-Z0-9])")))
            .Distinct().ToArray();
        var answersQuantity = prior is { Product: not null, Color: not null, Size: not null, Quantity: null } && BareQuantity.IsMatch(text);
        var countText = answersQuantity ? text : OrderQuantity.Match(text).Groups["count"].Value;
        var count = int.TryParse(countText, CultureInfo.InvariantCulture, out var amount) ? amount :
            countText.Length == 1 ? "零一二三四五六七八九十".IndexOf(countText[0] == '两' ? '二' : countText[0]) : 0;
        var explicitlyAsksStock = StockWords.IsMatch(text);
        var hasVariant = products.Length + colors.Length + sizes.Length > 0;
        var purchaseIntent = Purchase.IsMatch(text);
        if (prior?.OrderId is not null && purchaseIntent && products.Length == 1 &&
            Regex.IsMatch(text, @"^(?:我)?(?:再|还|另|重新)?(?:要买|想买|买|想要|要)") &&
            (prior.Address is not null || Regex.IsMatch(text, @"再|另|重新")))
            prior = null;
        var requestsOrder = !explicitlyAsksStock && (count > 0 && (answersQuantity || purchaseIntent || QuantityOnly.IsMatch(text)) ||
            purchaseIntent && products.Length == 1);
        var stockContinuation = prior is not null && (hasAddress || requestsOrder);
        if (!explicitlyAsksStock && !stockContinuation && (OtherQuestion.IsMatch(text) || !hasVariant ||
            prior is null && (items.Count == 0 || sizeOnly is null && !requestsOrder &&
                !Regex.IsMatch(text, @"想要|我要|想买|来一件|[几一二两三四五六七八九十0-9]件"))))
            return null;
        if (products.Length > 1 || colors.Length > 1 || sizes.Length > 1)
            return new("你想先查哪一款、什么颜色和尺码？");

        // A named new product starts a new inquiry. A size or color correction keeps the other fields.
        var product = products.SingleOrDefault() ?? prior?.Product;
        var sameProduct = prior?.Product is null || product == prior.Product;
        var color = colors.SingleOrDefault() ?? (sameProduct ? prior?.Color : null);
        var size = sizes.SingleOrDefault() ?? (sameProduct ? prior?.Size : null);
        int? quantity = count > 0 ? count : sameProduct ? prior?.Quantity : null;
        var orderRequested = requestsOrder || sameProduct && !explicitlyAsksStock && prior?.OrderRequested == true;
        if (items.Count == 0)
            return Regex.IsMatch(text, @"库存|现货|有货|补货|缺货") ? new("库存和补货时间还得请店主确认。") : null;

        // An unrecognized garment name must not be answered using a different garment's inventory.
        if (products.Length == 0 && Regex.IsMatch(text, @"短袖|长袖|外套|衬衫|夹克|卫衣|毛衣|羽绒服|风衣|裙|裤|背心|T恤") &&
            (product is null || !text.Contains(product, StringComparison.Ordinal)))
            return new("你问的是哪一款？发个款名我帮你查。", new(null, color, size, quantity, orderRequested));

        var availableProducts = items.Select(item => Key(item.Product)).Distinct().ToArray();
        if (product is null && availableProducts.Length == 1) product = availableProducts[0];
        var sameVariant = sameProduct && (prior?.Color is null || color == prior.Color) && (prior?.Size is null || size == prior.Size);
        var query = new PilotStockQuery(product, color, size, quantity, orderRequested,
            hasAddress ? address : sameVariant ? prior?.Address : null, sameVariant ? prior?.OrderId : null);
        if (product is null) return new("您想看哪一款？", query);
        if (color is null) return new("您想要什么颜色？", query);
        if (size is null) return new("您要什么尺码？", query);
        var stock = items.SingleOrDefault(item => Key(item.Product) == product && ColorKey(item.Color) == color && Key(item.Size) == size);
        if (stock is null) return new("这个规格的库存还没确认，得请店主看一下。", query);
        var followUp = explicitlyAsksStock && sameVariant && prior is { Product: not null, Color: not null, Size: not null, OrderRequested: true }
            ? prior : query;
        var order = query is { OrderRequested: true, Quantity: > 0 } ? query : null;
        if (hasAddress && order is not null)
            return new(ConfirmAddress(order, null, today), query, order, Receipt: PilotStockReceipt.Address);
        var available = availableQuantity?.Invoke(stock, order?.OrderId) ?? stock.Quantity;
        if (order?.OrderId is not null && order.Quantity <= prior?.Quantity)
            available = Math.Max(available, order.Quantity.GetValueOrDefault());
        var shortageFollowUp = order?.OrderId is not null ? prior : followUp with { Quantity = null };
        if (available == 0)
        {
            if (stock.Restock is not { } date || date < today)
                return new("这个规格暂时没货，补货时间还没确认。", shortageFollowUp);
            var weekday = "日一二三四五六"[(int)date.DayOfWeek];
            var label = date == today ? "今天" : $"{date.Month}月{date.Day}日（周{weekday}）";
            return new($"这个规格暂时没货，预计{label}补货。", shortageFollowUp);
        }
        if (quantity > available) return new(StockShortageReply(available), shortageFollowUp);
        if (order is not null)
            return new(ConfirmQuantityAndAddress(order, null, today), query, order, Receipt: PilotStockReceipt.Quantity);
        if (quantity is > 0) return new($"有现货，{quantity}件够的。", followUp);
        return new(Regex.IsMatch(text, @"多少|剩几|还剩") ? $"目前还有{available}件，您要几件？" : "这款有现货，您要几件？", followUp);
    }

    internal static string? ReadAddress(string incoming, bool allowStandalone)
    {
        var text = incoming.Trim();
        var address = ShippingAddress.Match(text).Groups["address"].Value.Trim();
        if (address.Length == 0 && allowStandalone && StandaloneAddress.IsMatch(text)) address = text;
        address = address.TrimEnd('。', '！', '!', '？', '?');
        return Regex.IsMatch(address, @"省|市|区|县|镇|路|街|号|村|栋|室") ? address : null;
    }

    internal static string? ReadSizeReply(IReadOnlyList<PilotStockItem> items, string incoming, PilotStockQuery? prior = null)
    {
        var size = Key(incoming).TrimEnd('。', '.', '?', '？', '!', '！').TrimEnd('的');
        if (size.EndsWith('码') && size != "均码") size = size[..^1];
        var available = items.Where(item => (prior?.Product is null || Key(item.Product) == prior.Product) &&
            (prior?.Color is null || ColorKey(item.Color) == prior.Color)).Select(item => Key(item.Size)).ToHashSet();
        if (available.Contains(size)) return size;
        return size is "XI" or "X1" && available.Contains("XL") ? "XL" : null;
    }

    private static string[] MatchingNames(IEnumerable<string> names, string text)
    {
        var matches = names.Distinct().Where(name => text.Contains(name, StringComparison.Ordinal)).ToArray();
        return matches.Where(name => !matches.Any(other => other.Length > name.Length &&
            other.Contains(name, StringComparison.Ordinal))).ToArray();
    }

    private static string Key(string value) => VisualMessagePolicy.Normalize(value.Normalize(NormalizationForm.FormKC)).ToUpperInvariant();
    private static string MessageKey(string value) => Key(value).TrimEnd('?', '？', '。', '!', '！', '.', '，', ',');
    private static string ColorKey(string value) => Key(value).TrimEnd('色');
}
