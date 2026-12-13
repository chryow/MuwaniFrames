using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using MuwaniFrames.Controls;
using MuwaniFrames.Core.Engine;

namespace MuwaniFrames;

public sealed class MainForm : Form
{
    private readonly AppLogger _logger;
    private readonly VideoPipelineEngine _engine;
    private readonly TimelineEditorState _timelineState = new();

    private ToolEnvironmentStatus? _env;
    private VideoProbeInfo? _probe;
    private string? _lastOutputPath;
    private string? _customOutputDirectory;
    private Image? _previewImage;
    private bool _multiCutCopyNoticeActive;

    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _setupCts;
    private CancellationTokenSource? _thumbCts;
    private readonly System.Windows.Forms.Timer _thumbDebounceTimer;
    private TimeSpan _pendingThumbPosition;

    // Header & Setup Strip
    private readonly Panel _mastheadPanel;
    private readonly Panel _hardwareBadgePanel;
    private readonly Panel _setupStripPanel;
    private readonly Label _setupStatusLabel;
    private readonly InkButton _openToolsBtn;
    private readonly InkButton _autoSetupBtn;
    private readonly InkButton _recheckBtn;

    // Workspace & Sections
    private readonly Panel _workspacePanel;
    private readonly Panel _clipSection;
    private readonly Panel _controlsGrid;
    private readonly Panel _renderSection;
    private readonly Panel _outputDirPanel;
    private readonly Panel _receiptPanel;
    private readonly Panel _footerPanel;
    private readonly Label _footerRightLabel;

    // Drop Zone + Preview + DaVinci Razor Timeline + Editor Toolbar
    private readonly Panel _previewBox;
    private readonly Label _clipTitleLabel;
    private readonly Label _clipMetaLabel;
    private readonly Label _pipelineNoticeLabel;
    private readonly Label _shortcutHintLabel;
    private readonly InkButton _loadClipBtn;
    private readonly InkRazorTimeline _razorTimeline;
    private readonly Label _playheadBadgeLabel;
    private readonly InkButton _splitBtn;
    private readonly InkButton _toggleCutBtn;
    private readonly InkButton _nudgeBackBtn;
    private readonly InkButton _nudgeFwdBtn;
    private readonly InkButton _undoBtn;
    private readonly InkButton _resetCutsBtn;
    private readonly Label _keptLedgerLabel;

    // Left Column: Fluidity Engine
    private readonly Label _leftHeader;
    private readonly Label _modeCaption;
    private readonly InkOptionGroup _fluidityModeGroup;
    private readonly Label _curveCaption;
    private readonly InkOptionGroup _weightCurveGroup;
    private readonly Label _blurCaption;
    private readonly InkSlider _blurIntensitySlider;
    private readonly Label _fpsCaption;
    private readonly InkOptionGroup _outputFpsGroup;

    // Right Column: Output Quality
    private readonly Label _rightHeader;
    private readonly Label _presetCaption;
    private readonly InkOptionGroup _qualityPresetGroup;
    private readonly Label _codecCaption;
    private readonly InkOptionGroup _codecGroup;
    private readonly InkCheckBox _upscale1440Check;
    private readonly Label _estimateLabel;

    // Output Folder, Render Progress & Receipt Ledger
    private readonly Label _outputDirLabel;
    private readonly InkButton _chooseOutputDirBtn;
    private readonly InkButton _resetOutputDirBtn;
    private readonly InkButton _renderBtn;
    private readonly InkButton _cancelBtn;
    private readonly InkProgressBar _progressBar;
    private readonly Label _receiptLabel;
    private readonly InkButton _openFolderBtn;

    private static readonly string[] SupportedExtensions = { ".mp4", ".mkv", ".mov" };

    public MainForm(AppLogger logger)
    {
        _logger = logger;
        _engine = new VideoPipelineEngine(logger);
        _customOutputDirectory = UserSettingsStore.LoadOutputDirectory();

        _thumbDebounceTimer = new System.Windows.Forms.Timer { Interval = 100 };
        _thumbDebounceTimer.Tick += async (_, _) =>
        {
            _thumbDebounceTimer.Stop();
            await LoadThumbnailFrameAsync(_pendingThumbPosition);
        };

        SuspendLayout();

        const int InitialClientW = 796;
        const int InitialClientH = 696;

        Text = "MuwaniFrames — Editorial GPU Frame-Blend & Multi-Cut Master Utility";
        ClientSize = new Size(InitialClientW, InitialClientH);
        MinimumSize = new Size(796, 718);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Paper;
        ForeColor = Theme.Ink;
        Font = Theme.MonoRegular;
        DoubleBuffered = true;
        AllowDrop = true;
        KeyPreview = true;

        DragEnter += OnFormDragEnter;
        DragDrop += OnFormDragDrop;

        // 1. MASTHEAD (#EFECE6, 1px #1A1A1A bottom rule)
        _mastheadPanel = CreateBufferedPanel(Theme.Surface, InitialClientW, 52);
        _mastheadPanel.Dock = DockStyle.Top;
        _mastheadPanel.Paint += (_, e) =>
        {
            Theme.DrawHorizontalRule(e.Graphics, 0, _mastheadPanel.Width, _mastheadPanel.Height - 1, Theme.Ink);
        };

        var titleLbl = new Label
        {
            Text = "MUWANIFRAMES",
            Font = Theme.MastheadTitleFont,
            ForeColor = Theme.Ink,
            BackColor = Theme.Surface,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(16, 6)
        };
        var subtitleLbl = new Label
        {
            Text = "GPU FRAME-BLEND & MASTER UTILITY",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Surface,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(17, 30)
        };

        _hardwareBadgePanel = CreateBufferedPanel(Theme.Surface, 330, 26);
        _hardwareBadgePanel.Cursor = Cursors.Hand;
        _hardwareBadgePanel.Paint += OnPaintHardwareBadge;

        _mastheadPanel.Controls.Add(titleLbl);
        _mastheadPanel.Controls.Add(subtitleLbl);
        _mastheadPanel.Controls.Add(_hardwareBadgePanel);

        // 2. DEPENDENCY CHECK & GUIDED SETUP STRIP
        _setupStripPanel = CreateBufferedPanel(Theme.Surface, InitialClientW, 36);
        _setupStripPanel.Dock = DockStyle.Top;
        _setupStripPanel.Visible = false;
        _hardwareBadgePanel.Click += (_, _) =>
        {
            _setupStripPanel.Visible = !_setupStripPanel.Visible;
            LayoutAll();
        };
        _setupStripPanel.Paint += (_, e) =>
        {
            Theme.DrawHorizontalRule(e.Graphics, 0, _setupStripPanel.Width, _setupStripPanel.Height - 1, Theme.Rule);
        };

        _setupStatusLabel = new Label
        {
            Text = "CHECKING PORTABLE TOOLS...",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Ink,
            BackColor = Theme.Surface,
            UseMnemonic = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft
        };

        _openToolsBtn = new InkButton
        {
            Text = "OPEN TOOLS/",
            Font = Theme.MonoSmall,
            Size = new Size(94, 24),
            Variant = InkButtonVariant.Secondary
        };
        _openToolsBtn.Click += OnOpenToolsFolder;

        _autoSetupBtn = new InkButton
        {
            Text = "AUTO-SETUP",
            Font = Theme.MonoSmall,
            Size = new Size(106, 24),
            Variant = InkButtonVariant.Primary
        };
        _autoSetupBtn.Click += OnAutoSetupTools;

        _recheckBtn = new InkButton
        {
            Text = "RE-CHECK",
            Font = Theme.MonoSmall,
            Size = new Size(80, 24),
            Variant = InkButtonVariant.Secondary
        };
        _recheckBtn.Click += async (_, _) => await RefreshToolEnvironmentAsync();

        _setupStripPanel.Controls.Add(_setupStatusLabel);
        _setupStripPanel.Controls.Add(_openToolsBtn);
        _setupStripPanel.Controls.Add(_autoSetupBtn);
        _setupStripPanel.Controls.Add(_recheckBtn);

        // 3. FOOTER (#EFECE6, 1px #1A1A1A top rule)
        _footerPanel = CreateBufferedPanel(Theme.Surface, InitialClientW, 28);
        _footerPanel.Dock = DockStyle.Bottom;
        _footerPanel.Paint += (_, e) =>
        {
            Theme.DrawHorizontalRule(e.Graphics, 0, _footerPanel.Width, 0, Theme.Ink);
        };

        var footerLeft = new Label
        {
            Text = "LOCAL GPU PIPELINE — ZERO CLOUD UPLOADS",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Surface,
            AutoSize = true,
            UseMnemonic = false,
            Location = new Point(16, 7)
        };
        _footerRightLabel = new Label
        {
            Text = "v1.2 // chryow",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Ink,
            BackColor = Theme.Surface,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleRight,
            Size = new Size(140, 16)
        };
        _footerPanel.Controls.Add(footerLeft);
        _footerPanel.Controls.Add(_footerRightLabel);

        // 4. MAIN WORKSPACE CONTAINER
        _workspacePanel = CreateBufferedPanel(Theme.Paper, InitialClientW, InitialClientH - 80);
        _workspacePanel.Dock = DockStyle.Fill;

        // --- SECTION A: DROP ZONE + LIVE FRAME PREVIEW + DAVINCI RAZOR TIMELINE ---
        _clipSection = CreateBufferedPanel(Theme.Paper, InitialClientW - 32, 164);
        _clipSection.Paint += (_, e) =>
        {
            Theme.DrawHorizontalRule(e.Graphics, 0, _clipSection.Width, _clipSection.Height - 1, Theme.Rule);
        };

        _previewBox = CreateBufferedPanel(Theme.Surface, 150, 84);
        _previewBox.Location = new Point(0, 0);
        _previewBox.Cursor = Cursors.Hand;
        _previewBox.Paint += OnPaintPreviewBox;
        _previewBox.Click += (_, _) => PromptLoadClip();

        _clipTitleLabel = new Label
        {
            Text = "NO CLIP LOADED",
            Font = Theme.MonoMediumBold,
            ForeColor = Theme.Ink,
            BackColor = Theme.Paper,
            UseMnemonic = false,
            AutoEllipsis = true
        };

        _loadClipBtn = new InkButton
        {
            Text = "LOAD CLIP",
            Size = new Size(96, 24),
            Variant = InkButtonVariant.Secondary
        };
        _loadClipBtn.Click += (_, _) => PromptLoadClip();

        _clipMetaLabel = new Label
        {
            Text = "Drop .mp4, .mkv, or .mov clip anywhere — or click LOAD CLIP.",
            Font = Theme.MonoRegular,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Paper,
            UseMnemonic = false,
            AutoEllipsis = true
        };

        _pipelineNoticeLabel = new Label
        {
            Text = "SEGMENT-ISOLATED RIFE + TMIX · ZERO CROSS-CUT MORPHS",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Paper,
            UseMnemonic = false,
            AutoEllipsis = true
        };

        _shortcutHintLabel = new Label
        {
            Text = "KEYS: [B/S] SPLIT  [DEL] CUT/KEEP  [◄/►] ±1F  [SHIFT+◄/►] ±0.5S  [CTRL+Z] UNDO",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Paper,
            UseMnemonic = false,
            AutoEllipsis = true
        };

        _razorTimeline = new InkRazorTimeline
        {
            State = _timelineState,
            Height = 44
        };
        _razorTimeline.StateChanged += (_, _) => OnTimelineStateChanged();
        _razorTimeline.ScrubPreviewRequested += (_, pos) => RequestDebouncedThumbnail(pos);

        // Compact Editorial E-Ink Razor Toolbar directly beneath the timeline
        _playheadBadgeLabel = new Label
        {
            Text = "PLAYHEAD 00:00.00",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Ink,
            BackColor = Theme.Surface,
            BorderStyle = BorderStyle.FixedSingle,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(128, 22)
        };

        _splitBtn = new InkButton
        {
            Text = "SPLIT (B)",
            Font = Theme.MonoSmall,
            Size = new Size(72, 22),
            Variant = InkButtonVariant.Primary
        };
        _splitBtn.Click += (_, _) => PerformBladeSplit();

        _toggleCutBtn = new InkButton
        {
            Text = "CUT/KEEP (DEL)",
            Font = Theme.MonoSmall,
            Size = new Size(106, 22),
            Variant = InkButtonVariant.Secondary
        };
        _toggleCutBtn.Click += (_, _) => PerformToggleCut();

        _nudgeBackBtn = new InkButton
        {
            Text = "◄ -1F",
            Font = Theme.MonoSmall,
            Size = new Size(50, 22),
            Variant = InkButtonVariant.Secondary
        };
        _nudgeBackBtn.Click += (_, _) => PerformFrameNudge(-1);

        _nudgeFwdBtn = new InkButton
        {
            Text = "+1F ►",
            Font = Theme.MonoSmall,
            Size = new Size(50, 22),
            Variant = InkButtonVariant.Secondary
        };
        _nudgeFwdBtn.Click += (_, _) => PerformFrameNudge(1);

        _undoBtn = new InkButton
        {
            Text = "UNDO",
            Font = Theme.MonoSmall,
            Size = new Size(48, 22),
            Variant = InkButtonVariant.Secondary
        };
        _undoBtn.Click += (_, _) => PerformUndo();

        _resetCutsBtn = new InkButton
        {
            Text = "RESET",
            Font = Theme.MonoSmall,
            Size = new Size(50, 22),
            Variant = InkButtonVariant.Secondary
        };
        _resetCutsBtn.Click += (_, _) => PerformResetCuts();

        _keptLedgerLabel = new Label
        {
            Text = "KEPT 00:00.0 / 00:00.0 · 0 CLIPS",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Ink,
            BackColor = Theme.Paper,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleRight,
            AutoEllipsis = true
        };

        _clipSection.Controls.AddRange(new Control[]
        {
            _previewBox, _clipTitleLabel, _loadClipBtn, _clipMetaLabel, _pipelineNoticeLabel, _shortcutHintLabel,
            _razorTimeline, _playheadBadgeLabel, _splitBtn, _toggleCutBtn, _nudgeBackBtn, _nudgeFwdBtn,
            _undoBtn, _resetCutsBtn, _keptLedgerLabel
        });

        // --- SECTION B: 2-COLUMN CONTROLS GRID (1px #D4D0C8 center divider) ---
        _controlsGrid = CreateBufferedPanel(Theme.Paper, InitialClientW - 32, 248);
        _controlsGrid.Paint += (_, e) =>
        {
            int midX = _controlsGrid.Width / 2;
            Theme.DrawVerticalRule(e.Graphics, midX, 2, _controlsGrid.Height - 6, Theme.Rule);
            Theme.DrawHorizontalRule(e.Graphics, 0, _controlsGrid.Width, _controlsGrid.Height - 1, Theme.Rule);
        };

        // LEFT COLUMN: FLUIDITY ENGINE
        _leftHeader = new Label
        {
            Text = "FLUIDITY ENGINE",
            Font = Theme.SectionHeaderFont,
            ForeColor = Theme.Ink,
            BackColor = Theme.Paper,
            AutoSize = true,
            UseMnemonic = false
        };

        _modeCaption = CreateCaption("INTERPOLATION MODE");
        _fluidityModeGroup = new InkOptionGroup { Vertical = true, Height = 92 };
        _fluidityModeGroup.SetItems(
            "480FPS BLEND (8X)",
            "240FPS BLEND (4X)",
            "DIRECT BLEND",
            "NO INTERPOLATION");
        _fluidityModeGroup.SelectedIndexChanged += (_, _) =>
        {
            UpdateControlAvailability();
            UpdateDynamicEstimates();
        };

        _curveCaption = CreateCaption("WEIGHT CURVE");
        _weightCurveGroup = new InkOptionGroup { Vertical = false, Height = 24 };
        _weightCurveGroup.SetItems("VEGAS", "GAUSSIAN", "EQUAL");
        _weightCurveGroup.SelectedIndexChanged += (_, _) => UpdateDynamicEstimates();

        _blurCaption = CreateCaption("BLUR INTENSITY (0.50 – 1.50)");
        _blurIntensitySlider = new InkSlider
        {
            Minimum = 0.5,
            Maximum = 1.5,
            Step = 0.05,
            Value = 1.0,
            Height = 24
        };
        _blurIntensitySlider.ValueChanged += (_, _) => UpdateDynamicEstimates();

        _fpsCaption = CreateCaption("OUTPUT FPS");
        _outputFpsGroup = new InkOptionGroup { Vertical = false, Height = 24 };
        _outputFpsGroup.SetItems("60", "120");
        _outputFpsGroup.SelectedIndexChanged += (_, _) => UpdateDynamicEstimates();

        _controlsGrid.Controls.AddRange(new Control[]
        {
            _leftHeader, _modeCaption, _fluidityModeGroup,
            _curveCaption, _weightCurveGroup,
            _blurCaption, _blurIntensitySlider,
            _fpsCaption, _outputFpsGroup
        });

        // RIGHT COLUMN: OUTPUT QUALITY
        _rightHeader = new Label
        {
            Text = "OUTPUT QUALITY",
            Font = Theme.SectionHeaderFont,
            ForeColor = Theme.Ink,
            BackColor = Theme.Paper,
            AutoSize = true,
            UseMnemonic = false
        };

        _presetCaption = CreateCaption("EXPORT PROFILE");
        _qualityPresetGroup = new InkOptionGroup { Vertical = true, Height = 115 };
        _qualityPresetGroup.SetItems(
            "VISUALLY LOSSLESS CQ14",
            "TRUE LOSSLESS",
            "DISCORD 9.5 MB",
            "SHARE 25 MB",
            "INSTANT COPY");
        _qualityPresetGroup.SelectedIndexChanged += (_, _) =>
        {
            EnforceMultiCutInstantCopyGuardrail();
            UpdateControlAvailability();
            UpdateDynamicEstimates();
        };

        _codecCaption = CreateCaption("CODEC");
        _codecGroup = new InkOptionGroup { Vertical = false, Height = 24 };
        _codecGroup.SetItems("H.264", "HEVC");
        _codecGroup.SelectedIndexChanged += (_, _) => UpdateDynamicEstimates();

        _upscale1440Check = new InkCheckBox
        {
            Text = "1440p UPSCALE (YT VP9)",
            Height = 22
        };
        _upscale1440Check.CheckedChanged += (_, _) => UpdateDynamicEstimates();

        _estimateLabel = new Label
        {
            Text = "PROFILE: CQ14 · YUV420P · FASTSTART",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Paper,
            UseMnemonic = false,
            AutoEllipsis = true
        };

        _controlsGrid.Controls.AddRange(new Control[]
        {
            _rightHeader, _presetCaption, _qualityPresetGroup,
            _codecCaption, _codecGroup, _upscale1440Check, _estimateLabel
        });

        // --- SECTION C: OUTPUT FOLDER, RENDER PROGRESS & RECEIPT LEDGER ---
        _renderSection = CreateBufferedPanel(Theme.Paper, InitialClientW - 32, 114);

        _outputDirPanel = CreateBufferedPanel(Theme.Surface, InitialClientW - 32, 28);
        _outputDirPanel.Paint += (_, e) =>
        {
            Theme.DrawSharpBorder(e.Graphics, _outputDirPanel.ClientRectangle, Theme.Rule);
        };

        _outputDirLabel = new Label
        {
            Text = "OUTPUT: SAME AS SOURCE CLIP (DEFAULT)",
            Font = Theme.MonoSmall,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Surface,
            UseMnemonic = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft
        };

        _chooseOutputDirBtn = new InkButton
        {
            Text = "OUTPUT FOLDER",
            Font = Theme.MonoSmall,
            Variant = InkButtonVariant.Secondary,
            Size = new Size(108, 20)
        };
        _chooseOutputDirBtn.Click += OnChooseOutputFolder;

        _resetOutputDirBtn = new InkButton
        {
            Text = "DEFAULT",
            Font = Theme.MonoSmall,
            Variant = InkButtonVariant.Secondary,
            Size = new Size(64, 20),
            Enabled = false
        };
        _resetOutputDirBtn.Click += OnResetOutputFolder;

        _outputDirPanel.Controls.Add(_outputDirLabel);
        _outputDirPanel.Controls.Add(_chooseOutputDirBtn);
        _outputDirPanel.Controls.Add(_resetOutputDirBtn);

        _renderBtn = new InkButton
        {
            Text = "RENDER CLIP",
            Variant = InkButtonVariant.Primary,
            Location = new Point(0, 36),
            Size = new Size(134, 30)
        };
        _renderBtn.Click += OnRenderClicked;

        _cancelBtn = new InkButton
        {
            Text = "CANCEL",
            Variant = InkButtonVariant.Stamp,
            Location = new Point(142, 36),
            Size = new Size(80, 30),
            Enabled = false
        };
        _cancelBtn.Click += OnCancelClicked;

        _progressBar = new InkProgressBar
        {
            Height = 30
        };

        _receiptPanel = CreateBufferedPanel(Theme.Surface, InitialClientW - 32, 36);
        _receiptPanel.Paint += (_, e) =>
        {
            Theme.DrawSharpBorder(e.Graphics, _receiptPanel.ClientRectangle, Theme.Rule);
        };

        _receiptLabel = new Label
        {
            Text = "RECEIPT LEDGER — LOAD A CLIP AND CLICK RENDER CLIP",
            Font = Theme.MonoRegular,
            ForeColor = Theme.Graphite,
            BackColor = Theme.Surface,
            UseMnemonic = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft
        };

        _openFolderBtn = new InkButton
        {
            Text = "OPEN FOLDER",
            Font = Theme.MonoSmall,
            Variant = InkButtonVariant.Secondary,
            Size = new Size(106, 24),
            Enabled = false
        };
        _openFolderBtn.Click += OnOpenOutputFolder;

        _receiptPanel.Controls.Add(_receiptLabel);
        _receiptPanel.Controls.Add(_openFolderBtn);

        _renderSection.Controls.AddRange(new Control[]
        {
            _outputDirPanel, _renderBtn, _cancelBtn, _progressBar, _receiptPanel
        });

        _workspacePanel.Controls.Add(_clipSection);
        _workspacePanel.Controls.Add(_controlsGrid);
        _workspacePanel.Controls.Add(_renderSection);

        Controls.Add(_workspacePanel);
        Controls.Add(_setupStripPanel);
        Controls.Add(_mastheadPanel);
        Controls.Add(_footerPanel);

        ResumeLayout(false);

        // Deterministic responsive layout — eliminates all WinForms Dock+Anchor right-edge drift at any DPI/size
        Resize += (_, _) => LayoutAll();
        _mastheadPanel.Resize += (_, _) => LayoutMasthead();
        _setupStripPanel.Resize += (_, _) => LayoutSetupStrip();
        _footerPanel.Resize += (_, _) => LayoutFooter();
        _workspacePanel.Resize += (_, _) => LayoutWorkspace();

        LayoutAll();
        UpdateOutputDirectoryUI();
        UpdateTimelineToolbarUI();
        UpdateControlAvailability();
        UpdateDynamicEstimates();

        Shown += async (_, _) =>
        {
            LayoutAll();
            await RefreshToolEnvironmentAsync();
        };
        FormClosing += (_, _) => CleanupOnClose();
    }

    private int S(int px) => (int)Math.Round(px * (DeviceDpi / 96f));

    private void LayoutAll()
    {
        LayoutMasthead();
        LayoutSetupStrip();
        LayoutFooter();
        LayoutWorkspace();
    }

    private void LayoutMasthead()
    {
        _mastheadPanel.Height = S(52);
        int w = _mastheadPanel.ClientSize.Width;
        int pad = S(16);
        int badgeH = S(26);
        int badgeW = Math.Clamp(w - S(310), S(260), S(360));
        _hardwareBadgePanel.SetBounds(w - pad - badgeW, (_mastheadPanel.ClientSize.Height - badgeH) / 2, badgeW, badgeH);
        _hardwareBadgePanel.Invalidate();
    }

    private void LayoutSetupStrip()
    {
        _setupStripPanel.Height = S(36);
        int w = _setupStripPanel.ClientSize.Width;
        int h = _setupStripPanel.ClientSize.Height;
        int pad = S(16);
        int gap = S(6);
        int btnH = S(24);
        int btnY = (h - btnH) / 2;

        _openToolsBtn.Size = new Size(S(94), btnH);
        _autoSetupBtn.Size = new Size(S(106), btnH);
        _recheckBtn.Size = new Size(S(80), btnH);

        int recheckX = w - pad - _recheckBtn.Width;
        int autoX = recheckX - gap - _autoSetupBtn.Width;
        int openX = autoX - gap - _openToolsBtn.Width;

        _recheckBtn.Location = new Point(recheckX, btnY);
        _autoSetupBtn.Location = new Point(autoX, btnY);
        _openToolsBtn.Location = new Point(openX, btnY);
        _setupStatusLabel.SetBounds(pad, 0, Math.Max(S(100), openX - pad - S(10)), h - 1);
    }

    private void LayoutFooter()
    {
        _footerPanel.Height = S(28);
        int w = _footerPanel.ClientSize.Width;
        _footerRightLabel.SetBounds(w - S(16) - S(140), S(6), S(140), S(16));
    }

    private void LayoutWorkspace()
    {
        int wsW = _workspacePanel.ClientSize.Width;
        int pad = S(16);
        int contentW = Math.Max(S(400), wsW - pad * 2);

        // Section A: Clip preview + DaVinci Razor Timeline + Toolbar
        int clipSecH = S(164);
        _clipSection.SetBounds(pad, S(10), contentW, clipSecH);
        _previewBox.SetBounds(0, 0, S(150), S(84));

        int infoX = S(162);
        _loadClipBtn.Size = new Size(S(96), S(24));
        int loadX = contentW - _loadClipBtn.Width;
        _loadClipBtn.Location = new Point(loadX, 0);
        _clipTitleLabel.SetBounds(infoX, 0, Math.Max(S(100), loadX - infoX - S(8)), S(20));
        _clipMetaLabel.SetBounds(infoX, S(23), Math.Max(S(100), loadX - infoX - S(8)), S(18));
        _pipelineNoticeLabel.SetBounds(infoX, S(44), Math.Max(S(100), contentW - infoX), S(16));
        _shortcutHintLabel.SetBounds(infoX, S(64), Math.Max(S(100), contentW - infoX), S(16));

        _razorTimeline.SetBounds(0, S(86), contentW, S(44));

        int tbY = S(134);
        int tbH = S(22);
        int x = 0;
        int g = S(4);
        _playheadBadgeLabel.SetBounds(x, tbY, S(128), tbH); x += _playheadBadgeLabel.Width + g;
        _splitBtn.SetBounds(x, tbY, S(72), tbH); x += _splitBtn.Width + g;
        _toggleCutBtn.SetBounds(x, tbY, S(106), tbH); x += _toggleCutBtn.Width + g;
        _nudgeBackBtn.SetBounds(x, tbY, S(50), tbH); x += _nudgeBackBtn.Width + g;
        _nudgeFwdBtn.SetBounds(x, tbY, S(50), tbH); x += _nudgeFwdBtn.Width + g;
        _undoBtn.SetBounds(x, tbY, S(48), tbH); x += _undoBtn.Width + g;
        _resetCutsBtn.SetBounds(x, tbY, S(50), tbH); x += _resetCutsBtn.Width + S(6);
        _keptLedgerLabel.SetBounds(x, tbY + 1, Math.Max(S(80), contentW - x), S(20));

        // Section B: 2-Column Controls Grid (true 50/50 split around center 1px rule)
        int gridY = S(180);
        int gridH = S(248);
        _controlsGrid.SetBounds(pad, gridY, contentW, gridH);
        int midX = contentW / 2;
        int colGap = S(14);
        int leftW = Math.Max(S(200), midX - colGap);
        int rightX = midX + colGap;
        int rightW = Math.Max(S(200), contentW - rightX);

        _leftHeader.Location = new Point(0, 0);
        _modeCaption.Location = new Point(0, S(24));
        _fluidityModeGroup.SetBounds(0, S(40), leftW, S(92));
        _curveCaption.Location = new Point(0, S(138));
        _weightCurveGroup.SetBounds(0, S(154), leftW, S(24));
        _blurCaption.Location = new Point(0, S(184));
        int fpsW = S(128);
        int sliderW = Math.Max(S(120), leftW - fpsW - S(12));
        _blurIntensitySlider.SetBounds(0, S(198), sliderW, S(24));
        _fpsCaption.Location = new Point(sliderW + S(12), S(184));
        _outputFpsGroup.SetBounds(sliderW + S(12), S(199), fpsW, S(24));

        _rightHeader.Location = new Point(rightX, 0);
        _presetCaption.Location = new Point(rightX, S(24));
        _qualityPresetGroup.SetBounds(rightX, S(40), rightW, S(115));
        _codecCaption.Location = new Point(rightX, S(161));
        int codecW = Math.Min(S(146), rightW / 2 - S(6));
        _codecGroup.SetBounds(rightX, S(176), codecW, S(24));
        _upscale1440Check.SetBounds(rightX + codecW + S(10), S(177), Math.Max(S(120), rightW - codecW - S(10)), S(22));
        _estimateLabel.SetBounds(rightX, S(210), rightW, S(26));

        // Section C: Output Folder, Render Progress & Receipt Ledger
        int renderY = gridY + gridH + S(10);
        _renderSection.SetBounds(pad, renderY, contentW, S(114));

        int outDirH = S(28);
        _outputDirPanel.SetBounds(0, 0, contentW, outDirH);
        int outBtnH = S(20);
        int outBtnY = (outDirH - outBtnH) / 2;
        _resetOutputDirBtn.Size = new Size(S(64), outBtnH);
        _chooseOutputDirBtn.Size = new Size(S(108), outBtnH);
        int resetOutX = contentW - S(6) - _resetOutputDirBtn.Width;
        int chooseOutX = resetOutX - S(6) - _chooseOutputDirBtn.Width;
        _resetOutputDirBtn.Location = new Point(resetOutX, outBtnY);
        _chooseOutputDirBtn.Location = new Point(chooseOutX, outBtnY);
        _outputDirLabel.SetBounds(S(10), 1, Math.Max(S(100), chooseOutX - S(18)), outDirH - 2);

        int actionY = outDirH + S(8);
        int actionH = S(30);
        _renderBtn.SetBounds(0, actionY, S(134), actionH);
        _cancelBtn.SetBounds(_renderBtn.Right + S(8), actionY, S(80), actionH);
        int progX = _cancelBtn.Right + S(8);
        _progressBar.SetBounds(progX, actionY, Math.Max(S(120), contentW - progX), actionH);

        int receiptH = S(36);
        _receiptPanel.SetBounds(0, actionY + actionH + S(8), contentW, receiptH);
        _openFolderBtn.Size = new Size(S(106), S(24));
        int openFolderX = contentW - S(8) - _openFolderBtn.Width;
        _openFolderBtn.Location = new Point(openFolderX, (receiptH - _openFolderBtn.Height) / 2);
        _receiptLabel.SetBounds(S(10), 1, Math.Max(S(100), openFolderX - S(18)), receiptH - 2);

        _controlsGrid.Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ActiveControl is TextBoxBase || _renderCts is not null || !_timelineState.HasClip)
        {
            return base.ProcessCmdKey(ref msg, keyData);
        }

        switch (keyData)
        {
            case Keys.B:
            case Keys.S:
                PerformBladeSplit();
                return true;

            case Keys.Delete:
            case Keys.Back:
                PerformToggleCut();
                return true;

            case Keys.Left:
                PerformFrameNudge(-1);
                return true;

            case Keys.Right:
                PerformFrameNudge(1);
                return true;

            case Keys.Shift | Keys.Left:
                PerformSecondsNudge(-0.5);
                return true;

            case Keys.Shift | Keys.Right:
                PerformSecondsNudge(0.5);
                return true;

            case Keys.Control | Keys.Z:
                PerformUndo();
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void PerformBladeSplit()
    {
        if (!_timelineState.HasClip)
        {
            return;
        }

        if (_timelineState.SplitAtPlayhead())
        {
            _razorTimeline.Invalidate();
            OnTimelineStateChanged();
        }
    }

    private void PerformToggleCut()
    {
        if (!_timelineState.HasClip)
        {
            return;
        }

        if (_timelineState.DeleteSelectedSegment())
        {
            _razorTimeline.Invalidate();
            OnTimelineStateChanged();
        }
    }

    private void PerformFrameNudge(int frameDelta)
    {
        if (!_timelineState.HasClip)
        {
            return;
        }

        double fps = _probe is not null && _probe.FrameRate > 1.0 ? _probe.FrameRate : 60.0;
        PerformSecondsNudge(frameDelta / fps);
    }

    private void PerformSecondsNudge(double deltaSeconds)
    {
        if (!_timelineState.HasClip)
        {
            return;
        }

        _timelineState.NudgePlayhead(deltaSeconds);
        _razorTimeline.Invalidate();
        UpdateTimelineToolbarUI();
        RequestDebouncedThumbnail(TimeSpan.FromSeconds(_timelineState.PlayheadSeconds));
    }

    private void PerformUndo()
    {
        if (_timelineState.Undo())
        {
            _razorTimeline.Invalidate();
            OnTimelineStateChanged();
            RequestDebouncedThumbnail(TimeSpan.FromSeconds(_timelineState.PlayheadSeconds));
        }
    }

    private void PerformResetCuts()
    {
        if (!_timelineState.HasClip)
        {
            return;
        }

        _timelineState.ResetCuts();
        _razorTimeline.Invalidate();
        OnTimelineStateChanged();
    }

    private void OnTimelineStateChanged()
    {
        EnforceMultiCutInstantCopyGuardrail();
        UpdateTimelineToolbarUI();
        UpdateControlAvailability();
        UpdateDynamicEstimates();
    }

    private void EnforceMultiCutInstantCopyGuardrail()
    {
        bool isMultiCut = _timelineState.HasClip && _timelineState.KeptSegmentCount > 1;
        if (isMultiCut && SelectedQualityPreset == QualityPreset.InstantCopy)
        {
            _multiCutCopyNoticeActive = true;
            _qualityPresetGroup.SelectedIndex = 0; // Auto-select VISUALLY LOSSLESS CQ14
        }
        else if (!isMultiCut)
        {
            _multiCutCopyNoticeActive = false;
        }
    }

    private void UpdateTimelineToolbarUI()
    {
        bool hasClip = _timelineState.HasClip && _renderCts is null;
        _splitBtn.Enabled = hasClip;
        _toggleCutBtn.Enabled = hasClip && _timelineState.Segments.Count > 1;
        _nudgeBackBtn.Enabled = hasClip;
        _nudgeFwdBtn.Enabled = hasClip;
        _undoBtn.Enabled = hasClip && _timelineState.CanUndo;
        _resetCutsBtn.Enabled = hasClip && (_timelineState.Segments.Count > 1 || _timelineState.Segments.Any(s => !s.IsKept));

        _playheadBadgeLabel.Text = $"PLAYHEAD {VideoProbeInfo.FormatTimecodeCenti(TimeSpan.FromSeconds(_timelineState.PlayheadSeconds))}";

        if (_timelineState.HasClip)
        {
            string keptStr = VideoProbeInfo.FormatTimecodeShort(_timelineState.TotalKeptDuration);
            string totalStr = VideoProbeInfo.FormatTimecodeShort(TimeSpan.FromSeconds(_timelineState.ClipDurationSeconds));
            int count = _timelineState.KeptSegmentCount;
            string clipWord = count == 1 ? "CLIP" : "CLIPS";
            _keptLedgerLabel.Text = $"KEPT {keptStr} / {totalStr} · {count} {clipWord}";
            _keptLedgerLabel.ForeColor = count > 1 ? Theme.Stamp : Theme.Ink;
        }
        else
        {
            _keptLedgerLabel.Text = "KEPT 00:00.0 / 00:00.0 · 0 CLIPS";
            _keptLedgerLabel.ForeColor = Theme.Graphite;
        }
    }

    private static Panel CreateBufferedPanel(Color backColor, int width, int height) =>
        new DoubleBufferedPanel { BackColor = backColor, Size = new Size(width, height) };

    private static Label CreateCaption(string text) => new()
    {
        Text = text,
        Font = Theme.MonoSmall,
        ForeColor = Theme.Graphite,
        BackColor = Theme.Paper,
        AutoSize = true,
        UseMnemonic = false
    };

    private void OnPaintHardwareBadge(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);

        string text = _env?.FormatHardwareBadge() ?? "[ ● SCANNING GPU & TOOLS... ]";
        bool ready = _env is not null && _env.IsFfmpegReady && _env.IsRifeArbitraryFpsReady;

        var rect = _hardwareBadgePanel.ClientRectangle;
        Theme.DrawSharpBorder(g, rect, ready ? Theme.Ink : Theme.Stamp);

        int dotIdx = text.IndexOf('●');
        if (dotIdx >= 0)
        {
            string before = text[..dotIdx];
            string after = text[(dotIdx + 1)..];
            var fullSize = TextRenderer.MeasureText(g, text, Theme.MonoBold);
            int startX = Math.Max(6, (rect.Width - fullSize.Width) / 2);

            var rBefore = new Rectangle(startX, 0, rect.Width - startX, rect.Height);
            TextRenderer.DrawText(g, before, Theme.MonoBold, rBefore, Theme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            int wBefore = TextRenderer.MeasureText(g, before, Theme.MonoBold, Size.Empty, TextFormatFlags.NoPadding).Width;

            var rDot = new Rectangle(startX + wBefore, 0, 14, rect.Height);
            TextRenderer.DrawText(g, "●", Theme.MonoBold, rDot, Theme.Stamp, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            int wDot = TextRenderer.MeasureText(g, "●", Theme.MonoBold, Size.Empty, TextFormatFlags.NoPadding).Width;

            var rAfter = new Rectangle(startX + wBefore + wDot, 0, rect.Width - (startX + wBefore + wDot), rect.Height);
            TextRenderer.DrawText(g, after, Theme.MonoBold, rAfter, Theme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        else
        {
            TextRenderer.DrawText(g, text, Theme.MonoBold, rect, Theme.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private void OnPaintPreviewBox(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);

        if (_previewImage is not null)
        {
            double imgRatio = _previewImage.Width / (double)Math.Max(1, _previewImage.Height);
            double boxRatio = _previewBox.Width / (double)Math.Max(1, _previewBox.Height);
            int drawW, drawH;
            if (imgRatio > boxRatio)
            {
                drawW = _previewBox.Width - 2;
                drawH = Math.Max(1, (int)Math.Round(drawW / imgRatio));
            }
            else
            {
                drawH = _previewBox.Height - 2;
                drawW = Math.Max(1, (int)Math.Round(drawH * imgRatio));
            }
            int x = (_previewBox.Width - drawW) / 2;
            int y = (_previewBox.Height - drawH) / 2;
            g.DrawImage(_previewImage, x, y, drawW, drawH);
        }
        else
        {
            TextRenderer.DrawText(
                g,
                "DROP CLIP\n.MP4 · .MKV · .MOV",
                Theme.MonoSmall,
                _previewBox.ClientRectangle,
                Theme.Graphite,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        Theme.DrawSharpBorder(g, _previewBox.ClientRectangle, _probe is not null ? Theme.Ink : Theme.Rule);
    }

    private async Task RefreshToolEnvironmentAsync()
    {
        try
        {
            _env = await ToolLocator.InspectEnvironmentAsync();
            _hardwareBadgePanel.Invalidate();

            string ffmpegState = _env.IsFfmpegReady ? "[ READY ]" : "[ MISSING ]";
            string rifeState = _env.IsRifeArbitraryFpsReady
                ? $"[ READY · {_env.RifeModelName} ]"
                : _env.IsRifeReady
                    ? $"[ LEGACY 2X ONLY · {_env.RifeModelName} ]"
                    : "[ MISSING ]";
            _setupStatusLabel.Text = $"FFMPEG {ffmpegState}  ·  RIFE {rifeState}";
            _setupStatusLabel.ForeColor = (_env.IsFfmpegReady && _env.IsRifeArbitraryFpsReady) ? Theme.Ink : Theme.Stamp;

            bool needsSetup = !_env.IsFfmpegReady || !_env.IsRifeArbitraryFpsReady;
            _setupStripPanel.Visible = needsSetup;
            _autoSetupBtn.Enabled = needsSetup;
            _autoSetupBtn.Text = (!_env.IsFfmpegReady || !_env.IsRifeReady)
                ? "AUTO-SETUP"
                : _env.IsRifeV4Model ? "ALL READY" : "GET RIFE-V4+";

            LayoutAll();
            UpdateDynamicEstimates();
            _logger.Info($"Environment scanned: FFMPEG={ffmpegState}, RIFE={rifeState}, Encoders=[{string.Join(", ", _env.AvailableEncoders)}]");
        }
        catch (Exception ex)
        {
            _logger.Error("Tool environment scan failed.", ex);
            _setupStatusLabel.Text = $"TOOL SCAN ERROR: {ex.Message}";
            _setupStripPanel.Visible = true;
            LayoutAll();
        }
    }

    private void OnOpenToolsFolder(object? sender, EventArgs e)
    {
        string toolsDir = Path.GetFullPath(_env?.ToolsDirectory ?? ToolLocator.GetDefaultToolsDirectory());
        Directory.CreateDirectory(toolsDir);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = false
            };
            psi.ArgumentList.Add(toolsDir);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                DependencyDownloader.GetManualSetupInstructions(toolsDir) + $"\n\n({ex.Message})",
                "MuwaniFrames — Tools Folder",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private async void OnAutoSetupTools(object? sender, EventArgs e)
    {
        await RunAutoSetupAsync();
    }

    private async Task RunAutoSetupAsync()
    {
        if (_setupCts is not null || _renderCts is not null ||
            _env is null || (_env.IsFfmpegReady && _env.IsRifeArbitraryFpsReady))
        {
            return;
        }

        _setupCts = new CancellationTokenSource();
        _autoSetupBtn.Enabled = false;
        _recheckBtn.Enabled = false;
        _renderBtn.Enabled = false;
        _cancelBtn.Enabled = true;

        var progress = new Progress<string>(status =>
        {
            _setupStatusLabel.Text = status;
            _progressBar.IsActive = true;
            _progressBar.StatusText = status;
        });

        try
        {
            await DependencyDownloader.InstallMissingToolsAsync(_env, progress, _logger, _setupCts.Token);
            _progressBar.ResetIdle("PORTABLE TOOLS INSTALLED — READY");
            await RefreshToolEnvironmentAsync();
        }
        catch (OperationCanceledException)
        {
            _setupStatusLabel.Text = "AUTO-SETUP CANCELED.";
            _progressBar.ResetIdle("SETUP CANCELED");
        }
        catch (Exception ex)
        {
            _logger.Error("Auto-setup failed.", ex);
            _setupStatusLabel.Text = "AUTO-SETUP FAILED — USE OPEN TOOLS/ FOR MANUAL INSTALL";
            _progressBar.ResetIdle("SETUP ERROR — SEE LOG");
            MessageBox.Show(
                $"Automated tool download failed:\n{ex.Message}\n\n" +
                DependencyDownloader.GetManualSetupInstructions(_env.ToolsDirectory),
                "MuwaniFrames — Guided Setup",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        finally
        {
            _setupCts?.Dispose();
            _setupCts = null;
            _recheckBtn.Enabled = true;
            _renderBtn.Enabled = true;
            _cancelBtn.Enabled = false;
            if (_env is not null)
            {
                _autoSetupBtn.Enabled = !_env.IsFfmpegReady || !_env.IsRifeArbitraryFpsReady;
            }
        }
    }

    private void OnFormDragEnter(object? sender, DragEventArgs e)
    {
        if (_renderCts is null && _setupCts is null &&
            e.Data?.GetDataPresent(DataFormats.FileDrop) == true &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0 &&
            IsSupportedClip(files[0]))
        {
            e.Effect = DragDropEffects.Copy;
        }
        else
        {
            e.Effect = DragDropEffects.None;
        }
    }

    private async void OnFormDragDrop(object? sender, DragEventArgs e)
    {
        if (_renderCts is not null || _setupCts is not null)
        {
            return;
        }

        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 && IsSupportedClip(files[0]))
        {
            await LoadClipAsync(files[0]);
        }
    }

    private static bool IsSupportedClip(string path)
    {
        string ext = Path.GetExtension(path);
        return SupportedExtensions.Any(s => s.Equals(ext, StringComparison.OrdinalIgnoreCase));
    }

    private async void PromptLoadClip()
    {
        if (_renderCts is not null || _setupCts is not null)
        {
            return;
        }

        using var ofd = new OpenFileDialog
        {
            Title = "Select Video Clip",
            Filter = "Video Clips (*.mp4;*.mkv;*.mov)|*.mp4;*.mkv;*.mov|All Files (*.*)|*.*"
        };

        if (ofd.ShowDialog(this) == DialogResult.OK)
        {
            await LoadClipAsync(ofd.FileName);
        }
    }

    private async Task LoadClipAsync(string filePath)
    {
        if (_env is null || !_env.IsFfmpegReady || string.IsNullOrWhiteSpace(_env.FfprobePath))
        {
            _setupStripPanel.Visible = true;
            LayoutAll();
            var choice = MessageBox.Show(
                "FFmpeg / FFprobe is required to inspect and process clips.\n\nDownload and install FFmpeg & RIFE automatically into tools/ now?",
                "MuwaniFrames — FFmpeg Missing",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (choice == DialogResult.Yes)
            {
                await RunAutoSetupAsync();
                if (_env is null || !_env.IsFfmpegReady || string.IsNullOrWhiteSpace(_env.FfprobePath))
                {
                    return;
                }
            }
            else
            {
                return;
            }
        }

        try
        {
            _clipTitleLabel.Text = $"PROBING {Path.GetFileName(filePath)}...";
            _probe = await _engine.ProbeAsync(_env.FfprobePath, filePath);

            _clipTitleLabel.Text = Path.GetFileName(_probe.FilePath).ToUpperInvariant();
            _clipMetaLabel.Text = _probe.FormatMetadataStrip();

            _multiCutCopyNoticeActive = false;
            _timelineState.LoadClip(_probe.Duration.TotalSeconds);
            _razorTimeline.Invalidate();
            UpdateOutputDirectoryUI();
            UpdateTimelineToolbarUI();
            UpdateDynamicEstimates();
            RequestDebouncedThumbnail(TimeSpan.Zero);

            _progressBar.ResetIdle("CLIP LOADED — SCRUB & PRESS B TO SPLIT");
            _logger.Info($"Loaded clip: {_probe.FilePath} ({_probe.FormatMetadataStrip()})");
        }
        catch (Exception ex)
        {
            _logger.Error($"Failed to load clip {filePath}", ex);
            _clipTitleLabel.Text = "LOAD FAILED";
            _clipMetaLabel.Text = ex.Message;
        }
    }

    private void RequestDebouncedThumbnail(TimeSpan position)
    {
        _pendingThumbPosition = position;
        try { _thumbCts?.Cancel(); } catch (ObjectDisposedException) { }
        _thumbDebounceTimer.Stop();
        _thumbDebounceTimer.Start();
    }

    private async Task LoadThumbnailFrameAsync(TimeSpan position)
    {
        if (_probe is null || _env?.FfmpegPath is null)
        {
            return;
        }

        try { _thumbCts?.Cancel(); } catch (ObjectDisposedException) { }

        using var cts = new CancellationTokenSource();
        _thumbCts = cts;
        var token = cts.Token;

        try
        {
            byte[]? bytes = await _engine.ExtractThumbnailBytesAsync(
                _env.FfmpegPath,
                _probe.FilePath,
                position,
                token);

            if (token.IsCancellationRequested || bytes is null || bytes.Length == 0)
            {
                return;
            }

            using var ms = new MemoryStream(bytes);
            using var loaded = Image.FromStream(ms);

            var old = _previewImage;
            _previewImage = new Bitmap(loaded);
            old?.Dispose();
            _previewBox.Invalidate();
        }
        catch (OperationCanceledException)
        {
            // Expected while scrubbing rapidly
        }
        catch
        {
            // Ignore transient seek failures
        }
        finally
        {
            if (ReferenceEquals(_thumbCts, cts))
            {
                _thumbCts = null;
            }
        }
    }

    private FluidityMode SelectedFluidityMode => _fluidityModeGroup.SelectedIndex switch
    {
        0 => FluidityMode.Blend480Fps8x,
        1 => FluidityMode.Blend240Fps4x,
        2 => FluidityMode.DirectBlend,
        _ => FluidityMode.NoInterpolation
    };

    private WeightCurve SelectedWeightCurve => _weightCurveGroup.SelectedIndex switch
    {
        0 => WeightCurve.Vegas,
        1 => WeightCurve.Gaussian,
        _ => WeightCurve.Equal
    };

    private int SelectedOutputFps => _outputFpsGroup.SelectedIndex == 1 ? 120 : 60;

    private QualityPreset SelectedQualityPreset => _qualityPresetGroup.SelectedIndex switch
    {
        0 => QualityPreset.VisuallyLosslessCq14,
        1 => QualityPreset.TrueLossless,
        2 => QualityPreset.Discord9_5Mb,
        3 => QualityPreset.Share25Mb,
        _ => QualityPreset.InstantCopy
    };

    private VideoCodec SelectedCodec => _codecGroup.SelectedIndex == 1 ? VideoCodec.Hevc : VideoCodec.H264;

    private void UpdateControlAvailability()
    {
        bool isInstantCopy = SelectedQualityPreset == QualityPreset.InstantCopy;
        bool isCapped = SelectedQualityPreset is QualityPreset.Discord9_5Mb or QualityPreset.Share25Mb;
        bool blendEnabled = !isInstantCopy && SelectedFluidityMode != FluidityMode.NoInterpolation;

        _fluidityModeGroup.Enabled = !isInstantCopy;
        _weightCurveGroup.Enabled = blendEnabled;
        _blurIntensitySlider.Enabled = blendEnabled;
        _outputFpsGroup.Enabled = !isInstantCopy && !isCapped;
        _codecGroup.Enabled = !isInstantCopy;
        _upscale1440Check.Enabled = !isInstantCopy && !isCapped;

        if (isCapped && _outputFpsGroup.SelectedIndex != 0)
        {
            _outputFpsGroup.SelectedIndex = 0; // Discord/Share caps strictly enforce 60fps CFR
        }
    }

    private void UpdateDynamicEstimates()
    {
        var preset = SelectedQualityPreset;
        var mode = SelectedFluidityMode;
        var available = _env?.AvailableEncoders ?? Array.Empty<string>();
        var encoder = EncoderCommandBuilder.SelectEncoder(available, SelectedCodec, preset);

        bool wantsRifeMulti = mode is FluidityMode.Blend480Fps8x or FluidityMode.Blend240Fps4x && preset != QualityPreset.InstantCopy;
        bool hasLegacyRifeOnly = _env is not null && _env.IsRifeReady && !_env.IsRifeV4Model;
        bool isMultiCut = _timelineState.HasClip && _timelineState.KeptSegmentCount > 1;

        if (_multiCutCopyNoticeActive && isMultiCut)
        {
            _pipelineNoticeLabel.Text = "MULTI-CUT REQUIRES RE-ENCODE FOR FRAME ACCURACY — AUTO-SELECTED CQ14";
            _pipelineNoticeLabel.ForeColor = Theme.Stamp;
        }
        else if (_probe is not null && _probe.IsHighFpsSource && wantsRifeMulti)
        {
            _pipelineNoticeLabel.Text = $"SMART SHORTCUT: SOURCE IS {_probe.FrameRate:0.#} FPS — SKIPPING RIFE, DIRECT TMIX ACTIVE";
            _pipelineNoticeLabel.ForeColor = Theme.Stamp;
        }
        else if (wantsRifeMulti && hasLegacyRifeOnly)
        {
            _pipelineNoticeLabel.Text = $"'{_env!.RifeModelName}' IS 2X-ONLY — CLICK GET RIFE-V4+ ABOVE FOR 4X/8X";
            _pipelineNoticeLabel.ForeColor = Theme.Stamp;
        }
        else if (preset == QualityPreset.InstantCopy)
        {
            _pipelineNoticeLabel.Text = "INSTANT STREAM-COPY TRIM · ZERO RE-ENCODE · SINGLE SEGMENT";
            _pipelineNoticeLabel.ForeColor = Theme.Ink;
        }
        else if (isMultiCut)
        {
            _pipelineNoticeLabel.Text = $"SEGMENT-ISOLATED PIPELINE ({_timelineState.KeptSegmentCount} CLIPS) · ZERO CROSS-CUT MORPHS · 10MS AUDIO MICRO-FADE";
            _pipelineNoticeLabel.ForeColor = Theme.Ink;
        }
        else
        {
            _pipelineNoticeLabel.Text = "3S OVERLAP-CHUNKED PIPELINE · SINGLE-PASS AUDIO MUX · ZERO CMD WINDOWS";
            _pipelineNoticeLabel.ForeColor = Theme.Graphite;
        }

        if (preset == QualityPreset.InstantCopy)
        {
            _estimateLabel.Text = "EST: STREAM COPY (-c copy) · ORIGINAL CODEC & BITRATE";
            _estimateLabel.ForeColor = Theme.Graphite;
            return;
        }

        double? capMb = BitrateCalculator.GetTargetSizeMbForPreset(preset);
        if (capMb.HasValue)
        {
            var dur = _timelineState.HasClip ? _timelineState.TotalKeptDuration : TimeSpan.FromSeconds(15);
            int srcH = _probe?.Height ?? 1080;
            int? srcW = _probe?.Width;
            bool hasAudio = _probe?.HasAudio ?? true;
            var plan = BitrateCalculator.Calculate(capMb.Value, dur, srcH, hasAudio, srcW);
            _estimateLabel.Text = $"EST: {plan.Summary}";
            _estimateLabel.ForeColor = plan.ShouldDownscaleTo720p ? Theme.Stamp : Theme.Ink;
            return;
        }

        if (preset == QualityPreset.TrueLossless)
        {
            string note = encoder.Kind == GpuEncoderKind.Nvenc
                ? $"EST: {encoder.FfmpegEncoderName.ToUpperInvariant()} -preset p7 -tune lossless (.MP4)"
                : "EST: FFV1 TRUE LOSSLESS FALLBACK (.MKV)";
            _estimateLabel.Text = note;
            _estimateLabel.ForeColor = Theme.Ink;
            return;
        }

        string upscaleTag = _upscale1440Check.Checked ? " · 1440P LANCZOS" : string.Empty;
        _estimateLabel.Text = $"EST: CQ14 {encoder.DisplayBadge} ({encoder.FfmpegEncoderName}) · {SelectedOutputFps}FPS{upscaleTag}";
        _estimateLabel.ForeColor = Theme.Graphite;
    }

    private RenderSettings BuildRenderSettings()
    {
        var available = _env?.AvailableEncoders ?? Array.Empty<string>();
        var encoder = EncoderCommandBuilder.SelectEncoder(available, SelectedCodec, SelectedQualityPreset);
        var keptSegments = _timelineState.GetKeptSegments(mergeAdjacentKept: true);

        var draft = new RenderSettings
        {
            InputPath = _probe!.FilePath,
            OutputPath = string.Empty,
            TrimStart = keptSegments[0].Start,
            TrimEnd = keptSegments[^1].End,
            KeptSegments = keptSegments,
            FluidityMode = SelectedFluidityMode,
            WeightCurve = SelectedWeightCurve,
            BlurIntensity = _blurIntensitySlider.Value,
            OutputFps = SelectedOutputFps,
            QualityPreset = SelectedQualityPreset,
            Codec = SelectedCodec,
            UpscaleTo1440p = _upscale1440Check.Checked
        };

        string? targetDir = null;
        if (!string.IsNullOrWhiteSpace(_customOutputDirectory))
        {
            if (Directory.Exists(_customOutputDirectory))
            {
                targetDir = _customOutputDirectory;
            }
            else
            {
                _logger.Warn($"Custom output folder no longer exists ('{_customOutputDirectory}'); falling back to source clip folder.");
                _customOutputDirectory = null;
                UpdateOutputDirectoryUI();
            }
        }

        string outPath = EncoderCommandBuilder.BuildDefaultOutputPath(_probe.FilePath, draft, encoder, targetDir);
        return draft with { OutputPath = outPath };
    }

    private async void OnRenderClicked(object? sender, EventArgs e)
    {
        if (_probe is null || !_timelineState.HasClip)
        {
            PromptLoadClip();
            return;
        }

        if (_env is null || !_env.IsFfmpegReady)
        {
            _setupStripPanel.Visible = true;
            LayoutAll();
            var choice = MessageBox.Show(
                "FFmpeg is missing. Download and install FFmpeg & RIFE automatically now?",
                "MuwaniFrames — Missing FFmpeg",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (choice == DialogResult.Yes)
            {
                await RunAutoSetupAsync();
            }
            return;
        }

        EnforceMultiCutInstantCopyGuardrail();
        var settings = BuildRenderSettings();
        var plan = ChunkPlanner.Plan(_probe, settings);

        if (settings.QualityPreset != QualityPreset.InstantCopy && plan.RequiresRife && !_env.IsRifeReady)
        {
            _setupStripPanel.Visible = true;
            LayoutAll();
            var choice = MessageBox.Show(
                "rife-ncnn-vulkan.exe or its rife-v4.6 model folder is missing.\n\nDownload and install RIFE automatically now?",
                "MuwaniFrames — Missing RIFE",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (choice == DialogResult.Yes)
            {
                await RunAutoSetupAsync();
            }
            return;
        }

        if (settings.QualityPreset != QualityPreset.InstantCopy && plan.RequiresRife && !_env.IsRifeV4Model)
        {
            _setupStripPanel.Visible = true;
            LayoutAll();
            var choice = MessageBox.Show(
                $"Detected RIFE model '{_env.RifeModelName ?? "unknown"}' only supports 2x interpolation, while this mode needs {plan.RifeMultiplier}x.\n\nDownload and upgrade to RIFE v4.6 automatically now?",
                "MuwaniFrames — RIFE v4+ Upgrade Available",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (choice == DialogResult.Yes)
            {
                await RunAutoSetupAsync();
            }
            return;
        }

        _renderCts = new CancellationTokenSource();
        SetRenderingState(true);
        var progress = new Progress<RenderProgress>(p =>
        {
            _progressBar.IsActive = true;
            _progressBar.Percent = p.Percent;
            _progressBar.StatusText = p.FormatStatusLine();
        });

        try
        {
            var receipt = await _engine.RenderAsync(_probe, settings, _env, progress, _renderCts.Token);
            _lastOutputPath = receipt.OutputPath;
            _progressBar.IsActive = false;
            _progressBar.Percent = 100;
            _progressBar.StatusText = $"DONE IN {receipt.Elapsed.TotalSeconds:0.0}S — MASTER WRITTEN";

            _receiptLabel.Text = receipt.FormatReceiptLine();
            _receiptLabel.ForeColor = Theme.Ink;
            _openFolderBtn.Enabled = true;
            _logger.Info($"Render complete: {receipt.FormatReceiptLine()} ({receipt.OutputPath})");
        }
        catch (OperationCanceledException)
        {
            _progressBar.ResetIdle("RENDER CANCELED — TEMP FILES WIPED");
            _receiptLabel.Text = "RECEIPT LEDGER — LAST JOB CANCELED CLEANLY";
            _receiptLabel.ForeColor = Theme.Stamp;
            _logger.Warn("Render canceled by user.");
        }
        catch (Exception ex)
        {
            _logger.Error("Render failed.", ex);
            _progressBar.ResetIdle("RENDER FAILED — SEE MUWANIFRAMES.LOG");
            _receiptLabel.Text = $"ERROR: {ex.Message}";
            _receiptLabel.ForeColor = Theme.Stamp;
            MessageBox.Show(ex.Message, "MuwaniFrames — Render Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _renderCts?.Dispose();
            _renderCts = null;
            SetRenderingState(false);
        }
    }

    private void OnCancelClicked(object? sender, EventArgs e)
    {
        _renderCts?.Cancel();
        _setupCts?.Cancel();
        _cancelBtn.Enabled = false;
        _progressBar.StatusText = "CANCELING PROCESS TREE & WIPING SCRATCH...";
    }

    private void SetRenderingState(bool isRendering)
    {
        _renderBtn.Enabled = !isRendering;
        _cancelBtn.Enabled = isRendering;
        _loadClipBtn.Enabled = !isRendering;
        _razorTimeline.Enabled = !isRendering;
        _qualityPresetGroup.Enabled = !isRendering;
        _chooseOutputDirBtn.Enabled = !isRendering;

        if (isRendering)
        {
            _resetOutputDirBtn.Enabled = false;
            _splitBtn.Enabled = false;
            _toggleCutBtn.Enabled = false;
            _nudgeBackBtn.Enabled = false;
            _nudgeFwdBtn.Enabled = false;
            _undoBtn.Enabled = false;
            _resetCutsBtn.Enabled = false;
            _fluidityModeGroup.Enabled = false;
            _weightCurveGroup.Enabled = false;
            _blurIntensitySlider.Enabled = false;
            _outputFpsGroup.Enabled = false;
            _codecGroup.Enabled = false;
            _upscale1440Check.Enabled = false;
        }
        else
        {
            UpdateOutputDirectoryUI();
            UpdateTimelineToolbarUI();
            UpdateControlAvailability();
        }
    }

    private void OnChooseOutputFolder(object? sender, EventArgs e)
    {
        if (_renderCts is not null)
        {
            return;
        }

        using var dlg = new FolderBrowserDialog
        {
            Description = "Select folder for rendered videos",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };

        if (!string.IsNullOrWhiteSpace(_customOutputDirectory) && Directory.Exists(_customOutputDirectory))
        {
            dlg.InitialDirectory = _customOutputDirectory;
        }
        else if (_probe is not null)
        {
            string? clipDir = Path.GetDirectoryName(_probe.FilePath);
            if (!string.IsNullOrWhiteSpace(clipDir) && Directory.Exists(clipDir))
            {
                dlg.InitialDirectory = clipDir;
            }
        }
        else
        {
            string videosDir = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (!string.IsNullOrWhiteSpace(videosDir) && Directory.Exists(videosDir))
            {
                dlg.InitialDirectory = videosDir;
            }
        }

        if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            _customOutputDirectory = Path.GetFullPath(dlg.SelectedPath);
            try
            {
                UserSettingsStore.SaveOutputDirectory(_customOutputDirectory);
            }
            catch (Exception ex)
            {
                _logger.Warn($"Could not persist output folder preference: {ex.Message}");
            }
            UpdateOutputDirectoryUI();
            _logger.Info($"Custom output folder selected: {_customOutputDirectory}");
        }
    }

    private void OnResetOutputFolder(object? sender, EventArgs e)
    {
        if (_renderCts is not null)
        {
            return;
        }

        _customOutputDirectory = null;
        try
        {
            UserSettingsStore.SaveOutputDirectory(null);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not clear output folder preference: {ex.Message}");
        }
        UpdateOutputDirectoryUI();
        _logger.Info("Output folder reset to default (same folder as source clip).");
    }

    private void UpdateOutputDirectoryUI()
    {
        bool hasCustom = !string.IsNullOrWhiteSpace(_customOutputDirectory);
        if (hasCustom)
        {
            _outputDirLabel.Text = $"OUTPUT: {_customOutputDirectory}";
            _outputDirLabel.ForeColor = Theme.Ink;
        }
        else if (_probe is not null)
        {
            string clipDir = Path.GetDirectoryName(_probe.FilePath) ?? string.Empty;
            _outputDirLabel.Text = string.IsNullOrWhiteSpace(clipDir)
                ? "OUTPUT: SAME AS SOURCE CLIP (DEFAULT)"
                : $"OUTPUT: SAME AS SOURCE ({clipDir})";
            _outputDirLabel.ForeColor = Theme.Graphite;
        }
        else
        {
            _outputDirLabel.Text = "OUTPUT: SAME AS SOURCE CLIP (DEFAULT)";
            _outputDirLabel.ForeColor = Theme.Graphite;
        }

        _resetOutputDirBtn.Enabled = hasCustom && _renderCts is null;
    }

    private void OnOpenOutputFolder(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastOutputPath))
        {
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(_lastOutputPath);
            if (File.Exists(fullPath))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    UseShellExecute = false
                };
                psi.ArgumentList.Add("/select,");
                psi.ArgumentList.Add(fullPath);
                Process.Start(psi);
            }
            else
            {
                string? dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        UseShellExecute = false
                    };
                    psi.ArgumentList.Add(dir);
                    Process.Start(psi);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not open output folder: {ex.Message}");
        }
    }

    private void CleanupOnClose()
    {
        try { _renderCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _setupCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _thumbCts?.Cancel(); } catch (ObjectDisposedException) { }
        _thumbDebounceTimer.Stop();
        _thumbDebounceTimer.Dispose();
        _previewImage?.Dispose();
    }

    private sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            DoubleBuffered = true;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer,
                true);
        }
    }
}
