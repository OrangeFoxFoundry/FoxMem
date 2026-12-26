namespace FoxMem.ModelManagement;

public sealed record ModelStatus(LocalModel[] Library, string? Active, ModelOptions Options,
    DownloadState[] Downloads, long DiskFree, long WorkingSet, bool Changing, ModelLoad? Loading, string? LoadError);

public sealed record ModelLoad(string Id, DateTimeOffset StartedAt);

public sealed record ModelSelection(string Id);
public sealed record ModelImport(string Path);
