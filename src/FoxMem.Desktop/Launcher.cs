using System.Diagnostics;
using Velopack;
using Velopack.Sources;

namespace FoxMem.Desktop;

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
        layout.Controls.Add(actions);
        layout.Controls.Add(Heading("Chat and memory"));
        layout.Controls.Add(_models);
        AddFile("llama-server", _server, _settings.Server, "llama-server.exe",
            "Runs models on this computer. Part of llama.cpp, a free open source project. " +
            "The win-vulkan-x64 file suits most graphics cards.",
            "https://github.com/ggml-org/llama.cpp/releases");
        AddFile("Chat GGUF (optional)", _chat, _settings.Chat, "*.gguf",
            "The model you talk to. Leave this blank to download one later in FoxMem.");
        AddFile("Nomic embeddings", _embeddings, _settings.Embeddings, "*.gguf",
            "A small model that helps FoxMem find related memories. Choose the f16 file.",
            "https://huggingface.co/nomic-ai/nomic-embed-text-v1.5-GGUF/tree/main");
        layout.Controls.Add(_files);
        layout.Controls.Add(_learn);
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
        _learn.Checked = _settings.Learn;
        _files.Enabled = _learn.Enabled = _models.Checked;
        _models.CheckedChanged += (_, _) => _files.Enabled = _learn.Enabled = _models.Checked;
        _automatic.CheckedChanged += SavePreference;
        _open.Click += (_, _) => OpenBrowser();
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

    private void OpenBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo(LocalServices.Home) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            _status.Text = $"Open {LocalServices.Home} in your browser.";
        }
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

    private async Task StartAsync(bool save)
    {
        _starting = true;
        _monitor.Stop();
        _install.Enabled = _restart.Enabled = _open.Enabled = false;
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

            await _services.StartAsync(_settings, LauncherSettings.GetApiKey(), text => _status.Text = text,
                _closing.Token);
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            _monitor.Start();
            _open.Enabled = true;
            _status.Text = _settings.StartModels ? "Ready. Choose your chat model in FoxMem." : "Memory browser ready. Local models are off.";
            OpenBrowser();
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
                _install.Enabled = _restart.Enabled = true;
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
        if (update == null || _starting || _downloading)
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
        _restart.Enabled = _install.Enabled = _check.Enabled = false;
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
                _restart.Enabled = _install.Enabled = _check.Enabled = true;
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
