using FoxMem.Core.Models;
using FoxMem.Providers;

namespace FoxMem.Desktop;

/// <summary>Asks for the API keys of online providers here, so that they are never typed into a browser.</summary>
internal sealed class OnlineKeysWindow : Form
{
    private readonly OnlineAccess _access;
    private readonly FlowLayoutPanel _layout = new()
    {
        FlowDirection = FlowDirection.TopDown,
        AutoSize = true,
        WrapContents = false,
        Dock = DockStyle.Fill
    };

    public OnlineKeysWindow(OnlineAccess access, IEnumerable<OnlineProvider> providers)
    {
        _access = access;
        Text = "Online model keys";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Font = new Font("Segoe UI", 10);
        Padding = new Padding(18);
        Controls.Add(_layout);
        _layout.Controls.Add(Note("To chat with an online model, add your own API key, then turn the provider on in " +
            "FoxMem's Settings page. The key is encrypted for your Windows account, and backups don't include it."));
        foreach (var provider in providers)
        {
            AddProvider(provider);
        }

        var close = new Button
        {
            Text = "Close",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(3, 16, 3, 3)
        };
        _layout.Controls.Add(close);
        CancelButton = close;
    }

    private static Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(510, 0) };

    private void AddProvider(OnlineProvider provider)
    {
        var field = new TextBox
        {
            Width = 285,
            MaxLength = 1000,
            UseSystemPasswordChar = true,
            AccessibleName = $"{provider.Name} API key"
        };
        var save = new Button { Text = "Save key", AutoSize = true, Enabled = false };
        var remove = new Button { Text = "Remove", AutoSize = true };
        var status = Note("");

        void ShowState(string? message = null)
        {
            var hasKey = _access.GetKey(provider) is not null;
            field.PlaceholderText = hasKey ? "Paste a new key to replace it" : "Paste your API key";
            remove.Enabled = hasKey;
            status.Text = message ?? (hasKey ? $"{provider.Name} key saved." : $"No {provider.Name} key saved.");
        }

        void Change(Action change, string message)
        {
            try
            {
                change();
                field.Clear();
                ShowState(message);
            }
            catch (InvalidDataException error)
            {
                ShowState(error.Message);
            }
            catch (Exception)
            {
                ShowState("Could not change the saved key. Check that you can write to the FoxMem data folder.");
            }
        }

        field.TextChanged += (_, _) => save.Enabled = field.Text.Trim().Length > 0;
        save.Click += (_, _) => Change(() => _access.SaveKey(provider, field.Text),
            $"{provider.Name} key saved. You can turn {provider.Name} on in Settings.");
        remove.Click += (_, _) => Change(() => _access.RemoveKey(provider),
            $"{provider.Name} key removed from this computer. To cancel it, delete it in your {provider.Name} account.");

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
        row.Controls.AddRange([
            new Label { Text = provider.Name, AutoSize = true, MinimumSize = new Size(80, 0), Margin = new Padding(3, 8, 3, 3) },
            field, save, remove
        ]);
        _layout.Controls.Add(row);
        _layout.Controls.Add(status);
        ShowState();
    }
}
