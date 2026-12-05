using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace R5M
{
    internal sealed class LauncherForm : Form
    {
        private const int WM_DPICHANGED = 0x02E0;
        private const string SingleTierId = "small";
        private const string SingleTierTitle = "R5M V1.0 Small";
        private static readonly Regex RequiredBytesRx = new Regex(@"Required additional bytes:\s*([0-9]+)", RegexOptions.CultureInvariant);

        private enum Work { None, Game, CheckSource, Install, Verify, TrimCache, Addon, AutoDetect, Hotfix, RollbackHotfix, SelfUpdate }
        private enum PrimaryIntent { Launch, Install, Resume, Update, HotfixGame, UpdateLauncher, Unavailable }

        private readonly LauncherSettings settings;
        private readonly ToolTip tips = new ToolTip { AutoPopDelay = 15000 };
        private readonly System.Windows.Forms.Timer pulse = new System.Windows.Forms.Timer { Interval = 100 };
        private readonly System.Windows.Forms.Timer drawerAnimTimer = new System.Windows.Forms.Timer { Interval = 15 };
        private readonly System.Windows.Forms.Timer updatePollTimer = new System.Windows.Forms.Timer { Interval = 120000 };
        private readonly object progressLock = new object();

        // Scale & dynamic DPI font set
        private float dpiScale = 1.0f;
        private Font fBrand, fBrandTag, fNav, fHeroTitle, fSection, fBody, fSmall, fBtn, fBtnPrimary, fMono, fMonoBold, fPct;

        // Top Noir Fluted Glass Ambient Canopy + xAI Centered Hero + Seamless Chrome
        private NoirFlutedHeader heroHeader;
        private NoirBrandMark brandMark;
        private NoirTransparentLabel brandLabel;
        private NoirTransparentLabel brandTagLabel;
        private NoirPillButton checkTopBtn;
        private NoirPillButton rollbackTopBtn;
        private NoirPillButton uploadLogsTopBtn;
        private string rollbackTopBtnTip = "暂无可回退的更新记录";
        private bool showingDisabledRollbackTip;
        private NoirCaptionButton winMinBtn;
        private NoirCaptionButton winMaxBtn;
        private NoirCaptionButton winCloseBtn;
        private NoirTransparentLabel heroTitleLabel;
        private NoirPillButton primaryCtaBtn;
        private NoirPillButton secondaryCtaBtn;

        // Raycast Floating Bottom Glass Dock (2 pages: 首页, 设置 + 侧拉框入口 & 快捷工具)
        private NoirFloatingDock floatingDock;
        private readonly NoirDockTile[] navTiles = new NoirDockTile[2];
        private NoirDockTile dockDrawerBtn;
        private NoirDockTile dockRefreshBtn;
        private NoirDockTile dockFolderBtn;

        // Body page host (2 pages: 首页, 设置)
        private NoirEdgePassThroughPanel bodyHost;
        private readonly NoirEdgePassThroughPanel[] pages = new NoirEdgePassThroughPanel[2];
        private int activePage;

        // Home page widgets (Raycast Optical-Glass Command Surface: Single Edition + Rounded Launch Preferences)
        private NoirGlassWindow homeGlassShell;
        private NoirCardPanel alertCard;
        private Label alertTitleLbl, alertBodyLbl;
        private NoirPillButton alertActionBtn;
        private Action alertActionHandler;

        private NoirCardPanel progressCard;
        private Label progTitleLbl, progPctLbl, progMetaLbl, progFileLbl;
        private NoirProgressBar progBar;
        private NoirPillButton progPauseBtn;

        private NoirEditionShowcase editionShowcase;

        private NoirCardPanel controlCard;
        private Label launchHeadLbl, textLangLbl, voiceLangLbl, portLbl, homeLaunchArgsLbl;
        private NoirComboBox textLangBox, voiceLangBox;
        private NoirPortField portBox;
        private NoirTextField homeLaunchArgsBox;

        // Slide-Out Right Side Drawer (Tools, Maintenance & Language/Voice Pack Installer — hidden by default!)
        private NoirSlideDrawer sideDrawer;
        private NoirDrawerHandle drawerHandle;
        private Label drawerTitleLbl, drawerToolsHeadLbl, drawerAddonsHeadLbl, addonsPageSummaryLbl;
        private NoirPillButton drawerCloseBtn;
        private NoirPillButton autoLinkDrawerBtn, linkHomeBtn, verifyBtn, repairBtn, trimCacheBtn, useManagedHomeBtn, rescanHomeBtn, uploadLogsDrawerBtn;
        private NoirPillButton refreshAddonsBtn;
        private NoirCardPanel addonProgressCard;
        private Label addonProgTitleLbl, addonProgMetaLbl;
        private NoirProgressBar addonProgBar;
        private NoirPillButton addonCancelBtn;
        private Panel addonsListHost;
        private readonly List<Control> addonRowControls = new List<Control>();
        private bool drawerOpen;
        private bool startupDiskOptQueued;
        private float drawerProgress;
        private float drawerStartProgress;
        private readonly Stopwatch drawerAnimClock = new Stopwatch();
        private OutsideDrawerClickFilter outsideClickFilter;

        // Settings page widgets (Player-Friendly Cards + Collapsible Advanced Update Source)
        private Label settingsHeaderLbl;
        private NoirCardPanel rootCard, linkedCard, launchArgsCard, logsCard, sourceCard;
        private Label rootCardTitleLbl, rootCardDescLbl, diskSpaceLbl;
        private NoirTextField rootInput;
        private NoirPillButton browseRootBtn, openRootBtn;

        private Label linkedCardTitleLbl, linkedCardDescLbl;
        private NoirTextField linkedPathInput;
        private NoirPillButton autoLinkSettingsBtn, linkSettingsBtn, useManagedSettingsBtn;

        private Label launchArgsTitleLbl, launchArgsDescLbl, launchArgsHintLbl;
        private NoirTextField launchArgsInput;
        private NoirPillButton clearLaunchArgsBtn;

        private Label logsCardTitleLbl, logsCardDescLbl, logsUploadStatusLbl;
        private NoirPillButton uploadLogsSettingsBtn, openLogsDirBtn;

        private NoirPillButton advancedToggleBtn;
        private bool advancedExpanded;
        private Label sourceCardTitleLbl, sourceCardDescLbl, keyFingerprintLbl;
        private NoirTextField sourceInput;
        private NoirPillButton browseCatalogBtn;

        private NoirPillButton saveSettingsBtn;
        private Label settingsStatusLbl;

        private NoirToast toast;

        // Runtime state (truthfully backed by real services)
        private CancellationTokenSource operation;
        private Process activeGameProcess;
        private Work currentWork = Work.None;
        private bool closeWhenDone;
        private string playablePath;
        private string playableEdition;
        private CatalogSnapshot catalog;
        private Dictionary<string, string> preflightErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private string catalogErrorMessage;
        private bool catalogOfflineError;
        private InstallProgressSnapshot selectedProgress;
        private LauncherUpdateSpec launcherUpdate;
        private GameHotfixManifest gameHotfixManifest;
        private GameHotfixPlan gameHotfixPlan;
        private HotfixRollbackSnapshot rollbackSnapshot;
        private HotfixSkipRecord rollbackSkipRecord;
        private CancellationTokenSource pollCts;
        private Task pollTask;
        private bool updatePollInFlight;
        private bool bgUpdateCheckInFlight;
        private string lastNotifiedLauncherVersion;
        private string lastNotifiedHotfixId;
        private readonly string postUpdatedVersion;
        private PrimaryIntent currentIntent = PrimaryIntent.Unavailable;
        private List<AddonSpec> catalogAddons = new List<AddonSpec>();
        private readonly Dictionary<string, InstalledAddonReceipt> installedAddons =
            new Dictionary<string, InstalledAddonReceipt>(StringComparer.OrdinalIgnoreCase);
        private VoicePackManifest voicePackManifest;
        private readonly Dictionary<string, VoicePackStatus> voicePackStatuses =
            new Dictionary<string, VoicePackStatus>(StringComparer.OrdinalIgnoreCase);
        private bool cachedHasEnVoice;
        private bool cachedHasZhVoice;
        private bool hasVoiceCache;
        private int hotfixPlanGeneration;
        private int addonsRefreshGeneration;
        private int progressInspectGeneration;
        private int diskSpaceGeneration;
        private DiskSpaceSnapshot cachedDiskSpace;
        private bool launchingGame;
        private Task<LocalGameProbeResult> startupFastProbe;
        private bool startupPrewarmHandled;
        private bool logUploadInFlight;
        private CancellationTokenSource logUploadCts;
        private readonly CrashNoticeStore crashNoticeStore = new CrashNoticeStore();
        private readonly HashSet<string> sessionCrashNoticeIds = new HashSet<string>(StringComparer.Ordinal);
        private bool crashNoticeDialogOpen;

        // Live progress & EMA speed telemetry
        private string latestMessage;
        private long latestDone, latestTotal;
        private long installHighWaterBytes;
        private int progressRevision, shownRevision;
        private bool hasPausedInSession;
        private long pausedDoneBytes, pausedTotalBytes;
        private readonly Stopwatch speedClock = new Stopwatch();
        private long speedPrevBytes;
        private long speedPrevMs;
        private double speedBytesPerSec;
        private bool suppressLangEvents;
        private bool suppressLaunchArgsSync;

        public LauncherForm(string postUpdatedVersion = null)
        {
            this.postUpdatedVersion = postUpdatedVersion;
            settings = LauncherSettings.Load();
            settings.Tier = SingleTierId;
            settings.SeedAfterDownload = false;
            LogUploadService.AppendLauncherLog("STARTUP", "R5M Launcher v" + LauncherUpdater.CurrentVersion +
                " root=" + (settings.Root ?? String.Empty) + " game=" + (settings.Game ?? String.Empty));

            string prewarmRoot = settings.Root;
            string prewarmGame = settings.Game;
            VoicePackManifest prewarmVp = voicePackManifest;
            startupFastProbe = Task.Run(() => ProbeLocalGameSnapshot(prewarmRoot, prewarmGame, prewarmVp, true, CancellationToken.None));

            AutoScaleMode = AutoScaleMode.None;
            Text = "R5M Launcher";
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = NoirPalette.Bg;
            ForeColor = NoirPalette.Ink;
            DoubleBuffered = true;

            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) Icon = appIcon;
            }
            catch (IOException) { }
            catch (ArgumentException) { }

            dpiScale = NoirWin32.QueryDpiScale(null);
            RebuildFonts();
            SizeWindowForScale();
            BuildShell();
            ApplyFontsAndLayout();
            SelectPage(0);
            RefreshComputedUi();

            pulse.Tick += delegate { PaintProgress(); };
            drawerAnimTimer.Tick += delegate { StepDrawerAnimation(); };
            ConfigureUpdatePollInterval();
            updatePollTimer.Tick += async delegate { await PollUpdatesBackgroundAsync(); };
            Activated += delegate { if (heroHeader != null) heroHeader.SetWindowActive(true); };
            Deactivate += delegate { if (heroHeader != null) heroHeader.SetWindowActive(false); };
            Resize += delegate { SyncWindowStateChrome(); LayoutAll(); };
            Shown += async delegate
            {
                NoirWin32.ApplyNoirChrome(Handle, true);
                SyncWindowStateChrome();
                await StartupRefreshAsync();
            };
            FormClosing += ClosingWindow;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!startupPrewarmHandled && TryApplyCompletedStartupProbe())
                startupPrewarmHandled = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyNoirChrome(Handle, true);
            float liveScale = NoirWin32.QueryDpiScale(this);
            if (Math.Abs(liveScale - dpiScale) > 0.02f)
            {
                dpiScale = liveScale;
                RebuildFonts();
                SizeWindowForScale();
                ApplyFontsAndLayout();
            }
        }

        private void SyncWindowStateChrome()
        {
            if (winMaxBtn != null)
                winMaxBtn.IsMaximized = (WindowState == FormWindowState.Maximized);
        }

        private int S(float logicalPx)
        {
            return (int)Math.Round(logicalPx * dpiScale);
        }

        private void RebuildFonts()
        {
            DisposeFonts();
            fBrand = NoirPalette.Sans(17.5f, dpiScale, FontStyle.Bold);
            fBrandTag = NoirPalette.Mono(10f, dpiScale, FontStyle.Bold);
            fNav = NoirPalette.Sans(12.5f, dpiScale, FontStyle.Bold);
            fHeroTitle = NoirPalette.Sans(26f, dpiScale, FontStyle.Bold);
            fSection = NoirPalette.Sans(14f, dpiScale, FontStyle.Bold);
            fBody = NoirPalette.Sans(12.5f, dpiScale, FontStyle.Regular);
            fSmall = NoirPalette.Sans(11.5f, dpiScale, FontStyle.Regular);
            fBtn = NoirPalette.Sans(12f, dpiScale, FontStyle.Regular);
            fBtnPrimary = NoirPalette.Sans(13f, dpiScale, FontStyle.Bold);
            fMono = NoirPalette.Mono(11.5f, dpiScale, FontStyle.Regular);
            fMonoBold = NoirPalette.Mono(12f, dpiScale, FontStyle.Bold);
            fPct = NoirPalette.Mono(13f, dpiScale, FontStyle.Bold);
            Font = fBody;
        }

        private void DisposeFonts()
        {
            Font[] all = { fBrand, fBrandTag, fNav, fHeroTitle, fSection, fBody, fSmall, fBtn, fBtnPrimary, fMono, fMonoBold, fPct };
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null) all[i].Dispose();
        }

        private void SizeWindowForScale()
        {
            Rectangle workArea = IsHandleCreated ? Screen.FromControl(this).WorkingArea : Screen.PrimaryScreen.WorkingArea;
            int targetW = Math.Min(workArea.Width - 24, S(980));
            int targetH = Math.Min(workArea.Height - 40, S(668));
            MinimumSize = new Size(Math.Min(workArea.Width - 24, S(820)), Math.Min(workArea.Height - 40, S(540)));
            Size = new Size(Math.Max(MinimumSize.Width, targetW), Math.Max(MinimumSize.Height, targetH));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && drawerOpen)
            {
                SetDrawerOpen(false);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D1)) { SelectPage(0); return true; }
            if (keyData == (Keys.Control | Keys.D2)) { SelectPage(1); return true; }
            if (keyData == Keys.F5 && checkTopBtn != null && checkTopBtn.Enabled)
            {
                var _ = CheckSourceAsync(false);
                return true;
            }
            Control active = ActiveControl;
            bool typing = active is TextBoxBase;
            if (!typing && activePage == 0 && !drawerOpen && keyData == Keys.Return &&
                primaryCtaBtn != null && primaryCtaBtn.Enabled &&
                !(active is NoirPillButton) && !(active is NoirDockTile) && !(active is NoirComboBox))
            {
                var _ = HandlePrimaryCtaAsync();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NoirWin32.WM_NCCALCSIZE)
            {
                if (m.WParam != IntPtr.Zero)
                {
                    if (IsHandleCreated && NoirWin32.IsZoomed(Handle))
                    {
                        NoirWin32.RECT rcMon, rcWork;
                        if (NoirWin32.TryGetMonitorWorkRect(Handle, out rcMon, out rcWork))
                        {
                            var nccsp = (NoirWin32.NCCALCSIZE_PARAMS)Marshal.PtrToStructure(m.LParam, typeof(NoirWin32.NCCALCSIZE_PARAMS));
                            nccsp.rgrc0 = rcWork;
                            Marshal.StructureToPtr(nccsp, m.LParam, false);
                        }
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            else if (m.Msg == NoirWin32.WM_GETMINMAXINFO)
            {
                base.WndProc(ref m);
                if (IsHandleCreated)
                {
                    NoirWin32.RECT rcMon, rcWork;
                    if (NoirWin32.TryGetMonitorWorkRect(Handle, out rcMon, out rcWork))
                    {
                        var mmi = (NoirWin32.MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(NoirWin32.MINMAXINFO));
                        mmi.ptMaxPosition.X = rcWork.Left - rcMon.Left;
                        mmi.ptMaxPosition.Y = rcWork.Top - rcMon.Top;
                        mmi.ptMaxSize.X = rcWork.Right - rcWork.Left;
                        mmi.ptMaxSize.Y = rcWork.Bottom - rcWork.Top;
                        Marshal.StructureToPtr(mmi, m.LParam, false);
                    }
                }
                return;
            }
            else if (m.Msg == NoirWin32.WM_NCHITTEST)
            {
                base.WndProc(ref m);
                if (m.Result.ToInt32() == NoirWin32.HTCLIENT)
                {
                    int hit = NoirWin32.HitTestBorder(this, NoirWin32.ScreenPointFromLParam(m.LParam), Math.Max(5, S(6)));
                    if (hit != NoirWin32.HTCLIENT)
                        m.Result = new IntPtr(hit);
                }
                return;
            }

            base.WndProc(ref m);
            if (m.Msg == WM_DPICHANGED)
            {
                int newDpi = m.WParam.ToInt32() & 0xFFFF;
                if (newDpi >= 72 && newDpi <= 384 && String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("R5M_TEST_DPI_SCALE")))
                {
                    float nextScale = newDpi / 96f;
                    if (Math.Abs(nextScale - dpiScale) > 0.02f)
                    {
                        dpiScale = nextScale;
                        RebuildFonts();
                        SizeWindowForScale();
                        ApplyFontsAndLayout();
                    }
                }
            }
        }

        private void BuildShell()
        {
            heroHeader = new NoirFlutedHeader { Name = "HeroHeader", CenteredHeroVignette = true };
            Controls.Add(heroHeader);

            brandMark = new NoirBrandMark(Icon) { Name = "BrandMark" };
            heroHeader.Controls.Add(brandMark);

            brandLabel = new NoirTransparentLabel("R5M", NoirPalette.Ink) { Name = "BrandLabel", DragWindowOnMouseDown = true, EndEllipsis = false };
            heroHeader.Controls.Add(brandLabel);

            brandTagLabel = new NoirTransparentLabel("v" + LauncherUpdater.CurrentVersion, NoirPalette.InkMuted) { Name = "BrandTagLabel", DragWindowOnMouseDown = true, EndEllipsis = false };
            heroHeader.Controls.Add(brandTagLabel);

            uploadLogsTopBtn = new NoirPillButton("发送日志", NoirButtonKind.Soft) { Name = "UploadLogsTopBtn" };
            uploadLogsTopBtn.Click += async delegate { await UploadLogsAsync(); };
            tips.SetToolTip(uploadLogsTopBtn, "一键脱敏打包全部启动器与游戏日志并发送至官网排查问题");
            heroHeader.Controls.Add(uploadLogsTopBtn);

            rollbackTopBtn = new NoirPillButton("回退更新", NoirButtonKind.Soft) { Name = "RollbackHotfixBtn", Enabled = false };
            rollbackTopBtn.Click += async delegate { await RollbackLastHotfixAsync(); };
            tips.SetToolTip(rollbackTopBtn, rollbackTopBtnTip);
            heroHeader.Controls.Add(rollbackTopBtn);
            heroHeader.MouseMove += delegate(object sender, MouseEventArgs e) { UpdateDisabledRollbackTooltip(e.Location); };
            heroHeader.MouseLeave += delegate { HideDisabledRollbackTooltip(); };

            checkTopBtn = new NoirPillButton("检查更新", NoirButtonKind.Soft) { Name = "CheckSourceBtn" };
            checkTopBtn.Click += async delegate { await CheckSourceAsync(false); };
            heroHeader.Controls.Add(checkTopBtn);

            winMinBtn = new NoirCaptionButton(NoirCaptionButtonKind.Minimize, "最小化") { Name = "WinMinBtn" };
            winMinBtn.Click += delegate { WindowState = FormWindowState.Minimized; };
            winMaxBtn = new NoirCaptionButton(NoirCaptionButtonKind.MaximizeRestore, "最大化") { Name = "WinMaxBtn" };
            winMaxBtn.Click += delegate { NoirWin32.ToggleMaximize(this); SyncWindowStateChrome(); };
            winCloseBtn = new NoirCaptionButton(NoirCaptionButtonKind.Close, "关闭") { Name = "WinCloseBtn" };
            winCloseBtn.Click += delegate { Close(); };
            tips.SetToolTip(winMinBtn, "最小化");
            tips.SetToolTip(winMaxBtn, "最大化 / 还原");
            tips.SetToolTip(winCloseBtn, "关闭");
            heroHeader.Controls.AddRange(new Control[] { winMinBtn, winMaxBtn, winCloseBtn });

            heroTitleLabel = new NoirTransparentLabel(SingleTierTitle, NoirPalette.Ink)
            {
                Name = "HeroTitleLabel",
                TextAlign = ContentAlignment.MiddleCenter,
                DragWindowOnMouseDown = true
            };
            heroHeader.Controls.Add(heroTitleLabel);

            primaryCtaBtn = new NoirPillButton("检查中", NoirButtonKind.Primary) { Name = "PrimaryCtaBtn" };
            primaryCtaBtn.Click += async delegate { await HandlePrimaryCtaAsync(); };
            secondaryCtaBtn = new NoirPillButton("暂停", NoirButtonKind.Soft) { Name = "SecondaryCtaBtn", Visible = false };
            secondaryCtaBtn.Click += async delegate { await HandleSecondaryCtaAsync(); };
            heroHeader.Controls.AddRange(new Control[] { primaryCtaBtn, secondaryCtaBtn });

            WireHeaderFluidPointer(heroHeader);

            bodyHost = new NoirEdgePassThroughPanel { BackColor = NoirPalette.Bg };
            Controls.Add(bodyHost);

            for (int i = 0; i < 2; i++)
            {
                pages[i] = new NoirEdgePassThroughPanel { BackColor = NoirPalette.Bg, AutoScroll = true, Visible = false };
                bodyHost.Controls.Add(pages[i]);
            }

            BuildHomePage(pages[0]);
            BuildSettingsPage(pages[1]);
            BuildSideDrawer();

            // Raycast Floating Bottom Glass Dock
            floatingDock = new NoirFloatingDock { Name = "FloatingDock" };
            string[] navNames = { "首页", "设置" };
            NoirDockIconKind[] navIcons = { NoirDockIconKind.Home, NoirDockIconKind.Settings };
            string[] navTips = { "首页与游戏启动 (Ctrl+1)", "安装位置与目录关联设置 (Ctrl+2)" };
            for (int i = 0; i < 2; i++)
            {
                int pageIndex = i;
                var tile = new NoirDockTile(navNames[i], navIcons[i], false)
                {
                    Name = "NavBtn_" + i.ToString(CultureInfo.InvariantCulture),
                    Active = (i == 0)
                };
                tile.Click += delegate
                {
                    if (drawerOpen) SetDrawerOpen(false);
                    SelectPage(pageIndex);
                };
                tips.SetToolTip(tile, navTips[i]);
                navTiles[i] = tile;
                floatingDock.Controls.Add(tile);
            }

            dockDrawerBtn = new NoirDockTile("工具与语言", NoirDockIconKind.Drawer, false) { Name = "DockDrawerBtn" };
            dockDrawerBtn.Click += delegate { ToggleDrawer(); };
            tips.SetToolTip(dockDrawerBtn, "拉出侧边工具栏（维护校验、目录关联、语言语音包安装）");

            dockRefreshBtn = new NoirDockTile("刷新更新", NoirDockIconKind.Refresh, true) { Name = "DockRefreshBtn" };
            dockRefreshBtn.Click += async delegate { await CheckSourceAsync(false); };
            tips.SetToolTip(dockRefreshBtn, "检查更新 (F5)");

            dockFolderBtn = new NoirDockTile("打开目录", NoirDockIconKind.Folder, true) { Name = "DockFolderBtn" };
            dockFolderBtn.Click += delegate { OpenFolderSafe(!String.IsNullOrWhiteSpace(playablePath) ? playablePath : settings.Root); };
            tips.SetToolTip(dockFolderBtn, "打开游戏安装文件夹");

            floatingDock.Controls.AddRange(new Control[] { dockDrawerBtn, dockRefreshBtn, dockFolderBtn });
            Controls.Add(floatingDock);
            floatingDock.BringToFront();

            sideDrawer.BringToFront();
            drawerHandle.BringToFront();

            outsideClickFilter = new OutsideDrawerClickFilter(this);
            Application.AddMessageFilter(outsideClickFilter);

            toast = new NoirToast { Name = "ToastPill" };
            Controls.Add(toast);
            toast.BringToFront();
        }

        private void WireHeaderFluidPointer(Control container)
        {
            foreach (Control child in container.Controls)
            {
                Control captured = child;
                captured.MouseMove += delegate(object sender, MouseEventArgs e)
                {
                    Point inHeader = heroHeader.PointToClient(captured.PointToScreen(e.Location));
                    heroHeader.NotifyPointer(inHeader, true);
                };
            }
        }

        private void BuildHomePage(Panel page)
        {
            // Minimalist Raycast Optical-Glass Command Card (zero bottom status bar, zero green dots)
            homeGlassShell = new NoirGlassWindow { Name = "HomeGlassShell", CornerRadiusLogical = 16f };
            page.Controls.Add(homeGlassShell);

            alertCard = new NoirCardPanel
            {
                Name = "AlertCard",
                SurfaceColor = NoirPalette.ErrorSurface,
                BorderColor = NoirPalette.ErrorBorder,
                AccentBarColor = NoirPalette.ErrorInk,
                CornerRadiusLogical = 12f,
                SpecularTopEdge = false,
                Visible = false
            };
            alertTitleLbl = new Label { Name = "AlertTitle", BackColor = NoirPalette.ErrorSurface, ForeColor = NoirPalette.ErrorInk, UseMnemonic = false };
            alertBodyLbl = new Label { Name = "AlertBody", BackColor = NoirPalette.ErrorSurface, ForeColor = NoirPalette.InkBody, UseMnemonic = false };
            alertActionBtn = new NoirPillButton("重试", NoirButtonKind.Soft) { Name = "AlertActionBtn", Visible = false };
            alertActionBtn.Click += delegate { if (alertActionHandler != null) alertActionHandler(); };
            alertCard.Controls.AddRange(new Control[] { alertTitleLbl, alertBodyLbl, alertActionBtn });
            homeGlassShell.Controls.Add(alertCard);

            progressCard = new NoirCardPanel
            {
                Name = "ProgressCard",
                SurfaceColor = NoirPalette.PanelBg,
                BorderColor = NoirPalette.CardBorderHover,
                CornerRadiusLogical = 12f,
                Visible = false
            };
            progTitleLbl = new Label { Name = "ProgTitle", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };
            progPctLbl = new Label { Name = "ProgPct", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false };
            progBar = new NoirProgressBar { Name = "ProgBar" };
            progMetaLbl = new Label { Name = "ProgMeta", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkBody, UseMnemonic = false };
            progFileLbl = new Label { Name = "ProgFile", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkSecondary, AutoEllipsis = true, UseMnemonic = false };
            progPauseBtn = new NoirPillButton("暂停", NoirButtonKind.Soft) { Name = "ProgPauseBtn" };
            progPauseBtn.Click += async delegate { await HandleProgressCardButtonAsync(); };
            progressCard.Controls.AddRange(new Control[] { progTitleLbl, progPctLbl, progBar, progMetaLbl, progFileLbl, progPauseBtn });
            homeGlassShell.Controls.Add(progressCard);

            // Left Pane: Single Flagship Edition Card (R5M V1.0 Small, ~9 GB)
            editionShowcase = new NoirEditionShowcase
            {
                Name = "EditionShowcase",
                EditionTitle = SingleTierTitle,
                SizeBadge = "约 9 GB",
                VersionLine = "准备检查版本…",
                PathLine = settings.Root ?? String.Empty
            };
            homeGlassShell.Controls.Add(editionShowcase);

            // Right Pane: Clean Launch Preferences with Rounded Dropdowns & Port Input
            controlCard = new NoirCardPanel
            {
                Name = "ControlCard",
                SurfaceColor = NoirPalette.GlassWindowBg,
                BorderColor = Color.Transparent,
                SpecularTopEdge = false,
                CornerRadiusLogical = 0f
            };
            launchHeadLbl = new Label { Text = "启动偏好", BackColor = NoirPalette.GlassWindowBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };

            textLangLbl = new Label { Text = "界面语言", BackColor = NoirPalette.GlassWindowBg, ForeColor = NoirPalette.InkSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            textLangBox = new NoirComboBox { Name = "TextLangBox", AccessibleName = "界面语言" };
            textLangBox.Items.Add("简体中文（默认）");
            textLangBox.Items.Add("English（需安装英文包）");
            textLangBox.SelectedIndex = settings.TextLanguage == "english" ? 1 : 0;
            textLangBox.SelectedIndexChanged += delegate { PersistLaunchPreferenceQuick(); };

            voiceLangLbl = new Label { Text = "游戏语音", BackColor = NoirPalette.GlassWindowBg, ForeColor = NoirPalette.InkSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            voiceLangBox = new NoirComboBox { Name = "VoiceLangBox", AccessibleName = "游戏语音" };
            voiceLangBox.Items.Add("英文语音（默认）");
            voiceLangBox.Items.Add("中文语音（需安装语音包）");
            voiceLangBox.SelectedIndex = settings.VoiceLanguage == "mandarin" ? 1 : 0;
            voiceLangBox.SelectedIndexChanged += delegate { OnVoiceLanguageSelectionChanged(); };

            portLbl = new Label { Text = "私人比赛端口", BackColor = NoirPalette.GlassWindowBg, ForeColor = NoirPalette.InkSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            portBox = new NoirPortField
            {
                Name = "PortBox",
                AccessibleName = "私人比赛本地端口",
                Value = settings.Port >= 1 && settings.Port <= 65535 ? settings.Port : 39671
            };
            portBox.ValueChanged += delegate { PersistLaunchPreferenceQuick(); };

            homeLaunchArgsLbl = new Label { Text = "自定义启动项", BackColor = NoirPalette.GlassWindowBg, ForeColor = NoirPalette.InkSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            homeLaunchArgsBox = new NoirTextField("自定义启动项", false)
            {
                Name = "HomeLaunchArgsBox",
                BackColor = NoirPalette.GlassWindowBg,
                Text = settings.CustomLaunchArgs ?? String.Empty,
                Placeholder = "可选，如 +fps_max 144 -windowed"
            };
            homeLaunchArgsBox.TextChanged += delegate
            {
                if (suppressLaunchArgsSync) return;
                suppressLaunchArgsSync = true;
                try
                {
                    if (launchArgsInput != null && launchArgsInput.Text != homeLaunchArgsBox.Text)
                        launchArgsInput.Text = homeLaunchArgsBox.Text;
                }
                finally { suppressLaunchArgsSync = false; }
            };
            homeLaunchArgsBox.InnerBox.LostFocus += delegate { PersistLaunchPreferenceQuick(); };
            tips.SetToolTip(homeLaunchArgsBox.InnerBox, "附加到游戏启动命令末尾的自定义参数，例如：+fps_max 144 -windowed -noborder +cl_showfps 4");

            controlCard.Controls.AddRange(new Control[]
            {
                launchHeadLbl,
                textLangLbl, textLangBox, voiceLangLbl, voiceLangBox, portLbl, portBox,
                homeLaunchArgsLbl, homeLaunchArgsBox
            });
            homeGlassShell.Controls.Add(controlCard);
        }

        private void BuildSideDrawer()
        {
            sideDrawer = new NoirSlideDrawer
            {
                Name = "ToolsSideDrawer",
                Visible = false
            };

            Color dbg = sideDrawer.BackColor;
            drawerTitleLbl = new Label { Text = "工具与语言", BackColor = dbg, ForeColor = NoirPalette.Ink, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            drawerCloseBtn = new NoirPillButton("收起", NoirButtonKind.Ghost) { Name = "CloseDrawerBtn" };
            drawerCloseBtn.Click += delegate { SetDrawerOpen(false); };

            drawerToolsHeadLbl = new Label { Text = "维护", BackColor = dbg, ForeColor = NoirPalette.InkSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            autoLinkDrawerBtn = new NoirPillButton("自动关联游戏", NoirButtonKind.Primary) { Name = "AutoLinkDrawerBtn" };
            autoLinkDrawerBtn.Click += async delegate { await AutoLinkGameAsync(); };
            linkHomeBtn = new NoirPillButton("手动关联目录", NoirButtonKind.Soft) { Name = "LinkGameHomeBtn" };
            linkHomeBtn.Click += async delegate { await LinkGameAsync(); };
            verifyBtn = new NoirPillButton("校验完整性", NoirButtonKind.Soft) { Name = "VerifyBtn" };
            verifyBtn.Click += async delegate { SetDrawerOpen(false); await VerifyAsync(); };
            repairBtn = new NoirPillButton("修复游戏", NoirButtonKind.Soft) { Name = "RepairBtn" };
            repairBtn.Click += async delegate { SetDrawerOpen(false); await ApplyAsync(true); };
            trimCacheBtn = new NoirPillButton("释放缓存", NoirButtonKind.Soft) { Name = "TrimCacheBtn" };
            trimCacheBtn.Click += async delegate { SetDrawerOpen(false); await TrimCacheAsync(); };
            useManagedHomeBtn = new NoirPillButton("恢复默认安装", NoirButtonKind.Soft) { Name = "UseManagedHomeBtn" };
            useManagedHomeBtn.Click += async delegate { await UseManagedAsync(); };
            rescanHomeBtn = new NoirPillButton("重新检测", NoirButtonKind.Ghost) { Name = "RescanHomeBtn" };
            rescanHomeBtn.Click += async delegate { await RefreshAllAsync(true); };
            uploadLogsDrawerBtn = new NoirPillButton("一键发送全部日志至官网", NoirButtonKind.Soft) { Name = "UploadLogsDrawerBtn" };
            uploadLogsDrawerBtn.Click += async delegate { await UploadLogsAsync(); };
            tips.SetToolTip(uploadLogsDrawerBtn, "自动脱敏并打包全部启动器与游戏日志发送至官网，生成排查单号");

            drawerAddonsHeadLbl = new Label { Text = "语言包", BackColor = dbg, ForeColor = NoirPalette.InkSecondary, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            refreshAddonsBtn = new NoirPillButton("刷新", NoirButtonKind.Soft) { Name = "RefreshAddonsBtn" };
            refreshAddonsBtn.Click += async delegate { await RefreshAddonsAsync(); };
            addonsPageSummaryLbl = new Label
            {
                Text = "默认简体中文 + 英文语音。",
                BackColor = dbg,
                ForeColor = NoirPalette.InkMuted,
                UseMnemonic = false
            };

            addonProgressCard = new NoirCardPanel
            {
                Name = "AddonProgressCard",
                SurfaceColor = NoirPalette.PanelBg,
                BorderColor = NoirPalette.CardBorder,
                CornerRadiusLogical = 12f,
                Visible = false
            };
            addonProgTitleLbl = new Label { BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };
            addonProgMetaLbl = new Label { BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkSecondary, AutoEllipsis = true, UseMnemonic = false };
            addonProgBar = new NoirProgressBar();
            addonCancelBtn = new NoirPillButton("取消", NoirButtonKind.Soft) { Name = "AddonCancelBtn" };
            addonCancelBtn.Click += delegate { CancelOperation(); };
            addonProgressCard.Controls.AddRange(new Control[] { addonProgTitleLbl, addonProgMetaLbl, addonProgBar, addonCancelBtn });

            addonsListHost = new Panel { BackColor = dbg };

            sideDrawer.Controls.AddRange(new Control[]
            {
                drawerTitleLbl, drawerCloseBtn,
                drawerToolsHeadLbl, autoLinkDrawerBtn, linkHomeBtn, verifyBtn, repairBtn, trimCacheBtn, useManagedHomeBtn, rescanHomeBtn, uploadLogsDrawerBtn,
                drawerAddonsHeadLbl, refreshAddonsBtn, addonsPageSummaryLbl, addonProgressCard, addonsListHost
            });
            Controls.Add(sideDrawer);

            drawerHandle = new NoirDrawerHandle { Name = "DrawerPullHandle" };
            drawerHandle.Click += delegate { ToggleDrawer(); };
            tips.SetToolTip(drawerHandle, "点击拉出工具与语言包侧边栏");
            Controls.Add(drawerHandle);
        }

        private void BuildSettingsPage(Panel page)
        {
            settingsHeaderLbl = new Label { Text = "设置", BackColor = NoirPalette.Bg, ForeColor = NoirPalette.Ink, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };

            // Card 1: Game Install Location (Plain, player-friendly)
            rootCard = new NoirCardPanel { SurfaceColor = NoirPalette.PanelBg, BorderColor = NoirPalette.CardBorder, CornerRadiusLogical = 16f };
            rootCardTitleLbl = new Label { Text = "游戏安装位置", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };
            rootCardDescLbl = new Label { Text = "建议剩余空间 ≥ 25 GB。", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkSecondary, UseMnemonic = false };
            rootInput = new NoirTextField("游戏安装位置", false) { Name = "RootInput", Text = settings.Root ?? String.Empty };
            rootInput.TextChanged += delegate { UpdateDiskSpaceReadout(); };
            browseRootBtn = new NoirPillButton("更改位置", NoirButtonKind.Soft) { Name = "BrowseRootBtn" };
            browseRootBtn.Click += delegate
            {
                try
                {
                    string folder = ChooseFolder("选择游戏安装文件夹", rootInput.Text, true);
                    if (folder != null) { rootInput.Text = NoirInstallLocationDialog.NormalizeInstallFolder(folder); UpdateDiskSpaceReadout(); }
                }
                catch (Exception error) { settingsStatusLbl.Text = DescribeShort(error); settingsStatusLbl.ForeColor = NoirPalette.ErrorInk; }
            };
            openRootBtn = new NoirPillButton("打开文件夹", NoirButtonKind.Ghost) { Name = "OpenRootBtn" };
            openRootBtn.Click += delegate { OpenFolderSafe(rootInput.Text); };
            diskSpaceLbl = new Label { Name = "DiskSpaceLbl", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkSecondary, AutoEllipsis = true, UseMnemonic = false };
            rootCard.Controls.AddRange(new Control[] { rootCardTitleLbl, rootCardDescLbl, rootInput, browseRootBtn, openRootBtn, diskSpaceLbl });

            // Card 2: Auto & Manual Existing Game Linking (Plain, player-friendly)
            linkedCard = new NoirCardPanel { SurfaceColor = NoirPalette.PanelBg, BorderColor = NoirPalette.CardBorder, CornerRadiusLogical = 16f };
            linkedCardTitleLbl = new Label { Text = "关联已有游戏", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };
            linkedCardDescLbl = new Label { Text = "已有客户端时可直接关联目录。", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkSecondary, UseMnemonic = false };
            linkedPathInput = new NoirTextField("当前关联目录", true) { Name = "LinkedPathInput", Text = settings.Game ?? String.Empty };
            autoLinkSettingsBtn = new NoirPillButton("自动扫描关联", NoirButtonKind.Primary) { Name = "AutoLinkSettingsBtn" };
            autoLinkSettingsBtn.Click += async delegate { await AutoLinkGameAsync(); };
            linkSettingsBtn = new NoirPillButton("手动选择目录", NoirButtonKind.Soft) { Name = "LinkSettingsBtn" };
            linkSettingsBtn.Click += async delegate { await LinkGameAsync(); };
            useManagedSettingsBtn = new NoirPillButton("恢复默认安装", NoirButtonKind.Soft) { Name = "UseManagedSettingsBtn" };
            useManagedSettingsBtn.Click += async delegate { await UseManagedAsync(); };
            linkedCard.Controls.AddRange(new Control[]
            {
                linkedCardTitleLbl, linkedCardDescLbl, linkedPathInput,
                autoLinkSettingsBtn, linkSettingsBtn, useManagedSettingsBtn
            });

            // Card 3: Custom Launch Arguments (Player-Friendly, Always Visible)
            launchArgsCard = new NoirCardPanel { SurfaceColor = NoirPalette.PanelBg, BorderColor = NoirPalette.CardBorder, CornerRadiusLogical = 16f };
            launchArgsTitleLbl = new Label { Text = "自定义启动项", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };
            launchArgsDescLbl = new Label { Text = "附加到游戏启动命令末尾的自定义参数（留空则仅使用默认参数），支持引擎开关与 ConVar。", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkSecondary, UseMnemonic = false };
            launchArgsInput = new NoirTextField("自定义启动项", false)
            {
                Name = "LaunchArgsInput",
                Text = settings.CustomLaunchArgs ?? String.Empty,
                Placeholder = "例如：+fps_max 144 -windowed -noborder +cl_showfps 4"
            };
            launchArgsInput.TextChanged += delegate
            {
                if (suppressLaunchArgsSync) return;
                suppressLaunchArgsSync = true;
                try
                {
                    if (homeLaunchArgsBox != null && homeLaunchArgsBox.Text != launchArgsInput.Text)
                        homeLaunchArgsBox.Text = launchArgsInput.Text;
                }
                finally { suppressLaunchArgsSync = false; }
            };
            clearLaunchArgsBtn = new NoirPillButton("清空", NoirButtonKind.Soft) { Name = "ClearLaunchArgsBtn" };
            clearLaunchArgsBtn.Click += delegate
            {
                launchArgsInput.Text = String.Empty;
                PersistLaunchPreferenceQuick();
                settingsStatusLbl.ForeColor = NoirPalette.InkBody;
                settingsStatusLbl.Text = "已清空自定义启动项。";
            };
            launchArgsHintLbl = new Label
            {
                Text = "常用示例：+fps_max 144  |  -windowed -noborder  |  +cl_showfps 4  |  -high",
                BackColor = NoirPalette.PanelBg,
                ForeColor = NoirPalette.InkMuted,
                AutoEllipsis = true,
                UseMnemonic = false
            };
            launchArgsCard.Controls.AddRange(new Control[]
            {
                launchArgsTitleLbl, launchArgsDescLbl, launchArgsInput, clearLaunchArgsBtn, launchArgsHintLbl
            });

            // Card 4: Diagnostics & One-Click Log Upload
            logsCard = new NoirCardPanel { SurfaceColor = NoirPalette.PanelBg, BorderColor = NoirPalette.CardBorder, CornerRadiusLogical = 16f };
            logsCardTitleLbl = new Label { Text = "诊断与日志上报", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };
            logsCardDescLbl = new Label
            {
                Text = "遇到闪退、掉线、下载或热更异常时，可一键收集启动器与游戏日志并发送至官网（自动脱敏隐私信息，不上传原始 .dmp 崩溃转储，单包 ≤ 15 MB）。",
                BackColor = NoirPalette.PanelBg,
                ForeColor = NoirPalette.InkSecondary,
                UseMnemonic = false
            };
            uploadLogsSettingsBtn = new NoirPillButton("一键发送全部日志至官网", NoirButtonKind.Primary) { Name = "UploadLogsSettingsBtn" };
            uploadLogsSettingsBtn.Click += async delegate { await UploadLogsAsync(); };
            openLogsDirBtn = new NoirPillButton("打开日志目录", NoirButtonKind.Ghost) { Name = "OpenLogsDirBtn" };
            openLogsDirBtn.Click += delegate { OpenFolderSafe(LogUploadService.ResolveLogsFolderToOpen(settings, playablePath)); };
            logsUploadStatusLbl = new Label
            {
                Name = "LogsUploadStatusLbl",
                Text = "上传成功后将生成唯一排查单号（R5M-YYYYMMDD-XXXXXX）并自动复制到剪贴板。",
                BackColor = NoirPalette.PanelBg,
                ForeColor = NoirPalette.InkMuted,
                AutoEllipsis = true,
                UseMnemonic = false
            };
            logsCard.Controls.AddRange(new Control[]
            {
                logsCardTitleLbl, logsCardDescLbl, uploadLogsSettingsBtn, openLogsDirBtn, logsUploadStatusLbl
            });

            // Collapsible Advanced Section (Hidden by default so players never see scary catalog/RSA jargon!)
            advancedToggleBtn = new NoirPillButton("▸ 高级设置", NoirButtonKind.Ghost) { Name = "AdvancedSettingsToggle" };
            advancedToggleBtn.Click += delegate
            {
                advancedExpanded = !advancedExpanded;
                advancedToggleBtn.Text = advancedExpanded ? "▾ 收起高级设置" : "▸ 高级设置";
                sourceCard.Visible = advancedExpanded;
                LayoutSettingsPage();
            };

            sourceCard = new NoirCardPanel { SurfaceColor = NoirPalette.PanelBg, BorderColor = NoirPalette.CardBorder, CornerRadiusLogical = 16f, Visible = false };
            sourceCardTitleLbl = new Label { Text = "更新源", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.Ink, UseMnemonic = false };
            sourceCardDescLbl = new Label { Text = "默认无需修改。", BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkSecondary, UseMnemonic = false };
            sourceInput = new NoirTextField("更新服务器地址", false) { Name = "SourceInput", Text = settings.Source ?? String.Empty };
            browseCatalogBtn = new NoirPillButton("选择本地清单", NoirButtonKind.Soft) { Name = "BrowseCatalogBtn" };
            browseCatalogBtn.Click += delegate { BrowseCatalog(); };
            string fp = LauncherService.PublicKeySha256();
            string shortFp = fp.Length > 24 ? fp.Substring(0, 16) + "…" + fp.Substring(fp.Length - 8) : fp;
            keyFingerprintLbl = new Label { Text = "安全校验指纹：" + shortFp, BackColor = NoirPalette.PanelBg, ForeColor = NoirPalette.InkMuted, AutoEllipsis = true, UseMnemonic = false };
            tips.SetToolTip(keyFingerprintLbl, "RSA 公钥 SHA-256：" + fp);
            sourceCard.Controls.AddRange(new Control[] { sourceCardTitleLbl, sourceCardDescLbl, sourceInput, browseCatalogBtn, keyFingerprintLbl });

            saveSettingsBtn = new NoirPillButton("保存更改", NoirButtonKind.Primary) { Name = "SaveSettingsBtn" };
            saveSettingsBtn.Click += async delegate { await SavePreferencesAsync(); };
            settingsStatusLbl = new Label { Name = "SettingsStatusLbl", BackColor = NoirPalette.Bg, ForeColor = NoirPalette.InkSecondary, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, UseMnemonic = false };

            page.Controls.AddRange(new Control[] { settingsHeaderLbl, rootCard, linkedCard, launchArgsCard, logsCard, advancedToggleBtn, sourceCard, saveSettingsBtn, settingsStatusLbl });
        }

        private void ApplyFontsAndLayout()
        {
            heroHeader.DpiScale = dpiScale;
            brandMark.DpiScale = dpiScale;
            brandLabel.Font = fBrand;
            brandTagLabel.Font = fBrandTag;
            floatingDock.DpiScale = dpiScale;
            for (int i = 0; i < 2; i++) { navTiles[i].Font = fNav; navTiles[i].DpiScale = dpiScale; }
            dockDrawerBtn.Font = fNav;
            dockDrawerBtn.DpiScale = dpiScale;
            dockRefreshBtn.DpiScale = dpiScale;
            dockFolderBtn.DpiScale = dpiScale;
            uploadLogsTopBtn.Font = fBtn;
            uploadLogsTopBtn.DpiScale = dpiScale;
            rollbackTopBtn.Font = fBtn;
            rollbackTopBtn.DpiScale = dpiScale;
            checkTopBtn.Font = fBtn;
            checkTopBtn.DpiScale = dpiScale;
            winMinBtn.DpiScale = dpiScale;
            winMaxBtn.DpiScale = dpiScale;
            winCloseBtn.DpiScale = dpiScale;
            bodyHost.DpiScale = dpiScale;
            for (int i = 0; i < 2; i++) pages[i].DpiScale = dpiScale;
            heroTitleLabel.Font = fHeroTitle;
            primaryCtaBtn.Font = fBtnPrimary;
            primaryCtaBtn.DpiScale = dpiScale;
            secondaryCtaBtn.Font = fBtn;
            secondaryCtaBtn.DpiScale = dpiScale;

            homeGlassShell.DpiScale = dpiScale;
            alertCard.DpiScale = dpiScale;
            alertTitleLbl.Font = fSection;
            alertBodyLbl.Font = fSmall;
            alertActionBtn.Font = fBtn;
            alertActionBtn.DpiScale = dpiScale;

            progressCard.DpiScale = dpiScale;
            progTitleLbl.Font = fSection;
            progPctLbl.Font = fPct;
            progBar.DpiScale = dpiScale;
            progMetaLbl.Font = fMonoBold;
            progFileLbl.Font = fMono;
            progPauseBtn.Font = fBtn;
            progPauseBtn.DpiScale = dpiScale;

            editionShowcase.DpiScale = dpiScale;

            controlCard.DpiScale = dpiScale;
            launchHeadLbl.Font = fSection;
            textLangLbl.Font = fSmall;
            textLangBox.Font = fSmall;
            textLangBox.DpiScale = dpiScale;
            textLangBox.ItemHeight = S(22);
            voiceLangLbl.Font = fSmall;
            voiceLangBox.Font = fSmall;
            voiceLangBox.DpiScale = dpiScale;
            voiceLangBox.ItemHeight = S(22);
            portLbl.Font = fSmall;
            portBox.Font = fMono;
            portBox.DpiScale = dpiScale;
            homeLaunchArgsLbl.Font = fSmall;
            homeLaunchArgsBox.Font = fMono;
            homeLaunchArgsBox.DpiScale = dpiScale;

            // Side drawer fonts
            sideDrawer.DpiScale = dpiScale;
            drawerHandle.DpiScale = dpiScale;
            drawerTitleLbl.Font = fSection;
            drawerCloseBtn.Font = fBtn;
            drawerCloseBtn.DpiScale = dpiScale;
            drawerToolsHeadLbl.Font = fSmall;
            drawerAddonsHeadLbl.Font = fSmall;
            addonsPageSummaryLbl.Font = fSmall;
            refreshAddonsBtn.Font = fBtn;
            refreshAddonsBtn.DpiScale = dpiScale;
            addonProgressCard.DpiScale = dpiScale;
            addonProgTitleLbl.Font = fBody;
            addonProgMetaLbl.Font = fMono;
            addonProgBar.DpiScale = dpiScale;
            addonCancelBtn.Font = fBtn;
            addonCancelBtn.DpiScale = dpiScale;
            NoirPillButton[] drawerBtns = { autoLinkDrawerBtn, linkHomeBtn, verifyBtn, repairBtn, trimCacheBtn, useManagedHomeBtn, rescanHomeBtn, uploadLogsDrawerBtn };
            for (int i = 0; i < drawerBtns.Length; i++) { drawerBtns[i].Font = fBtn; drawerBtns[i].DpiScale = dpiScale; }

            // Settings page fonts
            settingsHeaderLbl.Font = fSection;
            rootCard.DpiScale = dpiScale;
            rootCardTitleLbl.Font = fSection;
            rootCardDescLbl.Font = fSmall;
            rootInput.Font = fMono;
            rootInput.DpiScale = dpiScale;
            browseRootBtn.Font = fBtn;
            browseRootBtn.DpiScale = dpiScale;
            openRootBtn.Font = fBtn;
            openRootBtn.DpiScale = dpiScale;
            diskSpaceLbl.Font = fMono;

            linkedCard.DpiScale = dpiScale;
            linkedCardTitleLbl.Font = fSection;
            linkedCardDescLbl.Font = fSmall;
            linkedPathInput.Font = fMono;
            linkedPathInput.DpiScale = dpiScale;

            launchArgsCard.DpiScale = dpiScale;
            launchArgsTitleLbl.Font = fSection;
            launchArgsDescLbl.Font = fSmall;
            launchArgsInput.Font = fMono;
            launchArgsInput.DpiScale = dpiScale;
            launchArgsHintLbl.Font = fMono;

            logsCard.DpiScale = dpiScale;
            logsCardTitleLbl.Font = fSection;
            logsCardDescLbl.Font = fSmall;
            logsUploadStatusLbl.Font = fMono;

            NoirPillButton[] setBtns = { autoLinkSettingsBtn, linkSettingsBtn, useManagedSettingsBtn, clearLaunchArgsBtn, uploadLogsSettingsBtn, openLogsDirBtn, browseCatalogBtn, advancedToggleBtn, saveSettingsBtn };
            for (int i = 0; i < setBtns.Length; i++)
            {
                setBtns[i].Font = (setBtns[i] == saveSettingsBtn || setBtns[i] == autoLinkSettingsBtn || setBtns[i] == uploadLogsSettingsBtn) ? fBtnPrimary : fBtn;
                setBtns[i].DpiScale = dpiScale;
            }

            sourceCard.DpiScale = dpiScale;
            sourceCardTitleLbl.Font = fSection;
            sourceCardDescLbl.Font = fSmall;
            sourceInput.Font = fMono;
            sourceInput.DpiScale = dpiScale;
            keyFingerprintLbl.Font = fMono;
            settingsStatusLbl.Font = fSmall;
            toast.DpiScale = dpiScale;

            RebuildAddonCards();
            LayoutAll();
        }

        // ====================================================================
        // SLIDE-OUT SIDE DRAWER ANIMATION & LAYOUT
        // ====================================================================
        private void ToggleDrawer()
        {
            SetDrawerOpen(!drawerOpen);
        }

        private void SetDrawerOpen(bool open)
        {
            if (drawerOpen == open && ((open && drawerProgress >= 0.999f) || (!open && drawerProgress <= 0.001f)))
                return;
            drawerOpen = open;
            drawerStartProgress = drawerProgress;
            drawerAnimClock.Restart();
            if (drawerHandle != null) drawerHandle.DrawerOpen = open;
            if (dockDrawerBtn != null) dockDrawerBtn.Active = open;
            if (open)
            {
                sideDrawer.Visible = true;
                sideDrawer.BringToFront();
                drawerHandle.BringToFront();
                toast.BringToFront();
                LayoutDrawerContent();
            }
            drawerAnimTimer.Start();
            LayoutDrawerOverlay();
        }

        private void StepDrawerAnimation()
        {
            const float durationMs = 150f;
            float t = Math.Min(1f, (float)drawerAnimClock.ElapsedMilliseconds / durationMs);
            float ease = 1f - (1f - t) * (1f - t) * (1f - t);
            float target = drawerOpen ? 1f : 0f;
            drawerProgress = drawerStartProgress + (target - drawerStartProgress) * ease;

            if (t >= 1f)
            {
                drawerProgress = target;
                drawerAnimTimer.Stop();
                if (!drawerOpen)
                    sideDrawer.Visible = false;
            }
            LayoutDrawerOverlay();
        }

        private void LayoutDrawerOverlay()
        {
            if (sideDrawer == null || drawerHandle == null || ClientSize.Width < 100) return;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int topBarH = S(50);
            int drawerW = Math.Min(w - S(64), S(368));
            int drawerH = Math.Max(S(200), h - topBarH);
            int shownPx = (int)Math.Round(drawerW * drawerProgress);
            int drawerX = w - shownPx;

            if (drawerProgress > 0.005f)
            {
                bool widthChanged = sideDrawer.Width != drawerW;
                sideDrawer.SetBounds(drawerX, topBarH, drawerW, drawerH);
                if (widthChanged) LayoutDrawerContent();
            }

            int handleW = S(26);
            int handleH = S(98);
            int handleY = topBarH + Math.Max(S(40), (drawerH - handleH) / 2 - S(24));
            int handleX = (drawerProgress > 0.005f ? drawerX : w) - handleW;
            drawerHandle.SetBounds(Math.Max(0, handleX), handleY, handleW, handleH);
        }

        private bool IsClickInsideDrawerUi(Point screenPt)
        {
            if (sideDrawer != null && sideDrawer.Visible && sideDrawer.RectangleToScreen(sideDrawer.ClientRectangle).Contains(screenPt))
                return true;
            if (drawerHandle != null && drawerHandle.Visible && drawerHandle.RectangleToScreen(drawerHandle.ClientRectangle).Contains(screenPt))
                return true;
            if (dockDrawerBtn != null && dockDrawerBtn.Visible && dockDrawerBtn.RectangleToScreen(dockDrawerBtn.ClientRectangle).Contains(screenPt))
                return true;
            return false;
        }

        private sealed class OutsideDrawerClickFilter : IMessageFilter
        {
            private const int WM_LBUTTONDOWN = 0x0201;
            private readonly LauncherForm owner;

            internal OutsideDrawerClickFilter(LauncherForm form) { owner = form; }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg == WM_LBUTTONDOWN && owner.drawerOpen && owner.Visible && !owner.IsDisposed)
                {
                    Point pt = Cursor.Position;
                    if (owner.Bounds.Contains(pt) && !owner.IsClickInsideDrawerUi(pt))
                        owner.SetDrawerOpen(false);
                }
                return false;
            }
        }

        private void LayoutDrawerContent()
        {
            if (sideDrawer == null) return;
            int drawerW = Math.Min(Math.Max(S(300), ClientSize.Width - S(60)), S(374));
            int scrollW = sideDrawer.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0;
            int availW = Math.Max(S(240), drawerW - scrollW);
            int padX = S(18);
            int innerW = availW - padX * 2;
            int y = S(16) - sideDrawer.VerticalScroll.Value;

            // Header row
            int closeW = drawerCloseBtn.MeasureIdealWidth(54, 10);
            drawerCloseBtn.SetBounds(padX + innerW - closeW, y, closeW, S(28));
            drawerTitleLbl.SetBounds(padX, y, Math.Max(S(120), innerW - closeW - S(8)), S(28));
            y += S(40);

            // Section 1: Game Maintenance & Linking Buttons
            drawerToolsHeadLbl.SetBounds(padX, y, innerW, S(20));
            y += S(26);

            // Full-width primary auto-detect button
            int btnH = S(34);
            autoLinkDrawerBtn.SetBounds(padX, y, innerW, S(36));
            y += S(36) + S(8);

            // Clean 2-column grid for remaining 6 tools
            NoirPillButton[] gridBtns = { linkHomeBtn, useManagedHomeBtn, verifyBtn, repairBtn, trimCacheBtn, rescanHomeBtn };
            int gap = S(8);
            int colW = (innerW - gap) / 2;
            for (int i = 0; i < gridBtns.Length; i++)
            {
                int col = i % 2;
                int bx = padX + col * (colW + gap);
                gridBtns[i].SetBounds(bx, y, col == 0 ? colW : (innerW - colW - gap), btnH);
                if (col == 1 || i == gridBtns.Length - 1) y += btnH + S(8);
            }
            uploadLogsDrawerBtn.SetBounds(padX, y, innerW, btnH);
            y += btnH + S(14);

            // Section 2: Language & Voice Packs
            int refW = refreshAddonsBtn.MeasureIdealWidth(60, 12);
            refreshAddonsBtn.SetBounds(padX + innerW - refW, y, refW, S(26));
            drawerAddonsHeadLbl.SetBounds(padX, y, Math.Max(S(110), innerW - refW - S(8)), S(26));
            y += S(30);

            Size sumSz = TextRenderer.MeasureText(addonsPageSummaryLbl.Text, fSmall, new Size(innerW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            addonsPageSummaryLbl.SetBounds(padX, y, innerW, sumSz.Height + S(4));
            y += sumSz.Height + S(10);

            if (addonProgressCard.Visible)
            {
                int pPad = S(12);
                int cW = addonCancelBtn.MeasureIdealWidth(58, 10);
                int pH = S(78);
                addonProgressCard.SetBounds(padX, y, innerW, pH);
                addonProgTitleLbl.SetBounds(pPad, S(9), innerW - pPad * 2 - cW - S(8), S(20));
                addonProgBar.SetBounds(pPad, S(31), innerW - pPad * 2 - cW - S(8), S(20));
                addonProgMetaLbl.SetBounds(pPad, S(53), innerW - pPad * 2 - cW - S(8), S(16));
                addonCancelBtn.SetBounds(innerW - pPad - cW, (pH - S(28)) / 2, cW, S(28));
                y += pH + S(10);
            }

            int listY = 0;
            foreach (Control ctrl in addonRowControls)
            {
                int rh = LayoutSingleAddonRow(ctrl, innerW);
                ctrl.SetBounds(0, listY, innerW, rh);
                listY += rh + S(10);
            }
            int listH = Math.Max(S(64), listY);
            addonsListHost.SetBounds(padX, y, innerW, listH);
            y += listH + S(24);

            sideDrawer.AutoScrollMinSize = new Size(0, Math.Max(0, y + sideDrawer.VerticalScroll.Value));
        }

        // ====================================================================
        // MAIN SHELL & PAGE LAYOUTS
        // ====================================================================
        private void LayoutAll()
        {
            if (heroHeader == null || bodyHost == null || floatingDock == null || ClientSize.Width < 100) return;

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            bool isHome = (activePage == 0);

            int headerH = isHome ? S(166) : S(54);
            heroHeader.CenteredHeroVignette = isHome;
            heroHeader.SetBounds(0, 0, w, headerH);

            // Raycast Floating Bottom Glass Dock
            int dockH = S(52);
            int dockBottomMargin = S(14);
            int dockPadX = S(9);
            int dockTileH = S(36);
            int dockTileY = (dockH - dockTileH) / 2;
            int dockGap = S(4);
            int dx = dockPadX;
            for (int i = 0; i < 2; i++)
            {
                int tw = navTiles[i].MeasureIdealWidth();
                navTiles[i].SetBounds(dx, dockTileY, tw, dockTileH);
                dx += tw + dockGap;
            }
            int dockDivX = dx + S(4);
            floatingDock.DividerX = dockDivX;
            dx = dockDivX + S(9);

            int drwW = dockDrawerBtn.MeasureIdealWidth();
            dockDrawerBtn.SetBounds(dx, dockTileY, drwW, dockTileH);
            dx += drwW + dockGap;

            int iconTileW = dockRefreshBtn.MeasureIdealWidth();
            dockRefreshBtn.SetBounds(dx, dockTileY, iconTileW, dockTileH);
            dx += iconTileW + dockGap;
            dockFolderBtn.SetBounds(dx, dockTileY, iconTileW, dockTileH);
            dx += iconTileW + dockPadX;

            int dockW = dx;
            floatingDock.SetBounds(Math.Max(S(12), (w - dockW) / 2), h - dockBottomMargin - dockH, dockW, dockH);

            int dockReserve = dockH + dockBottomMargin + S(6);
            bodyHost.SetBounds(0, headerH, w, Math.Max(100, h - headerH - dockReserve));

            // Unified Minimalist Top Chrome Row inside Fluted Glass Header (zero green dots, zero status strip)
            int topY = S(11);
            int topH = S(32);
            int leftEdge = S(20);
            int markSz = S(22);
            brandMark.SetBounds(leftEdge, topY + (topH - markSz) / 2, markSz, markSz);

            int brandMeasured = TextRenderer.MeasureText(brandLabel.Text ?? "R5M", fBrand,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            int brandW = Math.Max(S(46), brandMeasured + S(6));
            brandLabel.SetBounds(brandMark.Right + S(8), topY, brandW, topH);

            int tagMeasured = TextRenderer.MeasureText(brandTagLabel.Text ?? "V1.0", fBrandTag,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            brandTagLabel.SetBounds(brandLabel.Right + S(4), topY + S(2), tagMeasured + S(8), topH);

            // Monochrome Noir window controls anchored flush top-right
            int capW = S(34);
            int capH = topH;
            int capGap = S(4);
            int capRight = w - S(14);
            winCloseBtn.SetBounds(capRight - capW, topY, capW, capH);
            winMaxBtn.SetBounds(winCloseBtn.Left - capGap - capW, topY, capW, capH);
            winMinBtn.SetBounds(winMaxBtn.Left - capGap - capW, topY, capW, capH);

            int dividerX = winMinBtn.Left - S(11);
            int checkW = checkTopBtn.MeasureIdealWidth(80, 14);
            checkTopBtn.SetBounds(dividerX - S(11) - checkW, topY, checkW, topH);
            int rbW = rollbackTopBtn.MeasureIdealWidth(80, 14);
            rollbackTopBtn.SetBounds(checkTopBtn.Left - S(8) - rbW, topY, rbW, topH);
            int logW = uploadLogsTopBtn.MeasureIdealWidth(80, 14);
            uploadLogsTopBtn.SetBounds(rollbackTopBtn.Left - S(8) - logW, topY, logW, topH);
            heroHeader.SetChromeDivider(dividerX, topY + S(7), topH - S(14));

            // xAI Centered Hero Stage on Home Page (title + dual pill CTAs only, zero clutter)
            heroTitleLabel.Visible = isHome;
            primaryCtaBtn.Visible = isHome;
            bool showSecCta = isHome && !String.IsNullOrEmpty(secondaryCtaBtn.Text);
            secondaryCtaBtn.Visible = showSecCta;

            if (isHome)
            {
                int heroTextW = Math.Min(w - S(72), S(760));
                int heroLeft = (w - heroTextW) / 2;
                heroTitleLabel.SetBounds(heroLeft, S(56), heroTextW, S(38));

                int ctaH = S(38);
                int primaryW = primaryCtaBtn.MeasureIdealWidth(138, 28);
                int secW = showSecCta ? secondaryCtaBtn.MeasureIdealWidth(104, 18) : 0;
                int ctaGap = showSecCta ? S(10) : 0;
                int totalCtaW = primaryW + secW + ctaGap;
                int ctaLeft = (w - totalCtaW) / 2;
                int ctaY = S(108);
                primaryCtaBtn.SetBounds(ctaLeft, ctaY, primaryW, ctaH);
                if (showSecCta)
                    secondaryCtaBtn.SetBounds(primaryCtaBtn.Right + ctaGap, ctaY + S(1), secW, S(36));
            }

            for (int i = 0; i < 2; i++)
                pages[i].SetBounds(0, 0, bodyHost.Width, bodyHost.Height);

            LayoutHomePage();
            LayoutSettingsPage();
            LayoutDrawerContent();
            LayoutDrawerOverlay();
        }

        private void LayoutHomePage()
        {
            Panel page = pages[0];
            int scrollW = page.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0;
            int availW = Math.Max(S(320), page.ClientSize.Width - scrollW);
            int contentW = Math.Min(availW - S(64), S(880));
            int left = Math.Max(S(24), (availW - contentW) / 2);
            int scrollTop = S(12) - page.VerticalScroll.Value;

            homeGlassShell.HeaderBandHeight = 0;
            homeGlassShell.FooterBandHeight = 0;

            int innerY = S(14);
            int innerPadX = S(16);
            int innerW = contentW - innerPadX * 2;

            // 1. Alert card (when visible)
            if (alertCard.Visible)
            {
                int aPadX = S(16), aPadY = S(10);
                int btnReserve = alertActionBtn.Visible ? alertActionBtn.MeasureIdealWidth(90, 14) + S(12) : 0;
                int textW = Math.Max(S(160), innerW - aPadX * 2 - btnReserve - S(8));
                Size tSz = TextRenderer.MeasureText(alertTitleLbl.Text, fSection, new Size(textW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                Size bSz = TextRenderer.MeasureText(alertBodyLbl.Text, fSmall, new Size(textW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                int aH = Math.Max(S(58), aPadY * 2 + tSz.Height + S(4) + bSz.Height + S(4));
                alertCard.SetBounds(innerPadX, innerY, innerW, aH);
                alertTitleLbl.SetBounds(aPadX + S(4), aPadY, textW, tSz.Height + S(2));
                alertBodyLbl.SetBounds(aPadX + S(4), aPadY + tSz.Height + S(4), textW, bSz.Height + S(4));
                if (alertActionBtn.Visible)
                {
                    int bw = alertActionBtn.MeasureIdealWidth(90, 14);
                    int bh = S(32);
                    alertActionBtn.SetBounds(innerW - aPadX - bw, (aH - bh) / 2, bw, bh);
                }
                innerY += aH + S(12);
            }

            // 2. Live Progress card (when downloading, verifying, or paused)
            if (progressCard.Visible)
            {
                int pPadX = S(16), pPadY = S(12);
                int pInnerW = innerW - pPadX * 2;
                int pctW = S(80);
                int titleH = S(22);
                int barH = S(24);
                int metaH = S(20);
                int fileH = S(18);
                int pauseW = progPauseBtn.Visible ? progPauseBtn.MeasureIdealWidth(82, 14) : 0;
                int pauseH = S(30);

                int pH = pPadY + titleH + S(6) + barH + S(6) + metaH + S(3) + fileH + pPadY;
                progressCard.SetBounds(innerPadX, innerY, innerW, pH);
                progTitleLbl.SetBounds(pPadX, pPadY, Math.Max(S(140), pInnerW - pctW - S(8)), titleH);
                progPctLbl.SetBounds(pPadX + pInnerW - pctW, pPadY, pctW, titleH);
                progBar.SetBounds(pPadX, pPadY + titleH + S(6), pInnerW, barH);

                int metaY = pPadY + titleH + S(6) + barH + S(6);
                int textRight = progPauseBtn.Visible ? pInnerW - pauseW - S(12) : pInnerW;
                progMetaLbl.SetBounds(pPadX, metaY, Math.Max(S(140), textRight), metaH);
                progFileLbl.SetBounds(pPadX, metaY + metaH + S(3), Math.Max(S(140), textRight), fileH);
                if (progPauseBtn.Visible)
                    progPauseBtn.SetBounds(pPadX + pInnerW - pauseW, metaY + (metaH + fileH + S(3) - pauseH) / 2, pauseW, pauseH);
                innerY += pH + S(12);
            }

            // 3. Clean 2-Column Stage: Left Single Edition Showcase | Right Launch Preferences
            int stageTop = innerY;
            bool sideBySide = contentW >= S(700);
            int editionMinH = S(168);

            if (sideBySide)
            {
                int splitX = (int)Math.Round(contentW * 0.54);
                int rightX = splitX + S(1);
                int rightW = contentW - rightX - S(4);
                int ctrlH = LayoutControlInspector(rightW);
                int stageH = Math.Max(editionMinH, ctrlH);

                editionShowcase.SetBounds(S(4), stageTop, splitX - S(8), stageH);
                controlCard.SetBounds(rightX, stageTop, rightW, stageH);
                homeGlassShell.SetSplitDivider(splitX, stageTop + S(16), stageTop + stageH - S(16));
                innerY = stageTop + stageH + S(14);
            }
            else
            {
                homeGlassShell.SetSplitDivider(-1, 0, 0);
                editionShowcase.SetBounds(S(4), stageTop, contentW - S(8), editionMinH);
                innerY = stageTop + editionMinH + S(8);
                int ctrlH = LayoutControlInspector(contentW - S(8));
                controlCard.SetBounds(S(4), innerY, contentW - S(8), ctrlH);
                innerY += ctrlH + S(14);
            }

            int shellH = innerY;
            // Vertically center the glass card nicely inside bodyHost when no scrollbar is needed
            int bodyAvailH = page.ClientSize.Height;
            if (!alertCard.Visible && !progressCard.Visible && bodyAvailH > shellH + S(28))
                scrollTop = Math.Max(S(12), (bodyAvailH - shellH) / 2 - S(8));

            homeGlassShell.SetBounds(left, scrollTop, contentW, shellH);
            int totalScrollH = scrollTop + page.VerticalScroll.Value + shellH + S(16);
            page.AutoScrollMinSize = new Size(0, Math.Max(0, totalScrollH));
        }

        private int LayoutControlInspector(int width)
        {
            int padX = S(22);
            int padY = S(18);
            int innerW = Math.Max(S(180), width - padX * 2);
            int cy = padY;

            launchHeadLbl.SetBounds(padX, cy, innerW, S(24));
            cy += S(34);

            int lblW = S(88);
            int fieldW = Math.Max(S(120), innerW - lblW - S(10));
            int fieldH = S(32);
            int fieldGap = S(11);

            textLangLbl.SetBounds(padX, cy, lblW, fieldH);
            textLangBox.SetBounds(padX + lblW + S(10), cy, fieldW, fieldH);
            cy += fieldH + fieldGap;

            voiceLangLbl.SetBounds(padX, cy, lblW, fieldH);
            voiceLangBox.SetBounds(padX + lblW + S(10), cy, fieldW, fieldH);
            cy += fieldH + fieldGap;

            portLbl.SetBounds(padX, cy, lblW, fieldH);
            portBox.SetBounds(padX + lblW + S(10), cy, fieldW, fieldH);
            cy += fieldH + fieldGap;

            homeLaunchArgsLbl.SetBounds(padX, cy, lblW, fieldH);
            homeLaunchArgsBox.SetBounds(padX + lblW + S(10), cy, fieldW, fieldH);
            cy += fieldH + padY;
            return cy;
        }

        private int LayoutSingleAddonRow(Control rowControl, int width)
        {
            var card = rowControl as NoirCardPanel;
            if (card == null)
            {
                rowControl.Size = new Size(width, S(54));
                return S(54);
            }
            card.DpiScale = dpiScale;
            var tag = card.Tag as AddonRowHandles;
            if (tag == null) return S(72);

            int padX = S(14), padY = S(12);
            int textW = Math.Max(S(140), width - padX * 2);

            Size titleSz = TextRenderer.MeasureText(tag.TitleLbl.Text, fBody, new Size(textW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            Size metaSz = TextRenderer.MeasureText(tag.MetaLbl.Text, fMono, new Size(textW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            Size noteSz = TextRenderer.MeasureText(tag.NoteLbl.Text, fSmall, new Size(textW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);

            int ty = padY;
            tag.TitleLbl.SetBounds(padX, ty, textW, titleSz.Height + S(2));
            ty += titleSz.Height + S(3);
            tag.MetaLbl.SetBounds(padX, ty, textW, metaSz.Height + S(2));
            ty += metaSz.Height + S(4);
            if (!String.IsNullOrWhiteSpace(tag.NoteLbl.Text))
            {
                tag.NoteLbl.Visible = true;
                tag.NoteLbl.SetBounds(padX, ty, textW, noteSz.Height + S(3));
                ty += noteSz.Height + S(6);
            }
            else
            {
                tag.NoteLbl.Visible = false;
                ty += S(4);
            }

            int btnH = S(28), gap = S(7);
            int wInst = tag.InstallBtn.MeasureIdealWidth(64, 12);
            int wVer = tag.VerifyBtn.MeasureIdealWidth(56, 12);
            int wRem = tag.RemoveBtn.MeasureIdealWidth(66, 12);
            int bx = padX;
            tag.InstallBtn.SetBounds(bx, ty, wInst, btnH); bx += wInst + gap;
            tag.VerifyBtn.SetBounds(bx, ty, wVer, btnH); bx += wVer + gap;
            tag.RemoveBtn.SetBounds(bx, ty, wRem, btnH);
            return ty + btnH + padY;
        }

        private void LayoutSettingsPage()
        {
            Panel page = pages[1];
            int scrollW = page.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0;
            int availW = Math.Max(S(320), page.ClientSize.Width - scrollW);
            int contentW = Math.Min(availW - S(64), S(780));
            int left = Math.Max(S(24), (availW - contentW) / 2);
            int y = S(12) - page.VerticalScroll.Value;

            // Top Settings Header Row
            int saveW = saveSettingsBtn.MeasureIdealWidth(104, 18);
            int saveH = S(32);
            saveSettingsBtn.SetBounds(left + contentW - saveW, y, saveW, saveH);
            settingsHeaderLbl.SetBounds(left, y, S(120), saveH);
            int statusX = settingsHeaderLbl.Right + S(10);
            int statusW = Math.Max(S(80), saveSettingsBtn.Left - statusX - S(12));
            settingsStatusLbl.SetBounds(statusX, y, statusW, saveH);
            y += saveH + S(12);

            // Card 1: Game Install Location
            int padX = S(18), padY = S(13);
            int innerW = contentW - padX * 2;
            int inputH = S(32), btnH = S(32);

            int cy = padY;
            rootCardTitleLbl.SetBounds(padX, cy, innerW, S(22)); cy += S(23);
            Size d2 = TextRenderer.MeasureText(rootCardDescLbl.Text, fSmall, new Size(innerW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            rootCardDescLbl.SetBounds(padX, cy, innerW, d2.Height + S(3)); cy += d2.Height + S(8);
            int bw2 = browseRootBtn.MeasureIdealWidth(84, 14);
            int bw3 = openRootBtn.MeasureIdealWidth(90, 14);
            rootInput.SetBounds(padX, cy, Math.Max(S(160), innerW - bw2 - bw3 - S(18)), inputH);
            browseRootBtn.SetBounds(rootInput.Right + S(10), cy, bw2, btnH);
            openRootBtn.SetBounds(browseRootBtn.Right + S(8), cy, bw3, btnH);
            cy += inputH + S(8);
            diskSpaceLbl.SetBounds(padX, cy, innerW, S(18)); cy += S(18) + padY;
            rootCard.SetBounds(left, y, contentW, cy);
            y += cy + S(10);

            // Card 2: Existing Game Auto & Manual Linking
            cy = padY;
            linkedCardTitleLbl.SetBounds(padX, cy, innerW, S(22)); cy += S(23);
            Size d3 = TextRenderer.MeasureText(linkedCardDescLbl.Text, fSmall, new Size(innerW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            linkedCardDescLbl.SetBounds(padX, cy, innerW, d3.Height + S(3)); cy += d3.Height + S(8);
            linkedPathInput.SetBounds(padX, cy, innerW, inputH); cy += inputH + S(10);
            NoirPillButton[] lBtns = { autoLinkSettingsBtn, linkSettingsBtn, useManagedSettingsBtn };
            int bx = padX;
            for (int i = 0; i < lBtns.Length; i++)
            {
                int wThis = lBtns[i].MeasureIdealWidth(96, 15);
                if (bx > padX && bx + wThis > padX + innerW) { bx = padX; cy += btnH + S(7); }
                lBtns[i].SetBounds(bx, cy, wThis, btnH);
                bx += wThis + S(8);
            }
            cy += btnH + padY;
            linkedCard.SetBounds(left, y, contentW, cy);
            y += cy + S(10);

            // Card 3: Custom Launch Arguments
            cy = padY;
            launchArgsTitleLbl.SetBounds(padX, cy, innerW, S(22)); cy += S(23);
            Size d4 = TextRenderer.MeasureText(launchArgsDescLbl.Text, fSmall, new Size(innerW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            launchArgsDescLbl.SetBounds(padX, cy, innerW, d4.Height + S(3)); cy += d4.Height + S(8);
            int bwClear = clearLaunchArgsBtn.MeasureIdealWidth(72, 14);
            launchArgsInput.SetBounds(padX, cy, Math.Max(S(180), innerW - bwClear - S(10)), inputH);
            clearLaunchArgsBtn.SetBounds(launchArgsInput.Right + S(10), cy, bwClear, btnH);
            cy += inputH + S(8);
            launchArgsHintLbl.SetBounds(padX, cy, innerW, S(18)); cy += S(18) + padY;
            launchArgsCard.SetBounds(left, y, contentW, cy);
            y += cy + S(10);

            // Card 4: Diagnostics & One-Click Log Upload
            cy = padY;
            logsCardTitleLbl.SetBounds(padX, cy, innerW, S(22)); cy += S(23);
            Size dLogs = TextRenderer.MeasureText(logsCardDescLbl.Text, fSmall, new Size(innerW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            logsCardDescLbl.SetBounds(padX, cy, innerW, dLogs.Height + S(3)); cy += dLogs.Height + S(10);
            int bwUpload = uploadLogsSettingsBtn.MeasureIdealWidth(176, 18);
            int bwOpenLogs = openLogsDirBtn.MeasureIdealWidth(104, 14);
            uploadLogsSettingsBtn.SetBounds(padX, cy, bwUpload, btnH);
            if (padX + bwUpload + S(10) + bwOpenLogs <= padX + innerW)
            {
                openLogsDirBtn.SetBounds(uploadLogsSettingsBtn.Right + S(10), cy, bwOpenLogs, btnH);
                cy += btnH + S(8);
            }
            else
            {
                cy += btnH + S(7);
                openLogsDirBtn.SetBounds(padX, cy, bwOpenLogs, btnH);
                cy += btnH + S(8);
            }
            logsUploadStatusLbl.SetBounds(padX, cy, innerW, S(18)); cy += S(18) + padY;
            logsCard.SetBounds(left, y, contentW, cy);
            y += cy + S(10);

            // Collapsible Advanced Update Source Toggle
            int advW = advancedToggleBtn.MeasureIdealWidth(210, 12);
            advancedToggleBtn.SetBounds(left, y, advW, S(28));
            y += S(32);

            if (advancedExpanded && sourceCard.Visible)
            {
                cy = padY;
                sourceCardTitleLbl.SetBounds(padX, cy, innerW, S(22)); cy += S(23);
                Size d1 = TextRenderer.MeasureText(sourceCardDescLbl.Text, fSmall, new Size(innerW, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                sourceCardDescLbl.SetBounds(padX, cy, innerW, d1.Height + S(3)); cy += d1.Height + S(8);
                int bw1 = browseCatalogBtn.MeasureIdealWidth(100, 14);
                sourceInput.SetBounds(padX, cy, Math.Max(S(180), innerW - bw1 - S(10)), inputH);
                browseCatalogBtn.SetBounds(padX + innerW - bw1, cy, bw1, btnH);
                cy += inputH + S(8);
                keyFingerprintLbl.SetBounds(padX, cy, innerW, S(18)); cy += S(18) + padY;
                sourceCard.SetBounds(left, y, contentW, cy);
                y += cy + S(10);
            }

            page.AutoScrollMinSize = new Size(0, Math.Max(0, y + page.VerticalScroll.Value + S(8)));
        }

        private void SelectPage(int index)
        {
            if (index < 0 || index >= 2) index = 0;
            activePage = index;
            for (int i = 0; i < 2; i++)
            {
                bool active = i == index;
                pages[i].Visible = active;
                navTiles[i].Active = active;
            }
            pages[index].BringToFront();
            if (index == 1) UpdateDiskSpaceReadout();
            LayoutAll();
        }

        // ====================================================================
        // STARTUP & STATE REFRESH (TRUTHFUL CATALOG + LOCAL DISK + PARTIAL STATE)
        // ====================================================================
        private async Task StartupRefreshAsync()
        {
            bool prewarmApplied = startupPrewarmHandled || TryApplyCompletedStartupProbe();
            startupPrewarmHandled = false;
            if (prewarmApplied)
            {
                if (!IsDisposed && !closeWhenDone)
                    BeginBackgroundRefreshIfConfigured(false);
            }
            else
            {
                await RefreshAllAsync(false);
            }
            if (!String.IsNullOrWhiteSpace(postUpdatedVersion))
                ShowToast("启动器已更新至 v" + postUpdatedVersion);
            if (!IsDisposed && !closeWhenDone)
                updatePollTimer.Start();
            await CheckAndShowCrashNoticeAsync(ResolveCrashInspectionRoot());
        }

        private bool TryApplyCompletedStartupProbe()
        {
            Task<LocalGameProbeResult> prewarm = startupFastProbe;
            if (prewarm == null || !prewarm.IsCompleted) return false;
            startupFastProbe = null;
            try
            {
                LocalGameProbeResult preSnap = prewarm.Result;
                if (preSnap != null &&
                    String.Equals(preSnap.Root ?? String.Empty, settings.Root ?? String.Empty, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(preSnap.Linked ?? String.Empty, settings.Game ?? String.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyLocalGameProbeSnapshot(preSnap);
                    RefreshComputedUi();
                    return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        private void BeginBackgroundRefreshIfConfigured(bool showToastOnSuccess)
        {
            if (IsDisposed || closeWhenDone) return;
            if (!String.IsNullOrWhiteSpace(settings.Source))
            {
                var _ = RunBackgroundCatalogAndUpdatesAsync(
                    reportCatalogErrorToBanner: true,
                    toastOnNewDetection: false,
                    toastOnSuccess: showToastOnSuccess);
            }
            else
            {
                catalog = null;
                catalogErrorMessage = null;
                catalogOfflineError = false;
                if (showToastOnSuccess) ShowToast("已刷新本地游戏状态");
                RefreshComputedUi();
            }
        }

        private void ConfigureUpdatePollInterval()
        {
            int intervalMs = 120000;
            string env = Environment.GetEnvironmentVariable("R5M_UPDATE_POLL_MS");
            int parsed;
            if (!String.IsNullOrWhiteSpace(env) &&
                Int32.TryParse(env.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            {
                intervalMs = Math.Max(2000, Math.Min(3600000, parsed));
            }
            updatePollTimer.Interval = intervalMs;
        }

        private void CancelBackgroundPoll()
        {
            CancellationTokenSource cts = pollCts;
            if (cts != null)
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }

        private sealed class HotfixPlanSnapshot
        {
            public HotfixRollbackSnapshot Rollback;
            public HotfixSkipRecord Skip;
            public GameHotfixPlan Plan;
        }

        private sealed class AddonVoiceSnapshot
        {
            public string TargetPath;
            public readonly Dictionary<string, InstalledAddonReceipt> Addons =
                new Dictionary<string, InstalledAddonReceipt>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, VoicePackStatus> VoiceStatuses =
                new Dictionary<string, VoicePackStatus>(StringComparer.OrdinalIgnoreCase);
            public bool HasEnVoice;
            public bool HasZhVoice;
        }

        private sealed class DiskSpaceSnapshot
        {
            public string Path;
            public bool IsReady;
            public long AvailableFreeBytes;
            public bool HasError;
        }

        private static HotfixPlanSnapshot ComputeHotfixPlanSnapshot(string targetPath, GameHotfixManifest mf, CancellationToken token)
        {
            var res = new HotfixPlanSnapshot();
            if (String.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
                return res;
            try { res.Rollback = LauncherService.InspectHotfixRollback(targetPath); }
            catch (Exception) { }
            try { res.Skip = LauncherService.ReadHotfixSkip(targetPath); }
            catch (Exception) { }
            if (mf != null)
            {
                try { res.Plan = LauncherService.PlanGameHotfix(targetPath, mf, token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { }
            }
            return res;
        }

        private static AddonVoiceSnapshot ComputeAddonVoiceSnapshot(string targetPath, VoicePackManifest vpManifest, CancellationToken token)
        {
            var snap = new AddonVoiceSnapshot { TargetPath = targetPath };
            if (String.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
                return snap;
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (InstalledAddonReceipt rec in AddonManager.ListInstalled(targetPath))
                    snap.Addons[rec.id] = rec;
            }
            catch (IOException) { }
            catch (InvalidDataException) { }

            try { snap.HasEnVoice = VoicePackManager.HasFullVoiceFiles(targetPath, "english"); }
            catch (IOException) { }
            try { snap.HasZhVoice = VoicePackManager.HasFullVoiceFiles(targetPath, "mandarin"); }
            catch (IOException) { }

            if (vpManifest != null && vpManifest.Packs != null)
            {
                foreach (VoicePackSpec vp in vpManifest.Packs)
                {
                    token.ThrowIfCancellationRequested();
                    try { snap.VoiceStatuses[vp.Id] = VoicePackManager.InspectStatus(targetPath, vp); }
                    catch (IOException) { }
                    catch (InvalidDataException) { }
                }
            }
            return snap;
        }

        private static DiskSpaceSnapshot ProbeDiskSpace(string path)
        {
            string trimmed = path != null ? path.Trim() : String.Empty;
            var res = new DiskSpaceSnapshot { Path = trimmed };
            if (!IsLocalAbsolute(trimmed))
                return res;
            try
            {
                string vol = Path.GetPathRoot(trimmed);
                var drive = new DriveInfo(vol);
                res.IsReady = drive.IsReady;
                if (drive.IsReady)
                    res.AvailableFreeBytes = drive.AvailableFreeSpace;
            }
            catch (IOException) { res.HasError = true; }
            catch (ArgumentException) { res.HasError = true; }
            catch (UnauthorizedAccessException) { res.HasError = true; }
            return res;
        }

        private void ApplyHotfixPlanSnapshot(string expectedPath, GameHotfixManifest expectedMf, HotfixPlanSnapshot snap)
        {
            if (!String.Equals(playablePath ?? String.Empty, expectedPath ?? String.Empty, StringComparison.OrdinalIgnoreCase))
                return;
            rollbackSnapshot = snap != null ? snap.Rollback : null;
            rollbackSkipRecord = snap != null ? snap.Skip : null;
            if (expectedMf == gameHotfixManifest)
                gameHotfixPlan = snap != null ? snap.Plan : null;
        }

        private void ApplyDiskSpaceSnapshot(DiskSpaceSnapshot snap)
        {
            if (snap == null) return;
            cachedDiskSpace = snap;
            UpdateDiskSpaceReadout();
        }

        private Task PollUpdatesBackgroundAsync()
        {
            return RunBackgroundCatalogAndUpdatesAsync(
                reportCatalogErrorToBanner: false,
                toastOnNewDetection: true,
                toastOnSuccess: false);
        }

        private async Task RunBackgroundCatalogAndUpdatesAsync(
            bool reportCatalogErrorToBanner,
            bool toastOnNewDetection,
            bool toastOnSuccess)
        {
            if (IsDisposed || closeWhenDone || operation != null) return;
            if (updatePollInFlight)
            {
                if (!reportCatalogErrorToBanner) return;
                Task prevTask = pollTask;
                CancelBackgroundPoll();
                if (prevTask != null)
                {
                    try { await prevTask; }
                    catch (Exception) { }
                }
                if (IsDisposed || closeWhenDone || operation != null || updatePollInFlight) return;
            }
            string source = settings.Source;
            if (String.IsNullOrWhiteSpace(source)) return;

            updatePollInFlight = true;
            bgUpdateCheckInFlight = reportCatalogErrorToBanner;
            var cts = new CancellationTokenSource();
            pollCts = cts;
            if (bgUpdateCheckInFlight)
                RefreshComputedUi();

            Task running = RunBackgroundCatalogAndUpdatesCoreAsync(
                cts,
                source,
                reportCatalogErrorToBanner,
                toastOnNewDetection,
                toastOnSuccess);
            pollTask = running;
            await running;
        }

        private async Task RunBackgroundCatalogAndUpdatesCoreAsync(
            CancellationTokenSource cts,
            string source,
            bool reportCatalogErrorToBanner,
            bool toastOnNewDetection,
            bool toastOnSuccess)
        {
            try
            {
                CancellationToken token = cts.Token;
                bool needCatalogFetch = reportCatalogErrorToBanner || (catalog == null);
                bool needVoiceFetch = reportCatalogErrorToBanner || (voicePackManifest == null);
                CatalogSnapshot recoveredCatalog = null;
                Dictionary<string, string> recoveredErrors = null;
                Exception catalogFetchError = null;
                LauncherUpdateSpec lu = null;
                GameHotfixManifest hf = null;
                VoicePackManifest vp = null;
                string currentPlayable = playablePath;
                VoicePackManifest currentVpManifest = voicePackManifest;
                string managedRoot = settings.Root;
                HotfixPlanSnapshot hfSnap = null;
                AddonVoiceSnapshot avSnap = null;
                InstallProgressSnapshot recoveredProgress = null;
                DiskSpaceSnapshot diskSnap = null;

                await Task.Run(delegate
                {
                    if (needCatalogFetch)
                    {
                        try { recoveredCatalog = LauncherService.LoadCatalog(source, token, out recoveredErrors); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { recoveredCatalog = null; catalogFetchError = ex; }
                    }
                    try { lu = LauncherService.CheckLauncherUpdate(source, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { lu = null; }

                    try { hf = LauncherService.FetchGameHotfix(source, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { hf = null; }

                    if (needVoiceFetch)
                    {
                        try { vp = LauncherService.FetchVoicePacks(source, token); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) { vp = null; }
                    }

                    if (!String.IsNullOrWhiteSpace(currentPlayable))
                    {
                        if (hf != null)
                            hfSnap = ComputeHotfixPlanSnapshot(currentPlayable, hf, token);
                        VoicePackManifest effectiveVp = vp ?? currentVpManifest;
                        if (vp != null || (reportCatalogErrorToBanner && effectiveVp != null))
                            avSnap = ComputeAddonVoiceSnapshot(currentPlayable, effectiveVp, token);
                    }
                    if (recoveredCatalog != null && !String.IsNullOrWhiteSpace(managedRoot))
                    {
                        Release rel;
                        if (recoveredCatalog.Releases != null && recoveredCatalog.Releases.TryGetValue(SingleTierId, out rel) && rel != null)
                            recoveredProgress = LauncherService.InspectSelection(managedRoot, rel);
                        diskSnap = ProbeDiskSpace(managedRoot);
                    }
                }, token);

                if (token.IsCancellationRequested || IsDisposed || closeWhenDone || operation != null) return;

                bgUpdateCheckInFlight = false;
                bool uiChanged = reportCatalogErrorToBanner;
                if (vp != null || avSnap != null)
                {
                    if (vp != null) voicePackManifest = vp;
                    ++addonsRefreshGeneration;
                    if (avSnap != null && String.Equals(playablePath, currentPlayable, StringComparison.OrdinalIgnoreCase))
                        ApplyAddonVoiceSnapshot(avSnap);
                    else
                        RebuildAddonCards();
                    uiChanged = true;
                }
                if (needCatalogFetch)
                {
                    if (recoveredCatalog != null)
                    {
                        catalog = recoveredCatalog;
                        preflightErrors = recoveredErrors ?? new Dictionary<string, string>(StringComparer.Ordinal);
                        catalogAddons = recoveredCatalog.Addons ?? new List<AddonSpec>();
                        catalogErrorMessage = null;
                        catalogOfflineError = false;
                        if (alertCard.Tag as string == "error") ClearAlert();
                        RebuildAddonCards();
                        if (recoveredProgress != null) selectedProgress = recoveredProgress;
                        if (diskSnap != null) ApplyDiskSpaceSnapshot(diskSnap);
                        else UpdateDiskSpaceReadout();
                        uiChanged = true;
                    }
                    else if (reportCatalogErrorToBanner && catalogFetchError != null)
                    {
                        catalog = null;
                        preflightErrors = new Dictionary<string, string>(StringComparer.Ordinal);
                        catalogAddons = new List<AddonSpec>();
                        catalogErrorMessage = catalogFetchError.Message;
                        catalogOfflineError = IsNetworkOrOfflineError(catalogFetchError);
                        PresentClassifiedError(catalogFetchError);
                        uiChanged = true;
                    }
                }

                bool newLauncherDetected = false;
                if (lu != null || reportCatalogErrorToBanner)
                {
                    bool changed = (lu == null) != (launcherUpdate == null) ||
                        (lu != null && launcherUpdate != null && (
                            !String.Equals(launcherUpdate.Version, lu.Version, StringComparison.Ordinal) ||
                            !String.Equals(launcherUpdate.Sha256, lu.Sha256, StringComparison.OrdinalIgnoreCase) ||
                            launcherUpdate.IsNewer != lu.IsNewer));
                    launcherUpdate = lu;
                    if (changed) uiChanged = true;
                    if (lu != null && lu.IsNewer)
                    {
                        if (!toastOnNewDetection)
                        {
                            lastNotifiedLauncherVersion = lu.Version;
                        }
                        else if (!String.Equals(lastNotifiedLauncherVersion, lu.Version, StringComparison.Ordinal))
                        {
                            lastNotifiedLauncherVersion = lu.Version;
                            newLauncherDetected = true;
                        }
                    }
                }

                bool newHotfixDetected = false;
                if (String.Equals(playablePath, currentPlayable, StringComparison.OrdinalIgnoreCase) &&
                    (hf != null || reportCatalogErrorToBanner))
                {
                    string prevEffectiveId = gameHotfixPlan != null && gameHotfixPlan.IsEffectiveNeeded && gameHotfixManifest != null
                        ? gameHotfixManifest.Id : null;
                    bool hadSkipped = gameHotfixPlan != null && gameHotfixPlan.IsSkipped;
                    gameHotfixManifest = hf;
                    ++hotfixPlanGeneration;
                    ApplyHotfixPlanSnapshot(currentPlayable, hf, hf != null ? hfSnap : null);
                    string nextEffectiveId = gameHotfixPlan != null && gameHotfixPlan.IsEffectiveNeeded && gameHotfixManifest != null
                        ? gameHotfixManifest.Id : null;
                    bool nextSkipped = gameHotfixPlan != null && gameHotfixPlan.IsSkipped;
                    if (!String.Equals(prevEffectiveId, nextEffectiveId, StringComparison.Ordinal) || hadSkipped != nextSkipped)
                        uiChanged = true;
                    if (nextEffectiveId != null)
                    {
                        if (!toastOnNewDetection)
                        {
                            lastNotifiedHotfixId = nextEffectiveId;
                        }
                        else if (!String.Equals(lastNotifiedHotfixId, nextEffectiveId, StringComparison.Ordinal))
                        {
                            lastNotifiedHotfixId = nextEffectiveId;
                            newHotfixDetected = true;
                        }
                    }
                }

                if (uiChanged || newLauncherDetected || newHotfixDetected)
                {
                    ShowLauncherUpdateBannerIfNeeded();
                    RefreshComputedUi();
                }

                if (recoveredCatalog != null || hf != null)
                    QueueBackgroundDiskOptimization(onlyOnce: true);

                if (toastOnNewDetection)
                {
                    if (newLauncherDetected)
                        ShowToast("发现启动器更新 v" + launcherUpdate.Version);
                    else if (newHotfixDetected)
                        ShowToast("发现游戏热更新 v" + gameHotfixManifest.Version + "（" + Bytes(gameHotfixPlan.DownloadBytes) + "）");
                }
                else if (toastOnSuccess && catalogErrorMessage == null)
                {
                    ShowToast("已刷新本地游戏与版本状态");
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                if (pollCts == cts) pollCts = null;
                pollTask = null;
                cts.Dispose();
                updatePollInFlight = false;
                if (bgUpdateCheckInFlight)
                {
                    bgUpdateCheckInFlight = false;
                    if (!IsDisposed && !closeWhenDone)
                        RefreshComputedUi();
                }
            }
        }

        private sealed class LocalGameProbeResult
        {
            public string Root;
            public string Linked;
            public string PlayablePath;
            public string PlayableEdition;
            public AddonVoiceSnapshot AddonVoice;
            public HotfixRollbackSnapshot Rollback;
            public HotfixSkipRecord Skip;
            public Exception Error;
        }

        private async Task RefreshAllAsync(bool showToastOnSuccess)
        {
            startupPrewarmHandled = false;
            Task<LocalGameProbeResult> prewarm = startupFastProbe;
            startupFastProbe = null;
            bool handledPrewarm = false;
            if (!showToastOnSuccess && prewarm != null && prewarm.IsCompleted)
            {
                LocalGameProbeResult preSnap = null;
                try { preSnap = await prewarm; }
                catch (Exception) { preSnap = null; }
                if (preSnap != null &&
                    String.Equals(preSnap.Root ?? String.Empty, settings.Root ?? String.Empty, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(preSnap.Linked ?? String.Empty, settings.Game ?? String.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyLocalGameProbeSnapshot(preSnap);
                    RefreshComputedUi();
                    handledPrewarm = true;
                }
            }
            if (!handledPrewarm)
            {
                await RunOperation("检查本地游戏", Work.Game, async token =>
                {
                    if (!showToastOnSuccess && prewarm != null)
                    {
                        LocalGameProbeResult preSnap = await prewarm;
                        if (String.Equals(preSnap.Root ?? String.Empty, settings.Root ?? String.Empty, StringComparison.OrdinalIgnoreCase) &&
                            String.Equals(preSnap.Linked ?? String.Empty, settings.Game ?? String.Empty, StringComparison.OrdinalIgnoreCase))
                        {
                            ApplyLocalGameProbeSnapshot(preSnap);
                            return;
                        }
                    }
                    await RefreshGameCoreAsync(token, fastInspect: true);
                });
            }
            if (IsDisposed || closeWhenDone) return;
            BeginBackgroundRefreshIfConfigured(showToastOnSuccess);
            if (showToastOnSuccess && !IsDisposed && !closeWhenDone)
                await CheckAndShowCrashNoticeAsync(ResolveCrashInspectionRoot());
        }

        private void QueueBackgroundDiskOptimization(bool onlyOnce)
        {
            if (onlyOnce && startupDiskOptQueued) return;
            string target = playablePath;
            if (String.IsNullOrWhiteSpace(target) || !Directory.Exists(target)) return;
            bool hotfixPending = gameHotfixPlan != null && gameHotfixPlan.IsEffectiveNeeded;
            if (onlyOnce && hotfixPending) return;
            if (onlyOnce) startupDiskOptQueued = true;

            string managedRoot = settings.Root;
            CatalogSnapshot snap = catalog;
            bool allowTrim = !settings.SeedAfterDownload;
            bool pruneStaging = !hotfixPending;
            Task.Run(delegate
            {
                LauncherService.OptimizeExistingInstallBestEffort(managedRoot, target, snap, allowTrim, pruneStaging, CancellationToken.None);
            });
        }

        private static LocalGameProbeResult ProbeLocalGameSnapshot(
            string root,
            string linked,
            VoicePackManifest curVp,
            bool fastInspect,
            CancellationToken token)
        {
            var res = new LocalGameProbeResult { Root = root, Linked = linked };
            try
            {
                token.ThrowIfCancellationRequested();
                string foundPath = LauncherService.Playable(root, linked);
                if (foundPath != null)
                {
                    res.PlayablePath = foundPath;
                    res.PlayableEdition = fastInspect
                        ? LocalGame.InspectFast(foundPath)
                        : LocalGame.Inspect(foundPath);
                    res.AddonVoice = ComputeAddonVoiceSnapshot(foundPath, curVp, token);
                    try { res.Rollback = LauncherService.InspectHotfixRollback(foundPath); }
                    catch (Exception) { }
                    try { res.Skip = LauncherService.ReadHotfixSkip(foundPath); }
                    catch (Exception) { }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                res.PlayablePath = null;
                res.PlayableEdition = null;
                res.Error = error;
            }
            return res;
        }

        private void ApplyLocalGameProbeSnapshot(LocalGameProbeResult snap)
        {
            if (snap == null) return;
            if (snap.Error != null)
            {
                playablePath = null;
                playableEdition = null;
                if (!String.IsNullOrWhiteSpace(snap.Linked))
                {
                    ShowAlert(NoirPalette.ErrorSurface, NoirPalette.ErrorBorder, NoirPalette.ErrorInk,
                        "已关联的游戏目录校验未通过",
                        LauncherService.SanitizeForDisplay(snap.Error.Message) + " 请重新自动识别目录，或恢复默认安装。",
                        "恢复默认安装", delegate { var _ = UseManagedAsync(); });
                }
            }
            else
            {
                playablePath = snap.PlayablePath;
                playableEdition = snap.PlayableEdition;
            }
            ++addonsRefreshGeneration;
            if (playablePath != null && snap.AddonVoice != null)
                ApplyAddonVoiceSnapshot(snap.AddonVoice);
            else
                ApplyAddonVoiceSnapshot(new AddonVoiceSnapshot { TargetPath = playablePath });
            rollbackSnapshot = playablePath != null ? snap.Rollback : null;
            rollbackSkipRecord = playablePath != null ? snap.Skip : null;
        }

        private async Task RefreshGameCoreAsync(CancellationToken token, bool fastInspect = false)
        {
            playablePath = null;
            playableEdition = null;
            string root = settings.Root, linked = settings.Game;
            VoicePackManifest curVp = voicePackManifest;
            LocalGameProbeResult snap = await Task.Run(
                () => ProbeLocalGameSnapshot(root, linked, curVp, fastInspect, token),
                token);
            token.ThrowIfCancellationRequested();
            ApplyLocalGameProbeSnapshot(snap);
        }

        private async Task LoadCatalogCoreAsync(CancellationToken token, bool swallowErrorToBanner)
        {
            string source = settings.Source;
            string currentPlayable = playablePath;
            try
            {
                Dictionary<string, string> errors = null;
                CatalogSnapshot snap = await Task.Run(() => LauncherService.LoadCatalog(source, token, out errors), token);
                token.ThrowIfCancellationRequested();
                catalog = snap;
                preflightErrors = errors ?? new Dictionary<string, string>(StringComparer.Ordinal);
                catalogAddons = snap.Addons ?? new List<AddonSpec>();
                catalogErrorMessage = null;
                catalogOfflineError = false;
                ClearAlert();
                RebuildAddonCards();

                // Sidecar RSA-signed checks + off-UI SHA-256 hotfix/voice scans (non-fatal if absent)
                LauncherUpdateSpec lu = null;
                GameHotfixManifest hf = null;
                VoicePackManifest vp = null;
                HotfixPlanSnapshot hfSnap = null;
                AddonVoiceSnapshot avSnap = null;
                VoicePackManifest fallbackVp = voicePackManifest;
                await Task.Run(delegate
                {
                    try { lu = LauncherService.CheckLauncherUpdate(source, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { lu = null; }

                    try { hf = LauncherService.FetchGameHotfix(source, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { hf = null; }

                    try { vp = LauncherService.FetchVoicePacks(source, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { vp = null; }

                    if (!String.IsNullOrWhiteSpace(currentPlayable))
                    {
                        avSnap = ComputeAddonVoiceSnapshot(currentPlayable, vp ?? fallbackVp, token);
                        hfSnap = ComputeHotfixPlanSnapshot(currentPlayable, hf, token);
                    }
                }, token);
                token.ThrowIfCancellationRequested();
                launcherUpdate = lu;
                gameHotfixManifest = hf;
                if (vp != null) voicePackManifest = vp;
                ++addonsRefreshGeneration;
                if (avSnap != null)
                    ApplyAddonVoiceSnapshot(avSnap);
                else
                    await RefreshInstalledAddonsSummaryAsync(token);
                ++hotfixPlanGeneration;
                if (hfSnap != null && String.Equals(playablePath, currentPlayable, StringComparison.OrdinalIgnoreCase))
                    ApplyHotfixPlanSnapshot(currentPlayable, hf, hfSnap);
                else
                    await RefreshHotfixPlanAsync(token);
                ShowLauncherUpdateBannerIfNeeded();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                catalog = null;
                preflightErrors = new Dictionary<string, string>(StringComparer.Ordinal);
                catalogErrorMessage = error.Message;
                catalogOfflineError = IsNetworkOrOfflineError(error);
                if (!swallowErrorToBanner) throw;
                PresentClassifiedError(error);
            }
        }

        private async Task RefreshRollbackStateAsync(CancellationToken token)
        {
            string target = playablePath;
            if (String.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
            {
                rollbackSnapshot = null;
                rollbackSkipRecord = null;
                return;
            }
            HotfixRollbackSnapshot rb = null;
            HotfixSkipRecord sk = null;
            try
            {
                await Task.Run(delegate
                {
                    token.ThrowIfCancellationRequested();
                    rb = LauncherService.InspectHotfixRollback(target);
                    sk = LauncherService.ReadHotfixSkip(target);
                }, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                rb = null;
                sk = null;
            }
            if (!String.Equals(playablePath, target, StringComparison.OrdinalIgnoreCase)) return;
            rollbackSnapshot = rb;
            rollbackSkipRecord = sk;
        }

        private async Task RefreshHotfixPlanAsync(CancellationToken token)
        {
            int gen = ++hotfixPlanGeneration;
            string target = playablePath;
            GameHotfixManifest mf = gameHotfixManifest;
            HotfixPlanSnapshot snap = null;
            try
            {
                snap = await Task.Run(() => ComputeHotfixPlanSnapshot(target, mf, token), token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { snap = new HotfixPlanSnapshot(); }
            if (gen != hotfixPlanGeneration || IsDisposed || closeWhenDone) return;
            ApplyHotfixPlanSnapshot(target, mf, snap);
        }

        private static string FormatRollbackEndpointLabel(string version, string id, string emptyFallback)
        {
            bool hasVer = !String.IsNullOrWhiteSpace(version);
            bool hasId = !String.IsNullOrWhiteSpace(id);
            if (hasVer && hasId) return "v" + version + " (" + id + ")";
            if (hasVer) return "v" + version;
            if (hasId) return id;
            return emptyFallback;
        }

        private void ShowLauncherUpdateBannerIfNeeded()
        {
            if (launcherUpdate != null && launcherUpdate.IsNewer)
            {
                lastNotifiedLauncherVersion = launcherUpdate.Version;
                string detail = String.IsNullOrWhiteSpace(launcherUpdate.Notes)
                    ? ("v" + launcherUpdate.Version + "（" + Bytes(launcherUpdate.Size) + "）")
                    : (launcherUpdate.Notes + "（" + Bytes(launcherUpdate.Size) + "）");
                alertCard.Tag = "launcher_update";
                Text = "R5M Launcher · 有更新 v" + launcherUpdate.Version;
                ShowAlert(
                    Color.FromArgb(14, 24, 18),
                    Color.FromArgb(42, 92, 60),
                    NoirPalette.ReadyDot,
                    "启动器更新 v" + launcherUpdate.Version,
                    detail,
                    "更新",
                    delegate { var _ = UpdateLauncherAsync(); });
            }
            else if (playablePath != null && gameHotfixPlan != null && gameHotfixPlan.IsEffectiveNeeded && gameHotfixManifest != null)
            {
                lastNotifiedHotfixId = gameHotfixManifest.Id;
                string detail = String.IsNullOrWhiteSpace(gameHotfixManifest.Notes)
                    ? (gameHotfixPlan.PendingFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个文件 · " + Bytes(gameHotfixPlan.DownloadBytes))
                    : (gameHotfixManifest.Notes + "（" + Bytes(gameHotfixPlan.DownloadBytes) + "）");
                alertCard.Tag = "game_hotfix";
                Text = "R5M Launcher · 游戏热更 v" + gameHotfixManifest.Version;
                ShowAlert(
                    Color.FromArgb(14, 24, 18),
                    Color.FromArgb(42, 92, 60),
                    NoirPalette.ReadyDot,
                    "游戏热更新 v" + gameHotfixManifest.Version,
                    detail,
                    "更新",
                    delegate { var _ = ApplyGameHotfixAsync(); });
            }
            else if (playablePath != null && gameHotfixPlan != null && gameHotfixPlan.IsSkipped && gameHotfixManifest != null)
            {
                HotfixSkipRecord sk = gameHotfixPlan.ActiveSkip;
                string fromDisp = FormatRollbackEndpointLabel(sk.RolledBackToVersion, sk.RolledBackToId, "初始版本");
                string toDisp = FormatRollbackEndpointLabel(gameHotfixManifest.Version, gameHotfixManifest.Id, sk.SkippedId);
                alertCard.Tag = "hotfix_skipped";
                Text = "R5M Launcher";
                ShowAlert(
                    NoirPalette.PanelBg,
                    NoirPalette.CardBorderHover,
                    NoirPalette.InkBody,
                    "已回退至 " + fromDisp + "，已跳过 " + toDisp,
                    "当前保留回退后的本地版本，可直接点击「开始游戏」；服务端发布更新的热更新时会自动恢复提示。",
                    "重新应用",
                    delegate { var _ = PromptReapplySkippedHotfixAsync(); });
            }
            else
            {
                Text = "R5M Launcher";
                string tag = alertCard.Tag as string;
                if (tag == "launcher_update" || tag == "game_hotfix" || tag == "hotfix_skipped")
                    ClearAlert();
            }
        }

        private async Task RefreshProgressSnapshotAsync(CancellationToken token)
        {
            int progGen = ++progressInspectGeneration;
            int diskGen = ++diskSpaceGeneration;
            Release sel = SelectedRelease();
            string managedRoot = settings.Root;
            string diskTarget = rootInput != null ? rootInput.Text.Trim() : (managedRoot ?? String.Empty);
            InstallProgressSnapshot progSnap = null;
            DiskSpaceSnapshot diskSnap = null;

            await Task.Run(delegate
            {
                token.ThrowIfCancellationRequested();
                if (sel != null && !String.IsNullOrWhiteSpace(managedRoot))
                    progSnap = LauncherService.InspectSelection(managedRoot, sel);
                diskSnap = ProbeDiskSpace(diskTarget);
            }, token);

            if (IsDisposed || closeWhenDone) return;
            if (progGen == progressInspectGeneration)
                selectedProgress = progSnap;
            if (diskGen == diskSpaceGeneration)
                ApplyDiskSpaceSnapshot(diskSnap);
            else
                UpdateDiskSpaceReadout();
        }

        private async void QueueDiskSpaceProbeAsync(string path)
        {
            int gen = ++diskSpaceGeneration;
            DiskSpaceSnapshot snap = null;
            try
            {
                snap = await Task.Run(() => ProbeDiskSpace(path));
            }
            catch (Exception) { return; }
            if (gen != diskSpaceGeneration || IsDisposed || closeWhenDone) return;
            ApplyDiskSpaceSnapshot(snap);
        }

        private Release SelectedRelease()
        {
            if (catalog == null || catalog.Releases == null) return null;
            Release rel;
            return catalog.Releases.TryGetValue(SingleTierId, out rel) ? rel : null;
        }

        private void RefreshComputedUi()
        {
            bool busy = operation != null;
            bool linkedMode = !String.IsNullOrWhiteSpace(settings.Game);
            Release sel = SelectedRelease();
            string preflightErr = null;
            if (sel != null) preflightErrors.TryGetValue(SingleTierId, out preflightErr);

            bool hasSelectedRelease = sel != null && String.IsNullOrEmpty(preflightErr);
            bool isUpToDate = selectedProgress != null && selectedProgress.IsActiveCurrent;
            bool hasResumable = (selectedProgress != null && selectedProgress.HasResumablePartial) || hasPausedInSession;
            bool hasPlayable = playablePath != null;
            bool hasHotfix = hasPlayable && gameHotfixPlan != null && gameHotfixPlan.IsEffectiveNeeded;
            bool hasSkippedHotfix = hasPlayable && gameHotfixPlan != null && gameHotfixPlan.IsSkipped;
            bool hasLauncherUpdate = launcherUpdate != null && launcherUpdate.IsNewer;

            string heroTitle;
            string displayPath = String.Empty;
            string ctaText;
            bool ctaEnabled;
            string secText = String.Empty;
            bool secEnabled = false;
            NoirButtonKind secKind = NoirButtonKind.Soft;

            if (busy)
            {
                heroTitle = WorkTitle(currentWork);
                displayPath = LauncherService.SanitizeForDisplay(linkedMode ? settings.Game : (settings.Root ?? String.Empty));
                currentIntent = PrimaryIntent.Unavailable;
                ctaText = WorkBusyCta(currentWork);
                ctaEnabled = false;
                if (currentWork != Work.Game && currentWork != Work.AutoDetect)
                {
                    secText = currentWork == Work.Install ? "暂停" :
                              currentWork == Work.TrimCache ? "停止" : "取消";
                    secEnabled = !operation.IsCancellationRequested;
                    secKind = NoirButtonKind.Danger;
                }
            }
            else if (linkedMode)
            {
                if (hasPlayable && hasHotfix)
                {
                    heroTitle = SingleTierTitle;
                    displayPath = playablePath;
                    currentIntent = PrimaryIntent.HotfixGame;
                    ctaText = gameHotfixPlan.DownloadBytes > 0
                        ? ("热更新游戏（" + Bytes(gameHotfixPlan.DownloadBytes) + "）")
                        : "应用热更新";
                    ctaEnabled = true;
                    secText = "直接启动";
                    secEnabled = true;
                }
                else if (hasPlayable)
                {
                    heroTitle = SingleTierTitle;
                    displayPath = playablePath;
                    currentIntent = PrimaryIntent.Launch;
                    ctaText = "开始游戏";
                    ctaEnabled = true;
                }
                else
                {
                    heroTitle = "关联目录不可用";
                    displayPath = settings.Game;
                    currentIntent = PrimaryIntent.Unavailable;
                    ctaText = "不可启动";
                    ctaEnabled = false;
                    secText = "自动关联游戏";
                    secEnabled = true;
                }
            }
            else if (hasResumable && hasSelectedRelease)
            {
                heroTitle = "继续下载 · " + SingleTierTitle;
                displayPath = settings.Root ?? String.Empty;
                currentIntent = PrimaryIntent.Resume;
                ctaText = "继续下载";
                ctaEnabled = !String.IsNullOrWhiteSpace(settings.Root);
                if (hasPlayable) { secText = "开始游戏"; secEnabled = true; }
            }
            else if (hasPlayable)
            {
                if (hasHotfix)
                {
                    heroTitle = SingleTierTitle;
                    displayPath = playablePath;
                    currentIntent = PrimaryIntent.HotfixGame;
                    ctaText = gameHotfixPlan.DownloadBytes > 0
                        ? ("热更新游戏（" + Bytes(gameHotfixPlan.DownloadBytes) + "）")
                        : "应用热更新";
                    ctaEnabled = true;
                    secText = "直接启动";
                    secEnabled = true;
                }
                else if (hasSelectedRelease && !isUpToDate)
                {
                    heroTitle = SingleTierTitle;
                    displayPath = playablePath;
                    currentIntent = PrimaryIntent.Update;
                    ctaText = "立即更新";
                    ctaEnabled = !String.IsNullOrWhiteSpace(settings.Root);
                    secText = "开始游戏";
                    secEnabled = true;
                }
                else
                {
                    heroTitle = SingleTierTitle;
                    displayPath = playablePath;
                    currentIntent = PrimaryIntent.Launch;
                    ctaText = "开始游戏";
                    ctaEnabled = true;
                }
            }
            else if (isUpToDate && sel != null)
            {
                heroTitle = SingleTierTitle + " · 已下载";
                displayPath = settings.Root ?? String.Empty;
                currentIntent = PrimaryIntent.Unavailable;
                ctaText = "暂无主程序";
                ctaEnabled = false;
                secText = "自动关联游戏";
                secEnabled = true;
            }
            else if (hasSelectedRelease)
            {
                heroTitle = SingleTierTitle;
                displayPath = String.IsNullOrWhiteSpace(settings.Root) ? "下载时选择安装位置" : settings.Root;
                currentIntent = PrimaryIntent.Install;
                ctaText = "下载安装";
                ctaEnabled = true;
                secText = "自动关联已有游戏";
                secEnabled = true;
            }
            else if (sel != null && !String.IsNullOrEmpty(preflightErr))
            {
                heroTitle = SingleTierTitle;
                displayPath = settings.Root ?? String.Empty;
                if (hasLauncherUpdate)
                {
                    currentIntent = PrimaryIntent.UpdateLauncher;
                    ctaText = "更新启动器 v" + launcherUpdate.Version;
                    ctaEnabled = true;
                }
                else
                {
                    currentIntent = PrimaryIntent.Unavailable;
                    ctaText = "需更新启动器";
                    ctaEnabled = false;
                }
            }
            else
            {
                heroTitle = SingleTierTitle;
                displayPath = settings.Root ?? String.Empty;
                currentIntent = PrimaryIntent.Unavailable;
                ctaText = bgUpdateCheckInFlight ? "检查更新中" : "下载安装";
                ctaEnabled = false;
                secText = "自动关联已有游戏";
                secEnabled = true;
            }

            heroTitleLabel.Text = heroTitle;
            primaryCtaBtn.Text = ctaText;
            primaryCtaBtn.Enabled = ctaEnabled;
            secondaryCtaBtn.Text = secText;
            secondaryCtaBtn.Visible = (activePage == 0) && !String.IsNullOrEmpty(secText);
            secondaryCtaBtn.Enabled = secEnabled;
            secondaryCtaBtn.Kind = secKind;

            // Update single flagship edition card
            editionShowcase.EditionTitle = SingleTierTitle;
            if (hasPlayable && hasHotfix)
            {
                editionShowcase.SizeBadge = "有热更";
                editionShowcase.VersionLine = "可热更至 v" + gameHotfixPlan.Manifest.Version + "（" +
                    gameHotfixPlan.PendingFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个文件 · " +
                    Bytes(gameHotfixPlan.DownloadBytes) + "）";
            }
            else if (hasPlayable && hasSkippedHotfix && gameHotfixManifest != null)
            {
                HotfixSkipRecord sk = gameHotfixPlan.ActiveSkip;
                string shortFrom = !String.IsNullOrWhiteSpace(sk.RolledBackToVersion)
                    ? ("v" + sk.RolledBackToVersion)
                    : (!String.IsNullOrWhiteSpace(sk.RolledBackToId) ? sk.RolledBackToId : "初始版本");
                editionShowcase.SizeBadge = "已回退";
                editionShowcase.VersionLine = "已回退至 " + shortFrom + " · 已跳过 v" + gameHotfixManifest.Version;
            }
            else if (hasPlayable)
            {
                editionShowcase.SizeBadge = linkedMode ? "已关联" : "已就绪";
                if (bgUpdateCheckInFlight)
                {
                    editionShowcase.VersionLine = "正在后台检查更新… · " + (playableEdition ?? "约 9 GB");
                }
                else
                {
                    editionShowcase.VersionLine = isUpToDate && sel != null
                        ? ("版本 " + sel.Version + " · 约 9 GB")
                        : ("已安装 · " + (playableEdition ?? "约 9 GB"));
                }
            }
            else if (busy && (currentWork == Work.Game || currentWork == Work.CheckSource || currentWork == Work.AutoDetect))
            {
                editionShowcase.SizeBadge = playablePath != null ? (linkedMode ? "已关联" : "已就绪") : "检测中";
                editionShowcase.VersionLine = currentWork == Work.AutoDetect
                    ? "正在自动扫描本地游戏目录…"
                    : (currentWork == Work.CheckSource ? "正在校验本地文件与热更新…" : "正在快速识别本地游戏…");
            }
            else if (hasSelectedRelease)
            {
                editionShowcase.SizeBadge = "约 9 GB";
                editionShowcase.VersionLine = bgUpdateCheckInFlight
                    ? "正在后台检查更新…"
                    : ("可下载版本 " + sel.Version + "（" + Bytes(TotalBytes(sel)) + "）");
            }
            else
            {
                editionShowcase.SizeBadge = "约 9 GB";
                editionShowcase.VersionLine = bgUpdateCheckInFlight
                    ? "正在后台检查更新…"
                    : (catalogOfflineError ? "离线模式" : "等待检测更新");
            }
            editionShowcase.PathLine = displayPath;
            tips.SetToolTip(editionShowcase, displayPath);

            // Progress card visibility when idle with resumable partial bytes
            if (!busy)
            {
                if (!linkedMode && hasResumable && hasSelectedRelease)
                {
                    long doneB = selectedProgress != null && selectedProgress.StagedBytes > 0 ? selectedProgress.StagedBytes : pausedDoneBytes;
                    long totalB = selectedProgress != null && selectedProgress.TotalBytes > 0 ? selectedProgress.TotalBytes : (pausedTotalBytes > 0 ? pausedTotalBytes : TotalBytes(sel));
                    double frac = totalB > 0 ? Math.Min(1.0, (double)doneB / totalB) : 0.0;
                    progressCard.Visible = true;
                    progTitleLbl.Text = "下载已暂停 · " + SingleTierTitle;
                    progPctLbl.Text = (frac * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";
                    progBar.Indeterminate = false;
                    progBar.ActiveGlow = false;
                    progBar.Value = frac;
                    progMetaLbl.Text = "已下载 " + Bytes(doneB) + " / " + Bytes(totalB);
                    progFileLbl.Text = "已暂停";
                    progPauseBtn.Text = "继续下载";
                    progPauseBtn.Kind = NoirButtonKind.Primary;
                    progPauseBtn.Visible = true;
                    progPauseBtn.Enabled = !String.IsNullOrWhiteSpace(settings.Root);
                }
                else if (currentWork == Work.None && !progressCard.TagEquals("keep_result"))
                {
                    progressCard.Visible = false;
                }
            }

            // Enable/disable controls truthfully
            bool readySource = !String.IsNullOrWhiteSpace(settings.Source);
            bool haveRoot = !String.IsNullOrWhiteSpace(settings.Root);
            checkTopBtn.Enabled = !busy && readySource;
            if (dockRefreshBtn != null) dockRefreshBtn.Enabled = checkTopBtn.Enabled;
            bool canRollback = !busy && hasPlayable && rollbackSnapshot != null;
            rollbackTopBtn.Enabled = canRollback;
            if (canRollback)
            {
                HideDisabledRollbackTooltip();
                string toPart = FormatRollbackEndpointLabel(rollbackSnapshot.ToVersion, rollbackSnapshot.ToId, rollbackSnapshot.ToId);
                string fromPart = FormatRollbackEndpointLabel(rollbackSnapshot.FromVersion, rollbackSnapshot.FromId, "更新前版本");
                rollbackTopBtnTip = toPart + " -> " + fromPart + "（共 " +
                    rollbackSnapshot.TotalAffectedCount.ToString(CultureInfo.InvariantCulture) + " 个文件）";
            }
            else
            {
                rollbackTopBtnTip = (busy && hasPlayable && rollbackSnapshot != null)
                    ? "正在执行其他任务，请稍候再回退"
                    : "暂无可回退的更新记录";
            }
            tips.SetToolTip(rollbackTopBtn, rollbackTopBtnTip);
            autoLinkDrawerBtn.Enabled = !busy;
            autoLinkSettingsBtn.Enabled = !busy;
            verifyBtn.Enabled = !busy && readySource && haveRoot && (catalog == null || hasSelectedRelease);
            repairBtn.Enabled = !busy && readySource && haveRoot && (catalog == null || hasSelectedRelease);
            trimCacheBtn.Enabled = !busy && readySource && haveRoot && hasPlayable && !linkedMode && (sel == null || LocalGame.HasNativeInstaller(sel));
            linkHomeBtn.Enabled = !busy;
            linkSettingsBtn.Enabled = !busy;
            useManagedHomeBtn.Enabled = !busy && linkedMode;
            useManagedSettingsBtn.Enabled = !busy && linkedMode;
            rescanHomeBtn.Enabled = !busy;
            textLangBox.Enabled = !busy;
            voiceLangBox.Enabled = !busy;
            portBox.Enabled = !busy;
            refreshAddonsBtn.Enabled = !busy && readySource;
            sourceInput.Enabled = !busy;
            rootInput.Enabled = !busy;
            browseCatalogBtn.Enabled = !busy;
            browseRootBtn.Enabled = !busy;
            saveSettingsBtn.Enabled = !busy;
            linkedPathInput.Text = linkedMode ? settings.Game : "当前未关联外部目录（使用上方默认安装位置）";

            UpdateAddonCardButtons(busy, readySource, hasPlayable);
            ProactiveLowDiskCheck(busy, linkedMode, sel);
            LayoutAll();
            if (homeGlassShell != null) homeGlassShell.Invalidate(true);
        }

        private void ProactiveLowDiskCheck(bool busy, bool linkedMode, Release sel)
        {
            if (busy || linkedMode || sel == null || String.IsNullOrWhiteSpace(settings.Root) || catalogOfflineError) return;
            if (selectedProgress != null && selectedProgress.IsActiveCurrent) return;
            if (alertCard.Visible && alertCard.Tag as string != "low_disk") return;
            string rootPath = settings.Root.Trim();
            if (!IsLocalAbsolute(rootPath)) return;
            DiskSpaceSnapshot diskSnap = cachedDiskSpace;
            if (diskSnap == null || !String.Equals(diskSnap.Path, rootPath, StringComparison.OrdinalIgnoreCase))
            {
                QueueDiskSpaceProbeAsync(rootPath);
                return;
            }
            if (!diskSnap.IsReady || diskSnap.HasError) return;
            long total = TotalBytes(sel);
            long staged = selectedProgress != null ? selectedProgress.StagedBytes : 0;
            long remaining = Math.Max(0L, total - staged);
            if (remaining > 0 && diskSnap.AvailableFreeBytes < remaining)
            {
                string driveName = (Path.GetPathRoot(rootPath) ?? rootPath).TrimEnd('\\');
                alertCard.Tag = "low_disk";
                ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                    "磁盘空间不足（" + driveName + "）",
                    "当前可用空间 " + Bytes(diskSnap.AvailableFreeBytes) + "，安装至少需要 " + Bytes(remaining) + "。请清理空间或在「设置」中更换安装磁盘。",
                    "更改位置", delegate { SelectPage(1); rootInput.Focus(); });
            }
            else if (alertCard.Tag as string == "low_disk")
            {
                ClearAlert();
            }
        }

        // ====================================================================
        // PRIMARY & SECONDARY HERO ACTIONS
        // ====================================================================
        private async Task HandlePrimaryCtaAsync()
        {
            if (operation != null) return;
            switch (currentIntent)
            {
                case PrimaryIntent.Launch:
                    await LaunchGameAsync();
                    break;
                case PrimaryIntent.HotfixGame:
                    await ApplyGameHotfixAsync();
                    break;
                case PrimaryIntent.UpdateLauncher:
                    await UpdateLauncherAsync();
                    break;
                case PrimaryIntent.Install:
                    await ChooseLocationAndApplyAsync();
                    break;
                case PrimaryIntent.Resume:
                case PrimaryIntent.Update:
                    await ApplyAsync(false);
                    break;
            }
        }

        private async Task ChooseLocationAndApplyAsync()
        {
            Release sel = SelectedRelease();
            long requiredBytes = sel != null ? TotalBytes(sel) : 8L * 1024 * 1024 * 1024;
            string suggested = await Task.Run(() => SuggestInstallDirectory());
            if (IsDisposed || closeWhenDone) return;
            string chosen = NoirInstallLocationDialog.Pick(this, suggested, requiredBytes, dpiScale);
            if (String.IsNullOrWhiteSpace(chosen)) return;
            chosen = chosen.Trim();
            if (!String.Equals(chosen, settings.Root ?? String.Empty, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    SaveConfiguration(settings.Source, chosen, String.Empty, SingleTierId);
                }
                catch (Exception error)
                {
                    PresentClassifiedError(error);
                    return;
                }
                await RefreshProgressSnapshotAsync(CancellationToken.None);
                RefreshComputedUi();
            }
            await ApplyAsync(false);
        }

        private string SuggestInstallDirectory()
        {
            string defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "R5M", "Game");
            string current = (settings.Root ?? String.Empty).Trim();
            if (!String.IsNullOrWhiteSpace(current) &&
                !String.Equals(current, defaultRoot, StringComparison.OrdinalIgnoreCase))
            {
                return NoirInstallLocationDialog.NormalizeInstallFolder(current);
            }
            try
            {
                string bestDrive = null;
                long bestFree = 0;
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    if (!String.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) continue;
                    if (d.Name.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) continue;
                    if (d.AvailableFreeSpace >= 25L * 1024 * 1024 * 1024 && d.AvailableFreeSpace > bestFree)
                    {
                        bestFree = d.AvailableFreeSpace;
                        bestDrive = d.Name;
                    }
                }
                if (bestDrive != null)
                    return NoirInstallLocationDialog.NormalizeInstallFolder(Path.Combine(bestDrive, "R5M"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return !String.IsNullOrWhiteSpace(current) ? current : defaultRoot;
        }

        private async Task HandleSecondaryCtaAsync()
        {
            if (operation != null)
            {
                CancelOperation();
                return;
            }
            if (playablePath != null && currentIntent != PrimaryIntent.Launch)
            {
                await LaunchGameAsync();
                return;
            }
            await AutoLinkGameAsync();
        }

        private async Task HandleProgressCardButtonAsync()
        {
            if (operation != null)
            {
                CancelOperation();
                return;
            }
            await ApplyAsync(false);
        }

        private void PersistLaunchPreferenceQuick()
        {
            if (suppressLangEvents || operation != null) return;
            try { SaveConfiguration(settings.Source, settings.Root, settings.Game, SingleTierId); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }

        // ====================================================================
        // ONE-CLICK AUTO-DETECT LOCAL GAME DIRECTORY
        // ====================================================================
        private async Task AutoLinkGameAsync()
        {
            if (operation != null) return;
            ClearAlert();
            List<Tuple<string, string>> matches = null;

            await RunOperation("正在扫描本地游戏目录", Work.AutoDetect, async token =>
            {
                matches = await Task.Run(() => DiscoverLocalGames(token), token);
            });

            if (matches == null || matches.Count == 0)
            {
                ShowToast("未在常见目录找到现成客户端，请手动选择或直接下载安装");
                return;
            }

            Tuple<string, string> chosen = matches[0];
            if (matches.Count > 1)
            {
                int idx = NoirChoiceDialog.Pick(
                    this,
                    "检测到多个本地游戏目录",
                    "请选择要关联的 R5M 客户端文件夹：",
                    matches,
                    dpiScale);
                if (idx < 0 || idx >= matches.Count) return;
                chosen = matches[idx];
            }

            try
            {
                SaveConfiguration(settings.Source, settings.Root, chosen.Item1, SingleTierId);
                playablePath = chosen.Item1;
                playableEdition = chosen.Item2;
                await RunOperation("检查已关联游戏", Work.Game, async token =>
                {
                    await RefreshHotfixPlanAsync(token);
                    await RefreshInstalledAddonsSummaryAsync(token);
                });
                ShowToast("已自动关联游戏：" + Path.GetFileName(chosen.Item1.TrimEnd('\\')));
            }
            catch (Exception error)
            {
                PresentClassifiedError(error);
                return;
            }
            await CheckAndShowCrashNoticeAsync(playablePath);
        }

        private List<Tuple<string, string>> DiscoverLocalGames(CancellationToken token)
        {
            var found = new List<Tuple<string, string>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string managedRootNorm = !String.IsNullOrWhiteSpace(settings.Root) && IsLocalAbsolute(settings.Root)
                ? Path.GetFullPath(settings.Root).TrimEnd('\\') : String.Empty;

            var candidates = new List<string>();
            Action<string> enqueue = delegate(string dir)
            {
                if (String.IsNullOrWhiteSpace(dir)) return;
                try
                {
                    string full = Path.GetFullPath(dir).TrimEnd('\\');
                    if (full.Length < 4) return;
                    if (seen.Add(full)) candidates.Add(full);
                    string managedInstalls = Path.Combine(full, ".r5m-managed", "native", "installs");
                    if (Directory.Exists(managedInstalls))
                    {
                        foreach (string sub in SafeSubDirectories(managedInstalls))
                        {
                            string sf = Path.GetFullPath(sub).TrimEnd('\\');
                            if (seen.Add(sf)) candidates.Add(sf);
                        }
                    }
                }
                catch (ArgumentException) { }
                catch (PathTooLongException) { }
                catch (NotSupportedException) { }
            };

            if (!String.IsNullOrEmpty(managedRootNorm))
                enqueue(managedRootNorm);

            // 1. Launcher executable folder, parent, and direct children
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            enqueue(exeDir);
            TryEnqueueChildren(exeDir, enqueue, 1, token);
            string parentDir = Path.GetDirectoryName(exeDir.TrimEnd('\\'));
            if (!String.IsNullOrEmpty(parentDir))
            {
                enqueue(parentDir);
                TryEnqueueChildren(parentDir, enqueue, 1, token);
            }

            // 2. Desktop & Downloads (depth 1-2)
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            TryEnqueueChildren(desktop, enqueue, 2, token);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!String.IsNullOrEmpty(userProfile))
                TryEnqueueChildren(Path.Combine(userProfile, "Downloads"), enqueue, 2, token);

            // 3. All fixed local drives: top-level folders + targeted game roots (depth 2)
            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    token.ThrowIfCancellationRequested();
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    string root = drive.RootDirectory.FullName;
                    foreach (string top in SafeSubDirectories(root))
                    {
                        token.ThrowIfCancellationRequested();
                        string name = Path.GetFileName(top);
                        if (IsSkippedSystemFolder(name)) continue;
                        enqueue(top);
                        if (IsLikelyGameContainer(name))
                        {
                            TryEnqueueChildren(top, enqueue, 2, token);
                        }
                        else if (String.Equals(name, "Program Files", StringComparison.OrdinalIgnoreCase) ||
                                 String.Equals(name, "Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                                 String.Equals(name, "SteamLibrary", StringComparison.OrdinalIgnoreCase))
                        {
                            string steamCommon = Path.Combine(top, "steamapps", "common");
                            if (Directory.Exists(steamCommon)) TryEnqueueChildren(steamCommon, enqueue, 1, token);
                            foreach (string sub in SafeSubDirectories(top))
                            {
                                string subName = Path.GetFileName(sub);
                                if (IsLikelyGameContainer(subName))
                                {
                                    enqueue(sub);
                                    TryEnqueueChildren(sub, enqueue, 1, token);
                                }
                            }
                        }
                    }
                }
            }
            catch (IOException) { }

            // Fast O(1) pre-check before cryptographic verification via LocalGame.Inspect
            foreach (string dir in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!File.Exists(Path.Combine(dir, "r5apex_dx12.exe"))) continue;
                    if (!File.Exists(Path.Combine(dir, "loader.dll"))) continue;
                    if (!File.Exists(Path.Combine(dir, "client_s30.dll"))) continue;
                    string edition = LocalGame.Inspect(dir);
                    found.Add(Tuple.Create(dir, edition));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { }
            }

            return found;
        }

        private static void TryEnqueueChildren(string dir, Action<string> enqueue, int depth, CancellationToken token)
        {
            if (depth <= 0 || String.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (string child in SafeSubDirectories(dir))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(child);
                if (IsSkippedSystemFolder(name)) continue;
                enqueue(child);
                if (depth > 1 && IsLikelyGameContainer(name))
                    TryEnqueueChildren(child, enqueue, depth - 1, token);
            }
        }

        private static List<string> SafeSubDirectories(string dir)
        {
            var list = new List<string>();
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    try
                    {
                        FileAttributes attr = File.GetAttributes(sub);
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                        list.Add(sub);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return list;
        }

        private static bool IsSkippedSystemFolder(string name)
        {
            if (String.IsNullOrEmpty(name)) return true;
            if (name[0] == '$' || name[0] == '.') return true;
            return String.Equals(name, "Windows", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name, "ProgramData", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name, "System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name, "Recovery", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name, "PerfLogs", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name, "node_modules", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsLikelyGameContainer(string name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            return name.IndexOf("r5", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("mrvn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("apex", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("game", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("s30", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("neon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("游戏", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ====================================================================
        // BACKEND ACTIONS (100% WIRED TO EXISTING M1-N SERVICES)
        // ====================================================================
        private void UpdateDisabledRollbackTooltip(Point headerPt)
        {
            if (rollbackTopBtn == null || rollbackTopBtn.Enabled || !rollbackTopBtn.Visible)
            {
                HideDisabledRollbackTooltip();
                return;
            }
            if (rollbackTopBtn.Bounds.Contains(headerPt))
            {
                if (!showingDisabledRollbackTip)
                {
                    showingDisabledRollbackTip = true;
                    tips.Show(rollbackTopBtnTip, heroHeader, rollbackTopBtn.Left, rollbackTopBtn.Bottom + S(6), 6000);
                }
            }
            else
            {
                HideDisabledRollbackTooltip();
            }
        }

        private void HideDisabledRollbackTooltip()
        {
            if (!showingDisabledRollbackTip) return;
            showingDisabledRollbackTip = false;
            if (heroHeader != null)
            {
                try { tips.Hide(heroHeader); }
                catch (Exception) { }
            }
        }

        private async Task CheckSourceAsync(bool silentToast)
        {
            if (String.IsNullOrWhiteSpace(settings.Source))
            {
                ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                    "未配置更新服务器",
                    "请前往「设置 → 高级设置」确认更新服务器地址。",
                    "前往设置", delegate { SelectPage(1); });
                return;
            }
            progressCard.Tag = null;
            bool promptSkippedReapply = false;
            await RunOperation("正在检查更新", Work.CheckSource, async token =>
            {
                await LoadCatalogCoreAsync(token, swallowErrorToBanner: false);
                await RefreshProgressSnapshotAsync(token);
                if (!silentToast && catalog != null)
                {
                    if (launcherUpdate != null && launcherUpdate.IsNewer)
                    {
                        ShowToast("发现新版启动器 v" + launcherUpdate.Version + "，可点击横幅一键热更新");
                    }
                    else if (gameHotfixPlan != null && gameHotfixPlan.IsEffectiveNeeded)
                    {
                        ShowToast("发现游戏热更新 v" + gameHotfixPlan.Manifest.Version + "（" + Bytes(gameHotfixPlan.DownloadBytes) + "）");
                    }
                    else if (playablePath != null && gameHotfixPlan != null && gameHotfixPlan.IsSkipped && gameHotfixManifest != null)
                    {
                        promptSkippedReapply = true;
                    }
                    else
                    {
                        Release rel = SelectedRelease();
                        ShowToast(rel != null
                            ? ("已是最新版本 · 启动器 v" + LauncherUpdater.CurrentVersion + " / 游戏 " + rel.Version)
                            : "检查完成 · 暂未发现新版本");
                    }
                }
            });
            if (promptSkippedReapply && !IsDisposed && !closeWhenDone)
                await PromptReapplySkippedHotfixAsync();
        }

        private async Task PromptReapplySkippedHotfixAsync()
        {
            if (operation != null || IsDisposed || closeWhenDone) return;
            string target = playablePath;
            GameHotfixManifest mf = gameHotfixManifest;
            GameHotfixPlan plan = gameHotfixPlan;
            if (String.IsNullOrWhiteSpace(target) || mf == null || plan == null || !plan.IsSkipped) return;

            HotfixSkipRecord sk = plan.ActiveSkip;
            string toDisp = FormatRollbackEndpointLabel(mf.Version, mf.Id, mf.Id);
            string fromDisp = FormatRollbackEndpointLabel(sk.RolledBackToVersion, sk.RolledBackToId, "初始版本");
            string msg = "服务端当前最新热更新仍为之前已回退并跳过的版本：\r\n" +
                toDisp + "（待更新 " + plan.PendingFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个文件 · " +
                Bytes(plan.DownloadBytes) + "）\r\n\r\n" +
                "当前本地游戏版本为：" + fromDisp + "。\r\n" +
                "是否清除跳过标记并立即重新应用该热更新？";

            bool confirmed = NoirConfirmDialog.Confirm(
                this,
                "重新应用已跳过的热更新",
                msg,
                "重新应用",
                "保持跳过",
                dpiScale);
            if (!confirmed)
            {
                ShowToast("已继续跳过 " + toDisp);
                return;
            }

            await Task.Run(() => LauncherService.ClearHotfixSkip(target));
            await RefreshHotfixPlanAsync(CancellationToken.None);
            ShowLauncherUpdateBannerIfNeeded();
            RefreshComputedUi();
            await ApplyGameHotfixAsync();
        }

        private async Task RollbackLastHotfixAsync()
        {
            if (operation != null) return;
            string target = playablePath;
            if (String.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
            {
                ShowToast("当前没有关联的可回退游戏目录");
                return;
            }
            await RefreshRollbackStateAsync(CancellationToken.None);
            if (operation != null || IsDisposed || closeWhenDone) return;
            HotfixRollbackSnapshot snap = rollbackSnapshot;
            if (snap == null)
            {
                RefreshComputedUi();
                ShowToast("暂无可回退的更新记录");
                return;
            }

            string toDisp = FormatRollbackEndpointLabel(snap.ToVersion, snap.ToId, snap.ToId);
            string fromDisp = FormatRollbackEndpointLabel(snap.FromVersion, snap.FromId, "更新前版本");
            string msg = "确认将游戏从 " + toDisp + "\r\n回退至 " + fromDisp + " 吗？\r\n\r\n" +
                "本次回退将处理共 " + snap.TotalAffectedCount.ToString(CultureInfo.InvariantCulture) + " 个文件：\r\n" +
                "· 恢复被覆盖文件：" + snap.OverwrittenFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个\r\n" +
                "· 恢复被删除文件：" + snap.DeletedFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个\r\n" +
                "· 清理本次新增文件：" + snap.CreatedFiles.Count.ToString(CultureInfo.InvariantCulture) + " 个\r\n\r\n" +
                "回退后将跳过 " + toDisp + " 的自动提示，直至服务端发布更新的版本（手动点击「检查更新」仍可选择重新应用）。";

            bool confirmed = NoirConfirmDialog.Confirm(
                this,
                "确认回退热更新",
                msg,
                "确认回退",
                "取消",
                dpiScale);
            if (!confirmed)
                return;

            if (drawerOpen) SetDrawerOpen(false);
            if (activePage != 0) SelectPage(0);
            ClearAlert();
            progressCard.Tag = null;
            ResetSpeedTracker();

            await RunOperation("回退游戏热更新", Work.RollbackHotfix, async token =>
            {
                HotfixRollbackResult res = await Task.Run(
                    () => LauncherService.RollbackLastHotfix(target, token, ReceiveProgress), token);

                string revertedTo = FormatRollbackEndpointLabel(res.FromVersion, res.FromId, "更新前版本");
                string skippedVer = FormatRollbackEndpointLabel(res.ToVersion, res.ToId, res.ToId);
                PaintProgress();
                progBar.Indeterminate = false;
                progBar.ActiveGlow = false;
                progBar.Value = 1.0;
                progPctLbl.Text = "100%";
                progTitleLbl.Text = "热更新已回退 · " + revertedTo;
                progMetaLbl.Text = "已恢复/清理 " + res.TotalTouchedCount.ToString(CultureInfo.InvariantCulture) +
                    " 个文件，并跳过 " + skippedVer;
                progFileLbl.Text = "目录：" + target;
                progPauseBtn.Visible = false;
                progressCard.Visible = true;
                progressCard.Tag = "keep_result";

                await RefreshGameCoreAsync(token);
                await RefreshHotfixPlanAsync(token);
                ShowLauncherUpdateBannerIfNeeded();
                ShowToast("已回退至 " + revertedTo + "，已跳过 " + skippedVer);
            });
        }

        private async Task ApplyGameHotfixAsync()
        {
            string target = playablePath;
            string source = settings.Source;
            GameHotfixManifest mf = gameHotfixManifest;
            if (String.IsNullOrWhiteSpace(target) || String.IsNullOrWhiteSpace(source) || mf == null) return;
            ClearAlert();
            progressCard.Tag = null;
            ResetSpeedTracker();

            await RunOperation("热更新游戏", Work.Hotfix, async token =>
            {
                int count = await Task.Run(
                    () => LauncherService.ApplyGameHotfix(target, source, mf, token, ReceiveProgress), token);
                token.ThrowIfCancellationRequested();

                PaintProgress();
                progBar.Indeterminate = false;
                progBar.ActiveGlow = false;
                progBar.Value = 1.0;
                progPctLbl.Text = "100%";
                progTitleLbl.Text = "游戏热更新完成 · v" + mf.Version;
                progMetaLbl.Text = count == 0
                    ? "当前游戏文件已是最新"
                    : ("已更新 " + count.ToString(CultureInfo.InvariantCulture) + " 个文件并校验通过");
                progFileLbl.Text = String.IsNullOrWhiteSpace(mf.Notes) ? ("目录：" + target) : mf.Notes;
                progPauseBtn.Visible = false;
                progressCard.Visible = true;
                progressCard.Tag = "keep_result";

                await RefreshGameCoreAsync(token);
                await RefreshHotfixPlanAsync(token);
                ShowLauncherUpdateBannerIfNeeded();
                ShowToast(count == 0
                    ? "游戏已是最新版本"
                    : ("游戏热更新完成（v" + mf.Version + "，共更新 " + count.ToString(CultureInfo.InvariantCulture) + " 项）"));
            });
            QueueBackgroundDiskOptimization(onlyOnce: false);
        }

        private async Task UpdateLauncherAsync()
        {
            string source = settings.Source;
            LauncherUpdateSpec spec = launcherUpdate;
            if (String.IsNullOrWhiteSpace(source) || spec == null || !spec.IsNewer) return;
            ClearAlert();
            progressCard.Tag = null;
            ResetSpeedTracker();

            bool applied = false;
            await RunOperation("热更新启动器", Work.SelfUpdate, async token =>
            {
                await Task.Run(
                    () => LauncherService.ApplyLauncherSelfUpdate(source, spec, token, ReceiveProgress), token);
                applied = true;
            });

            if (applied)
            {
                closeWhenDone = false;
                Application.Exit();
            }
        }

        private async Task ApplyAsync(bool repairing)
        {
            string root = settings.Root, source = settings.Source;
            if (String.IsNullOrWhiteSpace(source) || String.IsNullOrWhiteSpace(root))
            {
                ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                    "请先选择游戏安装位置",
                    "请在「设置」中选择一个剩余空间充足的文件夹用于存放游戏。",
                    "前往设置", delegate { SelectPage(1); });
                return;
            }
            ClearAlert();
            hasPausedInSession = false;
            progressCard.Tag = null;
            ResetSpeedTracker();

            P2pEngine.StopBackgroundSeeding();
            await RunOperation(repairing ? "校验并修复游戏" : "下载并安装", Work.Install, async token =>
            {
                Release release = await Task.Run(() => LauncherService.Load(source, SingleTierId, token), token);
                token.ThrowIfCancellationRequested();
                string installed = await Task.Run(() => repairing
                    ? LauncherService.Repair(root, source, release, token, ReceiveProgress, 4096, settings.DownloadMode)
                    : LauncherService.Apply(root, source, release, token, ReceiveProgress, 4096, settings.DownloadMode), token);
                token.ThrowIfCancellationRequested();

                PaintProgress();
                progBar.Indeterminate = false;
                progBar.ActiveGlow = false;
                progBar.Value = 1.0;
                progPctLbl.Text = "100%";
                progTitleLbl.Text = (repairing ? "修复完成 · " : "安装完成 · ") + SingleTierTitle;
                progMetaLbl.Text = "已完成（" + Bytes(TotalBytes(release)) + "）";
                progFileLbl.Text = installed == null
                    ? "已就绪"
                    : "目录：" + installed;
                progPauseBtn.Visible = false;
                progressCard.Visible = true;
                progressCard.Tag = "keep_result";

                await RefreshGameCoreAsync(token);
                if (catalog == null) await LoadCatalogCoreAsync(token, swallowErrorToBanner: true);
                await RefreshHotfixPlanAsync(token);
                await RefreshProgressSnapshotAsync(token);
                ShowToast(repairing ? "游戏文件已修复并校验通过" : "下载安装完成，可以开始游戏");
            });
        }

        private async Task VerifyAsync()
        {
            string root = settings.Root, source = settings.Source;
            ClearAlert();
            progressCard.Tag = null;
            ResetSpeedTracker();

            await RunOperation("校验游戏完整性", Work.Verify, async token =>
            {
                Release release = await Task.Run(() => LauncherService.Load(source, SingleTierId, token), token);
                token.ThrowIfCancellationRequested();
                List<string> bad = await Task.Run(() => LauncherService.Verify(root, source, release, token, ReceiveProgress), token);
                token.ThrowIfCancellationRequested();

                PaintProgress();
                progBar.Indeterminate = false;
                progBar.ActiveGlow = false;
                progBar.Value = 1.0;
                progPctLbl.Text = "100%";
                progPauseBtn.Visible = false;
                progressCard.Visible = true;
                progressCard.Tag = "keep_result";

                if (bad.Count == 0)
                {
                    progTitleLbl.Text = "完整性校验通过 · " + SingleTierTitle;
                    progMetaLbl.Text = "全部游戏文件完好无损（版本 " + release.Version + "）";
                    progFileLbl.Text = "无需修复。";
                    ShowToast("游戏文件全部完整，无需修复");
                }
                else
                {
                    progTitleLbl.Text = "发现 " + bad.Count.ToString(CultureInfo.CurrentCulture) + " 个文件异常";
                    progMetaLbl.Text = "点击「立即修复」可自动重新下载缺失或损坏的文件";
                    progFileLbl.Text = String.Join(" · ", bad.ToArray());
                    ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                        "检测到 " + bad.Count.ToString(CultureInfo.CurrentCulture) + " 个文件缺失或损坏",
                        "异常文件：" + String.Join("、", bad.GetRange(0, Math.Min(4, bad.Count)).ToArray()) + (bad.Count > 4 ? " 等" : String.Empty),
                        "立即修复", delegate { var _ = ApplyAsync(true); });
                }
            });
        }

        private async Task TrimCacheAsync()
        {
            string root = settings.Root, source = settings.Source;
            ClearAlert();
            progressCard.Tag = null;

            await RunOperation("清理安装缓存", Work.TrimCache, async token =>
            {
                string current = await Task.Run(() => LauncherService.Playable(root, String.Empty), token);
                token.ThrowIfCancellationRequested();
                if (current == null)
                    throw new InvalidOperationException("当前尚未通过启动器安装游戏，没有可清理的安装缓存。");
                Release release = await Task.Run(() => LauncherService.Load(source, SingleTierId, token), token);
                token.ThrowIfCancellationRequested();

                bool confirmed = NoirConfirmDialog.Confirm(
                    this,
                    "清理安装缓存",
                    "仅删除安装完成后不再需要的临时压缩包缓存，游戏本体文件与配置将完整保留。\r\n\r\n" +
                    "后续如需要修复损坏文件，保持联网即可自动重新拉取。",
                    "确认清理",
                    "取消",
                    dpiScale);
                if (!confirmed)
                {
                    ShowToast("已取消清理缓存");
                    return;
                }
                token.ThrowIfCancellationRequested();
                long released = await Task.Run(() => LauncherService.TrimCache(root, release, token, ReceiveProgress), token);
                PaintProgress();
                progBar.Indeterminate = false;
                progBar.ActiveGlow = false;
                progBar.Value = 1.0;
                progPctLbl.Text = "100%";
                progPauseBtn.Visible = false;
                progTitleLbl.Text = "安装缓存清理完成";
                progMetaLbl.Text = released == 0 ? "当前没有可释放的缓存空间" : ("已释放空间 " + Bytes(released));
                progFileLbl.Text = "游戏文件完整保留，可正常启动。";
                progressCard.Visible = true;
                progressCard.Tag = "keep_result";
                await RefreshProgressSnapshotAsync(token);
                ShowToast(released == 0 ? "没有可清理的缓存" : ("已释放 " + Bytes(released)));
            });
        }

        private async Task LinkGameAsync()
        {
            string initial = !String.IsNullOrWhiteSpace(settings.Game)
                ? settings.Game
                : (!String.IsNullOrWhiteSpace(playablePath) ? playablePath : settings.Root);
            string folder;
            try { folder = ChooseFolder("选择已下载的 R5M 客户端文件夹", initial, false); }
            catch (Exception error) { PresentClassifiedError(error); return; }
            if (folder == null) return;

            ClearAlert();
            string failMessage = null;
            await RunOperation("验证所选游戏目录", Work.Game, async token =>
            {
                string resolved = null, edition = null, detail = null;
                GameHotfixManifest curHf = gameHotfixManifest;
                VoicePackManifest curVp = voicePackManifest;
                HotfixPlanSnapshot hfSnap = null;
                AddonVoiceSnapshot avSnap = null;
                bool ok = await Task.Run(delegate
                {
                    bool found = LocalGame.TryResolveGameRoot(folder, out resolved, out edition, out detail);
                    if (found)
                    {
                        LocalGame.EnsureMaterializedMaps(resolved);
                        hfSnap = ComputeHotfixPlanSnapshot(resolved, curHf, token);
                        avSnap = ComputeAddonVoiceSnapshot(resolved, curVp, token);
                    }
                    return found;
                }, token);
                token.ThrowIfCancellationRequested();
                if (!ok)
                {
                    failMessage = detail ?? ("所选目录未包含有效的 R5M 客户端：" + folder);
                    if (settingsStatusLbl != null)
                    {
                        settingsStatusLbl.ForeColor = NoirPalette.ErrorInk;
                        settingsStatusLbl.Text = "关联失败：" + CompactDiagnostic(failMessage);
                    }
                    ShowAlert(NoirPalette.ErrorSurface, NoirPalette.ErrorBorder, NoirPalette.ErrorInk,
                        "无法关联所选游戏目录", failMessage, null, null);
                    return;
                }

                SaveConfiguration(settings.Source, settings.Root, resolved, SingleTierId);
                playablePath = resolved;
                playableEdition = edition;
                if (linkedPathInput != null) linkedPathInput.Text = resolved;
                if (linkedCardDescLbl != null) linkedCardDescLbl.Text = "已关联：" + edition;
                if (settingsStatusLbl != null)
                {
                    settingsStatusLbl.ForeColor = NoirPalette.InkBody;
                    settingsStatusLbl.Text = "已成功关联游戏目录：" + resolved;
                }
                ++hotfixPlanGeneration;
                ApplyHotfixPlanSnapshot(resolved, curHf, hfSnap);
                ++addonsRefreshGeneration;
                if (avSnap != null)
                    ApplyAddonVoiceSnapshot(avSnap);
                RefreshComputedUi();
                ShowToast("已成功关联本地游戏：" + edition);
            });
            if (!String.IsNullOrEmpty(failMessage))
            {
                MessageBox.Show(this, failMessage, "无法关联所选目录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (playablePath != null)
            {
                QueueBackgroundDiskOptimization(onlyOnce: false);
                await CheckAndShowCrashNoticeAsync(playablePath);
            }
        }

        private async Task UseManagedAsync()
        {
            ClearAlert();
            await RunOperation("恢复默认安装目录", Work.Game, async token =>
            {
                SaveConfiguration(settings.Source, settings.Root, String.Empty, SingleTierId);
                await RefreshGameCoreAsync(token);
                await RefreshHotfixPlanAsync(token);
                await RefreshProgressSnapshotAsync(token);
                ShowToast("已恢复默认安装模式");
            });
            await CheckAndShowCrashNoticeAsync(ResolveCrashInspectionRoot());
        }

        private async Task SavePreferencesAsync()
        {
            try
            {
                string source = sourceInput.Text.Trim();
                string root = rootInput.Text.Trim();
                if (source.Length != 0) ValidateSource(source);
                if (root.Length != 0 && !IsLocalAbsolute(root))
                    throw new ArgumentException("请选择本机磁盘上的完整文件夹路径（例如 D:\\R5M_Game）。");
                SaveConfiguration(source, root, settings.Game, SingleTierId);
                settingsStatusLbl.ForeColor = NoirPalette.InkBody;
                settingsStatusLbl.Text = "正在保存并刷新…";
                hasPausedInSession = false;
                progressCard.Tag = null;
                ClearAlert();
                await RefreshAllAsync(false);
                settingsStatusLbl.Text = "设置已保存。";
                ShowToast("设置已保存");
            }
            catch (Exception error)
            {
                settingsStatusLbl.ForeColor = NoirPalette.ErrorInk;
                settingsStatusLbl.Text = LauncherService.SanitizeForDisplay(DescribeShort(error));
            }
        }

        private async Task LaunchGameAsync()
        {
            if (launchingGame || operation != null) return;
            string target = playablePath;
            if (target == null) return;
            string reqText = textLangBox.SelectedIndex == 1 ? "english" : "schinese";
            string reqVoice = voiceLangBox.SelectedIndex == 1 ? "mandarin" : "english";
            launchingGame = true;
            try
            {
                if (reqVoice == "mandarin")
                {
                    bool hasZhVoice = await Task.Run(delegate
                    {
                        return VoicePackManager.HasFullVoiceFiles(target, "mandarin");
                    });
                    if (Disposing || IsDisposed) return;
                    if (!hasZhVoice)
                    {
                        VoicePackSpec zhSpec = FindVoicePackByLanguage("mandarin");
                        ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                            "尚未安装中文普通话语音包",
                            "选择「中文语音」前需要先安装中文语音包（约 3.67 GB，支持断点续传），或在下方下拉框切回英文语音。",
                            zhSpec != null ? "立即安装中文语音包" : "打开工具与语言",
                            delegate
                            {
                                SetDrawerOpen(true);
                                if (zhSpec != null) { var _ = InstallVoicePackAsync(zhSpec); }
                            });
                        return;
                    }
                }
                ClearAlert();

                await RunOperation("正在启动游戏", Work.Game, async token =>
                {
                    SaveConfiguration(settings.Source, settings.Root, settings.Game, SingleTierId);
                    string customArgs = settings.CustomLaunchArgs ?? String.Empty;
                    string resolvedText = "schinese", resolvedVoice = "english";
                    LaunchCrashBaseline crashBaseline = await Task.Run(delegate
                    {
                        token.ThrowIfCancellationRequested();
                        return CrashNoticeDetector.CaptureBaseline(target);
                    }, token);
                    Process spawned = await Task.Run(delegate
                    {
                        token.ThrowIfCancellationRequested();
                        AddonManager.ResolveLaunchLanguages(target, reqText, reqVoice, out resolvedText, out resolvedVoice);
                        Process proc = LocalGame.StartOnlineMenu(target, resolvedText, resolvedVoice, customArgs);
                        if (proc == null) throw new InvalidOperationException("游戏进程未能启动。");
                        return proc;
                    }, token);
                    if (activeGameProcess != null)
                    {
                        try { activeGameProcess.Dispose(); }
                        catch (Exception) { }
                    }
                    activeGameProcess = spawned;
                    HookGameExitCrashCheck(spawned, target, crashBaseline);
                    LogUploadService.AppendLauncherLog("LAUNCH", "Game started pid=" + spawned.Id.ToString(CultureInfo.InvariantCulture) +
                        " text=" + resolvedText + " voice=" + resolvedVoice + " target=" + target);
                    ShowToast(LocalGame.IsLocalSpireShimActive
                        ? "游戏已启动（游玩期间请保持启动器开启）"
                        : "游戏已启动");
                });
            }
            finally
            {
                launchingGame = false;
            }
        }

        private string ResolveCrashInspectionRoot()
        {
            if (!String.IsNullOrWhiteSpace(playablePath) && Directory.Exists(playablePath))
                return playablePath;
            if (!String.IsNullOrWhiteSpace(settings.Game) && Directory.Exists(settings.Game))
                return settings.Game;
            if (!String.IsNullOrWhiteSpace(settings.Root) && Directory.Exists(settings.Root))
                return settings.Root;
            return null;
        }

        private void HookGameExitCrashCheck(Process proc, string launchedRoot, LaunchCrashBaseline baseline)
        {
            if (proc == null || String.IsNullOrWhiteSpace(launchedRoot)) return;
            int handled = 0;
            Action handleExit = delegate
            {
                if (Interlocked.Exchange(ref handled, 1) != 0) return;
                int pid = 0;
                int? exitCode = null;
                try { pid = proc.Id; } catch (Exception) { }
                try { if (proc.HasExited) exitCode = proc.ExitCode; } catch (Exception) { }

                if (IsDisposed || closeWhenDone || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        var _ = OnTrackedGameExitedAsync(launchedRoot, baseline, pid, exitCode);
                    });
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            };

            try
            {
                proc.EnableRaisingEvents = true;
                proc.Exited += delegate { handleExit(); };
                if (proc.HasExited) handleExit();
            }
            catch (Exception) { }
        }

        private async Task OnTrackedGameExitedAsync(string launchedRoot, LaunchCrashBaseline baseline, int pid, int? exitCode)
        {
            await Task.Delay(400);
            if (IsDisposed || closeWhenDone) return;
            LogUploadService.AppendLauncherLog("GAME_EXIT",
                "pid=" + pid.ToString(CultureInfo.InvariantCulture) +
                " exitCode=" + (exitCode.HasValue ? exitCode.Value.ToString(CultureInfo.InvariantCulture) : "unknown"));
            await CheckAndShowCrashNoticeAsync(launchedRoot, baseline, pid, exitCode);
        }

        private async Task CheckAndShowCrashNoticeAsync(
            string gameRoot,
            LaunchCrashBaseline baseline = null,
            int? exitedPid = null,
            int? exitCode = null)
        {
            if (IsDisposed || closeWhenDone || crashNoticeDialogOpen) return;
            if (String.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot)) return;

            CrashNoticeRecord found = null;
            try
            {
                found = await Task.Run(delegate
                {
                    return baseline != null
                        ? CrashNoticeDetector.DetectPostLaunchCrash(gameRoot, baseline, exitedPid, exitCode, crashNoticeStore)
                        : CrashNoticeDetector.DetectUnacknowledgedCrash(gameRoot, crashNoticeStore);
                });
            }
            catch (Exception)
            {
                return;
            }

            if (found == null || IsDisposed || closeWhenDone || crashNoticeDialogOpen) return;
            if (sessionCrashNoticeIds.Contains(found.CrashId)) return;

            sessionCrashNoticeIds.Add(found.CrashId);
            crashNoticeDialogOpen = true;
            try
            {
                LogUploadService.AppendLauncherLog("CRASH_NOTICE_SHOW",
                    "id=" + found.CrashId + " source=" + (found.SourceKind ?? "") + " fault=" + (found.FaultSummary ?? ""));
                using (var dlg = new NoirCrashNoticeDialog(
                    found,
                    settings,
                    delegate(CrashNoticeRecord rec)
                    {
                        if (rec != null && !String.IsNullOrWhiteSpace(rec.CrashId))
                        {
                            sessionCrashNoticeIds.Add(rec.CrashId);
                            crashNoticeStore.Acknowledge(rec);
                        }
                    },
                    dpiScale))
                {
                    if (WindowState == FormWindowState.Minimized)
                        dlg.StartPosition = FormStartPosition.CenterScreen;
                    dlg.ShowDialog(this);
                }
            }
            finally
            {
                crashNoticeDialogOpen = false;
            }
        }

        // ====================================================================
        // ONE-CLICK SANITIZED LOG BUNDLE UPLOAD TO OFFICIAL WEBSITE
        // ====================================================================
        private void SetLogUploadUiBusy(bool uploading)
        {
            logUploadInFlight = uploading;
            if (uploadLogsTopBtn != null)
            {
                uploadLogsTopBtn.Enabled = !uploading;
                uploadLogsTopBtn.Text = uploading ? "发送中…" : "发送日志";
            }
            if (uploadLogsDrawerBtn != null)
            {
                uploadLogsDrawerBtn.Enabled = !uploading;
                uploadLogsDrawerBtn.Text = uploading ? "正在打包并发送日志…" : "一键发送全部日志至官网";
            }
            if (uploadLogsSettingsBtn != null)
            {
                uploadLogsSettingsBtn.Enabled = !uploading;
                uploadLogsSettingsBtn.Text = uploading ? "正在打包并发送日志…" : "一键发送全部日志至官网";
            }
            LayoutAll();
        }

        private void UpdateLogUploadStatus(string text, Color color)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)delegate { UpdateLogUploadStatus(text, color); }); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            if (logsUploadStatusLbl != null)
            {
                logsUploadStatusLbl.ForeColor = color;
                logsUploadStatusLbl.Text = text;
            }
        }

        private async Task UploadLogsAsync()
        {
            if (logUploadInFlight || IsDisposed) return;
            SetLogUploadUiBusy(true);
            UpdateLogUploadStatus("正在探测网络并收集脱敏日志…", NoirPalette.InkSecondary);
            ShowToast("正在收集并脱敏全部日志，请稍候…");

            CancellationTokenSource cts = new CancellationTokenSource();
            logUploadCts = cts;
            string gameHint = playablePath;
            try
            {
                LogUploadResult result = await Task.Run(delegate
                {
                    return LogUploadService.CollectAndUpload(
                        settings,
                        gameHint,
                        cts.Token,
                        delegate(string st) { UpdateLogUploadStatus(st, NoirPalette.InkSecondary); },
                        null,
                        null);
                }, cts.Token);

                if (IsDisposed) return;

                bool copied = false;
                try
                {
                    Clipboard.SetText(result.ReportId);
                    copied = true;
                }
                catch (ExternalException) { }
                catch (ThreadStateException) { }

                string sizeText = LogUploadService.FormatBytes(result.ZipBytes);
                string summaryLine = String.Format(CultureInfo.InvariantCulture,
                    "上次上报成功：{0}（{1} · {2} · {3} 个文件{4}）",
                    result.ReportId,
                    result.RouteLabel,
                    sizeText,
                    result.FileCount,
                    copied ? " · 已复制" : String.Empty);
                UpdateLogUploadStatus(summaryLine, NoirPalette.InkBody);
                ShowToast(copied
                    ? ("日志已发送至官网，排查单号 " + result.ReportId + " 已复制")
                    : ("日志已发送至官网，排查单号：" + result.ReportId));

                string dialogMsg = String.Format(CultureInfo.InvariantCulture,
                    "全部日志已自动脱敏并安全发送至 R5M 官网！\r\n\r\n" +
                    "排查单号：{0}\r\n" +
                    "上传线路：{1}\r\n" +
                    "日志包体积：{2}（共 {3} 个文件）\r\n\r\n" +
                    "{4}",
                    result.ReportId,
                    result.RouteLabel,
                    sizeText,
                    result.FileCount,
                    copied
                        ? "排查单号已自动复制到剪贴板，请直接粘贴发送给管理员定位问题。"
                        : "请记录上方排查单号并发送给管理员定位问题。");
                MessageBox.Show(this, dialogMsg, "日志发送成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OperationCanceledException)
            {
                UpdateLogUploadStatus("日志发送已取消。", NoirPalette.InkMuted);
            }
            catch (Exception error)
            {
                string msg = LauncherService.SanitizeForDisplay(DescribeShort(error));
                LogUploadService.AppendLauncherLog("LOG_UPLOAD_ERR", msg);
                UpdateLogUploadStatus("发送失败：" + CompactDiagnostic(msg), NoirPalette.ErrorInk);
                ShowToast("日志发送失败：" + CompactDiagnostic(msg));
                if (!IsDisposed)
                {
                    MessageBox.Show(this,
                        "日志发送未能完成：\r\n" + msg + "\r\n\r\n请检查网络连接或系统代理后重试，也可前往「设置 → 打开日志目录」手动查看日志。",
                        "日志发送失败",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            finally
            {
                if (ReferenceEquals(logUploadCts, cts))
                    logUploadCts = null;
                cts.Dispose();
                if (!IsDisposed)
                    SetLogUploadUiBusy(false);
            }
        }

        // ====================================================================
        // LANGUAGE & VOICE PACKS (INTEGRATED IN SLIDE-OUT SIDE DRAWER)
        // ====================================================================
        private sealed class AddonRowHandles
        {
            internal AddonSpec Spec;
            internal VoicePackSpec VoiceSpec;
            internal Label TitleLbl, MetaLbl, NoteLbl;
            internal NoirPillButton InstallBtn, VerifyBtn, RemoveBtn;
        }

        private VoicePackSpec FindVoicePackByLanguage(string language)
        {
            if (voicePackManifest == null || voicePackManifest.Packs == null) return null;
            return voicePackManifest.Packs.Find(item =>
                item != null && String.Equals(item.Language, language, StringComparison.OrdinalIgnoreCase));
        }

        private void OnVoiceLanguageSelectionChanged()
        {
            if (suppressLangEvents) return;
            PersistLaunchPreferenceQuick();
            if (operation != null || String.IsNullOrWhiteSpace(playablePath) || !hasVoiceCache) return;

            bool wantZh = voiceLangBox.SelectedIndex == 1;
            if (wantZh && !cachedHasZhVoice)
            {
                VoicePackSpec zhSpec = FindVoicePackByLanguage("mandarin");
                ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                    "已选择中文语音（需先安装中文语音包）",
                    "中文普通话语音包约 3.67 GB，支持 6 线程直连与断点续传，且可随时一键卸载释放空间。",
                    zhSpec != null ? "立即安装中文语音包" : "打开工具与语言",
                    delegate
                    {
                        SetDrawerOpen(true);
                        if (zhSpec != null) { var _ = InstallVoicePackAsync(zhSpec); }
                    });
            }
            else if (!wantZh && !cachedHasEnVoice)
            {
                VoicePackSpec enSpec = FindVoicePackByLanguage("english");
                ShowAlert(NoirPalette.PanelBg, NoirPalette.CardBorderHover, NoirPalette.Ink,
                    "当前为 7GB 无语音精简版（可按需安装英文完整语音包）",
                    "不安装也可直接静音畅玩；如需完整英文角色与播报语音（约 3.33 GB），可在「工具与语言」一键安装。",
                    enSpec != null ? "安装英文语音包" : "打开工具与语言",
                    delegate
                    {
                        SetDrawerOpen(true);
                        if (enSpec != null) { var _ = InstallVoicePackAsync(enSpec); }
                    });
            }
            else
            {
                ClearAlert();
            }
        }

        private void UpdateVoiceDropdownLabels()
        {
            if (voiceLangBox == null || voiceLangBox.Items.Count < 2) return;
            bool hasEn = !String.IsNullOrWhiteSpace(playablePath) && cachedHasEnVoice;
            bool hasZh = !String.IsNullOrWhiteSpace(playablePath) && cachedHasZhVoice;
            VoicePackStatus enSt;
            bool enBuiltIn = voicePackStatuses.TryGetValue("en-voice", out enSt) && enSt.State == VoicePackInstallState.BuiltIn;

            string enLabel = String.IsNullOrWhiteSpace(playablePath)
                ? "英文语音（默认）"
                : (!hasVoiceCache ? "英文语音（默认）"
                    : (hasEn ? (enBuiltIn ? "英文语音（内置）" : "英文语音（已安装）") : "英文语音（精简静默 · 可装语音包）"));
            string zhLabel = (!hasVoiceCache && !String.IsNullOrWhiteSpace(playablePath))
                ? "中文语音"
                : (hasZh ? "中文语音（已安装）" : "中文语音（需安装语音包）");

            suppressLangEvents = true;
            try
            {
                int prevIdx = voiceLangBox.SelectedIndex;
                if (!String.Equals(voiceLangBox.Items[0] as string, enLabel, StringComparison.Ordinal))
                    voiceLangBox.Items[0] = enLabel;
                if (!String.Equals(voiceLangBox.Items[1] as string, zhLabel, StringComparison.Ordinal))
                    voiceLangBox.Items[1] = zhLabel;
                if (prevIdx >= 0 && prevIdx < voiceLangBox.Items.Count)
                    voiceLangBox.SelectedIndex = prevIdx;
            }
            finally
            {
                suppressLangEvents = false;
            }
        }

        private void ApplyAddonVoiceSnapshot(AddonVoiceSnapshot snap)
        {
            installedAddons.Clear();
            voicePackStatuses.Clear();
            if (snap != null && String.Equals(snap.TargetPath ?? String.Empty, playablePath ?? String.Empty, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var kv in snap.Addons)
                    installedAddons[kv.Key] = kv.Value;
                foreach (var kv in snap.VoiceStatuses)
                    voicePackStatuses[kv.Key] = kv.Value;
                cachedHasEnVoice = snap.HasEnVoice;
                cachedHasZhVoice = snap.HasZhVoice;
                hasVoiceCache = !String.IsNullOrWhiteSpace(playablePath);
            }
            else
            {
                cachedHasEnVoice = false;
                cachedHasZhVoice = false;
                hasVoiceCache = false;
            }

            var installedNames = new List<string>();
            foreach (VoicePackStatus st in voicePackStatuses.Values)
            {
                if (st.State == VoicePackInstallState.Installed) installedNames.Add(st.Spec.Name);
                else if (st.State == VoicePackInstallState.BuiltIn) installedNames.Add(st.Spec.Name + "（内置）");
            }
            foreach (InstalledAddonReceipt rec in installedAddons.Values)
                installedNames.Add(rec.id);

            if (installedNames.Count == 0)
            {
                addonsPageSummaryLbl.Text = playablePath == null
                    ? "请先安装或关联游戏目录。"
                    : "可选安装中文普通话 / 英文完整语音包（支持断点续传与一键卸载）。";
            }
            else
            {
                addonsPageSummaryLbl.Text = "当前语音/语言：" + String.Join("、", installedNames.ToArray());
            }
            UpdateVoiceDropdownLabels();
            RebuildAddonCards();
        }

        private async Task RefreshInstalledAddonsSummaryAsync(CancellationToken token)
        {
            int gen = ++addonsRefreshGeneration;
            string target = playablePath;
            VoicePackManifest curVp = voicePackManifest;
            AddonVoiceSnapshot snap;
            try
            {
                snap = await Task.Run(() => ComputeAddonVoiceSnapshot(target, curVp, token), token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { snap = new AddonVoiceSnapshot { TargetPath = target }; }
            if (gen != addonsRefreshGeneration || IsDisposed || closeWhenDone) return;
            ApplyAddonVoiceSnapshot(snap);
        }

        private void RebuildAddonCards()
        {
            if (addonsListHost == null || fSection == null) return;
            foreach (Control c in addonRowControls) c.Dispose();
            addonRowControls.Clear();
            addonsListHost.Controls.Clear();

            Color dbg = sideDrawer != null ? sideDrawer.BackColor : Color.FromArgb(13, 13, 13);
            bool hasVoicePacks = voicePackManifest != null && voicePackManifest.Packs != null && voicePackManifest.Packs.Count > 0;
            bool hasLegacyAddons = catalogAddons != null && catalogAddons.Count > 0;

            if (!hasVoicePacks && !hasLegacyAddons)
            {
                var empty = new Label
                {
                    Text = catalog == null
                        ? "暂未读取到可选语音/语言包列表，可点击上方「刷新」。"
                        : "暂未发现可选语言包，可点击上方「刷新」重试。",
                    Font = fSmall,
                    ForeColor = NoirPalette.InkMuted,
                    BackColor = dbg,
                    TextAlign = ContentAlignment.MiddleLeft,
                    UseMnemonic = false
                };
                addonRowControls.Add(empty);
                addonsListHost.Controls.Add(empty);
                LayoutDrawerContent();
                return;
            }

            if (hasVoicePacks)
            {
                foreach (VoicePackSpec vp in voicePackManifest.Packs)
                {
                    VoicePackSpec captured = vp;
                    VoicePackStatus st;
                    if (!voicePackStatuses.TryGetValue(vp.Id, out st))
                        st = new VoicePackStatus { Spec = vp, State = VoicePackInstallState.NotInstalled };

                    bool isInstalled = st.State == VoicePackInstallState.Installed;
                    bool isBuiltIn = st.State == VoicePackInstallState.BuiltIn;
                    string statusText;
                    if (isInstalled)
                        statusText = "已安装 v" + st.Receipt.version + " · 占盘 " + Bytes(st.OnDiskBytes > 0 ? st.OnDiskBytes : vp.DiskBytes);
                    else if (isBuiltIn)
                        statusText = "已内置（完整版自带） · 占盘 " + Bytes(st.OnDiskBytes > 0 ? st.OnDiskBytes : vp.DiskBytes);
                    else
                        statusText = "未安装 · 下载 " + Bytes(vp.DownloadBytes) + " / 占盘 " + Bytes(vp.DiskBytes);

                    var card = new NoirCardPanel
                    {
                        Name = "VoicePackCard_" + vp.Id,
                        SurfaceColor = NoirPalette.PanelBg,
                        BorderColor = (isInstalled || isBuiltIn) ? Color.FromArgb(64, 64, 64) : NoirPalette.CardBorder,
                        CornerRadiusLogical = 12f,
                        DpiScale = dpiScale
                    };
                    var titleLbl = new Label
                    {
                        Text = vp.Name,
                        Font = fBody,
                        ForeColor = NoirPalette.Ink,
                        BackColor = NoirPalette.PanelBg,
                        UseMnemonic = false
                    };
                    var metaLbl = new Label
                    {
                        Text = "游戏语音 · " + statusText,
                        Font = fMono,
                        ForeColor = (isInstalled || isBuiltIn) ? NoirPalette.InkBody : NoirPalette.InkSecondary,
                        BackColor = NoirPalette.PanelBg,
                        UseMnemonic = false
                    };
                    var noteLbl = new Label
                    {
                        Text = vp.Note ?? String.Empty,
                        Font = fSmall,
                        ForeColor = NoirPalette.InkMuted,
                        BackColor = NoirPalette.PanelBg,
                        UseMnemonic = false
                    };

                    string installBtnText = isBuiltIn ? "已内置" : (isInstalled ? "重装" : "安装");
                    NoirButtonKind installBtnKind = (isInstalled || isBuiltIn) ? NoirButtonKind.Soft : NoirButtonKind.Primary;
                    var installBtn = new NoirPillButton(installBtnText, installBtnKind)
                    {
                        Name = "VoicePackInstall_" + vp.Id,
                        Font = fBtn,
                        DpiScale = dpiScale
                    };
                    installBtn.Click += async delegate { await InstallVoicePackAsync(captured); };

                    var verifyBtnLocal = new NoirPillButton("校验", NoirButtonKind.Soft)
                    {
                        Name = "VoicePackVerify_" + vp.Id,
                        Font = fBtn,
                        DpiScale = dpiScale
                    };
                    verifyBtnLocal.Click += async delegate { await VerifyVoicePackAsync(captured); };

                    var removeBtnLocal = new NoirPillButton("卸载", NoirButtonKind.Danger)
                    {
                        Name = "VoicePackRemove_" + vp.Id,
                        Font = fBtn,
                        DpiScale = dpiScale
                    };
                    removeBtnLocal.Click += async delegate { await RemoveVoicePackAsync(captured); };

                    card.Tag = new AddonRowHandles
                    {
                        VoiceSpec = vp,
                        TitleLbl = titleLbl,
                        MetaLbl = metaLbl,
                        NoteLbl = noteLbl,
                        InstallBtn = installBtn,
                        VerifyBtn = verifyBtnLocal,
                        RemoveBtn = removeBtnLocal
                    };
                    card.Controls.AddRange(new Control[] { titleLbl, metaLbl, noteLbl, installBtn, verifyBtnLocal, removeBtnLocal });
                    addonRowControls.Add(card);
                    addonsListHost.Controls.Add(card);
                }
            }

            if (hasLegacyAddons)
            {
                foreach (AddonSpec spec in catalogAddons)
                {
                    AddonSpec captured = spec;
                    long sz = 0;
                    if (spec.Files != null)
                        foreach (Payload p in spec.Files) sz = checked(sz + p.Size);

                    InstalledAddonReceipt rec;
                    bool isInstalled = installedAddons.TryGetValue(spec.Id, out rec);
                    string kindText = spec.Kind == "text" ? "界面文本" : "游戏语音";
                    string statusText = isInstalled
                        ? ("已安装 v" + rec.version)
                        : (spec.Available ? ("可安装 · " + Bytes(sz)) : "即将上架");

                    var card = new NoirCardPanel
                    {
                        Name = "AddonCard_" + spec.Id,
                        SurfaceColor = NoirPalette.PanelBg,
                        BorderColor = isInstalled ? Color.FromArgb(64, 64, 64) : NoirPalette.CardBorder,
                        CornerRadiusLogical = 12f,
                        DpiScale = dpiScale
                    };
                    var titleLbl = new Label
                    {
                        Text = spec.Name,
                        Font = fBody,
                        ForeColor = (isInstalled || spec.Available) ? NoirPalette.Ink : NoirPalette.InkSecondary,
                        BackColor = NoirPalette.PanelBg,
                        UseMnemonic = false
                    };
                    var metaLbl = new Label
                    {
                        Text = kindText + " · " + statusText,
                        Font = fMono,
                        ForeColor = isInstalled ? NoirPalette.InkBody : (spec.Available ? NoirPalette.InkSecondary : NoirPalette.InkMuted),
                        BackColor = NoirPalette.PanelBg,
                        UseMnemonic = false
                    };
                    var noteLbl = new Label
                    {
                        Text = spec.Note ?? String.Empty,
                        Font = fSmall,
                        ForeColor = NoirPalette.InkMuted,
                        BackColor = NoirPalette.PanelBg,
                        UseMnemonic = false
                    };

                    var installBtn = new NoirPillButton(isInstalled ? "重装" : "安装", isInstalled ? NoirButtonKind.Soft : NoirButtonKind.Primary)
                    {
                        Name = "AddonInstall_" + spec.Id,
                        Font = fBtn,
                        DpiScale = dpiScale
                    };
                    installBtn.Click += async delegate { await InstallAddonAsync(captured); };

                    var verifyBtnLocal = new NoirPillButton("校验", NoirButtonKind.Soft)
                    {
                        Name = "AddonVerify_" + spec.Id,
                        Font = fBtn,
                        DpiScale = dpiScale
                    };
                    verifyBtnLocal.Click += async delegate { await VerifyAddonAsync(captured); };

                    var removeBtnLocal = new NoirPillButton("卸载", NoirButtonKind.Danger)
                    {
                        Name = "AddonRemove_" + spec.Id,
                        Font = fBtn,
                        DpiScale = dpiScale
                    };
                    removeBtnLocal.Click += async delegate { await RemoveAddonAsync(captured); };

                    card.Tag = new AddonRowHandles
                    {
                        Spec = spec,
                        TitleLbl = titleLbl,
                        MetaLbl = metaLbl,
                        NoteLbl = noteLbl,
                        InstallBtn = installBtn,
                        VerifyBtn = verifyBtnLocal,
                        RemoveBtn = removeBtnLocal
                    };
                    card.Controls.AddRange(new Control[] { titleLbl, metaLbl, noteLbl, installBtn, verifyBtnLocal, removeBtnLocal });
                    addonRowControls.Add(card);
                    addonsListHost.Controls.Add(card);
                }
            }

            UpdateAddonCardButtons(operation != null, !String.IsNullOrWhiteSpace(settings.Source), playablePath != null);
            LayoutDrawerContent();
        }

        private void UpdateAddonCardButtons(bool busy, bool readySource, bool hasPlayable)
        {
            foreach (Control ctrl in addonRowControls)
            {
                var h = ctrl.Tag as AddonRowHandles;
                if (h == null) continue;
                if (h.VoiceSpec != null)
                {
                    VoicePackStatus st;
                    bool hasSt = voicePackStatuses.TryGetValue(h.VoiceSpec.Id, out st);
                    bool isInstalled = hasSt && st.State == VoicePackInstallState.Installed;
                    bool isBuiltIn = hasSt && st.State == VoicePackInstallState.BuiltIn;
                    h.InstallBtn.Enabled = !busy && readySource && hasPlayable && !isBuiltIn;
                    h.VerifyBtn.Enabled = !busy && hasPlayable && isInstalled;
                    h.RemoveBtn.Enabled = !busy && hasPlayable && isInstalled;
                }
                else if (h.Spec != null)
                {
                    bool isInstalled = installedAddons.ContainsKey(h.Spec.Id);
                    h.InstallBtn.Enabled = !busy && readySource && hasPlayable && h.Spec.Available;
                    h.VerifyBtn.Enabled = !busy && hasPlayable && isInstalled;
                    h.RemoveBtn.Enabled = !busy && hasPlayable && isInstalled;
                }
            }
        }

        private async Task RefreshAddonsAsync()
        {
            string source = settings.Source;
            await RunOperation("刷新语音与语言包列表", Work.Addon, async token =>
            {
                List<AddonSpec> addons = null;
                VoicePackManifest vp = null;
                await Task.Run(delegate
                {
                    try { addons = LauncherService.LoadAddons(source, token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { addons = new List<AddonSpec>(); }

                    vp = LauncherService.FetchVoicePacks(source, token);
                }, token);
                token.ThrowIfCancellationRequested();
                catalogAddons = addons ?? new List<AddonSpec>();
                voicePackManifest = vp;
                await RefreshInstalledAddonsSummaryAsync(token);
                int count = catalogAddons.Count + (vp != null && vp.Packs != null ? vp.Packs.Count : 0);
                ShowToast("已刷新语音与语言包列表（共 " + count.ToString(CultureInfo.CurrentCulture) + " 项）");
            });
        }

        private async Task InstallVoicePackAsync(VoicePackSpec spec)
        {
            string target = playablePath, source = settings.Source;
            if (spec == null || target == null) return;
            ResetSpeedTracker();
            await RunOperation("安装语音包 " + spec.Name, Work.Addon, async token =>
            {
                InstalledVoicePackReceipt rec = await Task.Run(() =>
                    LauncherService.InstallVoicePack(target, source, spec.Id, token, ReceiveProgress), token);
                token.ThrowIfCancellationRequested();
                ClearAlert();
                if (String.Equals(rec.language, "mandarin", StringComparison.OrdinalIgnoreCase))
                {
                    suppressLangEvents = true;
                    try { voiceLangBox.SelectedIndex = 1; }
                    finally { suppressLangEvents = false; }
                    PersistLaunchPreferenceQuick();
                }
                else if (String.Equals(rec.language, "english", StringComparison.OrdinalIgnoreCase))
                {
                    suppressLangEvents = true;
                    try { voiceLangBox.SelectedIndex = 0; }
                    finally { suppressLangEvents = false; }
                    PersistLaunchPreferenceQuick();
                }
                await RefreshInstalledAddonsSummaryAsync(token);
                ShowToast("已安装语音包：" + rec.name + "，下次启动游戏自动生效");
            });
        }

        private async Task VerifyVoicePackAsync(VoicePackSpec spec)
        {
            string target = playablePath;
            if (spec == null || target == null) return;
            await RunOperation("校验语音包 " + spec.Name, Work.Addon, async token =>
            {
                List<string> bad = await Task.Run(() => LauncherService.VerifyVoicePack(target, spec.Id, token), token);
                token.ThrowIfCancellationRequested();
                if (bad.Count == 0)
                    ShowToast("语音包 " + spec.Name + " 文件完整");
                else
                    ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                        "语音包 " + spec.Name + " 发现 " + bad.Count + " 个文件异常",
                        String.Join("、", bad.ToArray()) + "。可在右侧工具栏点击「重装」修复。",
                        "打开工具栏", delegate { SetDrawerOpen(true); });
            });
        }

        private async Task RemoveVoicePackAsync(VoicePackSpec spec)
        {
            string target = playablePath;
            if (spec == null || target == null) return;
            await RunOperation("卸载语音包 " + spec.Name, Work.Addon, async token =>
            {
                bool hasZhAfter = false;
                await Task.Run(delegate
                {
                    LauncherService.RemoveVoicePack(target, spec.Id, token);
                    if (String.Equals(spec.Language, "mandarin", StringComparison.OrdinalIgnoreCase))
                        hasZhAfter = VoicePackManager.HasFullVoiceFiles(target, "mandarin");
                }, token);
                token.ThrowIfCancellationRequested();
                if (String.Equals(spec.Language, "mandarin", StringComparison.OrdinalIgnoreCase) &&
                    voiceLangBox.SelectedIndex == 1 && !hasZhAfter)
                {
                    suppressLangEvents = true;
                    try { voiceLangBox.SelectedIndex = 0; }
                    finally { suppressLangEvents = false; }
                    PersistLaunchPreferenceQuick();
                }
                await RefreshInstalledAddonsSummaryAsync(token);
                ShowToast("已卸载 " + spec.Name + " 并释放磁盘空间");
            });
        }

        private async Task InstallAddonAsync(AddonSpec spec)
        {
            string target = playablePath, source = settings.Source;
            if (spec == null || target == null) return;
            ResetSpeedTracker();
            await RunOperation("安装语言包 " + spec.Name, Work.Addon, async token =>
            {
                InstalledAddonReceipt rec = await Task.Run(() =>
                    LauncherService.InstallAddon(target, source, spec.Id, token, ReceiveProgress), token);
                token.ThrowIfCancellationRequested();
                await RefreshInstalledAddonsSummaryAsync(token);
                ShowToast("已安装语言包：" + rec.name);
            });
        }

        private async Task VerifyAddonAsync(AddonSpec spec)
        {
            string target = playablePath;
            if (spec == null || target == null) return;
            await RunOperation("校验语言包 " + spec.Name, Work.Addon, async token =>
            {
                List<string> bad = await Task.Run(() => LauncherService.VerifyAddon(target, spec.Id, token), token);
                token.ThrowIfCancellationRequested();
                if (bad.Count == 0)
                    ShowToast("语言包 " + spec.Name + " 文件完整");
                else
                    ShowAlert(NoirPalette.WarnSurface, NoirPalette.WarnBorder, NoirPalette.WarnInk,
                        "语言包 " + spec.Name + " 发现 " + bad.Count + " 个文件异常",
                        String.Join("、", bad.ToArray()) + "。可在右侧工具栏卸载或重装。",
                        "打开工具栏", delegate { SetDrawerOpen(true); });
            });
        }

        private async Task RemoveAddonAsync(AddonSpec spec)
        {
            string target = playablePath;
            if (spec == null || target == null) return;
            await RunOperation("卸载语言包 " + spec.Name, Work.Addon, async token =>
            {
                await Task.Run(() => LauncherService.RemoveAddon(target, spec.Id, token), token);
                token.ThrowIfCancellationRequested();
                await RefreshInstalledAddonsSummaryAsync(token);
                ShowToast("已卸载 " + spec.Name + " 并恢复默认语言文件");
            });
        }

        // ====================================================================
        // OPERATION RUNNER, LIVE SPEED METER & ERROR CLASSIFICATION
        // ====================================================================
        private async Task RunOperation(string title, Work kind, Func<CancellationToken, Task> body)
        {
            if (operation != null) return;
            CancelBackgroundPoll();
            var own = new CancellationTokenSource();
            operation = own;
            currentWork = kind;
            bool showTransferProgress = kind == Work.Install || kind == Work.Verify || kind == Work.TrimCache || kind == Work.Hotfix || kind == Work.RollbackHotfix || kind == Work.SelfUpdate;
            bool showAddonProgress = kind == Work.Addon;

            lock (progressLock) { progressRevision = shownRevision = 0; latestDone = -1; latestTotal = -1; latestMessage = title + "…"; }
            if (showTransferProgress)
            {
                progressCard.Visible = true;
                progTitleLbl.Text = title + " · " + SingleTierTitle;
                progPctLbl.Text = "…";
                progBar.Indeterminate = true;
                progBar.ActiveGlow = true;
                progMetaLbl.Text = "正在准备…";
                progFileLbl.Text = String.Empty;
                progPauseBtn.Text = kind == Work.Install ? "暂停" : (kind == Work.TrimCache ? "停止" : "取消");
                progPauseBtn.Kind = NoirButtonKind.Danger;
                progPauseBtn.Visible = true;
                progPauseBtn.Enabled = true;
                pulse.Start();
            }
            else if (showAddonProgress)
            {
                addonProgressCard.Visible = true;
                addonProgTitleLbl.Text = title + "…";
                addonProgMetaLbl.Text = "正在下载并校验语言包…";
                addonProgBar.Indeterminate = true;
                addonProgBar.ActiveGlow = true;
                addonCancelBtn.Enabled = true;
                pulse.Start();
            }

            RefreshComputedUi();
            bool cancelledInstall = false;
            try
            {
                await body(own.Token);
            }
            catch (OperationCanceledException)
            {
                if (kind == Work.Install)
                {
                    hasPausedInSession = true;
                    lock (progressLock)
                    {
                        if (latestDone >= 0) pausedDoneBytes = latestDone;
                        if (latestTotal > 0) pausedTotalBytes = latestTotal;
                    }
                    cancelledInstall = true;
                    ShowToast("下载已暂停，断点已保存");
                }
                else
                {
                    ShowToast(kind == Work.TrimCache ? "已停止清理缓存" : "操作已取消");
                }
            }
            catch (Exception error)
            {
                PresentClassifiedError(error);
                if (showTransferProgress)
                {
                    progBar.Indeterminate = false;
                    progBar.ActiveGlow = false;
                    progPauseBtn.Visible = false;
                }
            }
            finally
            {
                pulse.Stop();
                if (showAddonProgress)
                {
                    addonProgBar.Indeterminate = false;
                    addonProgBar.ActiveGlow = false;
                    addonProgressCard.Visible = false;
                }
                operation = null;
                own.Dispose();
                currentWork = Work.None;
                P2pEngine.StopBackgroundSeeding();
                RefreshComputedUi();
                if (closeWhenDone && IsHandleCreated) BeginInvoke((Action)Close);
            }
            if (cancelledInstall && !IsDisposed && !closeWhenDone)
            {
                await RefreshProgressSnapshotAsync(CancellationToken.None);
            }
        }

        private void ResetSpeedTracker()
        {
            speedClock.Restart();
            speedPrevBytes = -1;
            speedPrevMs = 0;
            speedBytesPerSec = 0;
            installHighWaterBytes = 0;
        }

        private void ReceiveProgress(string message, long done, long total)
        {
            lock (progressLock)
            {
                latestMessage = message;
                latestDone = done;
                latestTotal = total;
                progressRevision++;
            }
        }

        private void PaintProgress()
        {
            if (operation == null || operation.IsCancellationRequested) return;
            string message;
            long done, total;
            lock (progressLock)
            {
                if (progressRevision == shownRevision) return;
                shownRevision = progressRevision;
                message = latestMessage;
                done = latestDone;
                total = latestTotal;
            }

            if (currentWork == Work.Addon)
            {
                if (done >= 0 && total > 0)
                {
                    double frac = Math.Min(1.0, (double)done / total);
                    addonProgBar.Indeterminate = false;
                    addonProgBar.Value = frac;
                    MtHttpTelemetry addonMt;
                    if (MultiThreadHttpDownloader.TryParseTelemetryMessage(message, out addonMt))
                    {
                        string spd = addonMt.DownBps > 1024 ? (" · " + Bytes(addonMt.DownBps) + "/s") : "";
                        addonProgMetaLbl.Text = (frac * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "% · " +
                            Bytes(done) + " / " + Bytes(total) + spd + " · " +
                            addonMt.Threads.ToString(CultureInfo.InvariantCulture) + " 线程";
                    }
                    else
                    {
                        addonProgMetaLbl.Text = (frac * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "% · " +
                            Bytes(done) + " / " + Bytes(total);
                    }
                }
                else
                {
                    addonProgBar.Indeterminate = true;
                    addonProgMetaLbl.Text = message ?? "正在处理…";
                }
                return;
            }

            if (done < 0 || total < 0)
            {
                progBar.Indeterminate = true;
                progPctLbl.Text = "处理中";
                progMetaLbl.Text = currentWork == Work.TrimCache ? "正在清理临时安装缓存…" :
                    currentWork == Work.SelfUpdate ? "正在校验并替换启动器…" :
                    currentWork == Work.RollbackHotfix ? "正在校验并还原更新前文件…" :
                    currentWork == Work.Hotfix ? "正在应用游戏热更新补丁…" :
                    "正在解压并安装游戏文件…";
                if (!String.IsNullOrWhiteSpace(message))
                    progFileLbl.Text = LauncherService.SanitizeForDisplay(message);
                return;
            }

            long nowMs = speedClock.ElapsedMilliseconds;
            if (speedPrevBytes < 0 || done < speedPrevBytes)
            {
                speedPrevBytes = done;
                speedPrevMs = nowMs;
            }
            else if (nowMs - speedPrevMs >= 300)
            {
                double dtSec = (nowMs - speedPrevMs) / 1000.0;
                double inst = (done - speedPrevBytes) / dtSec;
                speedBytesPerSec = speedBytesPerSec <= 0 ? inst : (speedBytesPerSec * 0.65 + inst * 0.35);
                speedPrevBytes = done;
                speedPrevMs = nowMs;
            }

            MtHttpTelemetry mt;
            if ((currentWork == Work.Install || currentWork == Work.Hotfix) && MultiThreadHttpDownloader.TryParseTelemetryMessage(message, out mt))
            {
                if (currentWork == Work.Install && done > installHighWaterBytes) installHighWaterBytes = done;
                long showDone = currentWork == Work.Install ? Math.Max(done, installHighWaterBytes) : done;
                double mtFrac = total == 0 ? 1.0 : Math.Min(1.0, (double)showDone / total);
                progBar.Indeterminate = false;
                progBar.Value = mtFrac;
                progPctLbl.Text = (mtFrac * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";
                long showSpeed = mt.DownBps > 0 ? mt.DownBps : (long)speedBytesPerSec;
                string mtSpeedText = showSpeed > 1024 ? (Bytes(showSpeed) + "/s") : "连接中…";
                progMetaLbl.Text = "已下载 " + Bytes(showDone) + " / " + Bytes(total) + "  ·  " + mtSpeedText;
                progFileLbl.Text = mt.Threads.ToString(CultureInfo.InvariantCulture) + " 线程 · " + mt.MirrorName;
                return;
            }

            P2pTelemetry p2p;
            if (currentWork == Work.Install && P2pEngine.TryParseTelemetryMessage(message, out p2p))
            {
                bool isChecking = p2p.State == "checking" || p2p.State == "checking_resume";
                long showDone = isChecking ? Math.Max(done, installHighWaterBytes) : done;
                if (!isChecking) installHighWaterBytes = Math.Max(done, 0);
                double p2pFrac = total == 0 ? 1.0 : Math.Min(1.0, (double)showDone / total);
                progBar.Indeterminate = false;
                progBar.Value = p2pFrac;
                progPctLbl.Text = (p2pFrac * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";
                long showSpeed = p2p.DownBps > 0 ? p2p.DownBps : (long)speedBytesPerSec;
                string p2pSpeedText = showSpeed > 1024 ? (Bytes(showSpeed) + "/s") :
                                      (isChecking ? "校验进度…" : "连接中…");
                progMetaLbl.Text = "已下载 " + Bytes(showDone) + " / " + Bytes(total) + "  ·  " + p2pSpeedText;
                if (isChecking)
                    progFileLbl.Text = "正在校验已下载进度…";
                else if (p2p.State == "verifying")
                    progFileLbl.Text = "正在校验文件…";
                else
                    progFileLbl.Text = "P2P · " + p2p.Peers.ToString(CultureInfo.InvariantCulture) + " 个节点";
                return;
            }

            long fallbackDone = currentWork == Work.Install ? Math.Max(done, installHighWaterBytes) : done;
            if (currentWork == Work.Install && fallbackDone > installHighWaterBytes) installHighWaterBytes = fallbackDone;
            double fraction = total == 0 ? 1.0 : Math.Min(1.0, (double)fallbackDone / total);
            progBar.Indeterminate = false;
            progBar.Value = fraction;
            progPctLbl.Text = (fraction * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";

            if (currentWork == Work.RollbackHotfix)
            {
                progMetaLbl.Text = "步骤 " + fallbackDone.ToString(CultureInfo.InvariantCulture) + " / " +
                    total.ToString(CultureInfo.InvariantCulture) + " · 回退中";
                if (!String.IsNullOrWhiteSpace(message))
                    progFileLbl.Text = FormatProgressMessage(message);
                return;
            }
            string speedText = (currentWork == Work.Install || currentWork == Work.Hotfix)
                ? (speedBytesPerSec > 1024 ? (Bytes((long)speedBytesPerSec) + "/s") : "准备中…")
                : (currentWork == Work.Verify ? "校验中" : "处理中");
            progMetaLbl.Text = "已下载 " + Bytes(fallbackDone) + " / " + Bytes(total) + "  ·  " + speedText;
            if (!String.IsNullOrWhiteSpace(message))
                progFileLbl.Text = FormatProgressMessage(message);
        }

        private static string FormatProgressMessage(string raw)
        {
            string clean = LauncherService.SanitizeForDisplay(raw);
            if (clean.StartsWith("Fetching signed torrent ", StringComparison.Ordinal))
                return "正在获取下载索引…";
            if (clean.StartsWith("Downloading ", StringComparison.Ordinal))
                return "正在下载：" + clean.Substring("Downloading ".Length);
            if (clean.StartsWith("Staged ", StringComparison.Ordinal))
                return "已校验完成：" + clean.Substring("Staged ".Length);
            if (clean.StartsWith("Reusing ", StringComparison.Ordinal))
                return "跳过已有完好文件：" + clean.Substring("Reusing ".Length);
            if (clean.StartsWith("Verifying ", StringComparison.Ordinal))
                return "正在校验：" + clean.Substring("Verifying ".Length);
            if (clean.StartsWith("Released cache: ", StringComparison.Ordinal))
                return "已清理缓存：" + clean.Substring("Released cache: ".Length);
            return clean;
        }

        private void PresentClassifiedError(Exception error)
        {
            string raw = LauncherService.SanitizeForDisplay(error.Message ?? error.GetType().Name);
            LogUploadService.AppendLauncherLog("UI_ERROR", raw);
            alertCard.Tag = "error";

            if (raw.IndexOf("Insufficient free space", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (error is IOException && (error.HResult & 0xFFFF) == 0x70))
            {
                string detail = "目标磁盘剩余空间不足，无法完成安装。";
                Match m = RequiredBytesRx.Match(raw);
                long reqBytes;
                string driveLabel = !String.IsNullOrWhiteSpace(settings.Root) && IsLocalAbsolute(settings.Root)
                    ? Path.GetPathRoot(settings.Root).TrimEnd('\\') : "目标盘";
                string freeText = String.Empty;
                if (!String.IsNullOrWhiteSpace(settings.Root) && IsLocalAbsolute(settings.Root))
                {
                    DiskSpaceSnapshot ds = cachedDiskSpace;
                    if (ds != null && ds.IsReady && !ds.HasError &&
                        String.Equals(ds.Path, settings.Root.Trim(), StringComparison.OrdinalIgnoreCase))
                        freeText = "，当前仅剩 " + Bytes(ds.AvailableFreeBytes);
                }
                if (m.Success && Int64.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out reqBytes))
                    detail = driveLabel + " 空间不足：还需要额外 " + Bytes(reqBytes) + freeText + "。请清理空间或更换安装磁盘。";
                ShowAlert(NoirPalette.ErrorSurface, NoirPalette.ErrorBorder, NoirPalette.ErrorInk,
                    "磁盘空间不足", detail,
                    "更改位置", delegate { SelectPage(1); rootInput.Focus(); });
                return;
            }

            if (IsNetworkOrOfflineError(error))
            {
                string extra = playablePath != null
                    ? " 已安装的本地游戏仍可直接离线启动。"
                    : " 请检查网络连接后重试。";
                string proxyHint = Feed.DescribeConfiguredProxy();
                string diag = CompactDiagnostic(raw);
                string body = "当前网络不可达或服务器暂时无法访问。" + extra;
                if (!String.IsNullOrEmpty(proxyHint))
                    body += " 检测到系统代理 " + proxyHint + "（已尝试自动绕过直连仍失败，请检查代理或防火墙）。";
                if (!String.IsNullOrEmpty(diag))
                    body += "（" + diag + "）";
                ShowAlert(NoirPalette.ErrorSurface, NoirPalette.ErrorBorder, NoirPalette.ErrorInk,
                    "无法连接更新服务器",
                    body,
                    "重试", delegate { var _ = CheckSourceAsync(false); });
                return;
            }

            if (raw.IndexOf("signature", StringComparison.OrdinalIgnoreCase) >= 0 ||
                raw.IndexOf("Signed manifest", StringComparison.OrdinalIgnoreCase) >= 0 ||
                raw.IndexOf("SHA-256", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ShowAlert(NoirPalette.ErrorSurface, NoirPalette.ErrorBorder, NoirPalette.ErrorInk,
                    "文件安全校验未通过",
                    raw + " 为保护本地文件，本次下载已安全中止。",
                    "重试", delegate { var _ = CheckSourceAsync(false); });
                return;
            }

            ShowAlert(NoirPalette.ErrorSurface, NoirPalette.ErrorBorder, NoirPalette.ErrorInk,
                "操作未能完成", raw, null, null);
        }

        private static string CompactDiagnostic(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return String.Empty;
            string s = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
            while (s.IndexOf("  ", StringComparison.Ordinal) >= 0)
                s = s.Replace("  ", " ");
            return s.Length > 110 ? s.Substring(0, 107) + "..." : s;
        }

        private static bool IsNetworkOrOfflineError(Exception error)
        {
            if (error == null) return false;
            if (error is System.Net.WebException || error is System.Net.Sockets.SocketException) return true;
            if (error.InnerException != null && IsNetworkOrOfflineError(error.InnerException)) return true;
            string msg = error.Message ?? String.Empty;
            return msg.IndexOf("Feed connection failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("Unexpected feed HTTP status", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("Unable to connect", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("remote name could not be resolved", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ShowAlert(Color bg, Color border, Color accent, string title, string body, string actionLabel, Action onAction)
        {
            alertCard.SurfaceColor = bg;
            alertCard.BorderColor = border;
            alertCard.AccentBarColor = accent;
            alertTitleLbl.BackColor = bg;
            alertTitleLbl.ForeColor = accent;
            alertTitleLbl.Text = title;
            alertBodyLbl.BackColor = bg;
            alertBodyLbl.Text = body;
            alertActionHandler = onAction;
            bool showBtn = !String.IsNullOrEmpty(actionLabel) && onAction != null;
            if (showBtn) alertActionBtn.Text = actionLabel;
            alertActionBtn.Visible = showBtn;
            alertCard.Visible = true;
            LayoutHomePage();
            // Never fail silently when user is on the Settings page (alertCard lives on pages[0])!
            if (activePage != 0)
            {
                if (settingsStatusLbl != null)
                {
                    settingsStatusLbl.ForeColor = accent;
                    settingsStatusLbl.Text = title + "：" + CompactDiagnostic(body);
                }
                ShowToast(title + "：" + CompactDiagnostic(body));
            }
        }

        private void ClearAlert()
        {
            alertCard.Visible = false;
            alertCard.Tag = null;
            alertActionHandler = null;
            if (pages[0] != null) pages[0].AutoScrollPosition = Point.Empty;
            LayoutHomePage();
        }

        private void ShowToast(string message)
        {
            if (toast != null && IsHandleCreated)
                toast.ShowMessage(message, this);
        }

        private void UpdateDiskSpaceReadout()
        {
            if (diskSpaceLbl == null) return;
            string path = (rootInput != null ? rootInput.Text : (settings.Root ?? String.Empty)).Trim();
            if (!IsLocalAbsolute(path))
            {
                diskSpaceLbl.ForeColor = NoirPalette.InkMuted;
                diskSpaceLbl.Text = "请选择本机磁盘上的文件夹路径（例如 D:\\R5M_Game）";
                return;
            }
            DiskSpaceSnapshot snap = cachedDiskSpace;
            if (snap == null || !String.Equals(snap.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                diskSpaceLbl.ForeColor = NoirPalette.InkMuted;
                diskSpaceLbl.Text = "正在读取目标磁盘可用空间…";
                QueueDiskSpaceProbeAsync(path);
                return;
            }
            string vol = Path.GetPathRoot(path);
            if (snap.HasError)
            {
                diskSpaceLbl.ForeColor = NoirPalette.InkMuted;
                diskSpaceLbl.Text = "无法读取目标磁盘空间";
                return;
            }
            if (!snap.IsReady)
            {
                diskSpaceLbl.ForeColor = NoirPalette.ErrorInk;
                diskSpaceLbl.Text = vol + " 磁盘当前不可用";
                return;
            }
            Release sel = SelectedRelease();
            long need = sel != null ? TotalBytes(sel) : 0;
            bool low = (need > 0 && snap.AvailableFreeBytes < need) || snap.AvailableFreeBytes < 10L * 1024 * 1024 * 1024;
            diskSpaceLbl.ForeColor = low ? NoirPalette.ErrorInk : NoirPalette.InkSecondary;
            diskSpaceLbl.Text = vol + " 剩余空间 " + Bytes(snap.AvailableFreeBytes) +
                (low ? "（建议预留 20 GB 以上空间）" : " · 空间充足");
        }

        // ====================================================================
        // HELPERS & DIALOGS
        // ====================================================================
        private void SaveConfiguration(string source, string root, string game, string tier)
        {
            string prevSource = settings.Source, prevRoot = settings.Root, prevGame = settings.Game, prevTier = settings.Tier;
            int prevPort = settings.Port;
            string prevText = settings.TextLanguage, prevVoice = settings.VoiceLanguage;
            string prevCustomArgs = settings.CustomLaunchArgs;
            string rawCustomArgs = launchArgsInput != null ? launchArgsInput.Text : (homeLaunchArgsBox != null ? homeLaunchArgsBox.Text : settings.CustomLaunchArgs);
            string cleanCustomArgs = LauncherSettings.SanitizeCustomLaunchArgs(rawCustomArgs, true);
            settings.Source = source;
            settings.Root = root;
            settings.Game = game;
            settings.Tier = SingleTierId;
            settings.Port = Decimal.ToInt32(portBox.Value);
            settings.TextLanguage = textLangBox.SelectedIndex == 1 ? "english" : "schinese";
            settings.VoiceLanguage = voiceLangBox.SelectedIndex == 1 ? "mandarin" : "english";
            settings.CustomLaunchArgs = cleanCustomArgs;
            settings.SeedAfterDownload = false;
            try { settings.Save(); }
            catch
            {
                settings.Source = prevSource;
                settings.Root = prevRoot;
                settings.Game = prevGame;
                settings.Tier = prevTier;
                settings.Port = prevPort;
                settings.TextLanguage = prevText;
                settings.VoiceLanguage = prevVoice;
                settings.CustomLaunchArgs = prevCustomArgs;
                throw;
            }
            suppressLangEvents = true;
            suppressLaunchArgsSync = true;
            try
            {
                if (sourceInput != null && sourceInput.Text != (settings.Source ?? String.Empty)) sourceInput.Text = settings.Source ?? String.Empty;
                if (rootInput != null && rootInput.Text != (settings.Root ?? String.Empty)) rootInput.Text = settings.Root ?? String.Empty;
                if (launchArgsInput != null && launchArgsInput.Text != cleanCustomArgs) launchArgsInput.Text = cleanCustomArgs;
                if (homeLaunchArgsBox != null && homeLaunchArgsBox.Text != cleanCustomArgs) homeLaunchArgsBox.Text = cleanCustomArgs;
            }
            finally
            {
                suppressLaunchArgsSync = false;
                suppressLangEvents = false;
            }
        }

        private void BrowseCatalog()
        {
            try
            {
                using (var picker = new OpenFileDialog
                {
                    Title = "选择本地更新清单文件",
                    Filter = "JSON 清单文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false,
                    RestoreDirectory = true
                })
                {
                    if (picker.ShowDialog(this) == DialogResult.OK) sourceInput.Text = picker.FileName;
                }
            }
            catch (Exception error)
            {
                settingsStatusLbl.ForeColor = NoirPalette.ErrorInk;
                settingsStatusLbl.Text = DescribeShort(error);
            }
        }

        private string ChooseFolder(string prompt, string current, bool allowNew)
        {
            using (var picker = new FolderBrowserDialog { Description = prompt, ShowNewFolderButton = allowNew })
            {
                if (!String.IsNullOrEmpty(current) && IsLocalAbsolute(current) && Directory.Exists(current))
                    picker.SelectedPath = current;
                return picker.ShowDialog(this) == DialogResult.OK ? picker.SelectedPath : null;
            }
        }

        private void OpenFolderSafe(string path)
        {
            try
            {
                if (!String.IsNullOrWhiteSpace(path) && IsLocalAbsolute(path) && Directory.Exists(path))
                    Process.Start("explorer.exe", "\"" + Path.GetFullPath(path) + "\"");
                else
                    ShowToast("目录尚未创建");
            }
            catch (Exception error) { ShowToast(DescribeShort(error)); }
        }

        private void CancelOperation()
        {
            if (operation == null || operation.IsCancellationRequested) return;
            operation.Cancel();
            if (currentWork == Work.Install)
            {
                progTitleLbl.Text = "正在安全暂停并保存断点…";
                progPauseBtn.Enabled = false;
            }
            else if (currentWork == Work.Addon)
            {
                addonProgTitleLbl.Text = "正在取消语言包任务…";
                addonCancelBtn.Enabled = false;
            }
            secondaryCtaBtn.Enabled = false;
        }

        private void ClosingWindow(object sender, FormClosingEventArgs args)
        {
            bool gameRunning = false;
            try { gameRunning = activeGameProcess != null && !activeGameProcess.HasExited; }
            catch (Exception) { gameRunning = false; }
            if (gameRunning && LocalGame.IsLocalSpireShimActive && args.CloseReason == CloseReason.UserClosing)
            {
                DialogResult dr = MessageBox.Show(this,
                    "游戏仍在运行中。关闭启动器会导致比赛服联机认证通道断开，无法再次点击「游玩」连接比赛服。\n\n建议最小化启动器保持后台运行，确定要立即关闭启动器吗？",
                    "R5M Launcher",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (dr != DialogResult.Yes)
                {
                    args.Cancel = true;
                    return;
                }
            }
            updatePollTimer.Stop();
            CancelBackgroundPoll();
            CancellationTokenSource luCts = logUploadCts;
            if (luCts != null)
            {
                try { luCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            P2pEngine.StopBackgroundSeeding();
            LocalGame.StopLocalSpireShim();
            if (operation == null) return;
            args.Cancel = true;
            closeWhenDone = true;
            CancelOperation();
        }

        private static bool IsLocalAbsolute(string value)
        {
            return !String.IsNullOrEmpty(value) && value.Length >= 4 &&
                ((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')) &&
                value[1] == ':' && (value[2] == '\\' || value[2] == '/');
        }

        private static void ValidateSource(string source)
        {
            if (IsLocalAbsolute(source)) return;
            Uri uri;
            if (!Uri.TryCreate(source, UriKind.Absolute, out uri) || String.IsNullOrEmpty(uri.Host) ||
                !String.IsNullOrEmpty(uri.UserInfo) ||
                !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1")))
                throw new ArgumentException("请输入有效的 HTTPS 地址、127.0.0.1 本地测试地址或本机清单路径。");
        }

        private static long TotalBytes(Release release)
        {
            long sum = 0;
            if (release != null && release.Files != null)
                foreach (Payload f in release.Files) sum = checked(sum + f.Size);
            return sum;
        }

        private static string WorkTitle(Work w)
        {
            switch (w)
            {
                case Work.CheckSource: return "正在检查更新";
                case Work.Install: return "正在下载与安装";
                case Work.Hotfix: return "正在热更新游戏";
                case Work.RollbackHotfix: return "正在回退热更新";
                case Work.SelfUpdate: return "正在热更新启动器";
                case Work.Verify: return "正在校验完整性";
                case Work.TrimCache: return "正在清理缓存";
                case Work.Addon: return "正在处理语言包";
                case Work.AutoDetect: return "正在自动扫描本地游戏";
                default: return "正在检测游戏状态";
            }
        }

        private static string WorkBusyCta(Work w)
        {
            switch (w)
            {
                case Work.Install: return "下载中…";
                case Work.Hotfix: return "热更中…";
                case Work.RollbackHotfix: return "回退中…";
                case Work.SelfUpdate: return "更新中…";
                case Work.Verify: return "校验中…";
                case Work.TrimCache: return "清理中…";
                case Work.Addon: return "处理中…";
                case Work.AutoDetect: return "扫描中…";
                default: return "检查中…";
            }
        }

        private static string DescribeShort(Exception error)
        {
            return String.IsNullOrWhiteSpace(error.Message) ? error.GetType().Name : error.Message;
        }

        private static string Bytes(long value)
        {
            double leading = value;
            foreach (string unit in new[] { "B", "KB", "MB", "GB" })
            {
                if (leading < 1000 || unit == "GB") return leading.ToString("0.##", CultureInfo.InvariantCulture) + " " + unit;
                leading /= 1000;
            }
            return value.ToString(CultureInfo.InvariantCulture) + " B";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (outsideClickFilter != null)
                {
                    Application.RemoveMessageFilter(outsideClickFilter);
                    outsideClickFilter = null;
                }
                P2pEngine.StopBackgroundSeeding();
                LocalGame.StopLocalSpireShim();
                if (activeGameProcess != null)
                {
                    try { activeGameProcess.Dispose(); }
                    catch (Exception) { }
                    activeGameProcess = null;
                }
                updatePollTimer.Stop();
                updatePollTimer.Dispose();
                CancelBackgroundPoll();
                CancellationTokenSource luCts = logUploadCts;
                if (luCts != null)
                {
                    try { luCts.Cancel(); }
                    catch (ObjectDisposedException) { }
                }
                drawerAnimTimer.Stop();
                drawerAnimTimer.Dispose();
                pulse.Dispose();
                tips.Dispose();
                DisposeFonts();
            }
            base.Dispose(disposing);
        }
    }

    internal static class NoirControlExt
    {
        internal static bool TagEquals(this Control c, string expected)
        {
            return c != null && String.Equals(c.Tag as string, expected, StringComparison.Ordinal);
        }
    }
}
