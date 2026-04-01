using System.ComponentModel;
using LivePostSalesWorker.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO;

namespace LivePostSalesWorker;

public class MainForm : Form
{
    private readonly ISyncRepository _syncRepository;
    private readonly ILogger<MainForm> _logger;
    private readonly SyncSettings _settings;

    private CancellationTokenSource? _cancellationTokenSource;
    private Task? _backgroundTask;

    // UI Controls
    private Label _lblStatus;
    private Button _btnStart;
    private Button _btnStop;
    private NotifyIcon _notifyIcon;
    private MenuStrip _menuStrip;
    private ToolStripMenuItem _settingsMenu;
    private ToolStripMenuItem _syncIntervalMenu;

    public MainForm(ISyncRepository syncRepository, ILogger<MainForm> logger, IOptions<SyncSettings> settings)
    {
        _syncRepository = syncRepository;
        _logger = logger;
        _settings = settings.Value;

        InitializeComponents();
        LoadAppIcon();
    }

    private void InitializeComponents()
    {
        this.Text = "LivePostSales - TaskMonitor";
        this.Size = new Size(350, 200);
        this.FormBorderStyle = FormBorderStyle.FixedDialog;
        this.MaximizeBox = false;

        _lblStatus = new Label
        {
            Text = "Status: Idle",
            Location = new Point(20, 20),
            AutoSize = true,
            Font = new Font(this.Font, FontStyle.Bold)
        };
        this.Controls.Add(_lblStatus);

        _btnStart = new Button
        {
            Text = "Start Sync",
            Location = new Point(20, 60),
            Size = new Size(100, 30),
            BackColor = Color.LightGreen
        };
        _btnStart.Click += BtnStart_Click;
        this.Controls.Add(_btnStart);

        _btnStop = new Button
        {
            Text = "Stop Sync",
            Location = new Point(140, 60),
            Size = new Size(100, 30),
            BackColor = Color.LightPink,
            Enabled = false
        };
        _btnStop.Click += BtnStop_Click;
        this.Controls.Add(_btnStop);

        // Menu System
        _menuStrip = new MenuStrip();
        _settingsMenu = new ToolStripMenuItem("Settings");
        _syncIntervalMenu = new ToolStripMenuItem("Sync Interval");

        int[] intervals = { 1, 5, 10, 20, 30, 60 };
        foreach (int interval in intervals)
        {
            var item = new ToolStripMenuItem($"{interval} Second" + (interval > 1 ? "s" : ""))
            {
                Tag = interval,
                Checked = (_settings.SyncIntervalSeconds == interval)
            };
            item.Click += SyncInterval_Click;
            _syncIntervalMenu.DropDownItems.Add(item);
        }

        _settingsMenu.DropDownItems.Add(_syncIntervalMenu);
        _menuStrip.Items.Add(_settingsMenu);
        this.MainMenuStrip = _menuStrip;
        this.Controls.Add(_menuStrip);

        // Notify Icon
        _notifyIcon = new NotifyIcon
        {
            Text = "LivePostSales Background Sync",
            Visible = true
        };
        _notifyIcon.DoubleClick += NotifyIcon_DoubleClick;

        this.Resize += MainForm_Resize;
        this.FormClosing += MainForm_FormClosing;
    }

    private void BtnStart_Click(object? sender, EventArgs e)
    {
        _lblStatus.Text = "Status: Running...";
        _lblStatus.ForeColor = Color.Green;
        _btnStart.Enabled = false;
        _btnStop.Enabled = true;

        _cancellationTokenSource = new CancellationTokenSource();
        _backgroundTask = Task.Run(async () => await RunBackgroundSyncAsync(_cancellationTokenSource.Token));
    }

    private void BtnStop_Click(object? sender, EventArgs e)
    {
        _lblStatus.Text = "Status: Stopping...";
        _btnStop.Enabled = false;
        
        // Signal the cancellation token
        _cancellationTokenSource?.Cancel();
        
        // The background task loop periodically checks the token, when it ends it will fire a continuation to re-enable the UI
    }

    private async Task RunBackgroundSyncAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                int delayMs = _settings.SyncIntervalSeconds < 1 ? 1_000 : _settings.SyncIntervalSeconds * 1000;
                try
                {
                    _logger.LogInformation("Starting sync cycle triggered by UI Event Loop...");

                    int invoiceDetailsCount = await _syncRepository.UpdateInvoiceDetailsAsync(token);
                    int salesTransCount = await _syncRepository.UpdateSalesTransAsync(token);
                    int periodTransCount = await _syncRepository.UpdatePeriodTransAsync(token);

                    _logger.LogInformation($"Successfully updated (Invoices: {invoiceDetailsCount}, Sales: {salesTransCount}, Period: {periodTransCount})");
                    
                    // Update UI safely on main thread using Invoke
                    if (this.IsHandleCreated && !this.IsDisposed)
                    {
                         this.Invoke(() => {
                            if (_cancellationTokenSource != null && !_cancellationTokenSource.IsCancellationRequested)
                            {
                                 _lblStatus.Text = $"Status: Running (Last Sync: {DateTime.Now:HH:mm:ss})";
                            }
                         });
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "An error occurred during UI-triggered synchronization cycle.");
                }

                await Task.Delay(delayMs, token);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected gracefully terminated
        }
        finally
        {
            // Restore UI State when loop is cleanly broken
            if (this.IsHandleCreated && !this.IsDisposed)
            {
                this.Invoke(() =>
                {
                     _btnStart.Enabled = true;
                     _btnStop.Enabled = false;
                     _lblStatus.Text = "Status: Idle";
                     _lblStatus.ForeColor = Color.Black;
                });
            }
            _cancellationTokenSource?.Dispose();           
            _cancellationTokenSource = null;
        }
    }

    private void MainForm_Resize(object? sender, EventArgs e)
    {
        // When minimized, hide from taskbar to emulate System Tray behavior
        if (this.WindowState == FormWindowState.Minimized)
        {
            this.Hide();
            _notifyIcon.ShowBalloonTip(3000, "LivePostSales", "Application is actively running in background.", ToolTipIcon.Info);
        }
    }

    private void NotifyIcon_DoubleClick(object? sender, EventArgs e)
    {
        // Restore window on tray icon double click
        this.Show();
        this.WindowState = FormWindowState.Normal;
        this.Activate();
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && _backgroundTask != null && !_backgroundTask.IsCompleted)
        {
            var dialogResult = MessageBox.Show("Application is actively syncing database records. Are you sure you wish to exit?", "Warning", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            
            if (dialogResult == DialogResult.No)
            {
                e.Cancel = true;
                return;
            }
        }
        
        // Hard exit, ensure task cleanly unwinds prior to process terminating
        _cancellationTokenSource?.Cancel();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }

    private void LoadAppIcon()
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Synchronize_16x16.ico");
            if (File.Exists(iconPath))
            {
                var icon = new Icon(iconPath);
                this.Icon = icon;
                _notifyIcon.Icon = icon;
                _settingsMenu.Image = icon.ToBitmap();
            }
            else
            {
                _notifyIcon.Icon = SystemIcons.Application;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load application icon.");
            _notifyIcon.Icon = SystemIcons.Application;
        }
    }

    private void SyncInterval_Click(object? sender, EventArgs e)
    {
        if (sender is ToolStripMenuItem clickedItem && clickedItem.Tag is int seconds)
        {
            // Update Checkmarks
            foreach (ToolStripMenuItem item in _syncIntervalMenu.DropDownItems)
            {
                item.Checked = (item == clickedItem);
            }

            SaveSyncSettings(seconds);
            _lblStatus.Text = $"Status: Interval updated to {seconds}s";
        }
    }

    private void SaveSyncSettings(int seconds)
    {
        _settings.SyncIntervalSeconds = seconds;
        try
        {
            string configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (File.Exists(configPath))
            {
                string json = File.ReadAllText(configPath);
                var jsonNode = JsonNode.Parse(json);
                if (jsonNode?["SyncSettings"] is JsonObject syncSettings)
                {
                    syncSettings["SyncIntervalSeconds"] = seconds;
                    var options = new JsonSerializerOptions { WriteIndented = true };
                    File.WriteAllText(configPath, jsonNode.ToJsonString(options));
                    _logger.LogInformation($"Saved new SyncIntervalSeconds: {seconds} to appsettings.json");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings to appsettings.json");
        }
    }
}
