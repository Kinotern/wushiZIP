using System.Text.Json;
using System.Text.Json.Serialization;

namespace WushiZip.Core;

[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class ShelfJson : JsonSerializerContext { }

// The platform provides protected storage. No plaintext files or automatic guesses.
public sealed class PasswordShelf(Func<Task<string?>> read, Func<string, Task> write)
{
    private Dictionary<string, string> entries = [];
    private Dictionary<string, string>? undo;
    private string? original;
    private bool loaded;
    public string[] Names => entries.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    public bool CanUndo => undo != null;
    public string Get(string name) => entries[name];

    public async Task LoadAsync()
    {
        var data = await read();
        var values = data == null ? [] : JsonSerializer.Deserialize(data, ShelfJson.Default.DictionaryStringString)
            ?? throw new IOException("密码本内容无效。");
        if (values.Any(p => string.IsNullOrWhiteSpace(p.Key) || string.IsNullOrEmpty(p.Value))) throw new IOException("密码本条目无效。");
        entries = values; original = data; undo = null; loaded = true;
    }

    public Task AddAsync(string name, string value)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80 || name.Any(char.IsControl)) throw new IOException("请输入 1–80 个字符的名称。");
        if (value.Length == 0) throw new IOException("请先填写密码。");
        if (entries.ContainsKey(name)) throw new IOException("名称已存在，请换一个名称。");
        return CommitAsync(new(entries) { [name] = value }, null);
    }

    public Task RemoveAsync(IEnumerable<string> names)
    {
        var next = new Dictionary<string, string>(entries);
        foreach (string name in names) next.Remove(name);
        if (next.Count == entries.Count) throw new IOException("请选择要删除的密码。");
        return CommitAsync(next, entries);
    }

    public Task UndoAsync() => CommitAsync(undo ?? throw new IOException("没有可撤销的删除。"), null);

    private async Task CommitAsync(Dictionary<string, string> next, Dictionary<string, string>? previous)
    {
        if (!loaded || await read() != original) throw new IOException("密码本已变化，请重新打开。");
        var data = JsonSerializer.Serialize(next, ShelfJson.Default.DictionaryStringString);
        await write(data);
        entries = next; original = data; undo = previous;
    }
}
