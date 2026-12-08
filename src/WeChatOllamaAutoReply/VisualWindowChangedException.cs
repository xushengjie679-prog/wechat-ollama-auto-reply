namespace WeChatOllamaAutoReply;

// A temporary desktop change is recoverable; ambiguous send confirmation is not.
internal sealed class VisualWindowChangedException(string message) : InvalidOperationException(message);
