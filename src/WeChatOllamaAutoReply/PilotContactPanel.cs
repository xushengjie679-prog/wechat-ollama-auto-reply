using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace WeChatOllamaAutoReply;

internal static class PilotContactPanel
{
    internal static void Show(Form owner, string work, string pause)
    {
        var directory = Path.Combine(work, PilotContactSelection.ProfilesDirectory);
        var selection = Path.Combine(work, PilotContactSelection.FileName);
        try
        {
            var enabled = PilotContactSelection.Read(selection).ToHashSet(StringComparer.OrdinalIgnoreCase);
            using var dialog = new Form
            {
                Text = "客户私聊管理", ClientSize = new Size(520, 380), StartPosition = FormStartPosition.CenterParent,
                Font = owner.Font, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false
            };
            var hint = new Label
            {
                Text = "打开微信，滚动到客户私聊并点开，再回来识别。\n管理时暂停自动回复，关闭后恢复原状态。",
                Dock = DockStyle.Top, Height = 64, Padding = new Padding(9, 6, 0, 0)
            };
            var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, AccessibleName = "已登记的客户私聊" };
            if (Directory.Exists(directory))
            {
                foreach (var path in Directory.EnumerateFiles(directory, "*-header.png"))
                {
                    var name = Path.GetFileName(path)[..^"-header.png".Length];
                    if (PilotContactSelection.HasProfile(directory, name)) list.Items.Add(name, enabled.Contains(name));
                }
            }
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(6) };
            var open = new Button { Text = "打开微信选客户", AutoSize = true };
            var enroll = new Button { Text = "识别当前私聊", AutoSize = true };
            var save = new Button { Text = "保存勾选", AutoSize = true };
            var status = new Label { Dock = DockStyle.Bottom, Height = 49, Padding = new Padding(9, 5, 0, 0) };
            var busy = false;
            dialog.FormClosing += (_, args) => args.Cancel = busy;
            open.Click += async (_, _) =>
            {
                try { await OpenWeChatAsync(); }
                catch (InvalidOperationException ex) { status.Text = ex.Message; }
            };
            enroll.Click += async (_, _) =>
            {
                busy = true;
                open.Enabled = enroll.Enabled = save.Enabled = false;
                try
                {
                    status.Text = "正在核对微信当前聊天…";
                    await OpenWeChatAsync();
                    var name = await EnrollAsync(work, directory);
                    var existing = list.Items.IndexOf(name);
                    if (existing < 0) list.Items.Add(name, true);
                    else list.SetItemChecked(existing, true);
                    status.Text = $"已识别「{name}」。点击「保存勾选」生效。";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    status.Text = ex.Message;
                }
                finally
                {
                    busy = false;
                    open.Enabled = enroll.Enabled = save.Enabled = true;
                    dialog.Activate();
                }
            };
            save.Click += (_, _) =>
            {
                try
                {
                    PilotContactSelection.Save(selection, list.CheckedItems.Cast<string>());
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    status.Text = ex.Message;
                }
            };
            actions.Controls.AddRange([open, enroll, save]);
            dialog.Controls.AddRange([list, status, actions, hint]);
            var wasTopMost = owner.TopMost;
            owner.TopMost = false;
            var marker = Guid.NewGuid().ToString("N");
            var pausedHere = !File.Exists(pause);
            try
            {
                if (pausedHere) File.WriteAllText(pause, marker);
                dialog.ShowDialog(owner);
            }
            finally
            {
                if (!owner.IsDisposed) owner.TopMost = wasTopMost;
                if (pausedHere && File.Exists(pause) && File.ReadAllText(pause) == marker) File.Delete(pause);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            MessageBox.Show(owner, ex.Message, "客户列表暂时无法打开");
        }
    }

    internal static async Task OpenWeChatAsync()
    {
        var processes = Process.GetProcessesByName("Weixin");
        try
        {
            var windows = processes.Where(process => process.MainWindowTitle == "微信")
                .Select(process => process.MainWindowHandle).Where(handle => handle != IntPtr.Zero).Distinct().ToArray();
            if (windows.Length != 1)
                throw new InvalidOperationException("请先从任务栏打开已登录的微信主窗口。");
            var window = windows[0];
            if (IsIconic(window) || IsZoomed(window))
            {
                ShowWindowAsync(window, 9);
            }
            SetForegroundWindow(window);
            for (var attempt = 0; attempt < 10; attempt++)
            {
                if (GetForegroundWindow() == window && !IsIconic(window) && !IsZoomed(window)) return;
                await Task.Delay(100);
            }
            throw new InvalidOperationException("微信未切到前台，请从任务栏点开微信后再试。");
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    private static async Task<string> EnrollAsync(string work, string directory)
    {
        var host = Environment.GetEnvironmentVariable("AICHAT_DOTNET_HOST")
            ?? Path.Combine(work, "dotnet10", "dotnet.exe");
        var info = new ProcessStartInfo(host)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--pilot-enroll-current");
        info.Environment["AICHAT_PILOT_PROFILE_DIR"] = directory;
        info.Environment["AICHAT_OCR_MODELS_DIR"] = Environment.GetEnvironmentVariable("AICHAT_OCR_MODELS_DIR")
            ?? Path.Combine(work, "wechat-ollama-auto-reply", "models");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动微信会话识别。");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            throw new InvalidOperationException("会话识别超时，请确认微信窗口在前台后重试。");
        }
        var name = (await output).Trim().Split('\n').Last().Trim();
        if (process.ExitCode != 0 || !PilotContactSelection.HasProfile(directory, name))
            throw new InvalidOperationException((await error).Trim().Split('\n').FirstOrDefault(line => line.Trim().Length > 0)?.Trim()
                ?? "没有识别到可登记的私聊，请确认微信窗口在前台。");
        return name;
    }
}
