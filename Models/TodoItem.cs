using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace TodayTodo.Models;

public enum TodoPriority
{
    Low = 0,
    Medium = 1,
    High = 2
}

public class TodoItem : INotifyPropertyChanged
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _title = string.Empty;
    private bool _isCompleted;
    private TodoPriority _priority = TodoPriority.Medium;
    private DateTime _createdAt = DateTime.Now;
    private DateTime? _completedAt;
    private bool _isCarriedOver;
    private int _sortOrder;
    private bool _isEditing;

    public string Id
    {
        get => _id;
        set => SetField(ref _id, value);
    }

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    public bool IsCompleted
    {
        get => _isCompleted;
        set
        {
            if (SetField(ref _isCompleted, value))
            {
                CompletedAt = value ? DateTime.Now : null;
            }
        }
    }

    public TodoPriority Priority
    {
        get => _priority;
        set
        {
            if (SetField(ref _priority, value))
            {
                OnPropertyChanged(nameof(PriorityLabel));
                OnPropertyChanged(nameof(PriorityColorHex));
            }
        }
    }

    public DateTime CreatedAt
    {
        get => _createdAt;
        set => SetField(ref _createdAt, value);
    }

    public DateTime? CompletedAt
    {
        get => _completedAt;
        set => SetField(ref _completedAt, value);
    }

    public bool IsCarriedOver
    {
        get => _isCarriedOver;
        set => SetField(ref _isCarriedOver, value);
    }

    public int SortOrder
    {
        get => _sortOrder;
        set => SetField(ref _sortOrder, value);
    }

    [JsonIgnore]
    public bool IsEditing
    {
        get => _isEditing;
        set => SetField(ref _isEditing, value);
    }

    [JsonIgnore]
    public string PriorityLabel => Priority switch
    {
        TodoPriority.High => "高",
        TodoPriority.Medium => "中",
        _ => "低"
    };

    [JsonIgnore]
    public string PriorityColorHex => Priority switch
    {
        TodoPriority.High => "#FF6B6B",
        TodoPriority.Medium => "#F59E0B",
        _ => "#60A5FA"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

public class AppSettings
{
    public bool IsTopmost { get; set; } = true;
    public bool IsClickThrough { get; set; } = false;
    public bool IsDarkTheme { get; set; } = true;
    public double WindowOpacity { get; set; } = 0.94;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 360;
    public double WindowHeight { get; set; } = 520;
    public bool IsCollapsed { get; set; } = false;
}

public class TodoStoreData
{
    public string LastActiveDate { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public AppSettings Settings { get; set; } = new();
    public List<TodoItem> Items { get; set; } = new();
}

public class ArchiveDayRecord
{
    public string Date { get; set; } = string.Empty;
    public DateTime ArchivedAt { get; set; } = DateTime.Now;
    public List<TodoItem> CompletedItems { get; set; } = new();
}

public record RolloverResult(bool RolledOver, string? PreviousDate, int ArchivedCount, int CarriedOverCount);
