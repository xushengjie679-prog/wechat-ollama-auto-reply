using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace WeChatOllamaAutoReply;

internal static class PilotControlPanel
{
    private sealed class ControlForm : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    public static void Run()
    {
        var thread = new Thread(RunWindow);
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    private static void RunWindow()
    {
        using var mutex = new Mutex(false, @"Local\WeChatPrivateAssistantControl");
        bool ownsMutex;
        try { ownsMutex = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) return;
        try
        {
            var work = Environment.GetEnvironmentVariable("AICHAT_CONTROL_WORK")
                ?? throw new InvalidOperationException("缺少开关工作目录。");
            var pause = Path.Combine(work, "wechat-pilot.pause");
            var stop = Path.Combine(work, "wechat-pilot.stop");
            var record = Path.Combine(work, "wechat-pilot-process.json");
            var show = Path.Combine(work, "wechat-control.show");
            using var form = new ControlForm
            {
                Text = "店主的私人助理",
                ClientSize = new Size(300, 286),
                FormBorderStyle = FormBorderStyle.Sizable,
                MaximizeBox = true,
                MinimizeBox = true,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(20, 20),
                Font = new Font("Microsoft YaHei UI", 10)
            };
            var approvedContactsFile = Path.Combine(work, PilotContactSelection.FileName);
            var scope = new Label { AutoSize = true, Location = new Point(14, 12) };
            using var scopeTip = new ToolTip();
            void RefreshScope()
            {
                try
                {
                    var names = PilotContactSelection.Read(approvedContactsFile);
                    scope.Text = $"回复范围  {names.Length} 个已勾选私聊";
                    scopeTip.SetToolTip(scope, string.Join("、", names));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    scope.Text = "私聊名单暂不可读";
                }
            }
            RefreshScope();
            var toggle = new Button { Location = new Point(14, 42), Size = new Size(272, 36) };
            var notesPath = Path.Combine(work, PilotErrands.NotesFileName);
            var ordersPath = Path.Combine(work, PilotInventory.OrdersFileName);
            var notesButton = new Button { Location = new Point(14, 84), Size = new Size(272, 32), Text = "待办与待转达（0）" };
            var inventory = new Button { Location = new Point(14, 122), Size = new Size(272, 32), Text = "商品库存与补货" };
            var contacts = new Button { Location = new Point(14, 160), Size = new Size(272, 32), Text = "选择客户私聊" };
            contacts.Click += (_, _) =>
            {
                PilotContactPanel.Show(form, work, pause);
                RefreshScope();
            };
            inventory.Click += (_, _) => PilotInventoryPanel.Show(form, Path.Combine(work, PilotInventory.FileName));
            var openWeChat = new Button { Text = "打开微信", Location = new Point(14, 198), Size = new Size(272, 32) };
            var hint = new Label { AutoSize = true, Location = new Point(14, 245), ForeColor = Color.DimGray };
            openWeChat.Click += async (_, _) =>
            {
                try { await PilotContactPanel.OpenWeChatAsync(); }
                catch (InvalidOperationException ex) { MessageBox.Show(form, ex.Message, "打开微信"); }
            };
            foreach (var button in new[] { toggle, notesButton, inventory, contacts, openWeChat })
                button.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            void RefreshState()
            {
                if (File.Exists(show))
                {
                    File.Delete(show);
                    if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
                    form.BringToFront();
                    form.Activate();
                }
                var running = WorkerIsRunning(record);
                if (!running && File.Exists(stop))
                {
                    form.Close();
                    return;
                }
                var paused = File.Exists(pause);
                var ready = File.Exists(stop + ".ready");
                toggle.Enabled = running && ready;
                toggle.Text = !running ? "监听已停止，请重新启动脚本" : !ready ? "正在启动，等待微信主窗口…" : paused
                    ? File.Exists(pause + ".ack") ? "已关闭 · 点击开启自动回复" : "正在关闭自动回复…"
                    : "已开启 · 点击关闭自动回复";
                toggle.BackColor = running && ready && !paused ? Color.Honeydew : Color.WhiteSmoke;
                var statePath = stop + ".state";
                string? state = null;
                try { if (File.Exists(statePath)) state = File.ReadAllText(statePath); }
                catch (IOException) { }
                hint.Text = !running ? "双击桌面图标可重启监听。" : !ready ? "请确认电脑微信已登录。" : paused ? "自动回复已暂停。" : state switch
                {
                    "foreground" => "等待微信回到前台，可点「打开微信」。",
                    "geometry" => "正在恢复微信窗口尺寸。",
                    _ => "正在监听已勾选的私聊。"
                };
                try
                {
                    var notes = PilotErrands.Read(notesPath).Select(note => note.RequestId ?? note.Id).Distinct().Count();
                    notesButton.Text = $"待办与待转达（{notes + PilotInventory.ReadOrders(ordersPath).Length}）";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { notesButton.Text = "待办暂不可读"; }
            }
            toggle.Click += (_, _) =>
            {
                if (File.Exists(pause)) File.Delete(pause);
                else
                {
                    if (File.Exists(pause + ".ack")) File.Delete(pause + ".ack");
                    File.WriteAllText(pause, "pause");
                }
                RefreshState();
            };
            notesButton.Click += (_, _) => PilotNotesPanel.Show(form, notesPath, ordersPath);
            form.FormClosing += (_, _) => File.WriteAllText(stop, "stop");
            void UpdateTopMost()
            {
                // A maximized panel must not cover WeChat as an always-on-top window.
                var topMost = form.WindowState == FormWindowState.Normal &&
                    Screen.FromControl(form).WorkingArea.Width >= 1200 + form.Width;
                if (form.TopMost != topMost) form.TopMost = topMost;
            }
            form.Resize += (_, _) => UpdateTopMost();
            form.Shown += (_, _) =>
            {
                var area = Screen.FromControl(form).WorkingArea;
                form.MinimumSize = form.Size;
                form.Location = new Point(area.Right - form.Width - 20, area.Top + 20);
                UpdateTopMost();
            };
            using var timer = new System.Windows.Forms.Timer { Interval = 400 };
            timer.Tick += (_, _) => RefreshState();
            form.Controls.AddRange([scope, toggle, notesButton, inventory, contacts, openWeChat, hint]);
            RefreshState();
            timer.Start();
            Application.Run(form);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static bool WorkerIsRunning(string record)
    {
        try
        {
            using var state = JsonDocument.Parse(File.ReadAllText(record));
            using var process = Process.GetProcessById(state.RootElement.GetProperty("Id").GetInt32());
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks.ToString() ==
                state.RootElement.GetProperty("Started").GetString();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or JsonException)
        {
            return false;
        }
    }
}
