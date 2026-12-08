# 微信 AI 自动回复助手

一个在 Windows 上运行的微信私聊助手。通过窗口截图、OCR 和桌面输入识别已勾选的私聊。本地 Ollama 负责生成回复。

- 控制面板支持暂停、恢复、最小化和选择已登记的私聊。
- 支持按款式、颜色、尺码记录库存和预计补货日期。
- 可在私聊中确认商品、数量和收货信息，并在待办与待转达面板里查看或清理记录。
- 依赖微信窗口布局，微信升级后需要重新验证识别和送达。

## 如何在 Windows 上打开

1. 从 GitHub 仓库的 **Code → Download ZIP** 下载并解压源码。
2. 安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 [Ollama](https://ollama.com/download/windows)，运行 `ollama pull qwen2.5:1.5b`。
3. 按 [OCR 模型清单](models/README.md) 将四个文件放入 `models` 文件夹。
4. 先登录电脑版微信并保持主窗口可见，然后双击 `Start.cmd`。程序默认暂停。
5. 打开微信中的目标私聊，在面板里点「选择客户私聊」登记并勾选。确认对象后，再通过面板开启自动回复。建议用自己的测试账号验证一次实际收发。

启动器只连接 `127.0.0.1:11434`。已安装其他兼容模型时，可通过环境变量 `AICHAT_MODEL` 指定模型。若启动失败，请查看 `%LOCALAPPDATA%\WeChatOllamaAssistant\wechat-pilot-error.log`。

## 自检与开发

```powershell
dotnet test AIChat.slnx --configuration Release
dotnet run --project src/WeChatOllamaAutoReply -- --ocr-check
```

自检无需发送消息。代码测试覆盖消息识别、联系人校验、休眠恢复相关状态、待办、库存与地址采集逻辑。实际送达取决于微信窗口、输入状态和 OCR，部署后需在当前电脑验证。

联系人、头像、聊天日志、交易记录和库存数据保存在本机用户目录。请勿将这些文件上传到公开仓库。项目使用 MIT 许可，基于 [Jeas-Code 的原项目](https://github.com/Jeas-Code/wechat-ollama-auto-reply) 继续开发。更多依赖说明见 [第三方声明](THIRD_PARTY_NOTICES.md)。
