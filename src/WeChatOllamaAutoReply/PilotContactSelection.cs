using System.Text.Json;

namespace WeChatOllamaAutoReply;

internal static class PilotContactSelection
{
    internal const string FileName = "wechat-approved-contacts.json";
    internal const string ProfilesDirectory = "wechat-pilot-contacts";

    internal static string[] Read(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? [] : [];

    internal static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 60 && name == name.Trim() &&
        !name.Any(char.IsControl) && !name.Contains(',') && !name.Contains('，') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !VisualMessagePolicy.IsGroupChat(name) && !VisualMessagePolicy.IsSystemChat(name) &&
        name is not ("新的朋友" or "微信好友" or "联系人" or "聊天");

    internal static bool HasProfile(string directory, string name) =>
        IsValidName(name) && File.Exists(Path.Combine(directory, name + "-header.png")) &&
        File.Exists(Path.Combine(directory, name + "-avatar.png"));

    internal static void Save(string path, IEnumerable<string> names)
    {
        var selected = names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Any(name => !IsValidName(name))) throw new ArgumentException("有无法识别的私聊名称。");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(selected));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
