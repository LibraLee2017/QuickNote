using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuickNote
{
    /// <summary>
    /// 隐藏宿主窗体：不显示界面，仅持有托盘图标、接收 WM_HOTKEY，
    /// 并协调胶囊 / 输入框 / 任务面板 / 快速截图 / 贴图。
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const int HOTKEY_ID = 0x5101;
        private const int LIST_HOTKEY_ID = 0x5103;
        private const int SNIP_HOTKEY_ID = 0x5104;
        private const int PIN_HOTKEY_ID = 0x5105;
        private const int SECOND_HOTKEY_ID = 0x5106;      // 快速记录的第二快捷键（F5）
        private const int LIST_SECOND_HOTKEY_ID = 0x5107; // 列表的第二快捷键（F7）
        private const string RunKeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string RunValueName = "QuickNote";

        private readonly AppConfig _config;
        private readonly DataManager _data;
        private readonly HotKeyManager _hotKey;
        private readonly HotKeyManager _listHotKey;
        private readonly HotKeyManager _snipHotKey;
        private readonly HotKeyManager _pinHotKey;
        private readonly HotKeyManager _secondHotKey;
        private readonly HotKeyManager _listSecondHotKey;
        private readonly NotifyIcon _tray;
        private readonly Icon _appIcon;
        private readonly Timer _guardTimer;
        private readonly Timer _undoTimer;
        private readonly Timer _hoverTimer;
        private readonly Timer _remindTimer;
        private readonly uint _showMeMessage;

        private ToolStripMenuItem _autoStartItem;
        private ToolStripMenuItem _inputMenuItem;
        private ToolStripMenuItem _listMenuItem;
        private ToolStripMenuItem _snipMenuItem;
        private ToolStripMenuItem _pinMenuItem;
        private CapsuleForm _capsule;
        private TaskPanelForm _panel;
        private InputForm _input;
        private IntPtr _beforePanel;
        private bool _panelByHover;   // 面板是"悬停徽章"打开的预览：光标移开即自动收起
        private string _balloonTargetPath; // 当前可点击托盘气泡要打开/选中的文件路径
        private bool _balloonOpenList;     // 当前气泡点击后打开清单（待办提醒）
        private readonly HashSet<string> _remindedKeys; // 已提醒过的 条目+截止时刻，避免重复打扰
        private bool _exiting;
        private bool _ready;
        private readonly bool _allowVisible = false;

        public MainForm()
        {
            // 句柄重建（DPI 切换 / 系统主题刷新）后要重新注册热键，先挂事件再取 Handle。
            HandleCreated += OnHandleCreated;

            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickNote");
            _config = AppConfig.Load(dir);
            _data = new DataManager(_config.UndoSeconds);
            _data.Changed += OnDataChanged;

            Text = "QuickNote";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(1, 1);
            Location = new Point(-32000, -32000);
            BackColor = Theme.Backdrop;

            // 访问 Handle 会创建窗口句柄，隐藏窗体同样能收到 WM_HOTKEY。
            _hotKey = new HotKeyManager(Handle, HOTKEY_ID);
            _listHotKey = new HotKeyManager(Handle, LIST_HOTKEY_ID);
            _snipHotKey = new HotKeyManager(Handle, SNIP_HOTKEY_ID);
            _pinHotKey = new HotKeyManager(Handle, PIN_HOTKEY_ID);
            _secondHotKey = new HotKeyManager(Handle, SECOND_HOTKEY_ID);
            _listSecondHotKey = new HotKeyManager(Handle, LIST_SECOND_HOTKEY_ID);
            _showMeMessage = NativeMethods.RegisterWindowMessage("QuickNote.ShowMe");

            _appIcon = Theme.CreateAppIcon();
            _tray = new NotifyIcon();
            _tray.Icon = _appIcon;
            _tray.Visible = true;
            _tray.Text = "QuickNote · 快速记录";
            _tray.DoubleClick += delegate(object sender, EventArgs e) { ShowInput(); };
            _tray.BalloonTipClicked += OnBalloonTipClicked;
            BuildTrayMenu();
            SyncAutoStartState();

            _capsule = new CapsuleForm(_data, _config);
            _capsule.ToggleRequested += delegate(object sender, EventArgs e) { TogglePanel(false); };
            _capsule.OpenListRequested += delegate(object sender, EventArgs e) { OpenPanelFromBadge(); };
            _capsule.Show();
            _capsule.RestoreOrReposition();

            _guardTimer = new Timer();
            _guardTimer.Interval = 1000;
            _guardTimer.Tick += OnGuardTick;
            _guardTimer.Start();

            _undoTimer = new Timer();
            _undoTimer.Interval = 200;
            _undoTimer.Tick += OnUndoTick;
            _undoTimer.Start();

            // 悬停预览的离开检测：80ms 足够跟手，又不会因为光标跨过 10px 间隙误收起。
            _hoverTimer = new Timer();
            _hoverTimer.Interval = 80;
            _hoverTimer.Tick += OnHoverTick;
            _hoverTimer.Start();

            // 待办到期提醒：每 30 秒巡检一次，启动时也立即检查一次。
            _remindedKeys = new HashSet<string>();
            _remindTimer = new Timer();
            _remindTimer.Interval = 30000;
            _remindTimer.Tick += delegate(object s, EventArgs e) { CheckDueReminders(); };
            _remindTimer.Start();
            CheckDueReminders();

            _ready = true;
            RegisterHotKeys();
        }

        private void OnHandleCreated(object sender, EventArgs e)
        {
            if (_ready) RegisterHotKeys();
        }

        private void BuildTrayMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            _inputMenuItem = new ToolStripMenuItem("快速记录（" + _config.HotKey.Display() + "）");
            _inputMenuItem.Click += delegate(object s, EventArgs e) { ShowInput(); };
            menu.Items.Add(_inputMenuItem);

            _listMenuItem = new ToolStripMenuItem("打开 / 收起列表（" + _config.HotKeyList.Display() + "）");
            _listMenuItem.Click += delegate(object s, EventArgs e) { TogglePanel(false); };
            menu.Items.Add(_listMenuItem);

            _snipMenuItem = new ToolStripMenuItem("快速截图（" + _config.HotKeySnip.Display() + "）");
            _snipMenuItem.Click += delegate(object s, EventArgs e) { StartSnip(); };
            menu.Items.Add(_snipMenuItem);

            _pinMenuItem = new ToolStripMenuItem("贴图（" + _config.HotKeyPin.Display() + "）");
            _pinMenuItem.Click += delegate(object s, EventArgs e) { PinClipboard(); };
            menu.Items.Add(_pinMenuItem);

            menu.Items.Add("显示 / 隐藏胶囊", null, delegate(object s, EventArgs e)
            {
                if (_capsule.Visible)
                {
                    _capsule.Hide();
                }
                else
                {
                    _capsule.Show();
                    _capsule.RestoreOrReposition();
                }
            });
            menu.Items.Add("查看仓库（历史）", null, delegate(object s, EventArgs e) { TogglePanel(true); });
            menu.Items.Add("重置胶囊位置", null, delegate(object s, EventArgs e) { _capsule.ResetToDefault(); });
            menu.Items.Add("修改热键…", null, delegate(object s, EventArgs e)
            {
                using (HotkeySettingsForm dialog = new HotkeySettingsForm(_config,
                    delegate { RegisterHotKeys(); }))
                {
                    dialog.ShowDialog();
                }
            });
            menu.Items.Add("打开数据目录", null, delegate(object s, EventArgs e)
            {
                try { Process.Start(_data.DataFolder); }
                catch (Exception) { }
            });
            _autoStartItem = new ToolStripMenuItem("开机自动启动");
            _autoStartItem.Click += delegate(object s, EventArgs e) { SetAutoStart(!_autoStartItem.Checked); };
            menu.Items.Add(_autoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出 QuickNote", null, delegate(object s, EventArgs e) { ExitApplication(); });
            // 版本号固定显示在菜单最底部（不可点击），热键设置窗口标题里也有。
            ToolStripItem version = menu.Items.Add(AppInfo.Title + " · 单文件免安装");
            version.Enabled = false;
            _tray.ContextMenuStrip = menu;
        }

        /// <summary>以注册表 Run 项为准同步开机自启状态（用户可能手工改过）。</summary>
        private void SyncAutoStartState()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    object value = key == null ? null : key.GetValue(RunValueName);
                    _config.AutoStart = value != null;
                }
            }
            catch (Exception)
            {
                // 注册表不可读时保持 config.json 里的值。
            }
            if (_autoStartItem != null) _autoStartItem.Checked = _config.AutoStart;
        }

        private void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true)
                       ?? Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (enable)
                    {
                        key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"");
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
                _config.AutoStart = enable;
                _config.Save();
                if (_autoStartItem != null) _autoStartItem.Checked = enable;
                Balloon("开机自动启动", enable
                    ? "已开启：下次登录 Windows 后自动驻留托盘"
                    : "已关闭：不再随 Windows 登录启动", ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                Balloon("设置失败", "无法修改开机启动项：" + ex.Message, ToolTipIcon.Error);
            }
        }

        /// <summary>主键被占用时自动改用备用键；返回真正生效的组合。</summary>
        private static HotKeySetting RegisterPair(HotKeyManager manager, HotKeySetting primary,
            HotKeySetting fallback, string label, ref string failures, ref string switched)
        {
            if (manager.TryRegister(primary)) return primary;
            string error = manager.LastError;
            if (fallback != null && manager.TryRegister(fallback))
            {
                switched += label + "改用 " + fallback.Display() + "；";
                return fallback;
            }
            failures += error + "；";
            return null;
        }

        /// <summary>
        /// 注册第二快捷键：与主键同时生效，不是备用键。注册失败不影响主键，
        /// 只记一行提示；与主键完全相同时跳过（同一组合不能注册两次）。
        /// </summary>
        private static HotKeySetting RegisterSecond(HotKeyManager manager, HotKeySetting second,
            HotKeySetting primary, string label, ref string notes)
        {
            if (second == null) return null;
            if (primary != null && second.SameAs(primary)) return null;
            if (manager.TryRegister(second)) return second;
            notes += label + "第二快捷键 " + second.Display() + " 被占用；";
            return null;
        }

        /// <summary>菜单标签：两个键都生效时显示「主键 / 第二键」。</summary>
        private static string DualLabel(HotKeySetting primary, HotKeySetting second)
        {
            if (primary == null && second == null) return "未注册";
            if (second == null) return primary.Display();
            if (primary == null) return second.Display();
            return primary.Display() + " / " + second.Display();
        }

        private void RegisterHotKeys()
        {
            string failures = string.Empty;
            string switched = string.Empty;

            HotKeySetting input = _hotKey.TryRegister(_config.HotKey) ? _config.HotKey : null;
            if (input == null)
            {
                string error = _hotKey.LastError;
                if (_hotKey.TryRegister(_config.HotKeyFallback))
                {
                    input = _config.HotKeyFallback;
                    switched += "记录改用 " + input.Display() + "；";
                }
                else
                {
                    failures += error + "；";
                }
            }

            HotKeySetting list = RegisterPair(_listHotKey, _config.HotKeyList,
                _config.HotKeyListFallback, "列表", ref failures, ref switched);
            HotKeySetting snip = RegisterPair(_snipHotKey, _config.HotKeySnip,
                _config.HotKeySnipFallback, "截图", ref failures, ref switched);
            HotKeySetting pin = RegisterPair(_pinHotKey, _config.HotKeyPin,
                _config.HotKeyPinFallback, "贴图", ref failures, ref switched);

            // 第二快捷键：与主键同时注册、同时生效（不是"主键失败才启用"）。
            string notes = string.Empty;
            HotKeySetting inputSecond = RegisterSecond(_secondHotKey, _config.HotKeySecond,
                input, "记录", ref notes);
            HotKeySetting listSecond = RegisterSecond(_listSecondHotKey, _config.HotKeyListSecond,
                list, "列表", ref notes);

            // 托盘菜单始终显示当前真正生效的键，双键时显示成「主键 / 第二键」。
            if (_inputMenuItem != null)
                _inputMenuItem.Text = "快速记录（" + DualLabel(input, inputSecond) + "）";
            if (_listMenuItem != null)
                _listMenuItem.Text = "打开 / 收起列表（" + DualLabel(list, listSecond) + "）";
            if (_snipMenuItem != null && snip != null)
                _snipMenuItem.Text = "快速截图（" + snip.Display() + "）";
            if (_pinMenuItem != null && pin != null)
                _pinMenuItem.Text = "贴图（" + pin.Display() + "）";
            _tray.Text = AppInfo.Title + " · " + (input == null ? "托盘快速记录" : input.Display() + " 记录");

            if (!string.IsNullOrEmpty(switched) || !string.IsNullOrEmpty(failures) ||
                !string.IsNullOrEmpty(notes))
            {
                string text = switched + notes;
                if (!string.IsNullOrEmpty(failures))
                    text += failures + "可用托盘菜单，或改 config.json 后重启";
                Balloon("热键状态", text.TrimEnd('；'), ToolTipIcon.Warning);
            }
            if (!string.IsNullOrEmpty(_data.LastError))
            {
                Balloon("QuickNote 数据提示", _data.LastError, ToolTipIcon.Warning);
            }
        }

        /// <summary>
        /// 巡检活动待办：进入截止前 10 分钟窗口时弹一次气泡。
        /// 用「条目 id + 截止时刻」去重，同一条只提醒一次；改时间后会重新提醒。
        /// </summary>
        private void CheckDueReminders()
        {
            if (_exiting) return;
            List<NoteItem> items;
            try { items = _data.GetActive(); }
            catch (Exception) { return; }
            if (items == null) return;

            DateTime now = DateTime.Now;
            foreach (NoteItem item in items)
            {
                if (item == null || !item.IsTodo || item.IsDone) continue;
                if (!DueReminder.IsDueSoon(item.DueAt, now, DueReminder.AheadMinutes)) continue;
                string key = item.Id + "|" + item.DueAt;
                if (!_remindedKeys.Add(key)) continue;
                BalloonReminder("待办即将到期",
                    DueReminder.MakeText(item.Text, DueReminder.AheadMinutes));
            }
        }

        /// <summary>待办提醒气泡：点击后打开清单查看。</summary>
        private void BalloonReminder(string title, string text)
        {
            _balloonTargetPath = null;
            _balloonOpenList = true;
            try { _tray.ShowBalloonTip(6000, title, text, ToolTipIcon.Warning); }
            catch (Exception) { }
        }

        /// <summary>普通提示气泡：点击不执行任何操作。</summary>
        private void Balloon(string title, string text, ToolTipIcon icon)
        {
            Balloon(title, text, icon, null);
        }

        /// <summary>可点击提示气泡：targetPath 非空时，点击后打开所在目录并选中该文件。</summary>
        private void Balloon(string title, string text, ToolTipIcon icon, string targetPath)
        {
            _balloonTargetPath = targetPath;
            _balloonOpenList = false;
            try { _tray.ShowBalloonTip(5000, title, text, icon); }
            catch (Exception) { }
        }

        private void OnBalloonTipClicked(object sender, EventArgs e)
        {
            bool openList = _balloonOpenList;
            _balloonOpenList = false;
            string path = _balloonTargetPath;
            _balloonTargetPath = null;
            if (openList)
            {
                TogglePanel(false); // 待办提醒：直接展开清单
                return;
            }
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                if (File.Exists(path))
                {
                    // /select, 会先打开文件所在目录，再把该文件选中。
                    Process.Start("explorer.exe", "/select, \"" + path + "\"");
                }
                else
                {
                    // 文件被移走/删掉时，退回到打开目录（目录还在的话）。
                    string folder = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                        Process.Start("explorer.exe", "\"" + folder + "\"");
                }
            }
            catch (Exception)
            {
                MessageBox.Show("无法打开截图目录，请手动前往：\n" + path,
                    "QuickNote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        /// <summary>主窗体永不显示，但句柄必须存在以接收热键消息。</summary>
        protected override void SetVisibleCore(bool value)
        {
            if (!_allowVisible)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == HotKeyManager.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_ID || id == SECOND_HOTKEY_ID)
                {
                    ShowInput();
                    return;
                }
                if (id == LIST_HOTKEY_ID || id == LIST_SECOND_HOTKEY_ID)
                {
                    TogglePanel(false);
                    return;
                }
                if (id == SNIP_HOTKEY_ID)
                {
                    StartSnip();
                    return;
                }
                if (id == PIN_HOTKEY_ID)
                {
                    PinClipboard();
                    return;
                }
            }
            if (_showMeMessage != 0 && m.Msg == (int)_showMeMessage)
            {
                ShowInput();
                return;
            }
            base.WndProc(ref m);
        }

        private void StartSnip()
        {
            ScreenSnip snip = new ScreenSnip();
            snip.Snip();
            if (!string.IsNullOrEmpty(snip.LastSavedPath))
            {
                Balloon(snip.LastCopiedToClipboard
                        ? "截图已复制，可直接粘贴"
                        : "截图已保存（剪贴板复制失败）",
                    snip.LastSavedPath + "\n点击此提示打开所在目录并选中截图",
                    ToolTipIcon.Info, snip.LastSavedPath);
            }
        }

        private void PinClipboard()
        {
            string message;
            if (!ScreenSnip.Pin(out message) && !string.IsNullOrEmpty(message))
                Balloon("贴图", message, ToolTipIcon.Warning);
        }

        private void ShowInput()
        {
            IntPtr previous = NativeMethods.GetForegroundWindow();
            string title = NativeMethods.GetForegroundWindowTitle();
            if (_input == null || _input.IsDisposed)
            {
                _input = new InputForm(_config);
                _input.NoteSubmitted += OnNoteSubmitted;
            }
            _input.BeginCapture(previous, title);
        }

        private void OnNoteSubmitted(string text, string type, string sourceWindow, string dueAt)
        {
            _data.Add(text, type, sourceWindow, dueAt);
        }

        private void OnDataChanged(object sender, EventArgs e)
        {
            if (_capsule != null && !_capsule.IsDisposed) _capsule.RefreshCount();
            if (_panel != null && !_panel.IsDisposed && _panel.Visible) _panel.RefreshData();
        }

        private void OnUndoTick(object sender, EventArgs e)
        {
            System.Collections.Generic.List<string> expired = _data.ExpireUndos();
            if (expired.Count > 0) OnDataChanged(this, EventArgs.Empty);
        }

        private void OnGuardTick(object sender, EventArgs e)
        {
            if (_capsule != null && !_capsule.IsDisposed && _capsule.Visible)
            {
                NativeMethods.AssertTopMost(_capsule.Handle);
            }
            if (_panel != null && !_panel.IsDisposed && _panel.Visible)
            {
                NativeMethods.AssertTopMost(_panel.Handle);
            }
            if (_input != null && !_input.IsDisposed && _input.Visible)
            {
                NativeMethods.AssertTopMost(_input.Handle);
            }
        }

        /// <summary>
        /// 悬停胶囊右侧总数徽章时展开列表：只展开、不收起，已展开时不重复触发
        /// （区别于点击胶囊 / 列表热键的"切换"语义）。
        /// 悬停打开的是预览：不抢焦点，光标离开胶囊与面板后由 OnHoverTick 自动收起。
        /// </summary>
        private void OpenPanelFromBadge()
        {
            if (_panel != null && !_panel.IsDisposed && _panel.Visible) return;
            TogglePanel(false, false);
            _panelByHover = true;
        }

        private void TogglePanel(bool showArchive)
        {
            TogglePanel(showArchive, true);
        }

        private void TogglePanel(bool showArchive, bool activate)
        {
            _panelByHover = false;
            if (_panel != null && !_panel.IsDisposed && _panel.Visible)
            {
                if (!showArchive) HidePanel(true);
                else _panel.SetView(true);
                return;
            }

            _beforePanel = NativeMethods.GetForegroundWindow();
            if (_panel == null || _panel.IsDisposed)
            {
                _panel = new TaskPanelForm(_data, _config);
                _panel.Deactivate += OnPanelDeactivate;
                _panel.CloseRequested += delegate(object s, EventArgs e) { HidePanel(false); };
            }
            _panel.SetView(showArchive);
            // 胶囊若贴在屏幕边缘处于缩进态，先滑出再定位，面板才不会跑到屏幕外。
            _capsule.EnsureDeployed();
            _panel.PositionRelativeTo(_capsule);
            _panel.Show();
            if (activate) _panel.Activate();
            _panel.BeginOpen();
            NativeMethods.AssertTopMost(_panel.Handle);
        }

        private void OnPanelDeactivate(object sender, EventArgs e)
        {
            // 点击面板外区域：自动收起，不强行抢回焦点。图钉固定时不收。
            if (_panel == null || !_panel.Visible || _panel.Pinned) return;
            // 长文本卡片首次显示会短暂抢走焦点，触发面板 Deactivate。这是"假失焦"，
            // 用户并未点击面板外；卡片显示期间忽略失焦，避免列表被连带收起。
            if (_panel.HoverCardBounds != Rectangle.Empty) return;
            HidePanel(false);
        }

        private void HidePanel(bool restoreFocus)
        {
            _panelByHover = false;
            if (_panel == null || _panel.IsDisposed || !_panel.Visible) return;
            _panel.Hide();
            if (restoreFocus) NativeMethods.RestoreForeground(_beforePanel);
        }

        /// <summary>
        /// 悬停预览的离开检测：光标既不在胶囊（含右侧徽章热区）也不在面板上就收起。
        /// 两块各外扩一圈，覆盖"徽章 → 面板"之间 10px 的间隙，避免移动途中闪断。
        /// </summary>
        private void OnHoverTick(object sender, EventArgs e)
        {
            if (!_panelByHover) return;
            if (_exiting || _capsule == null || _capsule.IsDisposed)
            {
                _panelByHover = false;
                return;
            }
            if (_panel == null || _panel.IsDisposed || !_panel.Visible)
            {
                _panelByHover = false;
                return;
            }

            Point p = Cursor.Position;
            // 图钉固定时悬停预览也不自动收起，需手动取消固定或关闭。
            if (_panel.Pinned) return;
            Rectangle capsule = _capsule.Bounds;
            capsule.Inflate(20, 20);
            if (capsule.Contains(p)) return;
            Rectangle panel = _panel.Bounds;
            panel.Inflate(12, 12);
            if (panel.Contains(p)) return;

            // 长文本卡片浮在面板正上方（面板矩形之外），光标移到卡片上时
            // 也算"仍在面板上"，否则巡检会在够向卡片的途中把面板误收起。
            Rectangle card = _panel.HoverCardBounds;
            if (card != Rectangle.Empty)
            {
                card.Inflate(12, 12);
                if (card.Contains(p)) return;
            }

            // 纯预览：不归还焦点（打开时也没抢），光标移开即静默收起。
            HidePanel(false);
        }

        private void ExitApplication()
        {
            if (_exiting) return;
            _exiting = true;
            _panelByHover = false;
            _hoverTimer.Stop();
            _remindTimer.Stop();
            _guardTimer.Stop();
            _undoTimer.Stop();
            _hotKey.Dispose();
            _listHotKey.Dispose();
            _snipHotKey.Dispose();
            _pinHotKey.Dispose();
            _secondHotKey.Dispose();
            _listSecondHotKey.Dispose();
            if (_input != null && !_input.IsDisposed) _input.ForceClose();
            if (_panel != null && !_panel.IsDisposed) _panel.Close();
            if (_capsule != null && !_capsule.IsDisposed) _capsule.Close();
            _tray.Visible = false;
            _tray.Dispose();
            _appIcon.Dispose();
            _data.SaveNow();
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting)
            {
                e.Cancel = true; // 只能从托盘菜单退出
                return;
            }
            base.OnFormClosing(e);
        }
    }
}
