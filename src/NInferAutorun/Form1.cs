using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace NInferAutorun;

public sealed class MainForm : Form
{
    private readonly StoreData _store;
    private readonly ProxyEngine _proxy;
    private readonly bool _startHidden;
    private bool _exiting;
    private NotifyIcon _tray = null!;

    // Control tab controls
    private Label _statusLabel = null!;
    private Label _loadedLabel = null!;
    private Button _listenerBtn = null!;
    private ComboBox _loadCombo = null!;
    private TextBox _rootTxt = null!, _saveFolderTxt = null!;
    private NumericUpDown _listenPortNum = null!, _internalPortNum = null!, _timeoutNum = null!, _cooldownNum = null!;
    private CheckBox _bindAllChk = null!, _notifyChk = null!, _trayChk = null!, _autostartChk = null!;
    private ComboBox _preloadCombo = null!;
    private readonly ToolTip _tip = new() { AutoPopDelay = 20000, InitialDelay = 300, ReshowDelay = 100 };
    private DataGridView _grid = null!;
    private TextBox _logTxt = null!;
    // Model-table sort/filter toolbar
    private TextBox _modelFilterTxt = null!;
    private ComboBox _modelSortCombo = null!;
    private CheckBox _modelSortDescChk = null!, _modelEnabledOnlyChk = null!;
    private Label _modelCountLbl = null!;

    // Runner Studio controls
    private ComboBox _presetCombo = null!, _artifactCombo = null!, _modeCombo = null!, _modelKeyCombo = null!;
    private ComboBox _profileCombo = null!, _hostCombo = null!;
    private NumericUpDown _standalonePortNum = null!;
    private TextBox _artifactTxt = null!, _serverIdTxt = null!, _draftModelTxt = null!;
    private ComboBox _ctxCombo = null!, _fitCombo = null!, _kvCombo = null!, _kvCapCombo = null!;
    private ComboBox _specCombo = null!, _draftCombo = null!, _chunkCombo = null!, _concCombo = null!;
    private ComboBox _hostMibCombo = null!, _vramCombo = null!, _visionCombo = null!, _residencyCombo = null!;
    private TextBox _extraFlagsTxt = null!, _extraEnvTxt = null!, _runnerNameTxt = null!;
    private TextBox _studioSaveTxt = null!, _fileNameTxt = null!, _aliasTxt = null!;
    private CheckBox _shortcutChk = null!, _addToModelsChk = null!;
    private Button _saveRunnerBtn = null!, _deletePresetBtn = null!;
    private TextBox _previewTxt = null!, _studioResultTxt = null!;
    private bool _applyingDef;
    // .bat the Studio form was loaded from (saved custom preset or Import .bat);
    // "" for built-in defaults / blank. Lets Save update in place (or clean up
    // the old file when the preset is renamed) instead of always creating new.
    private string _loadedPresetPath = "";
    private TableLayoutPanel? _studioForm; // Runner Studio form grid, for locking defaults
    private bool _studioIsDefault;         // a built-in preset is applied: settings locked
    // Full paths parallel to _artifactCombo's display items; null marks a
    // "Defaults" / "Custom" group header row (not selectable).
    private readonly List<string?> _artifactPaths = new();
    private int _lastArtifactIdx = -1; // last real (non-header) artifact selection
    private bool _studioReady; // suppress download prompts while the Studio UI is being built
    private bool _downloadingModel;
    private bool _testingRunner;
    private string _downloadPromptedFor = ""; // artifact path already prompted for (avoid repeats)

    private TabControl _tabs = null!;
    private TabPage _studioPage = null!;

    // Model Converter tab controls
    private TextBox _convRepoTxt = null!, _convSourceTxt = null!, _convOutNameTxt = null!;
    private ComboBox _convRecipeCombo = null!, _convDeviceCombo = null!;
    private CheckBox _convVisionChk = null!, _convMtpChk = null!, _convDflashChk = null!, _convDflash2Chk = null!, _convProposalChk = null!;
    private Label _convStatusLbl = null!, _convHintLbl = null!;
    private TextBox _convResultTxt = null!;
    private bool _convBusy;
    private string _convPython = "";      // e.g. "python" or "py"
    private string _convPythonArgs = "";  // e.g. "-3.11" for the py launcher

    private static readonly string[] ConverterRecipes =
        { "qwen3_6_27b", "qwen3_6_27b_nvfp4", "qwen3_8_27b", "qwen3_8_27b_nvfp4", "qwen3_8_27b_nvfp4_qad",
          "qwen3_6_35b_a3b", "qwen4_exp_gguf", "dsv4_gguf", "inkling2_gguf", "glimmer_1_5_int4",
          "nemochonk", "nanbeige", "nanbeige_bf16", "minicpm5_15b_a2_5b" };

    // Verified example Hugging Face repos for the safetensors recipes (docs/weight-conversion.md).
    private static readonly Dictionary<string, string> RecipeHfHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["qwen3_6_27b"] = "Qwen/Qwen3.6-27B",
        ["qwen3_8_27b"] = "Qwen/Qwen3.8-27B",
        ["qwen3_6_35b_a3b"] = "Qwen/Qwen3.6-35B-A3B-base",
        ["qwen3_8_27b_nvfp4_qad"] = "nvidia/Qwen3.8-27B-NVFP4-QAD",
    };

    // Connectors tab controls
    private ComboBox _connCombo = null!;
    private TextBox _connPathTxt = null!;
    private Label _connInfoLbl = null!;
    private CheckedListBox _connModels = null!;
    private TextBox _connPreview = null!;
    private Label _connResultLbl = null!;
    private CheckBox _connNetworkChk = null!;
    // Connector model sort/filter toolbar. _connAllModels is the unfiltered
    // discovery result; _connSeen/_connChecked remember each wire's check
    // state across filter, sort and re-discovery.
    private TextBox _connFilterTxt = null!;
    private ComboBox _connSortCombo = null!, _connSourceCombo = null!;
    private CheckBox _connCheckedOnlyChk = null!;
    private Label _connCountLbl = null!;
    private readonly List<ConnectorModel> _connAllModels = new();
    private readonly HashSet<string> _connSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _connChecked = new(StringComparer.OrdinalIgnoreCase);

    // NInfer Web tab controls
    private WebView2? _web;
    private TextBox _dashUrlTxt = null!;
    private Label _dashStatusLabel = null!;
    private CheckBox _dashReloadChk = null!;
    private bool _webReady;
    private bool _webInitStarted;
    private string _dashLoadedFor = "";

    private static readonly string[] RunBatKeys =
        { "qwen38-27b", "qwen38-27b-qad", "qwen36-35b-a3b", "qwen38-flash-next", "qwen38-flash-next-iq3", "glimmer15", "glimmer15-uncensored", "nemochonk", "qwen4-35b-a3b" };
    private static readonly string[] CtxPresets =
        { "32768", "65536", "72704", "110592", "134144", "163840", "188416", "196608", "201728", "262144" };

    public MainForm(StoreData store, bool startHidden)
    {
        _store = store;
        _startHidden = startHidden;
        Icon = AppIcon;
        _proxy = new ProxyEngine(() => _store, Log);
        _proxy.StateChanged += (_, _) => { if (IsHandleCreated) BeginInvoke(RefreshStatus); };
        BuildUi();
        LoadSettingsToUi();
        SyncModelsUi();
        RefreshStatus();
        Shown += OnShown;
        FormClosing += OnClosing;
    }

    // App icon: the .ico embedded into the exe via <ApplicationIcon> in the csproj.
    private static Icon? _appIcon;
    private static Icon AppIcon
    {
        get
        {
            _appIcon ??= Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            return _appIcon;
        }
    }

    // ---------------- UI construction ----------------

    private static Button Btn(string text, EventHandler onClick, int width = 130)
    {
        var b = new Button { Text = text, Width = width, Height = 30, Margin = new Padding(3) };
        b.Click += onClick;
        return b;
    }

    private static Label Lbl(string text, int width = 140)
        => new() { Text = text, Width = width, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };

    private static ComboBox Cbo(IEnumerable<string> items, bool editable = false, string def = "")
    {
        var c = new ComboBox { Width = 230, DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList };
        c.Items.AddRange(items.ToArray());
        if (def.Length > 0) c.Text = def;
        else if (c.Items.Count > 0 && !editable) c.SelectedIndex = 0;
        return c;
    }

    private void BuildUi()
    {
        Text = "NInfer Autorun";
        Width = 1320; Height = 800;
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        _tabs = tabs;
        var control = new TabPage("Control");
        var studio = new TabPage("Runner Studio");
        _studioPage = studio;
        var converter = new TabPage("Model Converter");
        var connectors = new TabPage("Connectors");
        var ninferWeb = new TabPage("NInfer Web");
        var settings = new TabPage("Settings");
        tabs.TabPages.Add(control);
        tabs.TabPages.Add(studio);
        tabs.TabPages.Add(converter);
        tabs.TabPages.Add(connectors);
        tabs.TabPages.Add(ninferWeb);
        tabs.TabPages.Add(settings);
        Controls.Add(tabs);

        // ----- Control: listener, model routing table, log -----
        var controlLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        controlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        controlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        controlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        controlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        control.Controls.Add(controlLayout);

        var statusPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        _statusLabel = new Label { Text = "Listener: stopped", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(6) };
        _loadedLabel = new Label { Text = "Loaded: (none)", AutoSize = true, Margin = new Padding(6) };
        statusPanel.Controls.AddRange(new Control[] { _statusLabel, _loadedLabel });
        controlLayout.Controls.Add(statusPanel, 0, 0);

        var btnPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        _listenerBtn = Btn("Start listener", (_, _) => ToggleListener());
        btnPanel.Controls.Add(_listenerBtn);
        _loadCombo = Cbo(Array.Empty<string>()); _loadCombo.Width = 300;
        btnPanel.Controls.Add(_loadCombo);
        btnPanel.Controls.Add(Btn("Load model", async (_, _) => await LoadSelectedAsync(), 110));
        btnPanel.Controls.Add(Btn("Stop NInfer", (_, _) => Task.Run(() =>
        {
            _proxy.StopNinferOnPort(_store.Settings.InternalPort);
            if (_store.Settings.ListenPort != _store.Settings.InternalPort) _proxy.StopNinferOnPort(_store.Settings.ListenPort);
        }), 110));
        btnPanel.Controls.Add(Btn("Restart listener", (_, _) => RestartListener(), 130));
        btnPanel.Controls.Add(Btn("Allow firewall", (_, _) => AllowFirewall(), 130));
        controlLayout.Controls.Add(btnPanel, 0, 1);

        var modelPanel = new GroupBox { Text = "Models — wire model-id -> runner .bat (requests are captured on the listen port and matched to these ids)", Dock = DockStyle.Fill };
        var modelLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3 };
        modelLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        modelLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        modelLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        // Sort/filter toolbar: filtering only hides rows (edits and hidden rows
        // survive Save model table); sorting reorders _store.Models itself.
        // Clicking a column header also sorts the grid natively.
        var modelToolbar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        modelToolbar.Controls.Add(Lbl("Filter:", 55));
        _modelFilterTxt = new TextBox { Width = 200 };
        _modelFilterTxt.TextChanged += (_, _) => ApplyModelGridFilter();
        modelToolbar.Controls.Add(_modelFilterTxt);
        modelToolbar.Controls.Add(Lbl("Sort:", 40));
        _modelSortCombo = Cbo(new[] { "No sort (saved order)", "Name", "Model id", "Runner file", "Enabled" });
        _modelSortCombo.Width = 170;
        _modelSortCombo.SelectedIndexChanged += (_, _) => SortModelGrid();
        modelToolbar.Controls.Add(_modelSortCombo);
        _modelSortDescChk = new CheckBox { Text = "Descending", AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
        _modelSortDescChk.CheckedChanged += (_, _) => SortModelGrid();
        modelToolbar.Controls.Add(_modelSortDescChk);
        _modelEnabledOnlyChk = new CheckBox { Text = "Enabled only", AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
        _modelEnabledOnlyChk.CheckedChanged += (_, _) => ApplyModelGridFilter();
        modelToolbar.Controls.Add(_modelEnabledOnlyChk);
        _modelCountLbl = new Label { Text = "", AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
        modelToolbar.Controls.Add(_modelCountLbl);
        modelLayout.Controls.Add(modelToolbar, 0, 0);
        _grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        _grid.Columns.Add("Name", "Name");
        _grid.Columns.Add("WireId", "Model id (as sent by clients)");
        _grid.Columns.Add("RunnerPath", "Runner .bat");
        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = "Enabled",
            HeaderText = "Enabled",
            Width = 60,
            FillWeight = 5,
            DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleCenter },
        });
        modelLayout.Controls.Add(_grid, 0, 1);
        var modelBtns = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        modelBtns.Controls.Add(Btn("Add row", (_, _) => _grid.Rows.Add("", "", "", true), 90));
        modelBtns.Controls.Add(Btn("Remove row", (_, _) => { foreach (DataGridViewRow r in _grid.SelectedRows) _grid.Rows.Remove(r); }, 110));
        modelBtns.Controls.Add(Btn("Browse runner…", (_, _) =>
        {
            if (_grid.CurrentRow == null) return;
            using var d = new OpenFileDialog { Filter = "Batch files (*.bat)|*.bat", InitialDirectory = _store.Settings.SaveRunnersFolder };
            if (d.ShowDialog() == DialogResult.OK) _grid.CurrentRow.Cells["RunnerPath"].Value = d.FileName;
        }, 140));
        modelBtns.Controls.Add(Btn("Save model table", (_, _) => { ReadGridToStore(); Store.Save(_store); SyncModelsUi(); Log("Model table saved."); }, 140));
        modelLayout.Controls.Add(modelBtns, 0, 2);
        modelPanel.Controls.Add(modelLayout);
        controlLayout.Controls.Add(modelPanel, 0, 2);

        var logPanel = new GroupBox { Text = "Log", Dock = DockStyle.Fill };
        _logTxt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9) };
        logPanel.Controls.Add(_logTxt);
        controlLayout.Controls.Add(logPanel, 0, 3);

        BuildStudio(studio);
        BuildConverter(converter);
        BuildConnectors(connectors);
        BuildNinferWebTab(ninferWeb);
        BuildSettings(settings);
        BuildTray();
    }

    private void BuildStudio(TabPage page)
    {
        // AutoScroll + a minimum size on the layout keep every control reachable
        // below the widths/heights the fixed grid needs; Relayout() stacks the
        // preview under the form on narrow windows instead of clipping columns.
        page.AutoScroll = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        page.Controls.Add(layout);

        // MinimumSize 0 here and in Cell(): a TableLayoutPanel otherwise enforces
        // its contents' preferred width as a minimum and overflows its outer cell
        // (covering the preview) instead of shrinking its percent columns.
        var form = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, Padding = new Padding(6), MinimumSize = new Size(0, 0) };
        _studioForm = form;
        // Percent columns (not Absolute labels): the form must shrink into its
        // outer cell at the minimum window width instead of overflowing it.
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24));
        for (int r = 0; r < 17; r++) form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        form.RowStyles[13] = new RowStyle(SizeType.Absolute, 58);
        form.RowStyles[14] = new RowStyle(SizeType.Absolute, 44);
        _presetCombo = Cbo(new[] { "(custom / blank)" }.Concat(Presets.All(_store.Settings.NinferRoot).Select(p => p.Name)));
        _presetCombo.SelectedIndexChanged += (_, _) => ApplyPreset();
        _artifactCombo = Cbo(Array.Empty<string>());
        _artifactCombo.DropDownWidth = 560; // file names can be long; keep the popup fully readable
        // Owner-drawn so the Defaults / Custom group headers render gray/italic
        // and are visually distinct from selectable file names.
        _artifactCombo.DrawMode = DrawMode.OwnerDrawFixed;
        _artifactCombo.ItemHeight = 16;
        _artifactCombo.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= _artifactCombo.Items.Count) return;
            var isHeader = e.Index < _artifactPaths.Count && _artifactPaths[e.Index] == null;
            var selected = (e.State & DrawItemState.Selected) != 0;
            using (var bg = new SolidBrush(selected ? SystemColors.Highlight : SystemColors.Window))
                e.Graphics.FillRectangle(bg, e.Bounds);
            var font = isHeader ? new Font(e.Font ?? SystemFonts.DefaultFont, FontStyle.Bold | FontStyle.Italic) : e.Font ?? SystemFonts.DefaultFont;
            var brush = new SolidBrush(isHeader ? SystemColors.GrayText : selected ? SystemColors.HighlightText : SystemColors.ControlText);
            e.Graphics.DrawString(_artifactCombo.GetItemText(_artifactCombo.Items[e.Index]), font, brush, e.Bounds.X + 4, e.Bounds.Y + 2);
        };
        _artifactTxt = new TextBox { Width = 120 };
        _modeCombo = Cbo(new[] { "runbat", "direct" });
        _modelKeyCombo = Cbo(RunBatKeys, editable: true, def: "qwen38-27b");
        _profileCombo = Cbo(new[] { "tuned", "int8", "c8", "none" });
        _serverIdTxt = new TextBox { Width = 120 };
        _hostCombo = Cbo(new[] { "0.0.0.0", "127.0.0.1" });
        _standalonePortNum = new NumericUpDown { Width = 80, Minimum = 1, Maximum = 65535, Value = 8081 };
        _ctxCombo = Cbo(CtxPresets, editable: true);
        _fitCombo = Cbo(new[] { "0" }.Concat(CtxPresets), editable: true, def: "0");
        _kvCombo = Cbo(new[] { "", "rk4v4", "k8i4", "int8", "bf16", "rk8v4", "k8v4", "fp8" }, editable: true);
        _kvCapCombo = Cbo(new[] { "0" }.Concat(CtxPresets), editable: true, def: "0");
        _specCombo = Cbo(new[] { "", "mtp", "dflash2", "dflash", "dspark", "none" }, editable: true);
        _draftCombo = Cbo(new[] { "0", "2", "3", "5", "7", "15" }, editable: true, def: "0");
        _chunkCombo = Cbo(new[] { "0", "512", "1024", "2048", "4096", "8192" }, editable: true, def: "0");
        _concCombo = Cbo(new[] { "0", "1", "2", "4" }, editable: true, def: "0");
        _hostMibCombo = Cbo(new[] { "0", "4096", "8192", "12288" }, editable: true, def: "0");
        _vramCombo = Cbo(new[] { "-1", "0", "256", "512", "1229" }, editable: true, def: "-1");
        _visionCombo = Cbo(new[] { "auto", "on", "off" });
        _residencyCombo = Cbo(new[] { "", "overlay", "resident" }, editable: true);
        _draftModelTxt = new TextBox { Width = 120 };
        _extraFlagsTxt = new TextBox { Width = 120, Height = 54, Multiline = true };
        _extraEnvTxt = new TextBox { Width = 120, Height = 40, Multiline = true };
        _runnerNameTxt = new TextBox { Width = 120 };
        _studioSaveTxt = new TextBox { Width = 120, Text = _store.Settings.SaveRunnersFolder };
        _fileNameTxt = new TextBox { Width = 120, ReadOnly = true };
        _aliasTxt = new TextBox { Width = 120, ReadOnly = true };
        // File name and alias are always derived from the runner name: the file
        // uses "_" separators, the client-facing alias uses "-" (see
        // Presets.AliasOf). Built-in defaults keep their canonical alias.
        _runnerNameTxt.TextChanged += (_, _) => { _fileNameTxt.Text = RunnerTemplate.FileNameFor(_runnerNameTxt.Text); UpdateAliasPreview(); };

        Panel BrowsePanel(Control fill, EventHandler browse)
        {
            var p = new Panel { Dock = DockStyle.Fill, Height = 26, MinimumSize = new Size(0, 0) };
            var b = Btn("Browse…", browse, 80); b.Dock = DockStyle.Right;
            fill.Dock = DockStyle.Fill; fill.MinimumSize = new Size(0, 0); if (fill is ComboBox or TextBox) fill.Width = 120;
            p.Controls.Add(fill); p.Controls.Add(b);
            return p;
        }
        void Cell(Control c, int row, int col, int span = 1)
        {
            c.Dock = DockStyle.Fill; c.MinimumSize = new Size(0, 0); if (c is ComboBox or TextBox) c.Width = 120;
            form.Controls.Add(c, col, row);
            if (span > 1) form.SetColumnSpan(c, span);
        }
        void Pair(int row, string label1, Control c1, string label2, Control c2)
        {
            Cell(Lbl(label1), row, 0); Cell(c1, row, 1);
            Cell(Lbl(label2), row, 2); Cell(c2, row, 3);
        }
        // Guided flow: 1) pick a model artifact (grouped into Defaults and Custom),
        // 2) start from a preset (auto-applied when a preset artifact is picked),
        // 3) tweak settings, then Test / Validate / Save below.
        // Artifact consumes the whole control row (label + dropdown + Browse);
        // its full path gets the row below instead of sharing this one.
        Cell(Lbl("1. Model artifact:"), 0, 0);
        Cell(BrowsePanel(_artifactCombo, (_, _) =>
        {
            using var d = new OpenFileDialog { Filter = "NInfer models (*.ninfer)|*.ninfer;*.gguf" };
            if (d.ShowDialog() == DialogResult.OK)
            {
                _artifactTxt.Text = d.FileName;
                var preset = Presets.All(ReadSettingsRoot()).FirstOrDefault(p => !p.Custom && string.Equals(Path.GetFileName(d.FileName), Path.GetFileName(p.ArtifactPath), StringComparison.OrdinalIgnoreCase))
                          ?? Presets.All(ReadSettingsRoot()).FirstOrDefault(p => string.Equals(Path.GetFileName(d.FileName), Path.GetFileName(p.ArtifactPath), StringComparison.OrdinalIgnoreCase));
                RefreshPresetList(preset?.Name ?? "(custom / blank)");
                if (preset != null) ApplyDefinition(preset, "");
                else
                {
                    _loadedPresetPath = "";
                    _studioIsDefault = false;
                    SetStudioLocked(false);
                    UpdatePreview();
                }
            }
        }), 0, 1, span: 3);
        Cell(Lbl("1. Artifact path:"), 1, 0); Cell(_artifactTxt, 1, 1, span: 3);
        Pair(2, "2. Start from preset:", _presetCombo, "Runner name:", _runnerNameTxt);
        Pair(3, "3. Launch mode:", _modeCombo, "Profile:", _profileCombo);
        Pair(4, "Via run.bat: model key", _modelKeyCombo, "Server model-id:", _serverIdTxt);
        Pair(5, "Host:", _hostCombo, "Standalone port:", _standalonePortNum);
        Pair(6, "Context tokens:", _ctxCombo, "Fit floor (0=off):", _fitCombo);
        Pair(7, "KV cap direct (0=ctx):", _kvCapCombo, "KV dtype (blank=auto):", _kvCombo);
        Pair(8, "Speculation:", _specCombo, "Draft tokens (0=auto):", _draftCombo);
        Pair(9, "Prefill chunk (0=auto):", _chunkCombo, "Concurrency (0=auto):", _concCombo);
        Pair(10, "Host context MiB (0=auto):", _hostMibCombo, "VRAM headroom (-1=auto):", _vramCombo);
        Pair(11, "Vision:", _visionCombo, "Vision residency:", _residencyCombo);
        Cell(Lbl("Draft model folder:"), 12, 0);
        Cell(BrowsePanel(_draftModelTxt, (_, _) =>
        {
            using var d = new FolderBrowserDialog();
            if (d.ShowDialog() == DialogResult.OK) { _draftModelTxt.Text = d.SelectedPath; UpdatePreview(); }
        }), 12, 1, span: 3);
        Cell(Lbl("Extra serve flags (direct):"), 13, 0); Cell(_extraFlagsTxt, 13, 1, span: 3);
        Cell(Lbl("Extra env lines (via run.bat):"), 14, 0); Cell(_extraEnvTxt, 14, 1, span: 3);
        Cell(Lbl("Save folder:"), 15, 0);
        Cell(BrowsePanel(_studioSaveTxt, (_, _) => PickFolder(_studioSaveTxt)), 15, 1, span: 3);
        Pair(16, "File name:", _fileNameTxt, "Alias (client model id):", _aliasTxt);
        _draftModelTxt.TextChanged += (_, _) => UpdatePreview();
        layout.Controls.Add(form, 0, 0);

        var previewPanel = new GroupBox { Text = "Generated .bat preview (live)", Dock = DockStyle.Fill };
        _previewTxt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 9), WordWrap = false };
        previewPanel.Controls.Add(_previewTxt);
        layout.Controls.Add(previewPanel, 1, 0);

        var studioBtns = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        _shortcutChk = new CheckBox { Text = "Create desktop shortcut", AutoSize = true, Checked = true };
        _addToModelsChk = new CheckBox { Text = "Add to Autorun model table", AutoSize = true, Checked = true };
        studioBtns.Controls.Add(Btn("Test (bench)", (_, _) => TestRunner(), 110));
        studioBtns.Controls.Add(Btn("Validate (--print-settings)", (_, _) => ValidateRunner(), 210));
        _saveRunnerBtn = Btn("Save runner", (_, _) => SaveRunnerFromStudio(), 120);
        studioBtns.Controls.Add(_saveRunnerBtn);
        _deletePresetBtn = Btn("Delete preset", (_, _) => DeletePresetFromStudio(), 110);
        studioBtns.Controls.Add(_deletePresetBtn);
        studioBtns.Controls.Add(Btn("Import .bat…", (_, _) => ImportBat(), 120));
        studioBtns.Controls.Add(_shortcutChk);
        studioBtns.Controls.Add(_addToModelsChk);
        layout.Controls.Add(studioBtns, 0, 1);
        layout.SetColumnSpan(studioBtns, 2);

        var resultPanel = new GroupBox { Text = "Test / validation / output", Dock = DockStyle.Fill };
        _studioResultTxt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9) };
        resultPanel.Controls.Add(_studioResultTxt);
        layout.Controls.Add(resultPanel, 0, 2);
        layout.SetColumnSpan(resultPanel, 2);

        // Two arrangements for the same controls: side-by-side when wide; stacked
        // (form, preview, buttons, result) when narrow, so the 4-column form grid
        // keeps usable cell widths instead of overflowing under the preview.
        bool stacked = false;
        void Place(Control c, int col, int row, int span)
        {
            layout.SetCellPosition(c, new TableLayoutPanelCellPosition(col, row));
            layout.SetColumnSpan(c, span);
        }
        void Relayout()
        {
            bool narrow = page.ClientSize.Width > 0 && page.ClientSize.Width < 1150;
            if (narrow == stacked && layout.ColumnStyles.Count > 0) return;
            stacked = narrow;
            layout.ColumnStyles.Clear();
            layout.RowStyles.Clear();
            if (!stacked)
            {
                layout.ColumnCount = 2; layout.RowCount = 3;
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 574));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                page.AutoScrollMinSize = new Size(1080, 700);
                Place(form, 0, 0, 1); Place(previewPanel, 1, 0, 1);
                Place(studioBtns, 0, 1, 2); Place(resultPanel, 0, 2, 2);
            }
            else
            {
                layout.ColumnCount = 1; layout.RowCount = 4;
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                // Fixed 574px row for the form: an AutoSize row here mis-measures
                // the nested TLP (collapses it to a few rows and overflows the
                // cell); the page's AutoScroll handles scrolling below instead.
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 574));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 250));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 170));
                page.AutoScrollMinSize = new Size(700, 1030);
                Place(form, 0, 0, 1); Place(previewPanel, 0, 1, 1);
                Place(studioBtns, 0, 2, 1); Place(resultPanel, 0, 3, 1);
            }
        }
        page.ClientSizeChanged += (_, _) => Relayout();
        // ClientSizeChanged alone misses some resize paths (e.g. the window is
        // resized while another tab is selected, or the page is resized before
        // its first paint). Hook the tab strip and the form as well so the
        // narrow/wide arrangement always matches the current width.
        if (page.Parent is TabControl tc) tc.SelectedIndexChanged += (_, _) => Relayout();
        SizeChanged += (_, _) => Relayout();
        Relayout();

        // Live preview on any edit
        void Hook(Control c)
        {
            if (c is ComboBox cb) { cb.SelectedIndexChanged += (_, _) => UpdatePreview(); cb.TextChanged += (_, _) => UpdatePreview(); }
            else if (c is TextBox tb) tb.TextChanged += (_, _) => UpdatePreview();
            else if (c is NumericUpDown n) n.ValueChanged += (_, _) => UpdatePreview();
        }
        foreach (Control c in form.Controls) Hook(c);
        _artifactCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_applyingDef) return;
            var selIdx = _artifactCombo.SelectedIndex;
            if (selIdx < 0 || selIdx >= _artifactPaths.Count || _artifactPaths[selIdx] == null)
            {
                // Group header row: snap back to the last real artifact.
                _artifactCombo.SelectedIndex = _lastArtifactIdx >= 0 && _lastArtifactIdx < _artifactCombo.Items.Count ? _lastArtifactIdx : -1;
                return;
            }
            _lastArtifactIdx = selIdx;
            _artifactTxt.Text = _artifactPaths[selIdx]!;
            _tip.SetToolTip(_artifactCombo, _artifactTxt.Text);
            // Auto-apply a matching preset by artifact file name.
            var fn = Path.GetFileName(_artifactTxt.Text);
            var preset = Presets.All(_store.Settings.NinferRoot).FirstOrDefault(p => !p.Custom && string.Equals(Path.GetFileName(p.ArtifactPath), fn, StringComparison.OrdinalIgnoreCase))
                      ?? Presets.All(_store.Settings.NinferRoot).FirstOrDefault(p => string.Equals(Path.GetFileName(p.ArtifactPath), fn, StringComparison.OrdinalIgnoreCase));
            RefreshPresetList(preset?.Name ?? "(custom / blank)");
            if (preset != null) ApplyDefinition(preset, ""); // prompts to download if the preset artifact is missing
            else
            {
                // Not a default: this is a custom model — unlock every field and
                // mark the preset selector as custom (values stay, editable).
                _loadedPresetPath = "";
                _studioIsDefault = false;
                SetStudioLocked(false);
                MaybePromptDownloadModel(_artifactTxt.Text);
            }
            UpdatePreview();
        };
        RefreshArtifacts();
        RefreshPresetList(); // include saved custom presets for the initially selected artifact
        UpdatePreview();
        _studioReady = true;
    }

    private void RefreshArtifacts(string? selectPath = null)
    {
        try
        {
            var root = _store.Settings.NinferRoot;
            var dir = Path.Combine(root, "models");
            // Defaults: the preset artifacts shipped with NInfer (with preset
            // settings), always listed even before they are downloaded, so they
            // can be selected and downloaded on demand. Custom: everything else
            // in <root>\models (converted models, user-dropped files).
            var defaults = new List<string>();
            foreach (var p in Presets.All(root).Where(p => !p.Custom))
                if (!defaults.Any(x => string.Equals(x, p.ArtifactPath, StringComparison.OrdinalIgnoreCase)))
                    defaults.Add(p.ArtifactPath);
            var customs = new List<string>();
            if (Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, "*.ninfer").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    if (!defaults.Any(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase)))
                        customs.Add(f);
            // Preserve the current selection by full path; display file names only
            // (full paths overflow the narrow cell, and are shown in Artifact path:).
            var prevIdx = _artifactCombo.SelectedIndex;
            var prevPath = selectPath
                ?? (prevIdx >= 0 && prevIdx < _artifactPaths.Count ? _artifactPaths[prevIdx] : _artifactTxt.Text);
            _artifactPaths.Clear();
            var display = new List<string>();
            void AddGroup(string header, List<string> group)
            {
                if (group.Count == 0) return;
                display.Add(header);
                _artifactPaths.Add(null);
                foreach (var p in group) { display.Add(Path.GetFileName(p) ?? ""); _artifactPaths.Add(p); }
            }
            AddGroup("── Defaults (built-in, preset settings) ──", defaults);
            AddGroup("── Custom (converted / local) ──", customs);
            _artifactCombo.Items.Clear();
            _artifactCombo.Items.AddRange(display.ToArray());
            var sel = -1;
            if (prevPath != null)
                for (int i = 0; i < _artifactPaths.Count; i++)
                    if (_artifactPaths[i] != null && string.Equals(_artifactPaths[i], prevPath, StringComparison.OrdinalIgnoreCase)) { sel = i; break; }
            if (sel < 0)
                for (int i = 0; i < _artifactPaths.Count; i++) if (_artifactPaths[i] != null) { sel = i; break; }
            if (sel >= 0) _artifactCombo.SelectedIndex = sel;
        }
        catch { }
    }

    /// <summary>If a preset's artifact is missing locally, offer to download it via download-model.bat.</summary>
    private void MaybePromptDownloadModel(RunnerDefinition d)
    {
        if (!_studioReady || _downloadingModel || string.IsNullOrWhiteSpace(d.DownloadName) || File.Exists(d.ArtifactPath)) return;
        var key = d.DownloadName + "|" + d.ArtifactPath;
        if (string.Equals(_downloadPromptedFor, key, StringComparison.OrdinalIgnoreCase)) return;
        _downloadPromptedFor = key;
        var root = ReadSettingsRoot();
        var script = new[] { Path.Combine(root, "download-model.bat"), Path.Combine(root, "scripts", "download-model.bat") }.FirstOrDefault(File.Exists);
        if (script == null)
        {
            Log($"Model not downloaded, and no download-model.bat found under {root} (update NInfer to restore it): {d.ArtifactPath}");
            return;
        }
        if (MessageBox.Show(this,
                $"This model is not downloaded yet:\n{Path.GetFileName(d.ArtifactPath)}\n\nDownload '{d.DownloadName}' now via download-model.bat?\n\nThis is a large download (roughly 18-30 GB) and can take a while.",
                "Download model", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        _ = DownloadModelAsync(root, script, d.DownloadName, d.ArtifactPath);
    }

    /// <summary>If a selected preset artifact is missing locally, offer to download it via download-model.bat.</summary>
    private void MaybePromptDownloadModel(string? artifactPath)
    {
        if (!_studioReady || _downloadingModel) return;
        if (string.IsNullOrWhiteSpace(artifactPath) || File.Exists(artifactPath)) return;
        if (string.Equals(_downloadPromptedFor, artifactPath, StringComparison.OrdinalIgnoreCase)) return;
        _downloadPromptedFor = artifactPath;
        var root = ReadSettingsRoot();
        var preset = Presets.All(root).FirstOrDefault(p => string.Equals(p.ArtifactPath, artifactPath, StringComparison.OrdinalIgnoreCase));
        var name = preset?.DownloadName ?? "";
        if (name.Length == 0) return;
        var script = new[] { Path.Combine(root, "download-model.bat"), Path.Combine(root, "scripts", "download-model.bat") }.FirstOrDefault(File.Exists);
        if (script == null)
        {
            Log($"Model not downloaded, and no download-model.bat found under {root} (update NInfer to restore it): {artifactPath}");
            return;
        }
        if (MessageBox.Show(this,
                $"This model is not downloaded yet:\n{Path.GetFileName(artifactPath)}\n\nDownload '{name}' now via download-model.bat?\n\nThis is a large download (roughly 18-30 GB) and can take a while.",
                "Download model", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        _ = DownloadModelAsync(root, script, name, artifactPath);
    }

    private void AppendStudioResult(string line)
    {
        if (!IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                _studioResultTxt.AppendText(line + "\r\n");
                if (_studioResultTxt.TextLength > 200_000) _studioResultTxt.Text = _studioResultTxt.Text[^100_000..];
                _studioResultTxt.SelectionStart = _studioResultTxt.TextLength;
                _studioResultTxt.ScrollToCaret();
            });
        }
        catch { }
    }

    private async Task DownloadModelAsync(string root, string script, string name, string artifactPath)
    {
        _downloadingModel = true;
        _studioResultTxt.Text = $"Downloading '{name}' via {Path.GetFileName(script)} {name} ... (large download, please wait)\r\n";
        Log($"Downloading model '{name}' via {script} ...");
        try
        {
            var exit = await Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"\"{script}\"\" {name}",
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var p = Process.Start(psi)!;
                p.OutputDataReceived += (_, e) => { if (e.Data != null) AppendStudioResult(e.Data); };
                p.ErrorDataReceived += (_, e) => { if (e.Data != null) AppendStudioResult(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                return p.ExitCode;
            });
            RefreshArtifacts();
            if (exit == 0 && File.Exists(artifactPath))
            {
                AppendStudioResult($"Downloaded '{name}'.");
                Log($"Model '{name}' downloaded to {artifactPath}.");
            }
            else if (exit == 0)
            {
                AppendStudioResult($"Download finished, but the expected file is still missing:\r\n{artifactPath}\r\nCheck the models folder for the downloaded file name.");
                Log($"Download of '{name}' finished but {artifactPath} is still missing (downloaded file name may differ).");
            }
            else
            {
                AppendStudioResult($"Download failed (exit code {exit}). Run download-model.bat {name} manually for details.");
                Log($"Model download '{name}' failed with exit code {exit}.");
            }
        }
        catch (Exception ex)
        {
            AppendStudioResult($"Download failed: {ex.Message}");
            Log($"Model download '{name}' failed: {ex.Message}");
        }
        finally
        {
            _downloadingModel = false;
            _downloadPromptedFor = "";
        }
    }

    private string DashboardUrl() => $"http://127.0.0.1:{_store.Settings.InternalPort}/dashboard";

    private bool _rebuildingConn;

    private void BuildConverter(TabPage page)
    {
        page.AutoScroll = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(layout);

        // 2-column form: label | control, section headers span both columns.
        var form = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, MinimumSize = new Size(0, 0) };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Header(string text, int row)
        {
            var l = new Label { Text = text, Font = new Font(Font, FontStyle.Bold), AutoSize = true, Margin = new Padding(3) };
            form.Controls.Add(l, 0, row); form.SetColumnSpan(l, 2);
        }
        void Row(string label, Control c, int row)
        {
            form.Controls.Add(Lbl(label), 0, row);
            c.Dock = DockStyle.Fill; c.Margin = new Padding(3);
            form.Controls.Add(c, 1, row);
        }
        void Span(Control c, int row)
        {
            c.Dock = DockStyle.Fill; c.Margin = new Padding(3);
            form.Controls.Add(c, 0, row); form.SetColumnSpan(c, 2);
        }

        _convRepoTxt = new TextBox { Width = 120 };
        _tip.SetToolTip(_convRepoTxt, "e.g. Qwen/Qwen3.6-27B — the Hugging Face repo to download (safetensors checkpoints, or a GGUF repo for *_gguf recipes)");
        Header("1. Source — download from Hugging Face, or use a local checkout", 0);
        Row("Hugging Face repo:", _convRepoTxt, 1);
        var dlRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        dlRow.Controls.Add(Btn("Download from Hugging Face", async (_, _) => await DownloadHfAsync(), 230));
        dlRow.Controls.Add(new Label { Text = "Downloads the whole repo into <NInfer root>\\converted\\<slug> (resumable).", AutoSize = true, Margin = new Padding(6, 8, 0, 0) });
        Span(dlRow, 2);
        _convSourceTxt = new TextBox { Width = 120 };
        _tip.SetToolTip(_convSourceTxt, "Local checkpoint folder (config.json + *.safetensors), or a .gguf file for *_gguf recipes");
        var srcBrowse = new Panel { Dock = DockStyle.Fill, Height = 26, MinimumSize = new Size(0, 0) };
        var srcBtn = Btn("Browse…", (_, _) =>
        {
            var isGguf = _convRecipeCombo.Text.Trim().EndsWith("_gguf", StringComparison.OrdinalIgnoreCase);
            if (isGguf)
            {
                using var d = new OpenFileDialog { Filter = "GGUF models (*.gguf)|*.gguf" };
                if (d.ShowDialog() == DialogResult.OK) _convSourceTxt.Text = d.FileName;
            }
            else
            {
                using var d = new FolderBrowserDialog();
                if (d.ShowDialog() == DialogResult.OK) _convSourceTxt.Text = d.SelectedPath;
            }
        }, 80);
        srcBtn.Dock = DockStyle.Right;
        _convSourceTxt.Dock = DockStyle.Fill; _convSourceTxt.MinimumSize = new Size(0, 0);
        srcBrowse.Controls.Add(_convSourceTxt); srcBrowse.Controls.Add(srcBtn);
        Row("Source folder / GGUF:", srcBrowse, 3);
        Span(new Label { Text = "Note: converter input is a safetensors checkpoint (config.json + *.safetensors). GGUF works only with the *_gguf recipes.", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 6) }, 4);

        Header("2. Conversion — python -m tools.convert", 5);
        _convRecipeCombo = Cbo(ConverterRecipes, editable: true, def: "qwen3_6_27b");
        _convRecipeCombo.SelectedIndexChanged += (_, _) => UpdateConvHint();
        _convRecipeCombo.TextChanged += (_, _) => UpdateConvHint();
        _tip.SetToolTip(_convRecipeCombo, "Official recipe name, or a path to a custom recipe .py[:function]");
        Row("Recipe:", _convRecipeCombo, 6);
        var compRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        compRow.Controls.Add(new CheckBox { Text = "text (always)", AutoSize = true, Checked = true, Enabled = false, Margin = new Padding(3) });
        _convVisionChk = new CheckBox { Text = "vision", AutoSize = true, Margin = new Padding(3) };
        _convMtpChk = new CheckBox { Text = "mtp", AutoSize = true, Margin = new Padding(3) };
        _convDflashChk = new CheckBox { Text = "dflash", AutoSize = true, Margin = new Padding(3) };
        _convDflash2Chk = new CheckBox { Text = "dflash2", AutoSize = true, Margin = new Padding(3) };
        _convProposalChk = new CheckBox { Text = "proposal head", AutoSize = true, Margin = new Padding(3) };
        compRow.Controls.AddRange(new Control[] { _convVisionChk, _convMtpChk, _convDflashChk, _convDflash2Chk, _convProposalChk });
        Row("Components (safetensors only):", compRow, 7);
        _convDeviceCombo = Cbo(new[] { "cuda", "cpu" });
        Row("Device:", _convDeviceCombo, 8);
        _convOutNameTxt = new TextBox { Width = 120 };
        _tip.SetToolTip(_convOutNameTxt, "Output file name without extension; written to <NInfer root>\\models\\<name>.ninfer");
        Row("Output name (.ninfer):", _convOutNameTxt, 9);
        _convHintLbl = new Label { Text = "", AutoSize = true, Margin = new Padding(3) };
        Span(_convHintLbl, 10);
        _convStatusLbl = new Label { Text = "Prerequisites not checked yet.", AutoSize = true, Margin = new Padding(3) };
        Span(_convStatusLbl, 11);
        form.RowCount = 12;
        layout.Controls.Add(form, 0, 0);

        var btns = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        btns.Controls.Add(Btn("Check prerequisites", async (_, _) => await CheckPrereqsAsync(), 150));
        btns.Controls.Add(Btn("Setup converter (tools + pip)", async (_, _) => await SetupConverterAsync(), 220));
        btns.Controls.Add(Btn("Convert to .ninfer", async (_, _) => await ConvertAsync(), 150));
        btns.Controls.Add(Btn("Open in Runner Studio", (_, _) => OpenInRunnerStudio(), 180));
        layout.Controls.Add(btns, 0, 1);

        var resultPanel = new GroupBox { Text = "Converter output", Dock = DockStyle.Fill };
        _convResultTxt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9) };
        resultPanel.Controls.Add(_convResultTxt);
        layout.Controls.Add(resultPanel, 0, 2);

        UpdateConvHint();
        // Defer to Shown: BeginInvoke before the window handle exists throws.
        Shown += async (_, _) => await CheckPrereqsAsync();
    }

    private void UpdateConvHint()
    {
        if (_convHintLbl == null) return;
        var recipe = _convRecipeCombo?.Text.Trim() ?? "";
        if (recipe.Length == 0) { _convHintLbl.Text = ""; return; }
        if (recipe.EndsWith("_gguf", StringComparison.OrdinalIgnoreCase))
            _convHintLbl.Text = "GGUF recipe: the source must be a .gguf file (Browse picks one, or download the repo and pick the GGUF from <converted>). Components and proposal do not apply.";
        else if (RecipeHfHints.TryGetValue(recipe, out var repo))
            _convHintLbl.Text = $"Suggested Hugging Face repo: {repo} — paste it above, then Download from Hugging Face.";
        else
            _convHintLbl.Text = "Pick a Hugging Face repo for this recipe (any safetensors checkpoint the adapter supports), or use a local checkout.";
    }

    private string ConvToolsDir() => Path.Combine(ReadSettingsRoot(), "ninfer-tools");
    private string ConvToolsMain() => Path.Combine(ConvToolsDir(), "tools", "convert", "__main__.py");
    // Packages live in a venv inside the tools folder, never in the system Python.
    private string ConvVenvDir() => Path.Combine(ConvToolsDir(), "venv");
    private string ConvVenvPython() => Path.Combine(ConvVenvDir(), "Scripts", "python.exe");

    private void AppendConvResult(string line)
    {
        void Append()
        {
            _convResultTxt.AppendText(line + "\r\n");
            if (_convResultTxt.TextLength > 200_000) _convResultTxt.Text = _convResultTxt.Text[^100_000..];
            _convResultTxt.SelectionStart = _convResultTxt.TextLength;
            _convResultTxt.ScrollToCaret();
        }
        try { if (IsHandleCreated) BeginInvoke(Append); else Append(); } catch { }
    }

    private void SetConvStatus(string text)
    {
        try { if (IsHandleCreated) BeginInvoke(() => _convStatusLbl.Text = text); else _convStatusLbl.Text = text; } catch { }
    }

    private async Task<bool> FindPythonAsync()
    {
        foreach (var (exe, args) in new[] { ("python", ""), ("py", "-3.11"), ("py", "-3") })
        {
            var ok = await Task.Run(() => RunCapture(exe, args + " -c \"import sys; print(sys.version)\"", out _));
            if (ok) { _convPython = exe; _convPythonArgs = args; return true; }
        }
        _convPython = ""; _convPythonArgs = "";
        return false;
    }

    private async Task<int> RunPythonAsync(string[] args, Action<string> onLine, string? workingDir = null, bool useVenv = true)
    {
        var venv = useVenv ? ConvVenvPython() : "";
        if (venv.Length > 0 && File.Exists(venv))
            return await RunPythonExeAsync(venv, Array.Empty<string>(), args, onLine, workingDir);
        if (_convPython.Length == 0 && !await FindPythonAsync())
        {
            onLine("No Python found. Install Python 3.11 (or any 3.11+) and make sure 'python' is on PATH.");
            return -1;
        }
        return await RunPythonExeAsync(_convPython, _convPythonArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries), args, onLine, workingDir);
    }

    private static async Task<int> RunPythonExeAsync(string exe, string[] prefix, string[] args, Action<string> onLine, string? workingDir)
    {
        return await Task.Run(() =>
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in prefix) psi.ArgumentList.Add(a);
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (workingDir != null) psi.WorkingDirectory = workingDir;
            using var p = Process.Start(psi)!;
            p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            p.WaitForExit();
            return p.ExitCode;
        });
    }

    private async Task CheckPrereqsAsync()
    {
        if (!await FindPythonAsync())
        {
            SetConvStatus("Python: NOT FOUND — install Python 3.11+ and add it to PATH.");
            return;
        }
        var exit = await RunPythonAsync(new[] { "-c", "import torch, numpy, huggingface_hub, safetensors; print('deps ok: torch', torch.__version__, '| numpy', numpy.__version__, '| cuda', torch.cuda.is_available())" }, AppendConvResult);
        var toolsOk = File.Exists(ConvToolsMain());
        var venvOk = File.Exists(ConvVenvPython());
        SetConvStatus(
            $"Python: {(venvOk ? ConvVenvPython() + " (venv)" : $"{_convPython} {_convPythonArgs} (system, venv not created)")} | deps (torch/numpy/hf_hub/safetensors): {(exit == 0 ? "ok" : "MISSING — run Setup converter")} | converter tools: {(toolsOk ? "ready" : "missing — run Setup converter")}");
    }

    private async Task SetupConverterAsync()
    {
        if (_convBusy) return;
        _convBusy = true;
        try
        {
            if (!File.Exists(ConvToolsMain()))
            {
                AppendConvResult("Fetching converter tools from GitHub (ashalliants/ninfer-3090, tools/ only)...");
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("NInferAutorun");
                    var zipPath = Path.Combine(Path.GetTempPath(), "ninfer-autorun", "ninfer-tools.zip");
                    Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
                    await File.WriteAllBytesAsync(zipPath, await http.GetByteArrayAsync("https://github.com/ashalliants/ninfer-3090/archive/refs/heads/master.zip"));
                    var dest = ConvToolsDir();
                    if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
                    Directory.CreateDirectory(dest);
                    using (var archive = ZipFile.OpenRead(zipPath))
                    {
                        foreach (var entry in archive.Entries)
                        {
                            if (!entry.FullName.StartsWith("ninfer-3090-master/tools/", StringComparison.Ordinal)) continue;
                            var rel = entry.FullName["ninfer-3090-master/".Length..];
                            var target = Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar));
                            if (entry.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            entry.ExtractToFile(target, overwrite: true);
                        }
                    }
                    try { File.Delete(zipPath); } catch { }
                    AppendConvResult($"Converter tools extracted to {dest}.");
                }
                catch (Exception ex)
                {
                    AppendConvResult($"Failed to fetch converter tools: {ex.Message}");
                    Log($"Converter tools fetch failed: {ex.Message}");
                    return;
                }
            }
            else AppendConvResult("Converter tools already present; skipping download.");

            if (!File.Exists(ConvVenvPython()))
            {
                AppendConvResult($"Creating virtual environment in {ConvVenvDir()} (packages stay out of the system Python)...");
                var vexit = await RunPythonAsync(new[] { "-m", "venv", ConvVenvDir() }, AppendConvResult, useVenv: false);
                if (vexit != 0) AppendConvResult($"venv creation failed (exit {vexit}); falling back to the system Python's pip.");
            }
            else AppendConvResult("Converter venv already present; skipping venv creation.");

            AppendConvResult("Installing Python packages into the venv: torch numpy huggingface_hub safetensors (first run downloads several hundred MB)...");
            var exit = await RunPythonAsync(new[] { "-m", "pip", "install", "--upgrade", "torch", "numpy", "huggingface_hub", "safetensors" }, AppendConvResult);
            AppendConvResult(exit == 0 ? "Package install finished." : $"pip install exited with code {exit}.");
        }
        finally
        {
            _convBusy = false;
            await CheckPrereqsAsync();
        }
    }

    private async Task DownloadHfAsync()
    {
        if (_convBusy) return;
        var repo = _convRepoTxt.Text.Trim();
        if (repo.Length == 0) { MessageBox.Show("Enter a Hugging Face repo id first, e.g. Qwen/Qwen3.6-27B.", "Model Converter"); return; }
        var dest = Path.Combine(ReadSettingsRoot(), "converted", RunnerTemplate.Slug(repo.Replace('/', '-')));
        if (_convOutNameTxt.Text.Trim().Length == 0)
            _convOutNameTxt.Text = RunnerTemplate.Slug(repo.Split('/').Last());
        _convBusy = true;
        try
        {
            var script = Path.Combine(Path.GetTempPath(), "ninfer-autorun", "download_hf.py");
            Directory.CreateDirectory(Path.GetDirectoryName(script)!);
            File.WriteAllText(script, """
                import sys
                from huggingface_hub import snapshot_download
                repo_id, dest = sys.argv[1], sys.argv[2]
                print(f"Downloading {repo_id} -> {dest}", flush=True)
                path = snapshot_download(repo_id=repo_id, local_dir=dest)
                print(f"Downloaded: {path}", flush=True)
                """);
            AppendConvResult($"Downloading '{repo}' into {dest} ...");
            var exit = await RunPythonAsync(new[] { script, repo, dest }, AppendConvResult);
            if (exit == 0 && Directory.Exists(dest))
            {
                BeginInvoke(() => _convSourceTxt.Text = dest);
                AppendConvResult($"Source ready: {dest}");
                Log($"Hugging Face download finished: {repo} -> {dest}");
                if (_convRecipeCombo.Text.Trim().EndsWith("_gguf", StringComparison.OrdinalIgnoreCase))
                {
                    var gguf = Directory.EnumerateFiles(dest, "*.gguf", SearchOption.TopDirectoryOnly).OrderBy(x => x).FirstOrDefault()
                               ?? Directory.EnumerateFiles(dest, "*.gguf", SearchOption.AllDirectories).OrderBy(x => x).FirstOrDefault();
                    if (gguf != null) BeginInvoke(() => _convSourceTxt.Text = gguf);
                }
            }
            else AppendConvResult("Download did not finish cleanly; check the output above.");
        }
        finally { _convBusy = false; }
    }

    private async Task ConvertAsync()
    {
        if (_convBusy) return;
        var source = _convSourceTxt.Text.Trim();
        var recipe = _convRecipeCombo.Text.Trim();
        var outName = RunnerTemplate.Slug(_convOutNameTxt.Text.Trim());
        if (outName == "runner") outName = "";
        if (string.IsNullOrWhiteSpace(source)) { MessageBox.Show("Pick a source first: download from Hugging Face or browse to a local checkpoint / GGUF.", "Model Converter"); return; }
        if (recipe.Length == 0) { MessageBox.Show("Choose a recipe.", "Model Converter"); return; }
        if (!File.Exists(ConvToolsMain())) { MessageBox.Show("Converter tools are missing. Run 'Setup converter' first.", "Model Converter"); return; }
        if (!Directory.Exists(source) && !File.Exists(source)) { MessageBox.Show($"Source not found:\n{source}", "Model Converter"); return; }
        if (string.IsNullOrWhiteSpace(outName))
            outName = RunnerTemplate.Slug(Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)));
        var outPath = Path.Combine(ReadSettingsRoot(), "models", outName + ".ninfer");
        if (File.Exists(outPath) && MessageBox.Show($"'{outName}.ninfer' already exists in the models folder. Overwrite it?", "Model Converter", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        var isGguf = recipe.EndsWith("_gguf", StringComparison.OrdinalIgnoreCase);
        var args = new List<string>
        {
            "-m", "tools.convert",
            "--model", source,
            "--recipe", recipe,
            "--out", outPath,
            "--device", _convDeviceCombo.Text.Trim().Length == 0 ? "cuda" : _convDeviceCombo.Text.Trim(),
            "--name", outName,
        };
        if (!isGguf)
        {
            var components = new List<string> { "text" };
            if (_convVisionChk.Checked) components.Add("vision");
            if (_convMtpChk.Checked) components.Add("mtp");
            if (_convDflashChk.Checked) components.Add("dflash");
            if (_convDflash2Chk.Checked) components.Add("dflash2");
            args.Add("--components"); args.Add(string.Join(",", components));
            if (_convProposalChk.Checked) args.Add("--proposal");
        }

        _convBusy = true;
        try
        {
            AppendConvResult($"Converting {source} with recipe '{recipe}' -> {outPath} ...");
            Log($"Converting {source} (recipe {recipe}) -> {outPath}");
            var exit = await RunPythonAsync(args.ToArray(), AppendConvResult, workingDir: ConvToolsDir());
            if (exit == 0 && File.Exists(outPath))
            {
                AppendConvResult($"Success: {outPath}");
                Log($"Converted model ready: {outPath} (now listed under Custom in Runner Studio)");
                _convLastOut = outPath;
                RefreshArtifacts(outPath);
            }
            else AppendConvResult(exit == 0 ? $"Converter exited 0 but {outPath} was not created." : $"Conversion failed (exit code {exit}). See output above.");
        }
        finally { _convBusy = false; }
    }

    private string _convLastOut = "";

    private void OpenInRunnerStudio()
    {
        _tabs.SelectedTab = _studioPage;
        if (!string.IsNullOrWhiteSpace(_convLastOut) && File.Exists(_convLastOut))
            RefreshArtifacts(_convLastOut);
        else
            RefreshArtifacts();
    }

    private void BuildConnectors(TabPage page)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(6) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.Controls.Add(layout);

        var top = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        top.Controls.Add(Lbl("IDE / app:", 90));
        _connCombo = Cbo(Connectors.All().Select(c => c.Name));
        _connCombo.Width = 260;
        var oc = _connCombo.Items.IndexOf("OpenCode");
        _connCombo.SelectedIndex = oc >= 0 ? oc : (_connCombo.Items.Count > 0 ? 0 : -1);
        top.Controls.Add(_connCombo);
        top.Controls.Add(Lbl("Config file:", 100));
        _connPathTxt = new TextBox { Width = 520, ReadOnly = true };
        top.Controls.Add(_connPathTxt);
        top.Controls.Add(Btn("Refresh models", (_, _) => RefreshConnectorModels(), 120));
        _connNetworkChk = new CheckBox { Text = "Connect via network (use local IP)", AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
        _connNetworkChk.CheckedChanged += (_, _) => RefreshConnectorPreview();
        top.Controls.Add(_connNetworkChk);
        layout.Controls.Add(top, 0, 0);
        layout.SetColumnSpan(top, 2);

        _connInfoLbl = new Label { Dock = DockStyle.Fill, AutoSize = true };
        layout.Controls.Add(_connInfoLbl, 0, 1);
        layout.SetColumnSpan(_connInfoLbl, 2);

        // Sort/filter toolbar: filtering/sorting only rebuilds the visible view
        // from _connAllModels; each model's check state is remembered by wire id.
        var connToolbar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        connToolbar.Controls.Add(Lbl("Filter:", 55));
        _connFilterTxt = new TextBox { Width = 200 };
        _connFilterTxt.TextChanged += (_, _) => RebuildConnectorView();
        connToolbar.Controls.Add(_connFilterTxt);
        connToolbar.Controls.Add(Lbl("Source:", 55));
        _connSourceCombo = Cbo(new[] { "All sources", "Built-in presets", "Custom runners", "Local / model table" });
        _connSourceCombo.Width = 170;
        _connSourceCombo.SelectedIndexChanged += (_, _) => RebuildConnectorView();
        connToolbar.Controls.Add(_connSourceCombo);
        connToolbar.Controls.Add(Lbl("Sort:", 40));
        _connSortCombo = Cbo(new[] { "Discovery order", "Name A → Z", "Name Z → A", "Model id A → Z", "Model id Z → A", "Context: largest first", "Context: smallest first" });
        _connSortCombo.Width = 200;
        _connSortCombo.SelectedIndexChanged += (_, _) => RebuildConnectorView();
        connToolbar.Controls.Add(_connSortCombo);
        _connCheckedOnlyChk = new CheckBox { Text = "Checked only", AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
        _connCheckedOnlyChk.CheckedChanged += (_, _) => RebuildConnectorView();
        connToolbar.Controls.Add(_connCheckedOnlyChk);
        _connCountLbl = new Label { Text = "", AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
        connToolbar.Controls.Add(_connCountLbl);
        layout.Controls.Add(connToolbar, 0, 2);
        layout.SetColumnSpan(connToolbar, 2);

        _connModels = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };
        // ItemCheck fires before the checked state updates; defer so the preview
        // reflects the new selection (otherwise the last-unchecked item "sticks").
        _connModels.ItemCheck += (_, e) =>
        {
            if (_rebuildingConn) return;
            if (e.Index >= 0 && e.Index < _connModels.Items.Count && _connModels.Items[e.Index] is ConnectorModel m)
            {
                if (e.NewValue == CheckState.Checked) _connChecked.Add(m.WireId); else _connChecked.Remove(m.WireId);
            }
            if (IsHandleCreated) BeginInvoke((Action)RefreshConnectorPreview);
            else RefreshConnectorPreview();
        };
        _connPreview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 9), WordWrap = false };

        // Draggable border between the models list and the code preview:
        // a SplitContainer instead of fixed 40/60 percent columns. Start at
        // 40% (the old split), keep both panes usable while dragging.
        var connSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 6,
            FixedPanel = FixedPanel.None,
        };
        connSplit.Panel1.Controls.Add(_connModels);
        connSplit.Panel2.Controls.Add(_connPreview);
        layout.Controls.Add(connSplit, 0, 3);
        layout.SetColumnSpan(connSplit, 2);
        // Min-sizes and the initial 40% split go in here, not the initializer:
        // setting them while Width is still 0 throws (SplitterDistance must be
        // between Panel1MinSize and Width - Panel2MinSize).
        var splitInitialized = false;
        connSplit.Resize += (_, _) =>
        {
            if (splitInitialized || connSplit.Width < 400) return;
            splitInitialized = true;
            connSplit.Panel1MinSize = 150;
            connSplit.Panel2MinSize = 150;
            connSplit.SplitterDistance = Math.Clamp(connSplit.Width * 40 / 100, 150, connSplit.Width - 150 - connSplit.SplitterWidth);
        };

        var btnRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        btnRow.Controls.Add(Btn("Write to file", (_, _) => WriteConnector(), 120));
        btnRow.Controls.Add(Btn("Copy config", (_, _) => { try { Clipboard.SetText(_connPreview.Text); _connResultLbl.Text = "Copied to clipboard."; } catch (Exception ex) { _connResultLbl.Text = $"Copy failed: {ex.Message}"; } }, 120));
        btnRow.Controls.Add(Btn("Open config file", (_, _) => OpenConnectorFile(), 140));
        btnRow.Controls.Add(Btn("Open folder", (_, _) => OpenConnectorFolder(), 110));
        _connResultLbl = new Label { Text = "One entry per runner preset: each runner gets its own alias (client model id) and context length, so several runners of the same model can be listed together. Local/custom models are listed too. The first checked model in the current sort order becomes the default.", AutoSize = true, Margin = new Padding(8, 6, 0, 0) };
        btnRow.Controls.Add(_connResultLbl);
        layout.Controls.Add(btnRow, 0, 4);
        layout.SetColumnSpan(btnRow, 2);

        _connCombo.SelectedIndexChanged += (_, _) => RefreshConnectorPreview();
        RefreshConnectorModels();
    }

    private ConnectorDefinition? SelectedConnector()
        => Connectors.All().FirstOrDefault(c => string.Equals(c.Name, _connCombo?.SelectedItem?.ToString(), StringComparison.Ordinal));

    private List<ConnectorModel> CheckedConnectorModels()
    {
        var list = new List<ConnectorModel>();
        foreach (int i in _connModels.CheckedIndices)
            if (i >= 0 && i < _connModels.Items.Count && _connModels.Items[i] is ConnectorModel m) list.Add(m);
        return list;
    }

    /// <summary>Re-discovers all models and rebuilds the visible view.
    /// New models start checked unless they are built-in presets (the old
    /// default); models seen before keep whatever check state the user set.</summary>
    private void RefreshConnectorModels()
    {
        if (_connModels == null) return;
        _connAllModels.Clear();
        foreach (var m in Connectors.Discover(_store.Settings.NinferRoot, _store.Models, _store.Settings.SaveRunnersFolder))
        {
            _connAllModels.Add(m);
            if (_connSeen.Add(m.WireId) && m.Source != "preset") _connChecked.Add(m.WireId);
        }
        RebuildConnectorView();
    }

    /// <summary>Applies the filter text, source, Checked-only toggle and sort
    /// to _connAllModels and repopulates the list, preserving check states.</summary>
    private void RebuildConnectorView()
    {
        if (_connModels == null) return;
        IEnumerable<ConnectorModel> view = _connAllModels;
        var q = _connFilterTxt?.Text.Trim() ?? "";
        if (q.Length > 0)
            view = view.Where(m => m.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                                || m.WireId.Contains(q, StringComparison.OrdinalIgnoreCase)
                                || m.Source.Contains(q, StringComparison.OrdinalIgnoreCase));
        view = (_connSourceCombo?.SelectedItem?.ToString() ?? "All sources") switch
        {
            "Built-in presets" => view.Where(m => m.Source == "preset"),
            "Custom runners" => view.Where(m => m.Source == "runner"),
            "Local / model table" => view.Where(m => m.Source is "models folder" or "model table"),
            _ => view,
        };
        if (_connCheckedOnlyChk?.Checked ?? false)
            view = view.Where(m => _connChecked.Contains(m.WireId));
        view = (_connSortCombo?.SelectedItem?.ToString() ?? "Discovery order") switch
        {
            "Name A → Z" => view.OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.WireId, StringComparer.OrdinalIgnoreCase),
            "Name Z → A" => view.OrderByDescending(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.WireId, StringComparer.OrdinalIgnoreCase),
            "Model id A → Z" => view.OrderBy(m => m.WireId, StringComparer.OrdinalIgnoreCase),
            "Model id Z → A" => view.OrderByDescending(m => m.WireId, StringComparer.OrdinalIgnoreCase),
            "Context: largest first" => view.OrderByDescending(m => m.ContextTokens).ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase),
            "Context: smallest first" => view.OrderBy(m => m.ContextTokens).ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => view,
        };
        var list = view.ToList();
        _rebuildingConn = true;
        try
        {
            _connModels.Items.Clear();
            foreach (var m in list)
            {
                _connModels.Items.Add(m);
                _connModels.SetItemChecked(_connModels.Items.Count - 1, _connChecked.Contains(m.WireId));
            }
        }
        finally { _rebuildingConn = false; }
        if (_connCountLbl != null) _connCountLbl.Text = $"{list.Count} of {_connAllModels.Count} shown";
        RefreshConnectorPreview();
    }

    private void RefreshConnectorPreview()
    {
        var def = SelectedConnector();
        if (def == null) return;
        _connPathTxt.Text = def.ConfigPath ?? "(GUI only — no config file to edit)";
        _connInfoLbl.Text = $"{def.Description}\nFormat: {def.FormatSummary}";
        if (def.ConfigPath != null)
        {
            var exists = File.Exists(def.ConfigPath);
            _connInfoLbl.Text += exists ? "\nFile exists — Write merges into it, keeping other settings." : "\nFile does not exist yet — Write creates it.";
        }
        var models = CheckedConnectorModels();
        var (v1, root) = ConnectorBaseUrls();
        _connPreview.Text = def.Preview(models, v1, root);
        if (_connNetworkChk.Checked)
        {
            var host = LocalIpAddress();
            _connInfoLbl.Text += host == "127.0.0.1"
                ? "\nNetwork mode: no LAN address found — falling back to 127.0.0.1."
                : $"\nNetwork mode: base URL uses this PC's local IP ({host}). Make sure 'Bind on all interfaces' is on (Control tab) so other PCs can reach it.";
        }
    }

    /// <summary>Base URLs for a connector: localhost by default, this PC's
    /// local IP when "Connect via network" is checked (for use from other PCs).</summary>
    private (string V1, string Root) ConnectorBaseUrls()
    {
        var host = (_connNetworkChk?.Checked ?? false) ? LocalIpAddress() : "127.0.0.1";
        var port = _store.Settings.ListenPort;
        return ($"http://{host}:{port}/v1", $"http://{host}:{port}");
    }

    /// <summary>First usable IPv4 address on an up Ethernet/Wireless interface
    /// (skipping loopback and link-local 169.254.x); falls back to 127.0.0.1.</summary>
    private static string LocalIpAddress()
    {
        try
        {
            foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (iface.OperationalStatus != OperationalStatus.Up) continue;
                if (iface.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var addr in iface.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = addr.Address;
                    if (IPAddress.IsLoopback(ip) || ip.ToString().StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    return ip.ToString();
                }
            }
            foreach (var addr in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                if (addr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr)) return addr.ToString();
        }
        catch { /* fall through to localhost */ }
        return "127.0.0.1";
    }

    private void WriteConnector()
    {
        var def = SelectedConnector();
        if (def == null || def.ConfigPath == null)
        {
            _connResultLbl.Text = "GUI-only connector — follow the steps in the preview.";
            Log($"Connector {def?.Name}: GUI-only, nothing written.");
            return;
        }
        try
        {
            var models = CheckedConnectorModels();
            if (models.Count == 0) { _connResultLbl.Text = "Check at least one model first."; return; }
            var (v1, root) = ConnectorBaseUrls();
            var existing = File.Exists(def.ConfigPath) ? File.ReadAllText(def.ConfigPath) : "";
            var written = def.Write(existing, models, v1, root);
            Directory.CreateDirectory(Path.GetDirectoryName(def.ConfigPath)!);
            File.WriteAllText(def.ConfigPath, written);
            _connResultLbl.Text = $"Written {models.Count} model(s) to {def.ConfigPath}";
            Log($"Connector {def.Name}: wrote {models.Count} model(s) to {def.ConfigPath}");
        }
        catch (Exception ex)
        {
            _connResultLbl.Text = $"Write failed: {ex.Message}";
            Log($"Connector {def.Name} write failed: {ex.Message}");
        }
    }

    private void OpenConnectorFile()
    {
        var def = SelectedConnector();
        if (def?.ConfigPath == null) { _connResultLbl.Text = "GUI-only connector — no file to open."; return; }
        if (!File.Exists(def.ConfigPath)) WriteConnector();
        if (File.Exists(def.ConfigPath))
            try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{def.ConfigPath}\"") { UseShellExecute = true }); }
            catch (Exception ex) { _connResultLbl.Text = $"Open failed: {ex.Message}"; }
    }

    private void OpenConnectorFolder()
    {
        var def = SelectedConnector();
        if (def?.ConfigPath == null) { _connResultLbl.Text = "GUI-only connector — no folder."; return; }
        var dir = Path.GetDirectoryName(def.ConfigPath)!;
        Directory.CreateDirectory(dir);
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); }
        catch (Exception ex) { _connResultLbl.Text = $"Open folder failed: {ex.Message}"; }
    }

    private void BuildNinferWebTab(TabPage page)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(6) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(layout);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        _dashUrlTxt = new TextBox { Width = 360, ReadOnly = true, Text = DashboardUrl() };
        _dashReloadChk = new CheckBox { Text = "Reload when loaded model changes", AutoSize = true, Checked = true, Margin = new Padding(8, 8, 3, 3) };
        bar.Controls.AddRange(new Control[]
        {
            Lbl("NInfer Web:", 125), _dashUrlTxt,
            Btn("Refresh", (_, _) => NavigateDashboard(), 90),
            Btn("Open in browser", (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(DashboardUrl()) { UseShellExecute = true }); }
                catch (Exception ex) { Log($"Open browser failed: {ex.Message}"); }
            }, 140),
            _dashReloadChk,
        });
        layout.Controls.Add(bar, 0, 0);

        _dashStatusLabel = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font(Font, FontStyle.Bold), Text = "Initializing embedded browser…" };
        var host = new Panel { Dock = DockStyle.Fill };
        host.Controls.Add(_dashStatusLabel);
        _web = new WebView2 { Dock = DockStyle.Fill, Visible = false };
        host.Controls.Add(_web);
        layout.Controls.Add(host, 0, 1);

        // WebView2 init is deferred to OnShown: starting it here (in the
        // constructor, before Application.Run installs the WinForms
        // synchronization context) lets the await resume on a ThreadPool
        // (MTA) thread, where WebView2's CoInitialize(STA) fails with
        // RPC_E_CHANGED_MODE (0x80010106).
    }

    private void BuildSettings(TabPage page)
    {
        page.AutoScroll = true;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(6) };
        for (int r = 0; r < 4; r++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.Controls.Add(root);

        void Tip(Control c, string text) => _tip.SetToolTip(c, text);

        Panel FolderRow(TextBox tb, EventHandler browse, string tip = "")
        {
            var p = new Panel { Dock = DockStyle.Fill, Height = 26, MinimumSize = new Size(0, 0) };
            var b = Btn("Browse…", browse, 80); b.Dock = DockStyle.Right;
            tb.Dock = DockStyle.Fill; tb.MinimumSize = new Size(0, 0);
            if (tip.Length > 0) { Tip(tb, tip); Tip(b, tip); }
            p.Controls.Add(tb); p.Controls.Add(b);
            return p;
        }
        // Two-column form inside a group: label (fixed) + control (fills the cell).
        int nextRow = 0;
        TableLayoutPanel FormGroup(string title, int rows, string tip = "")
        {
            var g = new GroupBox { Text = title, Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(10, 8, 10, 10) };
            if (tip.Length > 0) Tip(g, tip);
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Padding = new Padding(2) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int r = 0; r < rows; r++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            g.Controls.Add(t);
            root.Controls.Add(g, 0, nextRow++);
            return t;
        }
        void Row(TableLayoutPanel t, int r, string label, Control c, string tip = "")
        {
            var lbl = Lbl(label, 190); lbl.Dock = DockStyle.Fill;
            if (tip.Length > 0) { Tip(lbl, tip); Tip(c, tip); }
            c.Dock = DockStyle.Fill; c.Margin = new Padding(2, 4, 2, 4);
            if (c is NumericUpDown) { c.Width = 100; c.Dock = DockStyle.Left; }
            t.Controls.Add(lbl, 0, r);
            t.Controls.Add(c, 1, r);
        }

        _rootTxt = new TextBox();
        _saveFolderTxt = new TextBox();
        _listenPortNum = new NumericUpDown { Minimum = 1, Maximum = 65535 };
        _internalPortNum = new NumericUpDown { Minimum = 1, Maximum = 65535 };
        _timeoutNum = new NumericUpDown { Minimum = 10, Maximum = 1800 };
        _cooldownNum = new NumericUpDown { Minimum = 0, Maximum = 1800 };
        _bindAllChk = new CheckBox { Text = "Listen on all interfaces (LAN, 0.0.0.0)", AutoSize = true };
        _notifyChk = new CheckBox { Text = "Notify when a model loads", AutoSize = true };
        _trayChk = new CheckBox { Text = "Minimize to tray when closed", AutoSize = true };
        _autostartChk = new CheckBox { Text = "Start with Windows (hidden)", AutoSize = true };
        _preloadCombo = Cbo(Array.Empty<string>()); _preloadCombo.Items.Insert(0, "(none - lazy)"); _preloadCombo.SelectedIndex = 0;

        // ----- NInfer installation -----
        var install = FormGroup("NInfer installation", 3, "Where NInfer is installed from, and where it goes.");
        Row(install, 0, "NInfer root folder:", FolderRow(_rootTxt, (_, _) => PickFolder(_rootTxt),
            "Where NInfer lives: ninfer-serve.exe, run.bat, models and profiles. Checked on startup; a missing install is downloaded here."));
        Row(install, 1, "Save runners folder:", FolderRow(_saveFolderTxt, (_, _) => PickFolder(_saveFolderTxt),
            "Where generated .bat runners and their desktop shortcuts are saved. Defaults to <root>\\autorun-runners."));
        var installBtns = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var downloadBtn = Btn("Download NInfer (latest release)", async (_, _) =>
        {
            _ = await NinferSetup.EnsureInstalledAsync(_rootTxt.Text.Trim(), Log, force: true, repoUrl: NinferSetup.DefaultRepoUrl);
            RefreshStatus();
        }, 250);
        Tip(downloadBtn, "Re-download the latest release now. Overwrites binaries and scripts, but keeps your models, runners and profiles.");
        installBtns.Controls.Add(downloadBtn);
        installBtns.Controls.Add(new Label { Text = "Checked on startup — if ninfer-serve.exe / run.bat are missing, the latest Windows release is downloaded from the repo. Your models and runners folders are kept.", AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(8, 6, 0, 0) });
        install.Controls.Add(installBtns, 0, 2);
        install.SetColumnSpan(installBtns, 2);

        // ----- Proxy -----
        var proxy = FormGroup("Proxy", 6, "How the proxy forwards client requests to NInfer.");
        Row(proxy, 0, "Listen port (clients connect here):", _listenPortNum,
            "Port clients (OpenCode, chat UIs) connect to. The proxy captures the requested model and switches NInfer. Restart the listener after changing.");
        Row(proxy, 1, "Internal port (NInfer runs here):", _internalPortNum,
            "Port NInfer itself runs on, reachable only from the proxy (127.0.0.1). Restart the listener after changing.");
        Row(proxy, 2, "Load timeout (seconds):", _timeoutNum,
            "Seconds to wait for a model to finish loading before the request is reported as failed. Default 180.");
        Row(proxy, 3, "Switch cooldown (seconds, 0 = off):", _cooldownNum,
            "Minimum seconds between loading different models (0 = off). Prevents thrashing when clients request several models in a row.");
        Row(proxy, 4, "Preload model on startup:", _preloadCombo,
            "Model loaded automatically when the app starts (by model id from the Control tab). '(none - lazy)' loads on the first request.");
        Tip(_bindAllChk, "Listen on 0.0.0.0 so other PCs on your network can use the proxy. Off binds only to this PC (127.0.0.1).");
        var proxyChk = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        proxyChk.Controls.Add(_bindAllChk);
        proxy.Controls.Add(proxyChk, 0, 5);
        proxy.SetColumnSpan(proxyChk, 2);

        // ----- App behavior -----
        var behavior = FormGroup("App behavior", 1, "How the app behaves day to day.");
        Tip(_autostartChk, "Creates a Task Scheduler task that starts the app hidden in the tray at Windows logon.");
        Tip(_trayChk, "Closing the window hides it to the system tray instead of quitting. Use the tray icon's Exit to quit.");
        Tip(_notifyChk, "Show a tray balloon notification each time a model finishes loading.");
        var behaviorPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, FlowDirection = FlowDirection.TopDown };
        behaviorPanel.Controls.AddRange(new Control[] { _autostartChk, _trayChk, _notifyChk });
        behavior.Controls.Add(behaviorPanel, 0, 0);
        behavior.SetColumnSpan(behaviorPanel, 2);

        // ----- Save -----
        var savePanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var saveBtn = Btn("Save settings", (_, _) => SaveSettingsFromUi(applyAutostart: true), 140);
        Tip(saveBtn, "Writes all settings to %LOCALAPPDATA%\\NInferAutorun\\settings.json and applies the Start with Windows choice.");
        savePanel.Controls.Add(saveBtn);
        savePanel.Controls.Add(new Label { Text = "Saving writes settings.json. Restart the listener (Control tab) to apply new ports.", AutoSize = true, Margin = new Padding(8, 8, 0, 0) });
        root.Controls.Add(savePanel, 0, 3);
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NInferAutorun", "WebView2");
            Directory.CreateDirectory(userData);
            _web!.CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = userData };
            await _web.EnsureCoreWebView2Async(null);
            _webReady = true;
            _web.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess)
                {
                    _dashStatusLabel.Visible = false;
                    _web.Visible = true;
                }
                else
                {
                    _web.Visible = false;
                    _dashStatusLabel.Visible = true;
                    _dashStatusLabel.Text = $"Dashboard not reachable yet ({DashboardUrl()}).\nLoad a model first — it appears here automatically when NInfer is running.";
                }
            };
            NavigateDashboard();
        }
        catch (Exception ex)
        {
            _webInitStarted = false; // allow Refresh to retry initialization
            _dashStatusLabel.Text = $"Embedded browser unavailable ({ex.Message}).\nUse “Open in browser” above, or load a model and refresh.";
            Log($"WebView2 init failed: {ex.Message}");
        }
    }

    private void NavigateDashboard()
    {
        _dashUrlTxt.Text = DashboardUrl();
        if (!_webReady && !_webInitStarted)
        {
            _webInitStarted = true;
            _ = InitWebViewAsync();
            return;
        }
        if (_webReady && _web?.CoreWebView2 != null)
        {
            _dashStatusLabel.Visible = true;
            _dashStatusLabel.Text = "Loading dashboard…";
            _web.CoreWebView2.Navigate(DashboardUrl());
        }
    }

    private void BuildTray()
    {
        _tray = new NotifyIcon { Icon = AppIcon, Text = "NInfer Autorun", Visible = true };
        _tray.DoubleClick += (_, _) => ShowFromTray();
        _tray.ContextMenuStrip = new ContextMenuStrip();
        RebuildTrayMenu();
    }

    private void RebuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open NInfer Web", null, (_, _) => ShowFromTray());
        var loadItem = new ToolStripMenuItem("Load model");
        foreach (var m in _store.Models.Where(x => x.Enabled))
        {
            var wire = m.WireId;
            loadItem.DropDownItems.Add(wire, null, async (_, _) =>
            {
                var err = await _proxy.EnsureLoadedAsync(wire, bypassCooldown: true, forceReload: true);
                if (err == null) Balloon($"Reloaded {wire}");
            });
        }
        menu.Items.Add(loadItem);
        menu.Items.Add("Stop NInfer", null, (_, _) => Task.Run(() => _proxy.StopNinferOnPort(_store.Settings.InternalPort)));
        menu.Items.Add("Restart listener", null, (_, _) => RestartListener());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());
        if (_tray.ContextMenuStrip != null) _tray.ContextMenuStrip.Dispose();
        _tray.ContextMenuStrip = menu;
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        _exiting = true;
        _proxy.Stop();
        _tray.Visible = false;
        Close();
        Application.Exit();
    }

    // ---------------- behavior ----------------

    private void OnShown(object? sender, EventArgs e)
    {
        if (!_webInitStarted)
        {
            _webInitStarted = true;
            _ = InitWebViewAsync();
        }
        Log($"NInfer Autorun started (exe: {Application.ExecutablePath})");
        // Install NInfer from GitHub if missing, then start the listener.
        _ = Task.Run(async () =>
        {
            try { await NinferSetup.EnsureInstalledAsync(_store.Settings.NinferRoot, Log, repoUrl: NinferSetup.DefaultRepoUrl); }
            catch (Exception ex) { Log($"NInfer setup check failed: {ex.Message}"); }
            if (IsHandleCreated) BeginInvoke(StartListener);
        });
        if (_startHidden) Hide();
        var preload = _store.Settings.PreloadWireId;
        if (!string.IsNullOrWhiteSpace(preload))
            _ = Task.Run(async () => { var err = await _proxy.EnsureLoadedAsync(preload); Log(err ?? $"Preloaded {preload}"); });
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_exiting && _store.Settings.CloseHidesToTray)
        {
            e.Cancel = true;
            Hide();
        }
    }

    public void Log(string msg)
    {
        try
        {
            if (IsHandleCreated && InvokeRequired) { BeginInvoke(() => Log(msg)); return; }
            _logTxt.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
            _logTxt.SelectionStart = _logTxt.TextLength;
            _logTxt.ScrollToCaret();
        }
        catch { }
    }

    private void Balloon(string msg)
    {
        if (_store.Settings.NotifyOnLoad) _tray.ShowBalloonTip(3000, "NInfer Autorun", msg, ToolTipIcon.Info);
    }

    private void RefreshStatus()
    {
        _statusLabel.Text = _proxy.IsListening
            ? $"Listener: on :{_store.Settings.ListenPort} -> 127.0.0.1:{_store.Settings.InternalPort}"
            : "Listener: stopped";
        _loadedLabel.Text = !string.IsNullOrEmpty(_proxy.LoadingTarget)
            ? $"Loading: {_proxy.LoadingTarget} …"
            : $"Loaded: {(string.IsNullOrEmpty(_proxy.LoadedWireId) ? "(none)" : _proxy.LoadedWireId)}";
        _listenerBtn.Text = _proxy.IsListening ? "Stop listener" : "Start listener";
        var tip = !string.IsNullOrEmpty(_proxy.LoadingTarget) ? $"Loading {_proxy.LoadingTarget}…"
            : string.IsNullOrEmpty(_proxy.LoadedWireId) ? "NInfer Autorun (no model loaded)"
            : $"NInfer Autorun: {_proxy.LoadedWireId}";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
        RebuildTrayMenu();
        if (_proxy.LoadedWireId != _dashLoadedFor)
        {
            _dashLoadedFor = _proxy.LoadedWireId;
            _dashUrlTxt.Text = DashboardUrl();
            if (_dashReloadChk.Checked && !string.IsNullOrEmpty(_proxy.LoadedWireId)) NavigateDashboard();
        }
    }

    private void ToggleListener()
    {
        if (_proxy.IsListening) _proxy.Stop();
        else StartListener();
        RefreshStatus();
    }

    private void StartListener()
    {
        _proxy.Start();
        RefreshStatus();
        _ = Task.Run(async () => { await _proxy.RefreshLoadedAsync(); BeginInvoke(RefreshStatus); });
    }

    private void RestartListener()
    {
        ReadSettingsFromUi();
        Store.Save(_store);
        _proxy.Stop();
        StartListener();
        Log("Listener restarted with current settings.");
    }

    private async Task LoadSelectedAsync()
    {
        var wire = _loadCombo.Text;
        if (string.IsNullOrWhiteSpace(wire)) return;
        var err = await _proxy.EnsureLoadedAsync(wire, bypassCooldown: true, forceReload: true);
        Log(err ?? $"Reload requested (restarting server, e.g. to apply a new context): {wire} OK");
        if (err == null) Balloon($"Loaded {wire}");
        RefreshStatus();
    }

    private void AllowFirewall()
    {
        try
        {
            var port = (int)_listenPortNum.Value;
            var psi = new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = $"advfirewall firewall add rule name=\"NInfer Autorun {port}\" dir=in action=allow protocol=TCP localport={port} profile=private",
                UseShellExecute = true,
                Verb = "runas",
            };
            Process.Start(psi);
            Log($"Requested firewall rule for TCP {port} (approve the UAC prompt).");
        }
        catch (Exception ex) { Log($"Firewall rule failed: {ex.Message}"); }
    }

    // ---------------- settings / models sync ----------------

    private void PickFolder(TextBox target)
    {
        using var d = new FolderBrowserDialog { SelectedPath = target.Text };
        if (d.ShowDialog() == DialogResult.OK) target.Text = d.SelectedPath;
    }

    private void LoadSettingsToUi()
    {
        var s = _store.Settings;
        _rootTxt.Text = s.NinferRoot;
        _saveFolderTxt.Text = s.SaveRunnersFolder;
        _listenPortNum.Value = s.ListenPort;
        _internalPortNum.Value = s.InternalPort;
        _timeoutNum.Value = s.LoadTimeoutSeconds;
        _cooldownNum.Value = Math.Clamp(s.ModelSwitchCooldownSeconds, 0, 1800);
        _bindAllChk.Checked = s.BindAllInterfaces;
        _notifyChk.Checked = s.NotifyOnLoad;
        _trayChk.Checked = s.CloseHidesToTray;
        _autostartChk.Checked = TaskExists();
        FillWireCombos(s.PreloadWireId);
        _studioSaveTxt.Text = s.SaveRunnersFolder;
    }

    private void FillWireCombos(string preload)
    {
        var wires = _store.Models.Where(m => m.Enabled).Select(m => m.WireId).ToArray();
        _loadCombo.Items.Clear(); _loadCombo.Items.AddRange(wires);
        if (wires.Length > 0) _loadCombo.SelectedIndex = 0;
        _preloadCombo.Items.Clear();
        _preloadCombo.Items.Add("(none - lazy)");
        _preloadCombo.Items.AddRange(wires);
        _preloadCombo.Text = string.IsNullOrWhiteSpace(preload) ? "(none - lazy)" : preload;
    }

    private void ReadSettingsFromUi()
    {
        var s = _store.Settings;
        s.NinferRoot = _rootTxt.Text.Trim();
        s.SaveRunnersFolder = _saveFolderTxt.Text.Trim();
        s.ListenPort = (int)_listenPortNum.Value;
        s.InternalPort = (int)_internalPortNum.Value;
        s.LoadTimeoutSeconds = (int)_timeoutNum.Value;
        s.ModelSwitchCooldownSeconds = (int)_cooldownNum.Value;
        s.BindAllInterfaces = _bindAllChk.Checked;
        s.NotifyOnLoad = _notifyChk.Checked;
        s.CloseHidesToTray = _trayChk.Checked;
        var p = _preloadCombo.Text;
        s.PreloadWireId = p.StartsWith("(") ? "" : p;
        _studioSaveTxt.Text = s.SaveRunnersFolder;
    }

    private void SaveSettingsFromUi(bool applyAutostart)
    {
        ReadSettingsFromUi();
        ReadGridToStore();
        Store.Save(_store);
        if (applyAutostart) ApplyAutostart(_autostartChk.Checked);
        RefreshArtifacts();
        SyncModelsUi();
        if (_connModels != null) RefreshConnectorModels();
        _dashUrlTxt.Text = DashboardUrl();
        Log("Settings saved.");
    }

    private void SyncModelsUi()
    {
        _grid.Rows.Clear();
        foreach (var m in _store.Models)
            _grid.Rows.Add(m.Name, m.WireId, m.RunnerPath, m.Enabled);
        FillWireCombos(_store.Settings.PreloadWireId);
        RebuildTrayMenu();
        ApplyModelGridFilter(); // re-apply any active filter to the fresh rows
    }

    /// <summary>Hides grid rows not matching the filter text (name, model id or
    /// runner path) or the Enabled-only toggle. Rows are only hidden, never
    /// removed, so unsaved edits and hidden rows survive Save model table.</summary>
    private void ApplyModelGridFilter()
    {
        if (_grid == null || _modelFilterTxt == null) return;
        var q = _modelFilterTxt.Text.Trim();
        var enabledOnly = _modelEnabledOnlyChk?.Checked ?? false;
        var shown = 0;
        foreach (DataGridViewRow r in _grid.Rows)
        {
            var matches = string.IsNullOrEmpty(q)
                || (r.Cells["Name"].Value?.ToString() ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                || (r.Cells["WireId"].Value?.ToString() ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                || (r.Cells["RunnerPath"].Value?.ToString() ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);
            var enabled = r.Cells["Enabled"].Value is bool b && b;
            r.Visible = matches && (!enabledOnly || enabled);
            if (r.Visible) shown++;
        }
        if (_modelCountLbl != null) _modelCountLbl.Text = $"{shown} of {_grid.Rows.Count} shown";
    }

    /// <summary>Reorders _store.Models per the sort combo (stable; captures any
    /// unsaved grid edits first) and re-renders. "No sort" restores nothing —
    /// it keeps the current order (the grid as last saved / edited).</summary>
    private void SortModelGrid()
    {
        if (_grid == null || _modelSortCombo == null || _modelSortCombo.SelectedIndex < 0) return;
        var key = _modelSortCombo.Text;
        if (key == "No sort (saved order)") return;
        ReadGridToStore();
        var desc = _modelSortDescChk?.Checked ?? false;
        IOrderedEnumerable<ModelEntry> Sort(IEnumerable<ModelEntry> src) => key switch
        {
            "Name" => desc ? src.OrderByDescending(m => m.Name, StringComparer.OrdinalIgnoreCase) : src.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            "Model id" => desc ? src.OrderByDescending(m => m.WireId, StringComparer.OrdinalIgnoreCase) : src.OrderBy(m => m.WireId, StringComparer.OrdinalIgnoreCase),
            "Runner file" => desc ? src.OrderByDescending(m => Path.GetFileName(m.RunnerPath), StringComparer.OrdinalIgnoreCase) : src.OrderBy(m => Path.GetFileName(m.RunnerPath), StringComparer.OrdinalIgnoreCase),
            "Enabled" => desc ? src.OrderByDescending(m => m.Enabled) : src.OrderBy(m => m.Enabled),
            _ => src.OrderBy(_ => 0),
        };
        _store.Models = Sort(_store.Models).ToList();
        SyncModelsUi();
        Log($"Model table sorted by {key.ToLowerInvariant()} ({(desc ? "descending" : "ascending")}) — press Save model table to keep the order.");
    }

    private void ReadGridToStore()
    {
        var list = new List<ModelEntry>();
        foreach (DataGridViewRow r in _grid.Rows)
        {
            var name = r.Cells["Name"].Value?.ToString()?.Trim() ?? "";
            var wire = r.Cells["WireId"].Value?.ToString()?.Trim() ?? "";
            var runner = r.Cells["RunnerPath"].Value?.ToString()?.Trim() ?? "";
            var enabled = r.Cells["Enabled"].Value is bool b && b;
            if (wire.Length == 0 && runner.Length == 0) continue;
            list.Add(new ModelEntry { Name = name, WireId = wire, RunnerPath = runner, Enabled = enabled, StandardGenerated = runner.Contains("autorun-runners") });
        }
        _store.Models = list;
    }

    // ---------------- autostart (Task Scheduler) ----------------

    private const string TaskName = "NInfer Autorun";

    private static bool RunCapture(string exe, string args, out string output)
    {
        output = "";
        try
        {
            var psi = new ProcessStartInfo { FileName = exe, Arguments = args, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            output = p!.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(20000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static bool TaskExists() => RunCapture("schtasks.exe", $"/Query /TN \"{TaskName}\"", out _) || RegistryAutostartPath() != null;

    private static string? RegistryAutostartPath()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return key?.GetValue("NInferAutorun") as string;
    }

    private static void SetRegistryAutostart(string? exePath)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (key == null) return;
        if (exePath == null) key.DeleteValue("NInferAutorun", throwOnMissingValue: false);
        else key.SetValue("NInferAutorun", $"\"{exePath}\" --tray");
    }

    private void ApplyAutostart(bool on)
    {
        var exe = Application.ExecutablePath;
        if (on)
        {
            var ok = RunCapture("schtasks.exe",
                $"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\" --tray\" /SC ONLOGON /RL LIMITED /DELAY 0000:10 /F", out var output);
            if (ok)
            {
                // Prefer the scheduled task; clear any registry fallback.
                SetRegistryAutostart(null);
                Log("Autostart task created (logon, hidden to tray).");
            }
            else
            {
                SetRegistryAutostart(exe);
                Log($"Scheduled task unavailable ({output.Trim()}); fell back to HKCU Run autostart.");
            }
        }
        else
        {
            if (TaskExists()) RunCapture("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F", out _);
            SetRegistryAutostart(null);
            Log("Autostart removed.");
        }
    }

    // ---------------- Runner Studio ----------------

    private static int ParseInt(string? s, int fallback = 0) => int.TryParse(s?.Trim(), out var v) ? v : fallback;

    private RunnerDefinition ReadDefinitionFromUi()
    {
        var runnerName = string.IsNullOrWhiteSpace(_runnerNameTxt.Text) ? "My runner" : _runnerNameTxt.Text.Trim();
        return new RunnerDefinition
        {
            Name = runnerName,
            Mode = _modeCombo.Text,
            ModelKey = _modelKeyCombo.Text.Trim(),
            Profile = _profileCombo.Text,
            DirectProfile = _modeCombo.Text == "direct" ? (_profileCombo.Text == "none" ? "" : _profileCombo.Text) : "",
            ArtifactPath = _artifactTxt.Text.Trim(),
            ServerModelId = _serverIdTxt.Text.Trim(),
            Host = _hostCombo.Text,
            StandalonePort = (int)_standalonePortNum.Value,
            Context = ParseInt(_ctxCombo.Text),
            FitContext = ParseInt(_fitCombo.Text),
            KvCapacity = ParseInt(_kvCapCombo.Text),
            KvDtype = _kvCombo.Text.Trim(),
            Spec = _specCombo.Text.Trim(),
            DraftTokens = ParseInt(_draftCombo.Text),
            PrefillChunk = ParseInt(_chunkCombo.Text),
            Concurrency = ParseInt(_concCombo.Text),
            HostContextMib = ParseInt(_hostMibCombo.Text),
            VramHeadroomMib = ParseInt(_vramCombo.Text, -1),
            Vision = _visionCombo.Text,
            VisionResidency = _residencyCombo.Text.Trim(),
            DraftModelPath = _draftModelTxt.Text.Trim(),
            ExtraFlags = _extraFlagsTxt.Text.Trim(),
            ExtraEnv = _extraEnvTxt.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            SuggestedFileName = RunnerTemplate.FileNameFor(runnerName),
            // The alias shown in the form (derived from the runner name, or the
            // stored alias of an imported .bat). Saved into the NRDEF block so
            // re-imports and Connectors use the same client model id.
            Alias = _aliasTxt?.Text.Trim() ?? "",
            // A definition carrying a default preset's name is that preset, not
            // a custom runner; custom edits must get a new name (see save guard).
            Custom = !Presets.All(ReadSettingsRoot()).Any(p => !p.Custom && string.Equals(p.Name, runnerName, StringComparison.OrdinalIgnoreCase)),
        };
    }

    private bool IsDefaultPresetName(string name) =>
        Presets.All(ReadSettingsRoot()).Any(p => !p.Custom && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Alias for a runner name alone (form display): the built-in
    /// preset's canonical wire id when the name is a default preset, otherwise
    /// a hyphenated slug of the name.</summary>
    private string DeriveAliasFromName(string runnerName)
    {
        var root = ReadSettingsRoot();
        if (IsDefaultPresetName(runnerName))
        {
            var preset = Presets.All(root).FirstOrDefault(p => !p.Custom && string.Equals(p.Name, runnerName, StringComparison.OrdinalIgnoreCase));
            if (preset != null) return Presets.WireIdOf(preset);
        }
        return RunnerTemplate.AliasSlug(runnerName);
    }

    private void UpdateAliasPreview()
    {
        if (_aliasTxt != null) _aliasTxt.Text = DeriveAliasFromName(_runnerNameTxt?.Text ?? "");
    }

    /// <summary>Lock (default preset applied) or unlock (custom) the setting fields.
    /// Row 0 (artifact selector) and row 15 (save folder) stay usable; the preset
    /// combo stays usable so presets sharing one artifact can be switched. A
    /// built-in default is fixed, so Save runner and Delete preset are disabled
    /// too — only custom presets can be saved (updated) or deleted.</summary>
    private void SetStudioLocked(bool locked)
    {
        if (_saveRunnerBtn != null)
        {
            _saveRunnerBtn.Enabled = !locked;
            _deletePresetBtn.Enabled = !locked;
            if (locked)
            {
                _tip.SetToolTip(_saveRunnerBtn, "Built-in default preset — pick a custom preset or change the runner name first.");
                _tip.SetToolTip(_deletePresetBtn, "Built-in default presets cannot be deleted.");
            }
        }
        if (_studioForm == null) return;
        foreach (Control c in _studioForm.Controls)
        {
            if (c is Label || c == _presetCombo) continue;
            if (_studioForm.GetRow(c) is 0 or 15) continue;
            c.Enabled = !locked;
        }
    }

    private void ApplyDefinition(RunnerDefinition d, string? sourcePath = null)
    {
        // null = leave _loadedPresetPath alone; "" = built-in default / blank;
        // a path = a saved .bat this definition was loaded from.
        if (sourcePath != null) _loadedPresetPath = sourcePath;
        _applyingDef = true;
        try
        {
            _runnerNameTxt.Text = d.Name;
            _artifactTxt.Text = d.ArtifactPath;
            _modeCombo.Text = d.Mode;
            _modelKeyCombo.Text = d.ModelKey;
            _profileCombo.Text = d.Mode == "direct"
                ? (string.IsNullOrWhiteSpace(d.DirectProfile) ? "none" : d.DirectProfile)
                : (string.IsNullOrWhiteSpace(d.Profile) ? "tuned" : d.Profile);
            _serverIdTxt.Text = d.ServerModelId;
            _hostCombo.Text = d.Host;
            _standalonePortNum.Value = Math.Clamp(d.StandalonePort, 1, 65535);
            _ctxCombo.Text = d.Context.ToString();
            _fitCombo.Text = d.FitContext.ToString();
            _kvCapCombo.Text = d.KvCapacity.ToString();
            _kvCombo.Text = d.KvDtype;
            _specCombo.Text = d.Spec;
            _draftCombo.Text = d.DraftTokens.ToString();
            _chunkCombo.Text = d.PrefillChunk.ToString();
            _concCombo.Text = d.Concurrency.ToString();
            _hostMibCombo.Text = d.HostContextMib.ToString();
            _vramCombo.Text = d.VramHeadroomMib.ToString();
            _visionCombo.Text = d.Vision;
            _residencyCombo.Text = d.VisionResidency;
            _draftModelTxt.Text = d.DraftModelPath;
            _extraFlagsTxt.Text = d.ExtraFlags;
            _extraEnvTxt.Text = string.Join(Environment.NewLine, d.ExtraEnv);
            _fileNameTxt.Text = RunnerTemplate.FileNameFor(d.Name);
            // Prefer the alias stored in the .bat; fall back to deriving it from
            // the name (canonical for defaults, slug for user presets).
            _aliasTxt.Text = !string.IsNullOrWhiteSpace(d.Alias) ? d.Alias.Trim() : DeriveAliasFromName(d.Name);
            // Keep the preset's own name in the combo (built-in or saved custom),
            // so "Start from preset" still shows which preset is loaded — and
            // Delete preset can act on it. Only loose edits fall back to blank.
            _presetCombo.Text = Presets.All(ReadSettingsRoot()).Any(p => p.Name == d.Name)
                || SavedPresets().Any(s => string.Equals(s.Def.Name, d.Name, StringComparison.OrdinalIgnoreCase))
                ? d.Name : "(custom / blank)";
            // Keep the artifact selector on the definition's artifact (matters
            // when a preset is picked and its artifact differs from the current one).
            var artIdx = _artifactPaths.FindIndex(p => p != null && string.Equals(p, d.ArtifactPath, StringComparison.OrdinalIgnoreCase));
            if (artIdx >= 0 && _artifactCombo.SelectedIndex != artIdx) _artifactCombo.SelectedIndex = artIdx;
        }
        finally { _applyingDef = false; }
        // An upstream (non-Custom) preset is a fixed default: lock its settings.
        // Custom variants, imported .bats and loose artifacts are editable.
        _studioIsDefault = Presets.All(ReadSettingsRoot()).Any(p => !p.Custom && p.Name == d.Name);
        SetStudioLocked(_studioIsDefault);
        UpdatePreview();
        MaybePromptDownloadModel(d);
    }

    // _rootTxt is created in BuildSettings, after BuildStudio may already apply a preset.
    private string ReadSettingsRoot() => _rootTxt == null || string.IsNullOrWhiteSpace(_rootTxt.Text) ? _store.Settings.NinferRoot : _rootTxt.Text.Trim();

    /// <summary>Saved user runner presets: every NRDEF .bat in the save folder,
    /// paired with its file path. Built-in defaults are the same kind of thing,
    /// just shipped in code — a user preset saved from here reappears in the
    /// preset list for its artifact, can be re-loaded to update it, and can be
    /// deleted (defaults cannot).</summary>
    private List<(RunnerDefinition Def, string Path)> SavedPresets()
    {
        var folder = !string.IsNullOrWhiteSpace(_studioSaveTxt?.Text) ? _studioSaveTxt.Text.Trim() : _store.Settings.SaveRunnersFolder;
        var result = new List<(RunnerDefinition, string)>();
        try
        {
            if (!Directory.Exists(folder)) return result;
            foreach (var bat in Directory.EnumerateFiles(folder, "*.bat").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                if (RunnerTemplate.TryImport(bat) is { } def && !string.IsNullOrWhiteSpace(def.Name))
                    result.Add((def, bat));
        }
        catch { }
        return result;
    }

    private List<RunnerDefinition> SavedRunnerDefinitions() => SavedPresets().Select(s => s.Def).ToList();

    /// <summary>Show only presets that match the selected artifact (plus custom/blank).
    /// Built-in defaults and saved user presets for the artifact are listed alike;
    /// prevents applying a preset meant for a different model.</summary>
    private void RefreshPresetList(string? selectName = null)
    {
        if (_presetCombo == null) return;
        var root = ReadSettingsRoot();
        var art = _artifactTxt?.Text?.Trim() ?? "";
        bool MatchesArtifact(string artifactPath) =>
            string.IsNullOrWhiteSpace(art) ||
            string.Equals(Path.GetFileName(artifactPath), Path.GetFileName(art), StringComparison.OrdinalIgnoreCase);
        var matches = Presets.All(root).Where(p => MatchesArtifact(p.ArtifactPath)).ToList();
        // Saved user presets for this artifact (built-in default files carry a
        // default name, so they are already listed above — skip by name).
        foreach (var saved in SavedRunnerDefinitions().Where(s => MatchesArtifact(s.ArtifactPath)))
            if (!matches.Any(p => string.Equals(p.Name, saved.Name, StringComparison.OrdinalIgnoreCase)))
                matches.Add(saved);
        // No artifact selected => show all. Artifact selected but no matching preset => only custom/blank.
        var prev = selectName ?? _presetCombo.Text;
        _applyingDef = true;
        try
        {
            _presetCombo.Items.Clear();
            _presetCombo.Items.Add("(custom / blank)");
            foreach (var p in matches) _presetCombo.Items.Add(p.Name);
            var idx = _presetCombo.Items.IndexOf(prev);
            if (idx < 0) idx = 0;
            _presetCombo.SelectedIndex = idx;
        }
        finally { _applyingDef = false; }
    }

    private void ApplyPreset()
    {
        if (_applyingDef) return;
        var name = _presetCombo.Text;
        // Built-in defaults first; a saved user preset of the same name cannot
        // exist (defaults keep their name, user presets must use a new one).
        var builtIn = Presets.All(ReadSettingsRoot()).FirstOrDefault(p => p.Name == name);
        if (builtIn != null) { ApplyDefinition(builtIn, ""); return; }
        var saved = SavedPresets().FirstOrDefault(s => string.Equals(s.Def.Name, name, StringComparison.OrdinalIgnoreCase));
        if (saved.Def != null) { ApplyDefinition(saved.Def, saved.Path); return; }
        // "(custom / blank)": editable, not loaded from a file.
        _loadedPresetPath = "";
        _studioIsDefault = false; SetStudioLocked(false); UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_previewTxt == null || _applyingDef) return;
        try { _previewTxt.Text = RunnerTemplate.Generate(ReadDefinitionFromUi(), ReadSettingsRoot()); }
        catch (Exception ex) { _previewTxt.Text = $"Preview error: {ex.Message}"; }
    }

    private void SaveRunnerFromStudio()
    {
        var def = ReadDefinitionFromUi();
        var folder = _studioSaveTxt.Text.Trim();
        var fileName = RunnerTemplate.FileNameFor(def.Name);
        if (string.IsNullOrWhiteSpace(folder)) { MessageBox.Show("Choose a save folder first.", "Runner Studio"); return; }
        // Default presets are fixed: saving under a default preset's name
        // (which derives its file name) would overwrite the default runner.
        // A custom variant must be created as a new preset with a new name.
        if (IsDefaultPresetName(def.Name))
        {
            MessageBox.Show($"'{def.Name}' is a default preset and cannot be overwritten from Runner Studio.\n\nTo customize it, give the runner a new name first (e.g. \"{def.Name} 65K\") so it saves as a new preset, then edit its settings.", "Runner Studio");
            return;
        }
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName);
        // Updating a loaded custom preset overwrites its own file (same name);
        // any other existing file with this name belongs to a different runner
        // and must not be clobbered — a default preset's file never is.
        var isUpdate = false;
        string? existingAlias = null;
        if (File.Exists(path))
        {
            var existingDef = RunnerTemplate.TryImport(path);
            if (existingDef != null && string.Equals(existingDef.Name, def.Name, StringComparison.OrdinalIgnoreCase)
                && !IsDefaultPresetName(existingDef.Name))
            {
                isUpdate = true;
                existingAlias = existingDef.Alias;
            }
            else
            {
                var detail = existingDef != null && IsDefaultPresetName(existingDef.Name)
                    ? $"\n\n'{path}' is a default preset ('{existingDef.Name}')."
                    : existingDef != null
                        ? $"\n\n'{path}' is already a different runner ('{existingDef.Name}')."
                        : "";
                MessageBox.Show($"'{path}' already exists and cannot be overwritten.{detail}\n\nChoose a new runner name so this runner gets its own file.", "Runner Studio");
                return;
            }
        }
        // One alias per runner preset: never steal another row's wire id. A
        // custom variant of e.g. glimmer15 aliases from its name
        // (muse-glimmer-1-5-30b-65k), not the shared artifact id, so the
        // default row and this variant coexist in the model table and in
        // connector provider tables (keyed by id). Suffix -2, -3, ... only
        // when two different runners normalize to the same alias. An update
        // keeps the alias stored in the file it replaces.
        ReadGridToStore();
        var baseAlias = !string.IsNullOrWhiteSpace(existingAlias) ? existingAlias! : Presets.AliasOf(def, ReadSettingsRoot());
        var wire = baseAlias;
        for (var n = 2; _store.Models.Any(m => string.Equals(m.WireId, wire, StringComparison.OrdinalIgnoreCase) &&
                                               !string.Equals(m.RunnerPath, path, StringComparison.OrdinalIgnoreCase)); n++)
            wire = $"{baseAlias}-{n}";
        def.Alias = wire; // embed in NRDEF so re-import / Connectors reuse it
        File.WriteAllText(path, RunnerTemplate.Generate(def, ReadSettingsRoot()));
        Log(isUpdate ? $"Updated runner: {path}" : $"Saved runner: {path}");

        var artifactId = Presets.WireIdOf(def);
        if (_addToModelsChk.Checked && !string.IsNullOrWhiteSpace(wire))
        {
            // Prefer the row for this file (an update), else the row for this alias.
            var existing = _store.Models.FirstOrDefault(m => string.Equals(m.RunnerPath, path, StringComparison.OrdinalIgnoreCase))
                           ?? _store.Models.FirstOrDefault(m => string.Equals(m.WireId, wire, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
                _store.Models.Add(new ModelEntry { Name = def.Name, WireId = wire, RunnerPath = path, Enabled = true, StandardGenerated = true });
            else { existing.RunnerPath = path; existing.Name = def.Name; existing.WireId = wire; }
            Store.Save(_store);
            SyncModelsUi();
            if (_connModels != null) RefreshConnectorModels();
            Log($"Model table updated: {wire} -> {fileName}" +
                (string.Equals(wire, artifactId, StringComparison.OrdinalIgnoreCase) ? "" : $" (alias of artifact id '{artifactId}')"));
        }
        // Renamed while editing a loaded preset: the old file (and its row)
        // would otherwise linger as a second preset for the same runner.
        if (!string.IsNullOrWhiteSpace(_loadedPresetPath)
            && !string.Equals(_loadedPresetPath, path, StringComparison.OrdinalIgnoreCase)
            && File.Exists(_loadedPresetPath)
            && RunnerTemplate.TryImport(_loadedPresetPath) is { } oldDef
            && !string.Equals(oldDef.Name, def.Name, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(_loadedPresetPath); } catch (Exception ex) { Log($"Could not remove old runner file {_loadedPresetPath}: {ex.Message}"); }
            if (_store.Models.RemoveAll(m => string.Equals(m.RunnerPath, _loadedPresetPath, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                Store.Save(_store); SyncModelsUi();
                if (_connModels != null) RefreshConnectorModels();
            }
            Log($"Renamed preset: removed old '{oldDef.Name}' ({Path.GetFileName(_loadedPresetPath)}).");
        }
        _loadedPresetPath = path;
        if (_shortcutChk.Checked) CreateShortcut(path);
        // Make the (new or updated) custom preset selectable right away.
        RefreshPresetList(def.Name);
        var header = isUpdate ? "Runner updated:" : "Runner saved:";
        MessageBox.Show($"{header}\n{path}\n\nWire model-id (alias): {wire}" +
            (string.Equals(wire, artifactId, StringComparison.OrdinalIgnoreCase)
                ? ""
                : $"\nServer / run.bat id: {artifactId} (shared by all runners of this artifact)"), "Runner Studio");
    }

    private void DeletePresetFromStudio()
    {
        var name = _presetCombo?.Text.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(name) || name == "(custom / blank)")
        {
            MessageBox.Show("Select a saved custom preset from \"2. Start from preset\" first, then Delete preset.", "Runner Studio");
            return;
        }
        if (IsDefaultPresetName(name))
        {
            MessageBox.Show($"'{name}' is a built-in default preset and cannot be deleted.\n\nDefaults are regenerated from NInfer's settings on startup; delete a custom preset you created instead.", "Runner Studio");
            return;
        }
        var saved = SavedPresets().FirstOrDefault(s => string.Equals(s.Def.Name, name, StringComparison.OrdinalIgnoreCase));
        if (saved.Def == null)
        {
            MessageBox.Show($"'{name}' is not a saved custom preset (no NRDEF .bat with that name in {_studioSaveTxt.Text}).\n\nSave it first, then delete it from the preset list.", "Runner Studio");
            return;
        }
        if (MessageBox.Show($"Delete preset '{name}'?\n\nThis deletes:\n{saved.Path}\nand removes its model-table row(s).\nThe artifact (.ninfer) and other presets are kept.", "Delete preset", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try { File.Delete(saved.Path); Log($"Deleted preset: {saved.Path}"); }
        catch (Exception ex) { MessageBox.Show($"Could not delete {saved.Path}: {ex.Message}", "Delete preset"); return; }
        // Drop its desktop shortcut (CreateShortcut names it after the file).
        try
        {
            var shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Path.GetFileNameWithoutExtension(saved.Path) + ".lnk");
            if (File.Exists(shortcut)) File.Delete(shortcut);
        }
        catch { /* shortcut is optional */ }
        ReadGridToStore();
        if (_store.Models.RemoveAll(m => string.Equals(m.RunnerPath, saved.Path, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            Store.Save(_store);
            SyncModelsUi();
            if (_connModels != null) RefreshConnectorModels();
        }
        if (string.Equals(_loadedPresetPath, saved.Path, StringComparison.OrdinalIgnoreCase)) _loadedPresetPath = "";
        RefreshPresetList("(custom / blank)");
        _studioIsDefault = false;
        SetStudioLocked(false);
        UpdatePreview();
    }

    private void ImportBat()
    {
        using var d = new OpenFileDialog { Filter = "Batch files (*.bat)|*.bat", InitialDirectory = _store.Settings.SaveRunnersFolder };
        if (d.ShowDialog() != DialogResult.OK) return;
        var def = RunnerTemplate.TryImport(d.FileName);
        if (def == null) { MessageBox.Show("This .bat was not generated by Runner Studio (no NRDEF block), so its parameters can't be imported.\nUse it as-is via the model table's runner path.", "Runner Studio"); return; }
        ApplyDefinition(def, d.FileName);
        Log($"Imported runner definition from {d.FileName}");
    }

    private void ValidateRunner()
    {
        _studioResultTxt.Text = "Validating (print-settings, no server start)…";
        var def = ReadDefinitionFromUi();
        var folder = _studioSaveTxt.Text.Trim();
        Directory.CreateDirectory(folder);
        var tmp = Path.Combine(folder, $".validate-{RunnerTemplate.Slug(def.Name)}.bat");
        File.WriteAllText(tmp, RunnerTemplate.Generate(def, ReadSettingsRoot()));
        Task.Run(() =>
        {
            string output;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"\"{tmp}\"\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = ReadSettingsRoot(),
                };
                psi.Environment["NINFER_PRINT_SETTINGS"] = "on";
                psi.Environment["NINFER_PORT"] = _store.Settings.InternalPort.ToString();
                psi.Environment["NINFER_STOP_PORT"] = _store.Settings.InternalPort.ToString();
                psi.Environment["NINFER_HOST"] = "127.0.0.1";
                using var p = Process.Start(psi);
                output = p!.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                if (!p.WaitForExit(60000)) { try { p.Kill(entireProcessTree: true); } catch { } output += "\n[validation timed out after 60s]"; }
            }
            catch (Exception ex) { output = "Validation failed: " + ex.Message; }
            try { File.Delete(tmp); } catch { }
            if (IsHandleCreated) BeginInvoke(() => _studioResultTxt.Text = output);
        });
    }

    /// <summary>Benchmarks the current settings with the install's ninfer_bench.exe (pp512 + tg128) and shows the results.</summary>
    private void TestRunner()
    {
        if (_testingRunner) return;
        var def = ReadDefinitionFromUi();
        var root = ReadSettingsRoot();
        if (string.IsNullOrWhiteSpace(def.ArtifactPath))
        { MessageBox.Show("Pick a model artifact first (step 1).", "Runner Studio"); return; }
        if (!File.Exists(def.ArtifactPath))
        {
            MaybePromptDownloadModel(def.ArtifactPath);
            if (!File.Exists(def.ArtifactPath))
            { MessageBox.Show("The artifact is not downloaded yet. Download it first (step 1), then Test again.", "Runner Studio"); return; }
        }
        var bench = Path.Combine(root, "ninfer_bench.exe");
        if (!File.Exists(bench))
        {
            _studioResultTxt.Text = $"ninfer_bench.exe not found in {root}.\r\nUpdate NInfer (Settings -> Download NInfer) to get the benchmark tool.";
            Log($"Test skipped: {bench} missing.");
            return;
        }

        // Map Studio settings to ninfer_bench flags; only pass values the bench supports.
        var args = new List<string> { "--weights", $"\"{def.ArtifactPath}\"", "-pg", "'512,128'", "-r", "1", "--warmup", "0" };
        if (def.Context > 0) args.Add($"--max-ctx {def.Context}");
        if (def.PrefillChunk > 0) args.Add($"--prefill-chunk {def.PrefillChunk}");
        if (new[] { "bf16", "int8", "fp8", "nvfp4", "k8v4", "k8i4" }.Contains(def.KvDtype, StringComparer.OrdinalIgnoreCase))
            args.Add($"--kv-dtype {def.KvDtype}");
        if (new[] { "mtp", "dflash", "dflash2" }.Contains(def.Spec, StringComparer.OrdinalIgnoreCase) && def.DraftTokens > 0)
            args.Add($"--spec {def.Spec} --draft-tokens {def.DraftTokens} --lm-head-draft");
        else if (!string.IsNullOrWhiteSpace(def.Spec) && !string.Equals(def.Spec, "none", StringComparison.OrdinalIgnoreCase))
            args.Add("--spec none");
        if (def.Concurrency is > 0 and <= 8) args.Add($"--concurrency {def.Concurrency}");

        _testingRunner = true;
        _studioResultTxt.Text = $"Testing '{def.Name}' with ninfer_bench (pp512 + tg128, 1 repetition)...\r\nCommand: ninfer_bench.exe {string.Join(" ", args)}\r\n\r\n";
        Log($"Testing '{def.Name}' via ninfer_bench ...");
        var sw = Stopwatch.StartNew();
        Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = bench,
                    Arguments = string.Join(" ", args),
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var p = Process.Start(psi);
                p!.OutputDataReceived += (_, e) => { if (e.Data != null) AppendStudioResult(e.Data); };
                p.ErrorDataReceived += (_, e) => { if (e.Data != null) AppendStudioResult(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(600000)) { try { p.Kill(entireProcessTree: true); } catch { } AppendStudioResult("\n[test timed out after 10 min]"); }
                else
                {
                    AppendStudioResult($"\n--- finished in {sw.Elapsed:hh\\:mm\\:ss} (exit code {p.ExitCode}) ---");
                    Log($"Test '{def.Name}' finished in {sw.Elapsed:hh\\:mm\\:ss} (exit code {p.ExitCode}).");
                }
            }
            catch (Exception ex)
            {
                AppendStudioResult($"Test failed: {ex.Message}");
                Log($"Test '{def.Name}' failed: {ex.Message}");
            }
            finally { _testingRunner = false; }
        });
    }

    private void CreateShortcut(string batPath)
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var name = Path.GetFileNameWithoutExtension(batPath) + ".lnk";
            var link = Path.Combine(desktop, name);
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new Exception("WScript.Shell unavailable");
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(link);
            sc.TargetPath = batPath;
            sc.WorkingDirectory = Path.GetDirectoryName(batPath);
            sc.IconLocation = Application.ExecutablePath + ",0"; // same icon as the app
            sc.Save();
            Log($"Desktop shortcut created: {link}");
        }
        catch (Exception ex) { Log($"Shortcut creation failed: {ex.Message}"); }
    }
}
