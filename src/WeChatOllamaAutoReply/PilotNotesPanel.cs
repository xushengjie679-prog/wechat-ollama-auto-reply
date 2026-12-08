using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Windows.Forms;

namespace WeChatOllamaAutoReply;

internal static class PilotNotesPanel
{
    private sealed record Entry(DateTimeOffset At, string Summary, string Details, Func<bool> Remove,
        PilotStockOrder? Order = null);

    internal static void Show(Form owner, string notesPath, string ordersPath)
    {
        using var viewer = new Form
        {
            Text = "店主的待办与待转达", ClientSize = new Size(600, 420), MinimumSize = new Size(460, 340),
            StartPosition = FormStartPosition.CenterParent, TopMost = owner.TopMost, Font = owner.Font
        };
        var list = new ListBox { Dock = DockStyle.Fill, DisplayMember = nameof(Entry.Summary), AccessibleName = "待办列表" };
        var details = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(600, 370), SplitterDistance = 165
        };
        split.Panel1.Controls.Add(list);
        split.Panel2.Controls.Add(details);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(7) };
        var remove = new Button { Text = "完成并移除", AutoSize = true, Enabled = false };
        var editProgress = new Button { Text = "更新订单进度", AutoSize = true, Enabled = false };
        var refresh = new Button { Text = "刷新", AutoSize = true };
        var status = new Label { AutoSize = true, Padding = new Padding(6, 7, 0, 0) };

        void RefreshList()
        {
            list.Items.Clear();
            try
            {
                var orders = PilotInventory.ReadOrders(ordersPath).Select(order =>
                {
                    var product = $"{order.Request.Product} / {order.Request.Color} / {order.Request.Size}，{order.Request.Quantity} 件";
                    var summary = $"【{order.Status}】{order.Contact} · {product}";
                    var text = $"{summary}\r\n收货地址：{order.Request.Address ?? "待补充"}\r\n状态：{order.Status}";
                    if (order.PlannedShipDate is { } date) text += $"\r\n预计发货：{date:yyyy-MM-dd}";
                    if (order.TrackingNumber is { } tracking) text += $"\r\n物流：{order.Carrier} {tracking}";
                    return new Entry(order.Updated, summary, text, () => PilotInventory.RemoveOrder(ordersPath, order), order);
                });
                var notes = PilotErrands.Read(notesPath).GroupBy(note => (note.Contact, Id: note.RequestId ?? note.Id))
                    .Select(group =>
                    {
                        var first = group.First();
                        var latest = group.Last();
                        var summary = $"{first.Contact} · {first.Content.ReplaceLineEndings(" ")}";
                        var text = $"{first.Contact} · 待转达\r\n{string.Join("\r\n", group.Select(note => note.Content))}";
                        return new Entry(latest.Received, summary, text,
                            () => PilotErrands.Dismiss(notesPath, first.Contact, group.Key.Id, latest.Id, DateTimeOffset.Now));
                    });
                foreach (var entry in orders.Concat(notes)
                    .OrderByDescending(entry => entry.Order?.Status == "待发货").ThenByDescending(entry => entry.At))
                    list.Items.Add(entry);
                if (list.Items.Count > 0) list.SelectedIndex = 0;
                else details.Text = "暂无待处理事项。";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                details.Text = "记录暂不可读，请点击刷新重试。";
            }
        }

        list.SelectedIndexChanged += (_, _) =>
        {
            remove.Enabled = list.SelectedItem is Entry;
            editProgress.Enabled = list.SelectedItem is Entry { Order: not null };
            details.Text = list.SelectedItem is Entry entry ? $"{entry.At.LocalDateTime:MM-dd HH:mm}\r\n{entry.Details}" : "";
        };
        refresh.Click += (_, _) => { status.Text = ""; RefreshList(); };
        editProgress.Click += (_, _) =>
        {
            if (list.SelectedItem is not Entry { Order: { } order }) return;
            if (EditProgress(viewer, ordersPath, order)) RefreshList();
        };
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is not Entry selected ||
                MessageBox.Show(viewer, "将所选事项从待办移除？", "完成并移除", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                status.Text = selected.Remove() ? "已移除" : "事项已更新，请核对后再移除";
                RefreshList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                status.Text = "暂时无法移除，请重试";
            }
        };
        actions.Controls.AddRange([editProgress, remove, refresh, status]);
        viewer.Controls.Add(split);
        viewer.Controls.Add(actions);
        RefreshList();
        viewer.ShowDialog(owner);
    }

    private static bool EditProgress(Form owner, string path, PilotStockOrder order)
    {
        using var form = new Form
        {
            Text = "更新订单进度", ClientSize = new Size(430, 230), StartPosition = FormStartPosition.CenterParent,
            TopMost = owner.TopMost, Font = owner.Font, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false
        };
        var paid = new CheckBox { Text = "已核对实际收款", Checked = order.PaymentVerified, AutoSize = true };
        var date = new TextBox { Text = order.PlannedShipDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", Dock = DockStyle.Fill };
        var carrier = new TextBox { Text = order.Carrier ?? "", Dock = DockStyle.Fill };
        var tracking = new TextBox { Text = order.TrackingNumber ?? "", Dock = DockStyle.Fill };
        var save = new Button { Text = "保存进度", AutoSize = true };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.Controls.Add(paid, 1, 0);
        layout.Controls.Add(new Label { Text = "预计发货日期 yyyy-MM-dd", AutoSize = true }, 0, 1);
        layout.Controls.Add(date, 1, 1);
        layout.Controls.Add(new Label { Text = "快递公司", AutoSize = true }, 0, 2);
        layout.Controls.Add(carrier, 1, 2);
        layout.Controls.Add(new Label { Text = "实际发货后的运单号", AutoSize = true }, 0, 3);
        layout.Controls.Add(tracking, 1, 3);
        layout.Controls.Add(save, 1, 4);
        var hint = new Label { Text = "快递和运单号留空时，仅更新收款或预计日期。", AutoSize = true };
        layout.Controls.Add(hint, 0, 5);
        layout.SetColumnSpan(hint, 2);
        form.Controls.Add(layout);
        save.Click += (_, _) =>
        {
            try
            {
                DateOnly? planned = null;
                if (date.Text.Trim() is { Length: > 0 } value)
                {
                    if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                        throw new ArgumentException("日期应填写 yyyy-MM-dd。");
                    planned = parsed;
                }
                var inventoryPath = Path.Combine(Path.GetDirectoryName(path)!, PilotInventory.FileName);
                if (!PilotInventory.SetFulfillment(path, inventoryPath, order, paid.Checked, planned, carrier.Text, tracking.Text, DateTimeOffset.Now))
                {
                    MessageBox.Show(form, "该单已经更新，返回列表后请刷新。", "进度未保存");
                    form.DialogResult = DialogResult.Retry;
                    return;
                }
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                MessageBox.Show(form, ex.Message, "进度未保存");
            }
        };
        return form.ShowDialog(owner) is DialogResult.OK or DialogResult.Retry;
    }
}
