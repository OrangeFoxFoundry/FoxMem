using System.Text.Json;
using FoxMem.Core.Models;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace FoxMem.Web.Components;

public partial class BackupSection : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private BackupStatus? _status;
    private BackupUpload? _upload;
    private bool _undoing;
    private int _input;
    private string? _busy;
    private string? _done;
    private string? _error;
    private bool Busy => _busy != null;

    protected override Task OnInitializedAsync() => RunAsync("Loading backups…", RefreshAsync);

    // A plain link cannot prove the browser is signed in, so the signed-in app asks for a one-time ticket and
    // navigates to it. Another port that only has the cookie cannot get a ticket.
    private void Save()
    {
        var ticket = SignIn.IssueDownloadTicket();
        Navigation.NavigateTo($"backup/file?ticket={ticket}", forceLoad: true);
    }

    private async Task RefreshAsync(CancellationToken ct) => _status = await Api.GetStatusAsync(ct);

    private Task ChooseAsync(InputFileChangeEventArgs change) => RunAsync("Checking the backup…", async ct =>
    {
        try
        {
            await ClearAsync(ct);
            await using var file = change.File.OpenReadStream(long.MaxValue, ct);
            _upload = await Api.UploadAsync(file, ct);
            await RefreshAsync(ct);
        }
        finally
        {
            // A new input lets the user choose the same file again.
            _input++;
        }
    });

    private Task AskToUndoAsync() => RunAsync("Checking your data…", async ct =>
    {
        await ClearAsync(ct);
        await RefreshAsync(ct);
        _undoing = _status?.Previous != null;
    });

    private Task ConfirmAsync() => RunAsync("Replacing your data…", async ct =>
    {
        var undoing = _undoing;
        var upload = _upload;
        _undoing = false;
        _upload = null;
        if (undoing)
        {
            await Api.UndoAsync(ct);
        }
        else if (upload != null)
        {
            await Api.RestoreAsync(upload.Id, ct);
        }

        _done = (undoing ? "Restore undone." : "Backup restored.") + " Refresh any other open FoxMem tabs.";
        await RefreshAsync(ct);
    });

    private Task CancelAsync() => RunAsync("Cancelling…", ClearAsync);

    private async Task ClearAsync(CancellationToken ct)
    {
        _undoing = false;
        if (_upload is { } upload)
        {
            _upload = null;
            await Api.DiscardAsync(upload.Id, ct);
        }
    }

    private async Task RunAsync(string label, Func<CancellationToken, Task> action)
    {
        if (Busy)
        {
            return;
        }

        _busy = label;
        _done = null;
        _error = null;
        try
        {
            await action(_stop.Token);
        }
        catch (InvalidDataException ex)
        {
            _error = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException
            or IOException or JSException)
        {
            _error = "Could not reach FoxMem or read the file. Check that FoxMem is running, then try again.";
        }
        finally
        {
            _busy = null;
        }
    }

    private static string Describe(BackupSummary summary) =>
        $"{Count(summary.Chats, "chat", "chats")} and {Count(summary.Memories, "memory", "memories")}";

    private static string Count(int number, string one, string many) => $"{number:N0} {(number == 1 ? one : many)}";

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
