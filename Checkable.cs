using System.ComponentModel;
using System.Text.Json.Serialization;

namespace UpRoot.Services;

/// <summary>A list row that can be ticked for an action on several rows at once (delete, remove, end …).</summary>
public abstract class Checkable : INotifyPropertyChanged
{
    private bool _isChecked;

    [JsonIgnore]
    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked == value) return; _isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The ticked rows; with none ticked, the selected row (so one row still works without ticking).</summary>
    public static List<T> Targets<T>(IEnumerable<T>? rows, T? selected) where T : Checkable
    {
        var list = rows?.Where(r => r.IsChecked).ToList() ?? new List<T>();
        if (list.Count == 0 && selected != null) list.Add(selected);
        return list;
    }

    /// <summary>State for a "select all" box: true (all), false (none) or null (some).</summary>
    public static bool? AllState<T>(IEnumerable<T>? rows) where T : Checkable
    {
        var l = rows?.ToList() ?? new List<T>();
        if (l.Count == 0) return false;
        int n = l.Count(r => r.IsChecked);
        return n == 0 ? false : n == l.Count ? true : null;
    }
}
