using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GPTResetWidget
{
    public sealed class WidgetForm : Form
    {
        private const int WidgetWidth = 268;
        private const int WidgetHeight = 96;
        private const int CornerRadius = 14;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private readonly AppConfig _config;
        private ResetState _state;
        private bool _isFetching;
        private bool _isCheckingUpdate;
        private bool _isUpdating;
        private DateTime _nextGitUpdateCheckUtc = DateTime.UtcNow.AddHours(1);
        private bool _isDragging;
        private Point _dragStartCursor;
        private Point _dragStartForm;
        private bool _hoverRefresh;

        private readonly Rectangle _refreshHitBox = new Rectangle(WidgetWidth - 30, 8, 22, 20);
        private readonly Timer _uiTimer;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _appIcon;
        private readonly ToolTip _toolTip;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _topMostItem;

        private string _lastRenderKey = "";
        private DateTime? _lastNotifiedResetUtc;
        private DateTime? _lastNotifiedScheduledUtc;

        private readonly Font _fontHeader = new Font("Segoe UI", 7.25f, FontStyle.Bold);
        private readonly Font _fontHero = new Font("Consolas", 19.5f, FontStyle.Bold);
        private readonly Font _fontHeroKor = new Font("Malgun Gothic", 10.75f, FontStyle.Bold);
        private readonly Font _fontBadge = new Font("Malgun Gothic", 7.25f, FontStyle.Bold);
        private readonly Font _fontMeta = new Font("Malgun Gothic", 7.0f, FontStyle.Regular);
        private readonly Font _fontGlyph = new Font("Segoe UI Symbol", 9.5f, FontStyle.Regular);

        [DllImport("Gdi32.dll", EntryPoint = "CreateRoundRectRgn")]
        private static extern IntPtr CreateRoundRectRgn(
            int nLeftRect, int nTopRect, int nRightRect, int nBottomRect,
            int nWidthEllipse, int nHeightEllipse);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        public WidgetForm(AppConfig config)
        {
            _config = config ?? new AppConfig();
            _state = new ResetState();

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(WidgetWidth, WidgetHeight);
            ShowInTaskbar = false;
            TopMost = _config.AlwaysOnTop;
            Opacity = 0.93;
            BackColor = Color.FromArgb(20, 24, 33);
            Text = "Codex Reset Widget";

            ApplyRoundedRegion();
            ApplyInitialPosition();

            _toolTip = new ToolTip
            {
                AutoPopDelay = 12000,
                InitialDelay = 350,
                ReshowDelay = 200
            };

            _appIcon = CreateDotIcon(Color.FromArgb(56, 189, 148));
            Icon = _appIcon;

            // 우클릭 컨텍스트 메뉴
            _menu = new ContextMenuStrip();
            var refreshItem = new ToolStripMenuItem("지금 새로고침", null, delegate { TriggerFetchAsync(true); });
            _topMostItem = new ToolStripMenuItem("항상 위 표시", null, ToggleAlwaysOnTop)
            {
                Checked = _config.AlwaysOnTop
            };
            var manualItem = new ToolStripMenuItem("예정 시각 수동 설정...", null, OpenManualDialog);
            var accountUsageItem = new ToolStripMenuItem("내 계정 리셋 확인 (ChatGPT)", null, delegate { OpenUrl("https://chatgpt.com/codex/settings/usage"); });
            var openSourceItem = new ToolStripMenuItem("원본 공지 / 사이트 열기", null, delegate { OpenSourceUrl(); });
            var updateItem = new ToolStripMenuItem("업데이트 확인 (v" + GitUpdater.CurrentVersion + ")", null, delegate { CheckGitUpdateAsync(true); });
            var githubItem = new ToolStripMenuItem("GitHub 방문 (★ Star)", null, delegate { OpenUrl("https://github.com/Honeybear-KR/GPTResetWiget"); });
            var toggleVisibleItem = new ToolStripMenuItem("위젯 표시/숨기기", null, ToggleVisibility);
            var exitItem = new ToolStripMenuItem("종료", null, delegate { ExitApplication(); });

            _menu.Items.Add(refreshItem);
            _menu.Items.Add(_topMostItem);
            _menu.Items.Add(manualItem);
            _menu.Items.Add(accountUsageItem);
            _menu.Items.Add(openSourceItem);
            _menu.Items.Add(updateItem);
            _menu.Items.Add(githubItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(toggleVisibleItem);
            _menu.Items.Add(exitItem);
            ContextMenuStrip = _menu;

            // 시스템 트레이 아이콘
            _trayIcon = new NotifyIcon
            {
                Icon = _appIcon,
                Text = "Codex Reset Widget (Tibo @thsottiaux)",
                Visible = true,
                ContextMenuStrip = _menu
            };
            _trayIcon.DoubleClick += delegate
            {
                Show();
                WindowState = FormWindowState.Normal;
                Activate();
            };

            // 1초 카운트다운 틱 (변경 있을 때만 다시 그려 CPU 점유율 최소화)
            _uiTimer = new Timer { Interval = 1000 };
            _uiTimer.Tick += OnUiTick;
            _uiTimer.Start();

            // 시작 직후 즉시 첫 조회
            Shown += delegate { TriggerFetchAsync(false); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW; // Alt+Tab 목록에서 숨김
                return cp;
            }
        }

        private void ApplyRoundedRegion()
        {
            IntPtr hRgn = CreateRoundRectRgn(0, 0, Width + 1, Height + 1, CornerRadius * 2, CornerRadius * 2);
            Region = Region.FromHrgn(hRgn);
            DeleteObject(hRgn);
        }

        private void ApplyInitialPosition()
        {
            if (_config.HasSavedPosition)
            {
                var candidate = new Rectangle(_config.WindowX, _config.WindowY, Width, Height);
                bool onScreen = false;
                foreach (Screen s in Screen.AllScreens)
                {
                    if (s.WorkingArea.IntersectsWith(candidate))
                    {
                        onScreen = true;
                        break;
                    }
                }

                if (onScreen)
                {
                    Location = new Point(_config.WindowX, _config.WindowY);
                    return;
                }
            }

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 20, area.Bottom - Height - 20);
        }

        private void OnUiTick(object sender, EventArgs e)
        {
            // 1시간 주기 자동 갱신
            if (!_isFetching && DateTime.UtcNow >= _state.NextCheckUtc)
            {
                TriggerFetchAsync(false);
            }

            // 1시간 주기 Git 원격 저장소 자동 업데이트 확인
            if (!_isCheckingUpdate && DateTime.UtcNow >= _nextGitUpdateCheckUtc)
            {
                CheckGitUpdateAsync(false);
            }

            // 수동 예정 시간이 만료되었으면 자동 정리
            if (_config.ManualResetUtc.HasValue && _config.ManualResetUtc.Value <= DateTime.UtcNow)
            {
                _config.ManualResetUtc = null;
                ConfigStore.Save(_config);
                TriggerFetchAsync(false);
            }

            string key = BuildRenderKey();
            if (key != _lastRenderKey)
            {
                _lastRenderKey = key;
                Invalidate();
            }
        }

        private void CheckGitUpdateAsync(bool userInitiated)
        {
            if (_isCheckingUpdate) return;
            _isCheckingUpdate = true;
            _nextGitUpdateCheckUtc = DateTime.UtcNow.AddHours(1);

            Task.Run(delegate
            {
                GitUpdateCheckResult res = GitUpdater.CheckForUpdate();
                string updateError = "";
                bool readyToRestart = false;

                if (res.Available && !string.IsNullOrEmpty(res.DownloadUrl))
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try
                        {
                            BeginInvoke((Action)(delegate
                            {
                                _isUpdating = true;
                                _lastRenderKey = "";
                                Invalidate();
                                _trayIcon.ShowBalloonTip(
                                    4000,
                                    "Codex Reset Widget 업데이트",
                                    res.Message + " — 잠시 후 위젯이 재시작 됩니다.",
                                    ToolTipIcon.Info);
                            }));
                        }
                        catch
                        {
                        }
                    }

                    readyToRestart = GitUpdater.DownloadAndApplyUpdate(res.DownloadUrl, out updateError);
                    if (readyToRestart)
                    {
                        // 사용자가 위젯 안내 문구를 인지할 수 있도록 잠시 대기
                        System.Threading.Thread.Sleep(900);
                    }
                }

                if (!IsDisposed && IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke((Action)(delegate
                        {
                            _isCheckingUpdate = false;
                            if (readyToRestart)
                            {
                                ExitApplication();
                            }
                            else if (res.Available)
                            {
                                _isUpdating = false;
                                _lastRenderKey = "";
                                Invalidate();
                                _trayIcon.ShowBalloonTip(
                                    4000,
                                    "Codex Reset Widget 업데이트 실패",
                                    string.IsNullOrEmpty(updateError) ? "다운로드 또는 교체 준비에 실패했습니다." : updateError,
                                    ToolTipIcon.Warning);
                            }
                            else if (userInitiated)
                            {
                                _trayIcon.ShowBalloonTip(
                                    3500,
                                    "Codex Reset Widget 업데이트",
                                    res.Message ?? "업데이트 확인 완료",
                                    res.Succeeded ? ToolTipIcon.Info : ToolTipIcon.Warning);
                            }
                        }));
                    }
                    catch
                    {
                    }
                }
            });
        }

        private void TriggerFetchAsync(bool userInitiated)
        {
            if (_isFetching) return;
            _isFetching = true;
            Invalidate();

            DateTime? manualUtc = _config.ManualResetUtc;
            int pollSeconds = _config.PollIntervalSeconds;

            Task.Run(delegate
            {
                ResetState fresh = ApiClient.FetchLatest(manualUtc, pollSeconds);
                if (!IsDisposed && IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke((Action)(delegate { ApplyFreshState(fresh, userInitiated); }));
                    }
                    catch
                    {
                        // 종료 중 무시
                    }
                }
            });
        }

        private void ApplyFreshState(ResetState fresh, bool userInitiated)
        {
            _isFetching = false;

            // 새 리셋 감지 시 트레이 풍선 알림
            if (!userInitiated && _state.LastCheckedUtc.HasValue)
            {
                if (fresh.LastResetUtc.HasValue &&
                    (!_lastNotifiedResetUtc.HasValue || fresh.LastResetUtc.Value > _lastNotifiedResetUtc.Value))
                {
                    _lastNotifiedResetUtc = fresh.LastResetUtc.Value;
                    _trayIcon.ShowBalloonTip(
                        5000,
                        "Codex 리셋 확인",
                        fresh.Headline ?? "Tibo의 글로벌 리셋이 확인되었습니다.",
                        ToolTipIcon.Info);
                }
                else if (fresh.ScheduledResetUtc.HasValue &&
                         !fresh.IsManualSchedule &&
                         (!_lastNotifiedScheduledUtc.HasValue || fresh.ScheduledResetUtc.Value != _lastNotifiedScheduledUtc.Value))
                {
                    _lastNotifiedScheduledUtc = fresh.ScheduledResetUtc.Value;
                    string kstStr = ScheduleParser.ToKst(fresh.ScheduledResetUtc.Value).ToString("MM/dd HH:mm");
                    string title = fresh.IsLikelySchedule ? "Codex 예정 리셋 (가능성 높음)" : "Codex 예정 리셋 공지";
                    string prefix = fresh.IsApproximateSchedule ? "약 " : "";
                    _trayIcon.ShowBalloonTip(
                        5000,
                        title,
                        "예정 시각: " + prefix + kstStr + " KST" + (fresh.IsLikelySchedule ? " (가능성 높음)" : ""),
                        ToolTipIcon.Info);
                }
            }
            else
            {
                // 첫 로드 기준점 기록 (시작하자마자 중복 알림 방지)
                _lastNotifiedResetUtc = fresh.LastResetUtc;
                _lastNotifiedScheduledUtc = fresh.ScheduledResetUtc;
            }

            _state = fresh;
            UpdateTooltipAndTray();
            _lastRenderKey = "";
            Invalidate();
        }

        private void UpdateTooltipAndTray()
        {
            string tip = "Tibo (@thsottiaux) Codex Reset (KST 기준)\n";
            if (_state.ScheduledResetUtc.HasValue && _state.ScheduledResetUtc.Value > DateTime.UtcNow)
            {
                string kindLabel = string.IsNullOrEmpty(_state.ScheduledSourceKind) ? "공지" : _state.ScheduledSourceKind;
                string approxPrefix = _state.IsApproximateSchedule ? "약 " : "";
                string likelySuffix = _state.IsLikelySchedule ? " (가능성 높음)" : "";
                tip += "예정 시각: " + approxPrefix + ScheduleParser.ToKst(_state.ScheduledResetUtc.Value).ToString("yyyy-MM-dd HH:mm") + " KST" + likelySuffix + " [" + kindLabel + "]\n";
                if (_state.IsApproximateSchedule)
                    tip += "정규화: 시각 미지정 공지 → 미국 태평양(PT) 오후 기준 추정\n";
                if (!string.IsNullOrWhiteSpace(_state.VerificationSummary))
                    tip += "독자 검증: " + _state.VerificationSummary + "\n";
                if (_state.ScheduledPostUtc.HasValue)
                {
                    string tzLabel = string.IsNullOrEmpty(_state.ScheduledSourceTz) ? "UTC" : _state.ScheduledSourceTz;
                    tip += "원본 공지: " + ScheduleParser.ToKst(_state.ScheduledPostUtc.Value).ToString("MM/dd HH:mm") + " KST (" + tzLabel + "→KST 환산)\n";
                }
            }
            else
            {
                tip += "상태: 최근 1주일 이내 예정된 리셋 없음\n";
                if (!string.IsNullOrWhiteSpace(_state.SuppressionSummary))
                    tip += "차단 사유: " + _state.SuppressionSummary + "\n";
            }
            if (_state.LastResetUtc.HasValue)
            {
                tip += "최근 리셋: " + ScheduleParser.ToKst(_state.LastResetUtc.Value).ToString("MM/dd HH:mm") + " KST\n";
            }
            if (_state.ScannedPostsCount > 0)
            {
                tip += "스캔: 공지·답변·리트윗 " + _state.ScannedPostsCount + "건";
                if (_state.FilteredExpiredCount > 0 || _state.FilteredRejectedCount > 0)
                    tip += " (만료 " + _state.FilteredExpiredCount + " · 비예고 " + _state.FilteredRejectedCount + " 제외)";
                tip += "\n";
            }
            if (_state.Prob24h.HasValue)
            {
                tip += "24h 확률: " + _state.Prob24h.Value + "%";
                if (_state.Prob48h.HasValue) tip += " · 48h: " + _state.Prob48h.Value + "%";
                tip += "\n";
            }
            if (!string.IsNullOrWhiteSpace(_state.Headline))
                tip += "원문: " + _state.Headline + "\n";
            tip += "Data: codex-reset.com · tiboreset.com";

            _toolTip.SetToolTip(this, tip);

            string trayText = "Codex Reset";
            if (_state.ScheduledResetUtc.HasValue && _state.ScheduledResetUtc.Value > DateTime.UtcNow)
            {
                TimeSpan rem = _state.ScheduledResetUtc.Value - DateTime.UtcNow;
                string prefix = _state.IsApproximateSchedule ? "~" : "";
                string suffix = _state.IsLikelySchedule ? " (가능성 높음)" : "";
                trayText = "Codex Reset: " + prefix + FormatCountdown(rem) + " 남음" + suffix;
            }
            else if (_state.Prob24h.HasValue)
            {
                trayText = "Codex Reset · 24h " + _state.Prob24h.Value + "%";
            }
            if (trayText.Length > 63) trayText = trayText.Substring(0, 63);
            _trayIcon.Text = trayText;
        }

        private string BuildRenderKey()
        {
            string hero = GetHeroText();
            string meta = GetMetaText();
            return string.Format("{0}|{1}|{2}|{3}|{4}|{5}",
                _state.Status,
                hero,
                meta,
                _isFetching ? "1" : "0",
                _isUpdating ? "1" : "0",
                _hoverRefresh ? "1" : "0");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // 배경 + 미묘한 상단 그라데이션
            var rect = new Rectangle(0, 0, Width, Height);
            using (var bgBrush = new LinearGradientBrush(
                rect,
                Color.FromArgb(26, 31, 43),
                Color.FromArgb(18, 21, 30),
                LinearGradientMode.Vertical))
            {
                g.FillRectangle(bgBrush, rect);
            }

            // 얇은 외곽 테두리
            using (var borderPath = CreateRoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius))
            using (var borderPen = new Pen(Color.FromArgb(52, 61, 80), 1f))
            {
                g.DrawPath(borderPen, borderPath);
            }

            // 1) 상단 헤더: 상태 점 + 라벨 + 새로고침 아이콘
            Color dotColor = _isUpdating ? Color.FromArgb(245, 183, 66) : GetStatusColor();
            using (var glowBrush = new SolidBrush(Color.FromArgb(55, dotColor)))
            {
                g.FillEllipse(glowBrush, 11, 10, 14, 14);
            }
            using (var dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, 14, 13, 8, 8);
            }

            using (var headerBrush = new SolidBrush(Color.FromArgb(170, 180, 198)))
            {
                g.DrawString("CODEX RESET", _fontHeader, headerBrush, 28, 10);
            }

            // 업데이트 진행 중에는 시간을 지우고 안내 문구만 표시
            if (_isUpdating)
            {
                using (var titleBrush = new SolidBrush(Color.FromArgb(244, 247, 252)))
                using (var subBrush = new SolidBrush(Color.FromArgb(170, 180, 198)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("업데이트 진행중입니다.", _fontHeroKor, titleBrush, new RectangleF(8, 32, Width - 16, 24), sf);
                    g.DrawString("잠시 후 위젯이 재시작 됩니다.", _fontMeta, subBrush, new RectangleF(8, 57, Width - 16, 20), sf);
                }
                return;
            }

            Color refreshColor = _isFetching
                ? Color.FromArgb(245, 183, 66)
                : (_hoverRefresh ? Color.FromArgb(236, 240, 248) : Color.FromArgb(128, 138, 158));
            using (var refBrush = new SolidBrush(refreshColor))
            {
                g.DrawString(_isFetching ? "⋯" : "↻", _fontGlyph, refBrush, Width - 26, 8);
            }

            // 2) 중앙 메인 카운트다운 또는 상태 텍스트
            bool hasSchedule = _state.ScheduledResetUtc.HasValue && _state.ScheduledResetUtc.Value > DateTime.UtcNow;
            string hero = GetHeroText();

            using (var heroBrush = new SolidBrush(Color.FromArgb(244, 247, 252)))
            {
                if (hasSchedule)
                {
                    g.DrawString(hero, _fontHero, heroBrush, 13, 30);
                }
                else
                {
                    g.DrawString(hero, _fontHeroKor, heroBrush, 14, 34);
                }
            }

            // 우측 작은 배지 (예정 / 수동 / 확률)
            string badgeText = GetBadgeText(hasSchedule);
            if (!string.IsNullOrEmpty(badgeText))
            {
                SizeF badgeSize = g.MeasureString(badgeText, _fontBadge);
                int bw = (int)Math.Ceiling(badgeSize.Width) + 10;
                int bh = 18;
                int bx = Width - bw - 14;
                int by = 38;
                Color badgeBg = hasSchedule
                    ? Color.FromArgb(46, 245, 183, 66)
                    : Color.FromArgb(42, 92, 156, 245);
                Color badgeFg = hasSchedule
                    ? Color.FromArgb(250, 204, 102)
                    : Color.FromArgb(148, 190, 255);

                using (var bp = CreateRoundedPath(new Rectangle(bx, by, bw, bh), 6))
                using (var bb = new SolidBrush(badgeBg))
                using (var bf = new SolidBrush(badgeFg))
                {
                    g.FillPath(bb, bp);
                    g.DrawString(badgeText, _fontBadge, bf, bx + 5, by + 2);
                }
            }

            // 3) 하단 미세 메타 라인
            string meta = GetMetaText();
            using (var metaBrush = new SolidBrush(Color.FromArgb(132, 142, 162)))
            {
                g.DrawString(meta, _fontMeta, metaBrush, 14, 71);
            }
        }

        private string GetHeroText()
        {
            if (_state.ScheduledResetUtc.HasValue && _state.ScheduledResetUtc.Value > DateTime.UtcNow)
            {
                string cd = FormatCountdown(_state.ScheduledResetUtc.Value - DateTime.UtcNow);
                return _state.IsApproximateSchedule ? "~" + cd : cd;
            }

            switch (_state.Status)
            {
                case WidgetStatusKind.Loading:
                    return "확인 중...";
                case WidgetStatusKind.Offline:
                    return "오프라인";
                default:
                    return "예정된 리셋 없음";
            }
        }

        private string GetBadgeText(bool hasSchedule)
        {
            if (hasSchedule)
            {
                if (_state.IsManualSchedule) return "수동 예정";
                if (_state.IsLikelySchedule)
                    return "예정(가능성 높음)";
                return _state.ScheduledSourceKind == "답변" ? "답변 확정" : "예정 리셋";
            }

            if (_state.Prob24h.HasValue)
                return "24h " + _state.Prob24h.Value + "%";

            return "";
        }

        private string GetMetaText()
        {
            string left;
            if (_state.ScheduledResetUtc.HasValue && _state.ScheduledResetUtc.Value > DateTime.UtcNow)
            {
                string prefix = _state.IsApproximateSchedule ? "약 KST " : "KST ";
                left = prefix + ScheduleParser.ToKst(_state.ScheduledResetUtc.Value).ToString("MM/dd HH:mm");
            }
            else if (_state.LastResetUtc.HasValue)
            {
                left = "최근 " + FormatElapsed(DateTime.UtcNow - _state.LastResetUtc.Value);
            }
            else if (_state.Status == WidgetStatusKind.Offline)
            {
                left = "재시도 대기";
            }
            else
            {
                left = "@thsottiaux";
            }

            int nextMin = Math.Max(0, (int)Math.Ceiling((_state.NextCheckUtc - DateTime.UtcNow).TotalMinutes));
            string right = "다음 " + nextMin + "m";
            return left + "  ·  " + right + "  ·  codex-reset";
        }

        private Color GetStatusColor()
        {
            switch (_state.Status)
            {
                case WidgetStatusKind.Scheduled:
                    return Color.FromArgb(245, 183, 66); // Amber
                case WidgetStatusKind.ResetConfirmed:
                    return Color.FromArgb(56, 189, 148); // Emerald
                case WidgetStatusKind.Idle:
                    return Color.FromArgb(92, 156, 245); // Soft Blue
                case WidgetStatusKind.Offline:
                    return Color.FromArgb(239, 90, 90);  // Coral Red
                default:
                    return Color.FromArgb(142, 153, 173); // Muted Gray
            }
        }

        private static string FormatCountdown(TimeSpan ts)
        {
            if (ts.TotalSeconds < 0) return "00:00:00";
            if (ts.TotalDays >= 1)
                return string.Format("{0}d {1:00}h {2:00}m", (int)ts.TotalDays, ts.Hours, ts.Minutes);
            return string.Format("{0:00}:{1:00}:{2:00}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
        }

        private static string FormatElapsed(TimeSpan ts)
        {
            if (ts.TotalMinutes < 1) return "방금";
            if (ts.TotalHours < 1) return (int)ts.TotalMinutes + "m 전";
            if (ts.TotalDays < 1) return (int)ts.TotalHours + "h 전";
            return (int)ts.TotalDays + "d 전";
        }

        private static GraphicsPath CreateRoundedPath(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Icon CreateDotIcon(Color color)
        {
            using (var bmp = new Bitmap(16, 16))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var bg = new SolidBrush(Color.FromArgb(24, 28, 38)))
                    g.FillEllipse(bg, 0, 0, 15, 15);
                using (var dot = new SolidBrush(color))
                    g.FillEllipse(dot, 3, 3, 9, 9);
                IntPtr hIcon = bmp.GetHicon();
                return (Icon)Icon.FromHandle(hIcon).Clone();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (_refreshHitBox.Contains(e.Location))
            {
                TriggerFetchAsync(true);
                return;
            }

            _isDragging = true;
            _dragStartCursor = Cursor.Position;
            _dragStartForm = Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            bool hover = _refreshHitBox.Contains(e.Location);
            if (hover != _hoverRefresh)
            {
                _hoverRefresh = hover;
                Cursor = hover ? Cursors.Hand : Cursors.SizeAll;
                Invalidate();
            }

            if (_isDragging)
            {
                Point cur = Cursor.Position;
                Location = new Point(
                    _dragStartForm.X + (cur.X - _dragStartCursor.X),
                    _dragStartForm.Y + (cur.Y - _dragStartCursor.Y));
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_isDragging)
            {
                _isDragging = false;
                _config.WindowX = Left;
                _config.WindowY = Top;
                _config.HasSavedPosition = true;
                ConfigStore.Save(_config);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverRefresh)
            {
                _hoverRefresh = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            OpenSourceUrl();
        }

        private void ToggleAlwaysOnTop(object sender, EventArgs e)
        {
            _config.AlwaysOnTop = !_config.AlwaysOnTop;
            TopMost = _config.AlwaysOnTop;
            _topMostItem.Checked = _config.AlwaysOnTop;
            ConfigStore.Save(_config);
        }

        private void ToggleVisibility(object sender, EventArgs e)
        {
            if (Visible) Hide();
            else Show();
        }

        private void OpenManualDialog(object sender, EventArgs e)
        {
            using (var dlg = new ManualTimeDialog(_config.ManualResetUtc ?? _state.ScheduledResetUtc))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _config.ManualResetUtc = dlg.Cleared ? null : dlg.SelectedUtc;
                    ConfigStore.Save(_config);
                    TriggerFetchAsync(true);
                }
            }
        }

        private void OpenSourceUrl()
        {
            string url = string.IsNullOrWhiteSpace(_state.SourceUrl)
                ? "https://codex-reset.com/"
                : _state.SourceUrl;
            OpenUrl(url);
        }

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                // 브라우저 실행 실패 무시
            }
        }

        private void ExitApplication()
        {
            _uiTimer.Stop();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            Close();
            Application.Exit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiTimer.Dispose();
                _trayIcon.Dispose();
                _appIcon.Dispose();
                _toolTip.Dispose();
                _menu.Dispose();
                _fontHeader.Dispose();
                _fontHero.Dispose();
                _fontHeroKor.Dispose();
                _fontBadge.Dispose();
                _fontMeta.Dispose();
                _fontGlyph.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
