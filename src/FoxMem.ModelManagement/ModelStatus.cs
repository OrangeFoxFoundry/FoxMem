namespace FoxMem.ModelManagement;

public sealed record ModelStatus(LocalModel[] Library, string? Active, ModelOptions Options,
    DownloadState[] Downloads, long DiskFree, long WorkingSet);

public sealed record ModelSelection(string Id);
public sealed record ModelImport(string Path);
