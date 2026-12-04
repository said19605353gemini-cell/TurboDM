namespace TurboDM.Core.Models;

public enum DownloadStatus
{
    Queued,
    Probing,
    Downloading,
    Merging,
    Paused,
    Completed,
    Error
}

public enum DownloadCategory
{
    All,
    Compressed,
    Documents,
    Music,
    Programs,
    Video,
    Other
}

public enum SegmentStatus
{
    Pending,
    Connecting,
    Downloading,
    Completed,
    Paused,
    Error
}

public enum DuplicateFileRule
{
    AutoRename,
    Overwrite,
    Ask
}

public enum PostCompletionAction
{
    None,
    OpenFile,
    OpenFolder,
    ExitApp,
    SleepSystem,
    ShutdownSystem
}

public enum ProxyMode
{
    System,
    None,
    Manual
}

public enum AppTheme
{
    Dark,
    Light
}

public enum AppLanguage
{
    Turkish,
    English
}
