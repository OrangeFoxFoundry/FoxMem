using System.Diagnostics;
using FoxMem.Core.Models;
using FoxMem.Launcher;
using FoxMem.ModelManagement;
using FoxMem.Providers;
using Velopack;
using Velopack.Sources;

namespace FoxMem.Desktop;

// Inside this namespace, the plain name would mean FoxMem.Application.
using Application = System.Windows.Forms.Application;

internal sealed class Launcher : Form
{
    private readonly LocalServices _services = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly System.Windows.Forms.Timer _monitor = new() { Interval = 2000 };
    private readonly UpdateManager _updates = new(new GithubSource(UpdatePolicy.Repository, null, false),
        new UpdateOptions { AllowVersionDowngrade = false, MaximumDeltasBeforeFallback = -1 });
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(510, 0) };
    private readonly Label _news = new() { AutoSize = true, MaximumSize = new Size(510, 0) };
    private readonly Button _open = new() { Text = "Open FoxMem", AutoSize = true, Enabled = false };
    private readonly Button _logs = new() { Text = "Open logs", AutoSize = true };
    private readonly Button _restart = new() { Text = "Save and restart services", AutoSize = true };
    private readonly Button _check = new() { Text = "Check for updates", AutoSize = true };
    private readonly Button _install = new() { Text = "Update and restart", AutoSize = true, Visible = false };
    private readonly CheckBox _automatic = new() { Text = "Check GitHub when FoxMem starts", AutoSize = true };
    private readonly CheckBox _models = new() { Text = "Start local models with FoxMem", AutoSize = true };
    private readonly CheckBox _learn = new() { Text = "Suggest new memories from chat", AutoSize = true };
    private readonly TextBox _server = new();
    private readonly TextBox _chat = new();
    private readonly TextBox _embeddings = new();
    private readonly TableLayoutPanel _files = new() { AutoSize = true, ColumnCount = 3 };
    private readonly FlowLayoutPanel _setup = new()
    {
        AutoSize = true,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        Margin = new Padding(0)
    };
    private readonly ProgressBar _progress = new() { Width = 500, Visible = false, AccessibleName = "Download progress" };
    private readonly Button _setUp = new() { Text = "Set up chat", AutoSize = true, Enabled = false };
    private readonly Button _pause = new() { Text = "Pause download", AutoSize = true, Visible = false };
    private readonly Button _browse = new() { Text = "Just browse memories", AutoSize = true, Enabled = false };
    private readonly LinkLabel _manualLink = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
    private CancellationTokenSource? _download;
    private bool _manual;
    private LauncherSettings _settings = LauncherSettings.Load();
    private UpdateInfo? _available;
    private bool _starting;
    private bool _downloading;

    public Launcher()
    {
        Text = "FoxMem";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        Font = new Font("Segoe UI", 10);
        Padding = new Padding(18);
        var layout = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            WrapContents = false,
            Dock = DockStyle.Fill
        };
        Controls.Add(layout);
        var version = _updates.CurrentVersion?.ToString() ?? "development";
        layout.Controls.Add(Heading($"FoxMem   {version}"));
        layout.Controls.Add(_status);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([_open, _logs]);
        if (OnlineProvider.Available.Count > 0)
        {
            var keys = new Button { Text = "Online model keys...", AutoSize = true };
            keys.Click += (_, _) => ShowOnlineKeys();
            actions.Controls.Add(keys);
        }

        layout.Controls.Add(actions);
        layout.Controls.Add(Heading("Chat and memory"));
        _setup.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(510, 0),
            Text = "Chat with an AI model that runs on this computer. FoxMem will download a small search model " +
                $"({EmbeddingModel.Download.Bytes / 1e6:N0} MB) from Hugging Face, then help you choose a chat model."
        });
        _setup.Controls.Add(_progress);
        var choices = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        choices.Controls.AddRange([_setUp, _pause, _browse]);
        _setup.Controls.Add(choices);
        layout.Controls.Add(_setup);
        layout.Controls.Add(_models);
        var included = File.Exists(LauncherSettings.IncludedServer);
        _server.PlaceholderText = included ? "Included with FoxMem" : "";
        _embeddings.PlaceholderText = included ? "Downloaded by Set up chat" : "";
        AddFile("llama-server", _server, _settings.Server, "llama-server.exe",
            "Runs models on this computer. Part of llama.cpp, a free open source project. " +
            (included ? "Leave this blank unless you need a different build."
                : "The win-vulkan-x64 file suits most graphics cards."),
            "https://github.com/ggml-org/llama.cpp/releases");
        AddFile("Chat GGUF (optional)", _chat, _settings.Chat, "*.gguf",
            "The model you talk to. Leave this blank to download one later in FoxMem.");
        AddFile("Nomic embeddings", _embeddings, _settings.Embeddings, "*.gguf",
            "A small model that helps FoxMem find related memories. Choose the f16 file.",
            "https://huggingface.co/nomic-ai/nomic-embed-text-v1.5-GGUF/tree/main");
        layout.Controls.Add(_files);
        layout.Controls.Add(_learn);
        layout.Controls.Add(_manualLink);
        layout.Controls.Add(_restart);
        layout.Controls.Add(Heading("Updates"));
        layout.Controls.Add(_automatic);
        layout.Controls.Add(_news);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange([_check, _install]);
        layout.Controls.Add(buttons);
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "Minimise to keep FoxMem running. Closing this window stops the services.",
            Margin = new Padding(3, 16, 3, 3)
        });

        _automatic.Checked = _settings.CheckOnStartup;
        _models.Checked = _settings.StartModels;
        // Suggestions still need approval, so new users start with them on.
        _learn.Checked = _settings.Learn || _settings.NeedsSetup;
        ShowChatOptions();
        _models.CheckedChanged += (_, _) => ShowChatOptions();
        _manualLink.LinkClicked += (_, _) =>
        {
            _manual = !_manual;
            // Someone with files to choose wants to use them, so do not greet them with disabled boxes.
            _models.Checked |= _manual && _settings.NeedsSetup;
            ShowChatOptions();
        };
        _setUp.Click += async (_, _) => await SetUpAsync();
        _pause.Click += (_, _) => _download?.Cancel();
        _browse.Click += async (_, _) => await BrowseOnlyAsync();
        _automatic.CheckedChanged += SavePreference;
        _open.Click += async (_, _) => await OpenBrowserAsync();
        _logs.Click += (_, _) => OpenLogs();
        _restart.Click += async (_, _) => await StartAsync(true);
        _check.Click += async (_, _) => await CheckAsync();
        _install.Click += async (_, _) => await InstallAsync();
        _monitor.Tick += (_, _) =>
        {
            if (_services.HasExited)
            {
                _monitor.Stop();
                _open.Enabled = false;
                _status.Text = "A local service stopped. Check the logs, then restart the services.";
                StopServices();
            }
        };

        Shown += async (_, _) =>
        {
            var check = _automatic.Checked ? CheckAsync() : Task.CompletedTask;
            await StartAsync(false);
            await check;
        };
    }

    private Label Heading(string title) => new()
    {
        Text = title,
        AutoSize = true,
        Font = new Font(Font, FontStyle.Bold),
        Margin = new Padding(3, 12, 3, 6)
    };

    private void AddFile(string title, TextBox field, string value, string pattern, string help,
        string? source = null)
    {
        field.Width = 285;
        field.Text = value;
        field.AccessibleName = title;
        var browse = new Button { Text = "Browse...", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = title, Filter = $"{title}|{pattern}" };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                field.Text = dialog.FileName;
            }
        };

        _files.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left });
        _files.Controls.Add(field);
        _files.Controls.Add(browse);

        const string link = "Download page";
        var note = new LinkLabel
        {
            Text = source == null ? help : $"{help} {link}",
            LinkArea = source == null ? new LinkArea(0, 0) : new LinkArea(help.Length + 1, link.Length),
            AutoSize = true,
            MaximumSize = new Size(380, 0),
            Margin = new Padding(3, 0, 3, 10)
        };
        note.LinkClicked += (_, _) => OpenSource(source!);
        // An empty first cell lines the note up with the file box.
        _files.Controls.Add(new Label { AutoSize = true });
        _files.Controls.Add(note);
        _files.SetColumnSpan(note, 2);
    }

    private void OpenSource(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            _status.Text = $"Open {url} in your browser.";
        }
    }

    /// <summary>Keeps file paths out of sight unless the user asks for them or FoxMem cannot set up chat itself.</summary>
    private void ShowChatOptions()
    {
        var guided = _settings.NeedsSetup && !_manual;
        _setup.Visible = guided;
        _models.Visible = _restart.Visible = !guided;
        _files.Visible = _manual || !File.Exists(LauncherSettings.IncludedServer);
        _files.Enabled = _models.Checked;
        _learn.Enabled = guided || _models.Checked;
        _browse.Visible = _download == null && !_settings.BrowseOnly;
        _progress.Visible = _pause.Visible = _download != null;
        _setUp.Visible = _manualLink.Enabled = _download == null;
        _manualLink.Visible = File.Exists(LauncherSettings.IncludedServer);
        _manualLink.Text = _manual ? "Hide model files"
            : _settings.NeedsSetup ? "I already have model files" : "Choose model files";
    }

    private async Task BrowseOnlyAsync()
    {
        try
        {
            var changed = _settings with { BrowseOnly = true };
            changed.Save();
            _settings = changed;
        }
        catch (Exception error)
        {
            _status.Text = error.Message;
        }

        ShowChatOptions();
        await OpenBrowserAsync();
    }

    private async Task SetUpAsync()
    {
        if (_starting || _downloading || _download != null)
        {
            return;
        }

        using var download = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _download = download;
        _install.Enabled = false;
        ShowChatOptions();
        var ready = false;
        try
        {
            if (!File.Exists(_settings.EmbeddingsPath) && !File.Exists(EmbeddingModel.DefaultPath))
            {
                await DownloadSearchModelAsync(download.Token);
            }

            ready = true;
        }
        catch (OperationCanceledException) when (download.IsCancellationRequested)
        {
            _status.Text = "Download paused. Select Set up chat to continue.";
        }
        catch (Exception error)
        {
            _status.Text = error is InvalidDataException ? "The download was damaged. Select Set up chat to try again."
                : "Download interrupted. Check your connection and disk space, then select Set up chat to continue.";
        }
        finally
        {
            _download = null;
        }

        if (_closing.IsCancellationRequested)
        {
            return;
        }

        _install.Enabled = true;
        if (ready)
        {
            // Keep any files the user already chose, and leave the rest blank to use the included ones.
            _server.Text = File.Exists(_settings.Server) ? _settings.Server : "";
            _embeddings.Text = File.Exists(_settings.Embeddings) ? _settings.Embeddings : "";
            _models.Checked = true;
            await StartAsync(true, "setup");
        }

        ShowChatOptions();
    }

    private async Task DownloadSearchModelAsync(CancellationToken token)
    {
        var path = EmbeddingModel.DefaultPath;
        var partial = EmbeddingModel.Partial(path);
        var total = EmbeddingModel.Download.Bytes;
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false });
        var task = EmbeddingModel.DownloadAsync(client, path, token);
        while (!task.IsCompleted)
        {
            var file = new FileInfo(partial);
            var bytes = file.Exists ? file.Length : 0;
            _progress.Value = (int)Math.Min(100, 100 * bytes / total);
            _status.Text = bytes < total ? $"Downloading the search model: {bytes / 1e6:N0} of {total / 1e6:N0} MB"
                : "Checking the download...";
            await Task.WhenAny(task, Task.Delay(500, CancellationToken.None));
        }

        await task;
    }

    private void SavePreference(object? sender, EventArgs args)
    {
        try
        {
            var changed = _settings with { CheckOnStartup = _automatic.Checked };
            changed.Save();
            _settings = changed;
        }
        catch (Exception error)
        {
            _automatic.CheckedChanged -= SavePreference;
            _automatic.Checked = _settings.CheckOnStartup;
            _automatic.CheckedChanged += SavePreference;
            _news.Text = error.Message;
        }
    }

    private async Task OpenBrowserAsync(string page = "")
    {
        string link;
        try
        {
            link = await _services.CreateLinkAsync(page, _closing.Token);
        }
        catch (Exception)
        {
            if (!_closing.IsCancellationRequested)
            {
                _status.Text = "Could not open FoxMem. Close this window, then start FoxMem again.";
            }

            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            CopyLink(link);
        }
    }

    private void CopyLink(string link)
    {
        try
        {
            Clipboard.SetText(link);
            _status.Text = "Could not open your browser. A link is on the clipboard. Paste it within five minutes.";
        }
        catch (Exception)
        {
            _status.Text = "Could not open your browser. Choose a default browser in Windows and try again.";
        }
    }

    private void ShowOnlineKeys()
    {
        using var window = new OnlineKeysWindow(new OnlineAccess(OnlineAccess.DefaultFolder), OnlineProvider.Available);
        window.ShowDialog(this);
    }

    private void OpenLogs()
    {
        var folder = _services.LogFolder ?? ServiceLogs.Root;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            _status.Text = $"Open {folder} in File Explorer.";
        }
    }

    private bool StopServices()
    {
        try
        {
            _services.Stop();
            return true;
        }
        catch (Exception error)
        {
            _status.Text = error.Message;
            return false;
        }
    }

    private async Task StartAsync(bool save, string page = "")
    {
        _starting = true;
        _monitor.Stop();
        _install.Enabled = _restart.Enabled = _open.Enabled = _setUp.Enabled = _browse.Enabled = false;
        try
        {
            if (!StopServices())
            {
                return;
            }

            if (save)
            {
                _settings = _settings with
                {
                    StartModels = _models.Checked,
                    Learn = _learn.Checked,
                    Server = _server.Text.Trim(),
                    Chat = _chat.Text.Trim(),
                    Embeddings = _embeddings.Text.Trim()
                };
                _settings.Save();
            }

            await _services.StartAsync(_settings, ApiKeyStore.GetOrCreate(), text => _status.Text = text,
                _closing.Token);
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            _monitor.Start();
            _open.Enabled = _browse.Enabled = true;
            var choosing = _settings.NeedsSetup && !_settings.BrowseOnly && !save;
            _status.Text = _settings.StartModels ? "Ready. Choose your chat model in FoxMem."
                : choosing ? "FoxMem is ready. Would you like to set up chat?"
                : "Memory browser ready. Local models are off.";
            // On first use, leave this window in front so its choices are not hidden behind the browser.
            if (choosing)
            {
                _setUp.Enabled = true;
                _setUp.Select();
            }
            else
            {
                await OpenBrowserAsync(page);
            }
        }
        catch (Exception error)
        {
            if (!_closing.IsCancellationRequested)
            {
                _status.Text = error.Message;
                StopServices();
            }
        }
        finally
        {
            _starting = false;
            if (!_closing.IsCancellationRequested)
            {
                _install.Enabled = _restart.Enabled = _setUp.Enabled = true;
                ShowChatOptions();
            }
        }
    }

    private async Task CheckAsync()
    {
        _check.Enabled = _install.Visible = false;
        _available = null;
        if (!_updates.IsInstalled)
        {
            _news.Text = "Install FoxMem with Setup.exe to enable updates.";
            return;
        }

        _news.Text = "Checking GitHub...";
        try
        {
            var update = await _updates.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromSeconds(25), _closing.Token);
            if (update == null)
            {
                _news.Text = "No newer Windows release found.";
                return;
            }

            var target = update.TargetFullRelease;
            if (!UpdatePolicy.Accept(_updates.CurrentVersion!.ToString(), target.Version.ToString(),
                target.PackageId, target.FileName, target.SHA256))
            {
                _news.Text = "Unexpected update package. Check the FoxMem releases page.";
                return;
            }

            _available = update;
            _news.Text = $"Version {target.Version} is available ({target.Size / 1048576:N0} MB).";
            _install.Visible = true;
        }
        catch (Exception)
        {
            if (!_closing.IsCancellationRequested)
            {
                _news.Text = "Could not check GitHub. You can keep using FoxMem and try again later.";
            }
        }
        finally
        {
            if (!_closing.IsCancellationRequested)
            {
                _check.Enabled = true;
            }
        }
    }

    private async Task InstallAsync()
    {
        var update = _available;
        if (update == null || _starting || _downloading || _download != null)
        {
            return;
        }

        var question = $"Download FoxMem {update.TargetFullRelease.Version} from GitHub and restart? " +
            "Finish any active chat and save your settings first. Running services will stop.";
        if (MessageBox.Show(this, question, "Update FoxMem", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        _downloading = true;
        _restart.Enabled = _setUp.Enabled = _install.Enabled = _check.Enabled = false;
        try
        {
            _news.Text = "Downloading the update...";
            await _updates.DownloadUpdatesAsync(update, null, _closing.Token);
            _closing.Token.ThrowIfCancellationRequested();
            _monitor.Stop();
            _open.Enabled = false;
            if (StopServices())
            {
                _news.Text = "Restarting FoxMem...";
                _updates.ApplyUpdatesAndRestart(update.TargetFullRelease);
            }
            else
            {
                _news.Text = "Update paused. Close the local services and retry.";
            }
        }
        catch (Exception)
        {
            if (!_closing.IsCancellationRequested)
            {
                _news.Text = "Update failed. Retry the check or restart FoxMem if the services stopped.";
            }
        }
        finally
        {
            _downloading = false;
            if (!_closing.IsCancellationRequested)
            {
                _restart.Enabled = _setUp.Enabled = _install.Enabled = _check.Enabled = true;
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing.Cancel();
        _monitor.Stop();
        if (!StopServices())
        {
            MessageBox.Show(this, _status.Text, "Check running services");
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _monitor.Dispose();
            _services.Dispose();
            _closing.Dispose();
        }

        base.Dispose(disposing);
    }
}
