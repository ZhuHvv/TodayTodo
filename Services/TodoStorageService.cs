using System.IO;
using System.Text.Json;
using System.Threading;
using TodayTodo.Models;

namespace TodayTodo.Services;

public class TodoStorageService
{
    private const string FileMutexName = "Global\\TodayTodo_DataFile_Mutex_v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string DataDirectory { get; }
    public string DataFilePath { get; }
    public string ArchiveDirectory { get; }
    public DateTime LastSelfWriteUtc { get; private set; } = DateTime.MinValue;

    public TodoStorageService()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        DataDirectory = Path.Combine(localAppData, "TodayTodo");
        DataFilePath = Path.Combine(DataDirectory, "data.json");
        ArchiveDirectory = Path.Combine(DataDirectory, "archive");
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ArchiveDirectory);
    }

    private static T WithFileLock<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, FileMutexName);
        bool acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            return action();
        }
        finally
        {
            if (acquired)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    public TodoStoreData Load()
    {
        return WithFileLock(() =>
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (!File.Exists(DataFilePath))
                    {
                        return CreateInitialData();
                    }

                    using var fs = new FileStream(DataFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs);
                    var json = sr.ReadToEnd();
                    var data = JsonSerializer.Deserialize<TodoStoreData>(json, JsonOptions);
                    if (data is null)
                    {
                        return CreateInitialData();
                    }

                    data.Settings ??= new AppSettings();
                    data.Items ??= new List<TodoItem>();
                    if (string.IsNullOrWhiteSpace(data.LastActiveDate))
                    {
                        data.LastActiveDate = DateTime.Today.ToString("yyyy-MM-dd");
                    }
                    return data;
                }
                catch (IOException) when (attempt < 2)
                {
                    Thread.Sleep(60);
                }
                catch
                {
                    return CreateInitialData();
                }
            }
            return CreateInitialData();
        });
    }

    public void Save(TodoStoreData data)
    {
        WithFileLock(() =>
        {
            try
            {
                Directory.CreateDirectory(DataDirectory);
                var tempPath = DataFilePath + ".tmp";
                var json = JsonSerializer.Serialize(data, JsonOptions);
                LastSelfWriteUtc = DateTime.UtcNow;
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, DataFilePath, overwrite: true);
                LastSelfWriteUtc = DateTime.UtcNow;
            }
            catch
            {
                // Ignore transient IO failures during rapid saves
            }
            return true;
        });
    }

    /// <summary>
    /// Safely adds a new item from CLI / external caller under the cross-process file lock.
    /// </summary>
    public TodoItem AddItemExternal(string title, TodoPriority priority)
    {
        return WithFileLock(() =>
        {
            var data = Load();
            CheckAndRollover(data);

            var incomplete = data.Items.Where(i => !i.IsCompleted).ToList();
            var nextOrder = incomplete.Count == 0 ? 0 : incomplete.Max(i => i.SortOrder) + 1;

            var item = new TodoItem
            {
                Title = title.Trim(),
                Priority = priority,
                CreatedAt = DateTime.Now,
                SortOrder = nextOrder
            };
            data.Items.Add(item);
            Save(data);
            return item;
        });
    }

    /// <summary>
    /// Checks if the current date has advanced past LastActiveDate.
    /// Archives completed items to archive/yyyy-MM-dd.json and carries over incomplete items.
    /// </summary>
    public RolloverResult CheckAndRollover(TodoStoreData data, DateTime? nowOverride = null)
    {
        var todayStr = (nowOverride ?? DateTime.Today).ToString("yyyy-MM-dd");
        if (string.Equals(data.LastActiveDate, todayStr, StringComparison.Ordinal))
        {
            return new RolloverResult(false, null, 0, 0);
        }

        var previousDate = string.IsNullOrWhiteSpace(data.LastActiveDate)
            ? DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd")
            : data.LastActiveDate;

        var completedItems = data.Items.Where(i => i.IsCompleted).ToList();
        var incompleteItems = data.Items.Where(i => !i.IsCompleted).ToList();

        if (completedItems.Count > 0)
        {
            SaveArchive(previousDate, completedItems);
        }

        foreach (var item in incompleteItems)
        {
            item.IsCarriedOver = true;
        }

        data.Items = incompleteItems;
        data.LastActiveDate = todayStr;
        Save(data);

        return new RolloverResult(true, previousDate, completedItems.Count, incompleteItems.Count);
    }

    private void SaveArchive(string dateStr, List<TodoItem> completedItems)
    {
        try
        {
            Directory.CreateDirectory(ArchiveDirectory);
            var archivePath = Path.Combine(ArchiveDirectory, $"{dateStr}.json");

            ArchiveDayRecord record;
            if (File.Exists(archivePath))
            {
                var existingJson = File.ReadAllText(archivePath);
                record = JsonSerializer.Deserialize<ArchiveDayRecord>(existingJson, JsonOptions)
                         ?? new ArchiveDayRecord { Date = dateStr };
            }
            else
            {
                record = new ArchiveDayRecord { Date = dateStr };
            }

            var existingIds = record.CompletedItems.Select(x => x.Id).ToHashSet();
            foreach (var item in completedItems)
            {
                if (existingIds.Add(item.Id))
                {
                    record.CompletedItems.Add(item);
                }
            }
            record.ArchivedAt = DateTime.Now;

            var json = JsonSerializer.Serialize(record, JsonOptions);
            File.WriteAllText(archivePath, json);
        }
        catch
        {
            // Keep rollover resilient even if archive write fails
        }
    }

    private static TodoStoreData CreateInitialData()
    {
        return new TodoStoreData
        {
            LastActiveDate = DateTime.Today.ToString("yyyy-MM-dd"),
            Settings = new AppSettings(),
            Items = new List<TodoItem>
            {
                new()
                {
                    Title = "欢迎使用今日待办！点击左侧圆圈可勾选完成",
                    Priority = TodoPriority.Medium,
                    SortOrder = 0
                },
                new()
                {
                    Title = "双击任务文字可编辑，悬停可切换优先级或删除",
                    Priority = TodoPriority.Low,
                    SortOrder = 1
                },
                new()
                {
                    Title = "窗口默认置顶，可随时最小化、折叠或收起到托盘",
                    Priority = TodoPriority.High,
                    SortOrder = 2
                }
            }
        };
    }
}
