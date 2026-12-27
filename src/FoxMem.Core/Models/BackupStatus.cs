namespace FoxMem.Core.Models;

/// <summary>What a backup holds, or what FoxMem holds now.</summary>
public sealed record BackupSummary(DateTimeOffset CreatedAt, int Chats, int Memories);

/// <param name="Current">The data in use now.</param>
/// <param name="Previous">The data that the last restore replaced, if there was one.</param>
public sealed record BackupStatus(BackupSummary Current, BackupSummary? Previous);

/// <summary>A checked file that is waiting for the user to confirm the restore.</summary>
public sealed record BackupUpload(Guid Id, BackupSummary Summary);
