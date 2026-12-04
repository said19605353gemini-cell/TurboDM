using System.Text.Json.Serialization;

namespace TurboDM.Core.Models;

public sealed class DownloadQueue
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Ana Kuyruk";
    public int MaxConcurrent { get; set; } = 3;
    public bool ScheduleEnabled { get; set; }
    public TimeSpan StartTime { get; set; } = new(2, 0, 0);
    public TimeSpan StopTime { get; set; } = new(7, 0, 0);
    public bool UseStopTime { get; set; }
    public List<DayOfWeek> ActiveDays { get; set; } =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday,
        DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    ];
    public PostCompletionAction CompletionAction { get; set; } = PostCompletionAction.None;
    public List<string> ItemIds { get; set; } = [];

    [JsonIgnore]
    public bool IsRunning { get; set; }
}
