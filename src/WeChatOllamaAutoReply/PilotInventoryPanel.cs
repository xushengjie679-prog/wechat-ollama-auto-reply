using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Windows.Forms;

namespace WeChatOllamaAutoReply;

internal static class PilotInventoryPanel
{
    internal static void Show(Form owner, string path)
    {
        try { ShowEditor(owner, path, Path.Combine(Path.GetDirectoryName(path)!, PilotInventory.OrdersFileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            MessageBox.Show(owner, $"库存表暂时无法打开。\n{ex.Message}", "商品库存");
        }
    }

    private static void ShowEditor(Form owner, string path, string ordersPath)
    {
        var snapshot = PilotInventory.ReadCounts(path, ordersPath);
        using var form = new Form
        {
            Text = "商品库存与补货", ClientSize = new Size(780, 390), MinimumSize = new Size(670, 310),
            StartPosition = FormStartPosition.CenterParent, Font = owner.Font, TopMost = owner.TopMost
        };
        var hint = new Label
        {
            Text = "每个颜色和尺码单独一行。可售 = 实物库存 − 已占用。补货日期可留空。",
            Dock = DockStyle.Top, Height = 38, Padding = new Padding(10, 9, 0, 0)
        };
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, BackgroundColor = SystemColors.Window,
            AccessibleName = "商品库存表"
        };
        grid.Columns.Add("Product", "款式");
        grid.Columns.Add("Color", "颜色");
        grid.Columns.Add("Size", "尺码");
        grid.Columns.Add("Quantity", "实物库存");
        grid.Columns.Add("Restock", "补货日期 yyyy-MM-dd");
        grid.Columns.Add("Reserved", "已占用");
        grid.Columns.Add("Available", "可售");
        grid.Columns["Reserved"]!.ReadOnly = true;
        grid.Columns["Available"]!.ReadOnly = true;
        grid.Columns["Product"]!.FillWeight = 135;
        grid.Columns["Restock"]!.FillWeight = 155;
        static (string Product, string Color, string Size) Sku(PilotStockItem item) => (item.Product, item.Color, item.Size);
        void LoadRows()
        {
            grid.Rows.Clear();
            foreach (var count in snapshot)
            {
                var item = count.Item;
                var index = grid.Rows.Add(item.Product, item.Color, item.Size, count.OnHand,
                    item.Restock?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", count.Reserved, count.Available);
                grid.Rows[index].Tag = Sku(item);
            }
        }
        LoadRows();

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, Padding = new Padding(7) };
        var save = new Button { Text = "保存库存", AutoSize = true };
        var remove = new Button { Text = "移除所选行", AutoSize = true };
        var close = new Button { Text = "关闭", AutoSize = true };
        var status = new Label { AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
        var dirty = false;
        var refreshing = false;
        grid.CellValueChanged += (_, e) =>
        {
            if (refreshing || e.ColumnIndex is < 0 or >= 5) return;
            dirty = true;
            status.Text = "修改待保存";
        };
        using var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        timer.Tick += (_, _) =>
        {
            try
            {
                var current = PilotInventory.ReadCounts(path, ordersPath);
                var counts = current.ToDictionary(count => Sku(count.Item));
                var syncPhysical = !dirty && !grid.IsCurrentCellInEditMode &&
                    current.Select(count => count.Item with { Quantity = 0 })
                        .SequenceEqual(snapshot.Select(count => count.Item with { Quantity = 0 }));
                refreshing = true;
                foreach (DataGridViewRow row in grid.Rows)
                {
                    if (row.Tag is not ValueTuple<string, string, string> sku || !counts.TryGetValue(sku, out var count)) continue;
                    row.Cells["Reserved"].Value = count.Reserved;
                    row.Cells["Available"].Value = count.Available;
                    if (syncPhysical) row.Cells["Quantity"].Value = count.OnHand;
                }
                if (syncPhysical) snapshot = current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                status.Text = "库存暂时无法刷新";
            }
            finally { refreshing = false; }
        };
        remove.Click += (_, _) =>
        {
            if (grid.CurrentRow is { IsNewRow: false } row)
            {
                grid.Rows.Remove(row);
                dirty = true;
                status.Text = "修改待保存";
            }
        };
        save.Click += (_, _) =>
        {
            try
            {
                if (!grid.EndEdit()) return;
                var rows = new List<PilotStockItem>();
                foreach (DataGridViewRow row in grid.Rows)
                {
                    if (row.IsNewRow) continue;
                    string Cell(int index) => Convert.ToString(row.Cells[index].Value, CultureInfo.InvariantCulture)?.Trim() ?? "";
                    if (!int.TryParse(Cell(3), NumberStyles.None, CultureInfo.InvariantCulture, out var quantity))
                        throw new ArgumentException($"第 {row.Index + 1} 行库存数量应填写非负整数。");
                    DateOnly? restock = null;
                    if (Cell(4) is { Length: > 0 } date)
                    {
                        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                            throw new ArgumentException($"第 {row.Index + 1} 行补货日期应填写 yyyy-MM-dd。");
                        restock = parsed;
                    }
                    rows.Add(new(Cell(0), Cell(1), Cell(2), quantity, restock));
                }
                PilotInventory.SavePhysicalCounts(path, ordersPath, rows, snapshot);
                snapshot = PilotInventory.ReadCounts(path, ordersPath);
                LoadRows();
                dirty = false;
                status.Text = $"已保存 {rows.Count} 个规格";
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or JsonException)
            {
                MessageBox.Show(form, ex.Message, "库存未保存");
            }
        };
        close.Click += (_, _) => form.Close();
        actions.Controls.AddRange([save, remove, close, status]);
        form.Controls.Add(grid);
        form.Controls.Add(actions);
        form.Controls.Add(hint);
        timer.Start();
        form.ShowDialog(owner);
    }
}
