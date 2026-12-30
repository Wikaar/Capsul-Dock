using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WikarIsland.Services;

public sealed class TodoItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

/// <summary>Список дел: todo.json рядом с заметками. Сделанные дела остаются внизу, пока их не уберут.</summary>
public sealed class TodoService
{
    private readonly string _path;
    private readonly Action<Exception>? _failed;
    private List<TodoItem>? _items;

    /// <param name="path">Где хранить.</param>
    /// <param name="failed">Файл не прочитался или не записался — в журнал.</param>
    public TodoService(string path, Action<Exception>? failed = null)
    {
        _path = path;
        _failed = failed;
    }

    public event Action? Changed;

    /// <summary>Сначала несделанные, в каждой группе — в порядке добавления.</summary>
    public IReadOnlyList<TodoItem> Items => Load().OrderBy(i => i.Done).ToList();

    public int Left => Load().Count(i => !i.Done);

    public void Add(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        Load().Add(new TodoItem { Text = text });
        Save();
    }

    public void SetDone(TodoItem item, bool done)
    {
        item.Done = done;
        Save();
    }

    public void Remove(TodoItem item)
    {
        Load().Remove(item);
        Save();
    }

    public void ClearDone()
    {
        Load().RemoveAll(i => i.Done);
        Save();
    }

    private List<TodoItem> Load()
    {
        if (_items != null) return _items;
        try
        {
            if (File.Exists(_path)) _items = JsonSerializer.Deserialize<List<TodoItem>>(File.ReadAllText(_path));
        }
        catch (Exception ex)
        {
            _failed?.Invoke(ex);
            // испорченный или занятый файл откладываем, а не затираем
            try { File.Copy(_path, _path + ".broken", true); } catch (Exception copy) { _failed?.Invoke(copy); }
        }
        return _items ??= new List<TodoItem>();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _path, true);
        }
        catch (Exception ex)
        {
            _failed?.Invoke(ex);
        }
        Changed?.Invoke();
    }
}
