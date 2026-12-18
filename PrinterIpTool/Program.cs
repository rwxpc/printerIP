using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PrinterIpTool
{
    // by 任我行电脑工作室
    public partial class MainForm : Form
    {
        private ServiceController _spooler;
        private readonly List<PrinterInfo> _printers = new List<PrinterInfo>();
        private bool _loading;
        private string _statusText = "未检测";   // 不带圆点的纯状态文本，供日志引用

        public MainForm()
        {
            InitializeComponent();
            _spooler = new ServiceController("Spooler");
        }

        // 拦截系统级最大化/拉伸命令（含 Win + ↑ 快捷键、系统菜单"大小"）
        protected override void WndProc(ref Message m)
        {
            const int WM_SYSCOMMAND = 0x0112;
            const int SC_SIZE = 0xF000;
            const int SC_MAXIMIZE = 0xF030;

            if (m.Msg == WM_SYSCOMMAND)
            {
                int cmd = m.WParam.ToInt32() & 0xFFF0;
                if (cmd == SC_MAXIMIZE || cmd == SC_SIZE) return;
            }
            base.WndProc(ref m);
        }

        #region 界面布局
        private void InitializeComponent()
        {
            const int WinW = 760;                 // 较 720 再略加宽，兼容缺失默认字体时表头/标签仍完整显示
            const int RightEdge = WinW - 32;      // 内容区右边界（窗口边框 16 + 右边距 16）
            const int ContentW = RightEdge - 16;  // 内容宽度（左边距 16）

            this.Text = "网络打印机 IP 修改工具 - 开发者：任我行电脑工作室 微信号：RWXPC8";
            this.Size = new Size(WinW, 470);
            // 禁止调整窗口大小：固定单线边框 + 禁用最大化 + 锁定最小/最大尺寸
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.MinimizeBox = true;
            this.MinimumSize = this.Size;
            this.MaximumSize = this.Size;
            // 注意：不在这里按 ClientSize 自适应列宽——FixedSingle 窗口无法拉伸，自适应会把
            // 「打印机名称」列撑满，导致 DPI 缩放下右侧「默认」列被挤出视野；默认宽度 760 已留足余量。
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Icon = LoadAppIcon();
            this.BackColor = ColBg;
            this.Font = new Font("微软雅黑", 9F);
            this.Load += MainForm_Load;

            // ── 服务状态行：弱化标签，突出彩色状态 ──
            this.Label1 = new Label();
            this.Label1.Text = "Print Spooler 服务";
            this.Label1.Location = new Point(16, 18);
            this.Label1.AutoSize = true;
            this.Label1.ForeColor = ColMuted;
            this.StatusLight = new Label();
            this.StatusLight.Text = "● 未检测";
            this.StatusLight.Location = new Point(140, 17);
            this.StatusLight.AutoSize = true;
            this.StatusLight.Font = new Font("微软雅黑", 9.75F, FontStyle.Bold);
            this.lblStartType = new Label();
            this.lblStartType.Text = "启动类型：未检测";
            this.lblStartType.Location = new Point(248, 18);
            this.lblStartType.AutoSize = true;
            this.lblStartType.ForeColor = ColMuted;
            this.btnCheckSpooler = new Button();
            this.btnCheckSpooler.Text = "检查并启动服务";
            this.btnCheckSpooler.Location = new Point(RightEdge - 150, 12);
            StyleButton(this.btnCheckSpooler, false, 150, 32);
            this.btnCheckSpooler.Click += BtnCheckSpooler_Click;

            // ── 列表区：标题在左，操作按钮统一靠右，勾选项跟在标题后 ──
            this.Label2 = new Label();
            this.Label2.Text = "打印机列表";
            this.Label2.Location = new Point(16, 57);
            this.Label2.AutoSize = true;
            this.Label2.Font = new Font("微软雅黑", 9.75F, FontStyle.Bold);
            this.Label2.ForeColor = ColInk;
            this.chkShowAll = new CheckBox();
            this.chkShowAll.Text = "显示全部（含 USB/虚拟）";
            this.chkShowAll.Location = new Point(118, 57);
            this.chkShowAll.AutoSize = true;
            this.chkShowAll.ForeColor = ColMuted;
            this.chkShowAll.CheckedChanged += (s, e) => LoadPrinters();
            this.btnRefresh = new Button();
            this.btnRefresh.Text = "刷新列表";
            this.btnRefresh.Location = new Point(RightEdge - 294, 53);
            StyleButton(this.btnRefresh, false, 84, 30);
            this.btnRefresh.Click += BtnRefresh_Click;
            this.btnInstall = new Button();
            this.btnInstall.Text = "安装未列出打印机…";
            this.btnInstall.Location = new Point(RightEdge - 204, 53);
            StyleButton(this.btnInstall, false, 140, 30);
            this.btnInstall.Click += BtnInstall_Click;
            this.btnAbout = new Button();
            this.btnAbout.Text = "关于";
            this.btnAbout.Location = new Point(RightEdge - 56, 53);
            StyleButton(this.btnAbout, false, 56, 30);
            this.btnAbout.Click += (s, e) => { using (var dlg = new AboutForm()) dlg.ShowDialog(this); };

            // ── 表格：白卡片 + 1px 描边容器，去原生行头与蓝色选中 ──
            this.grid = new DataGridView();
            this.grid.Dock = DockStyle.Fill;
            this.grid.BorderStyle = BorderStyle.None;
            this.grid.ReadOnly = true;
            this.grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            this.grid.MultiSelect = false;
            this.grid.AllowUserToAddRows = false;
            this.grid.AllowUserToResizeRows = false;
            this.grid.RowHeadersVisible = false;
            this.grid.BackgroundColor = Color.White;
            this.grid.GridColor = Color.FromArgb(210, 218, 229);
            this.grid.CellBorderStyle = DataGridViewCellBorderStyle.Single;
            this.grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            this.grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            this.grid.ColumnHeadersHeight = 34;
            this.grid.EnableHeadersVisualStyles = false;
            this.grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(237, 241, 247);
            this.grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(58, 70, 86);
            this.grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(237, 241, 247);
            this.grid.ColumnHeadersDefaultCellStyle.Font = new Font("微软雅黑", 9F, FontStyle.Bold);
            this.grid.RowTemplate.Height = 32;
            this.grid.DefaultCellStyle.BackColor = Color.White;
            this.grid.DefaultCellStyle.ForeColor = ColInk;
            this.grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(222, 233, 255);
            this.grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(27, 58, 139);
            this.grid.DefaultCellStyle.Padding = new Padding(5, 0, 5, 0);
            this.grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 251, 253);
            this.grid.AlternatingRowsDefaultCellStyle.SelectionBackColor = Color.FromArgb(222, 233, 255);
            this.grid.AlternatingRowsDefaultCellStyle.SelectionForeColor = Color.FromArgb(27, 58, 139);
            this.grid.Columns.Add("colName", "打印机名称");
            this.grid.Columns.Add("colPort", "端口");
            this.grid.Columns.Add("colIp", "当前 IP");
            this.grid.Columns.Add("colType", "类型");
            this.grid.Columns.Add("colDefault", "默认");
            // 窄列固定足够宽度（保证 IP/端口完整显示），「打印机名称」列自动填充剩余空间，
            // 表格正好撑满容器，不出现横向滚动条
            this.grid.Columns["colPort"].Width = 115;
            this.grid.Columns["colIp"].Width = 122;
            this.grid.Columns["colType"].Width = 80;
            this.grid.Columns["colDefault"].Width = 56;
            this.grid.Columns["colName"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            this.grid.Columns["colName"].MinimumWidth = 180;
            // 红色框内全部列表标签统一居中（含「打印机名称」列），内容单行不截断
            this.grid.Columns["colName"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            this.grid.Columns["colName"].DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            this.grid.Columns["colPort"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            this.grid.Columns["colIp"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            this.grid.Columns["colType"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            this.grid.Columns["colDefault"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            this.grid.Columns["colDefault"].DefaultCellStyle.ForeColor = ColAccent;
            this.grid.SelectionChanged += Grid_SelectionChanged;
            var gridPanel = new Panel();
            gridPanel.Location = new Point(16, 90);
            gridPanel.Size = new Size(ContentW, 166);
            gridPanel.BackColor = ColBorder;
            gridPanel.Padding = new Padding(1);
            gridPanel.Controls.Add(this.grid);

            // ── IP 修改区：输入框加宽，主操作用品牌色实心按钮 ──
            this.Label3 = new Label();
            this.Label3.Text = "新 IP 地址：";
            this.Label3.Location = new Point(16, 275);
            this.Label3.AutoSize = true;
            this.Label3.Font = new Font("微软雅黑", 9.75F, FontStyle.Bold);
            this.Label3.ForeColor = ColInk;
            this.txtNewIp = new TextBox();
            this.txtNewIp.Location = new Point(250, 269);
            this.txtNewIp.Size = new Size(160, 28);
            this.txtNewIp.Font = new Font("微软雅黑", 10.5F);
            this.txtNewIp.MaxLength = 15;
            this.btnApplyIp = new Button();
            this.btnApplyIp.Text = "保存修改";
            this.btnApplyIp.Location = new Point(RightEdge - 236, 267);
            StyleButton(this.btnApplyIp, true, 104, 34);
            this.btnApplyIp.Enabled = false;
            this.btnApplyIp.Click += BtnSave_Click;
            this.btnDefault = new Button();
            this.btnDefault.Text = "设为默认打印机";
            this.btnDefault.Location = new Point(RightEdge - 124, 267);
            StyleButton(this.btnDefault, false, 124, 34);
            this.btnDefault.Enabled = false;
            this.btnDefault.Click += BtnDefault_Click;

            // ── 日志区：深色终端风，按 ✓ / ⚠ 分色 ──
            this.Label4 = new Label();
            this.Label4.Text = "操作日志（最新 4 条）";
            this.Label4.Location = new Point(16, 313);
            this.Label4.AutoSize = true;
            this.Label4.Font = new Font("微软雅黑", 9.75F, FontStyle.Bold);
            this.Label4.ForeColor = ColInk;
            this.txtLog = new RichTextBox();
            this.txtLog.Location = new Point(16, 335);
            this.txtLog.Size = new Size(ContentW, 78);
            this.txtLog.ReadOnly = true;
            this.txtLog.BorderStyle = BorderStyle.None;
            this.txtLog.BackColor = ColLogBg;
            this.txtLog.ForeColor = ColLogBody;
            this.txtLog.Font = new Font("微软雅黑", 9F);
            this.txtLog.ScrollBars = RichTextBoxScrollBars.Vertical;
            this.txtLog.WordWrap = true;

            this.Controls.AddRange(new Control[] {
                this.Label1, this.StatusLight, this.lblStartType, this.btnCheckSpooler,
                this.Label2, this.btnRefresh, this.btnInstall, this.btnAbout, this.chkShowAll,
                gridPanel,
                this.Label3, this.txtNewIp, this.btnApplyIp, this.btnDefault,
                this.Label4, this.txtLog });
        }

        // ── 设计令牌：统一色板，一处改动全局生效 ──
        internal static readonly Color ColBg = Color.FromArgb(244, 246, 250);
        internal static readonly Color ColInk = Color.FromArgb(43, 52, 64);
        internal static readonly Color ColMuted = Color.FromArgb(107, 118, 132);
        internal static readonly Color ColBorder = Color.FromArgb(216, 223, 233);
        internal static readonly Color ColAccent = Color.FromArgb(47, 111, 237);
        internal static readonly Color ColAccentHover = Color.FromArgb(35, 89, 198);
        internal static readonly Color ColAccentDown = Color.FromArgb(28, 74, 168);
        internal static readonly Color ColOk = Color.FromArgb(30, 142, 62);
        internal static readonly Color ColWarn = Color.FromArgb(183, 121, 31);
        internal static readonly Color ColDanger = Color.FromArgb(197, 48, 48);
        internal static readonly Color ColInfo = Color.FromArgb(29, 111, 191);
        private static readonly Color ColLogBg = Color.FromArgb(32, 40, 54);
        private static readonly Color ColLogBody = Color.FromArgb(201, 212, 230);
        private static readonly Color ColLogTime = Color.FromArgb(135, 148, 168);
        private static readonly Color ColLogOk = Color.FromArgb(140, 217, 160);
        private static readonly Color ColLogWarn = Color.FromArgb(240, 194, 75);

        /// <summary>统一按钮风格：主操作品牌蓝实心，次操作白底描边，含悬停/按下反馈</summary>
        internal static void StyleButton(Button b, bool primary, int w, int h)
        {
            b.Size = new Size(w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.Font = new Font("微软雅黑", 9F);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            if (primary)
            {
                b.BackColor = ColAccent;
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = ColAccentHover;
                b.FlatAppearance.MouseDownBackColor = ColAccentDown;
            }
            else
            {
                b.BackColor = Color.White;
                b.ForeColor = ColInk;
                b.FlatAppearance.BorderSize = 1;
                b.FlatAppearance.BorderColor = ColBorder;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(238, 242, 248);
                b.FlatAppearance.MouseDownBackColor = Color.FromArgb(223, 231, 243);
            }
        }

        private Label Label1, Label2, Label3, Label4, StatusLight, lblStartType;
        private Button btnCheckSpooler, btnRefresh, btnInstall, btnAbout, btnApplyIp, btnDefault;
        private CheckBox chkShowAll;
        private DataGridView grid;
        private TextBox txtNewIp;
        private RichTextBox txtLog;
        private PrinterInfo _selected;

        /// <summary>
        /// 应用图标：优先读 exe 内嵌资源（绿色包只有单个 exe 时也能显示图标），
        /// 其次读同目录 app.ico，再退回到提取 exe 自身图标。
        /// </summary>
        private Icon LoadAppIcon()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string[] names = asm.GetManifestResourceNames();
                foreach (string n in names)
                {
                    if (!n.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) continue;
                    using (Stream s = asm.GetManifestResourceStream(n))
                    {
                        if (s != null) return new Icon(s);
                    }
                }
            }
            catch { }

            try
            {
                string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
                if (File.Exists(p)) return new Icon(p);
            }
            catch { }

            try
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            return SystemIcons.Application;
        }
        #endregion

        #region 事件
        private void MainForm_Load(object s, EventArgs e)
        {
            Log("程序启动，正在检查 Print Spooler …");
            Log(TokenPrivilege.IsElevated()
                ? "✓ 权限检查：当前处于已提升的管理员会话。"
                : "⚠ 权限检查：当前未获得管理员权限，改 IP 很可能失败（请右键以管理员身份运行）。");

            // 先刷新一次，显示系统里真实的原始启动类型（这时还没做任何改动）
            RefreshServiceStatus();
            Log("检测到 Print Spooler 启动类型：" + StartTypeText() + "，当前状态：" + _statusText);

            EnsureSpooler(out string msg);
            RefreshServiceStatus();   // 修正后再刷新（通常会变为「自动」）
            if (msg.Length > 0) Log("⚠ " + msg);
            else Log("✓ 就绪：启动类型 " + StartTypeText() + "，状态 " + _statusText + "。");
            LoadPrinters();
        }

        private void BtnCheckSpooler_Click(object s, EventArgs e)
        {
            Log("检查 Print Spooler …");
            EnsureSpooler(out string msg);
            RefreshServiceStatus();
            if (msg.Length > 0) Log("⚠ " + msg); else Log("✓ Print Spooler 已就绪。");
            LoadPrinters();
        }

        private void BtnRefresh_Click(object s, EventArgs e)
        {
            LoadPrinters();
        }

        private void BtnInstall_Click(object s, EventArgs e)
        {
            using (var ofd = new OpenFileDialog())
            {
                ofd.Filter = "安装程序(*.exe)|*.exe|驱动包(*.zip)|*.zip|信息文件(*.inf)|*.inf|全部文件(*.*)|*.*";
                ofd.Title = "选择打印机安装程序 / 驱动包";
                if (ofd.ShowDialog() != DialogResult.OK) return;
                Installer.InstallDriver(ofd.FileName, out string msg);
                Log(msg);
                LoadPrinters();
            }
        }

        private void Grid_SelectionChanged(object s, EventArgs e)
        {
            if (_loading) return;
            if (grid.CurrentRow != null && grid.CurrentRow.Index < _printers.Count)
                _selected = _printers[grid.CurrentRow.Index];
            else _selected = null;
            UpdateSaveState();
        }

        private void BtnSave_Click(object s, EventArgs e)
        {
            if (_selected == null) return;
            if (!_selected.IsNetwork)
            {
                Log("⚠ 该打印机不是 TCP/IP 网络打印机，无 IP 可修改。");
                return;
            }
            string newIp = txtNewIp.Text.Trim();
            if (!IsValidIp(newIp)) { Log("⚠ 输入了非法 IPv4：" + newIp); return; }
            var r = MessageBox.Show(this,
                "将 \"" + _selected.Name + "\" 的 IP 由\n    " + _selected.Ip + "\n改为\n    " + newIp + "\n确认保存？",
                "确认修改", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (r != DialogResult.OK) return;

            string printerName = _selected.Name;
            string oldPort = _selected.PortName;

            // 保存前：若 Print Spooler 未运行，先设为「自动」并启动它（改端口必须依赖打印服务）
            EnsureSpooler(out string smsg);
            RefreshServiceStatus();
            if (smsg.Length > 0) Log("⚠ " + smsg);

            IpChanger.ChangePrinterIp(printerName, oldPort, newIp, out string via, out string err);
            if (err.Length > 0)
            {
                Log("⚠ " + err);
                var q = MessageBox.Show(this,
                    "无法在保持原端口名（" + oldPort + "）的前提下修改 IP。\n\n" +
                    "是否改为新建一个指向 " + newIp + " 的端口并切换？\n" +
                    "（选“否”将放弃本次修改，端口名保持原样不变）",
                    "是否换用新端口？", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (q != DialogResult.Yes)
                {
                    Log("已取消修改：端口名保持 " + oldPort + "，IP 未变更。");
                    return;
                }
                IpChanger.ForceNewPortAndSwitch(printerName, oldPort, newIp, out via, out err);
                if (err.Length > 0) { Log("⚠ " + err); return; }
            }

            Log("✓ " + via + "，新 IP：" + newIp + "（spooler 实时生效，无需重启服务）。");
            LoadPrinters(printerName);

            // 最终复核：从打印服务读回该打印机端口的真实地址
            string actual = "(未知)";
            if (_selected != null)
            {
                var ports = WmiPorts.GetAll();
                var pi = WmiPorts.FindByName(ports, _selected.PortName);
                if (pi != null) actual = pi.HostAddress;
            }
            Log(actual.Equals(newIp, StringComparison.OrdinalIgnoreCase)
                ? "✓ 复核通过：端口实际地址 = " + actual + "；端口名保持 " + oldPort
                : "⚠ 复核发现端口实际地址为 " + actual + "，与目标 " + newIp + " 不一致，请在系统端口设置中再确认一次。");
        }
        #endregion

        #region 业务
        /// <summary>读取 Print Spooler 的启动类型（自动 / 手动 / 禁用）</summary>
        private string StartTypeText()
        {
            try
            {
                _spooler.Refresh();
                switch (_spooler.StartType)
                {
                    case ServiceStartMode.Automatic: return "自动";
                    case ServiceStartMode.Manual: return "手动";
                    case ServiceStartMode.Disabled: return "禁用";
                    default: return _spooler.StartType.ToString();
                }
            }
            catch { return "未知"; }
        }

        private void RefreshServiceStatus()
        {
            // 运行状态（圆点 + 加粗彩色）
            try
            {
                _spooler.Refresh();
                if (_spooler.Status == ServiceControllerStatus.Running)
                {
                    _statusText = "运行中";
                    StatusLight.Text = "● 运行中";
                    StatusLight.ForeColor = ColOk;
                }
                else
                {
                    _statusText = "已停止";
                    StatusLight.Text = "● 已停止";
                    StatusLight.ForeColor = ColDanger;
                }
            }
            catch
            {
                _statusText = "无法读取";
                StatusLight.Text = "● 无法读取";
                StatusLight.ForeColor = ColWarn;
            }

            // 启动类型：自动（绿）/ 手动（蓝）/ 禁用（红）
            try
            {
                _spooler.Refresh();
                switch (_spooler.StartType)
                {
                    case ServiceStartMode.Automatic:
                        lblStartType.Text = "启动类型：自动";
                        lblStartType.ForeColor = ColOk;
                        break;
                    case ServiceStartMode.Manual:
                        lblStartType.Text = "启动类型：手动";
                        lblStartType.ForeColor = ColInfo;
                        break;
                    case ServiceStartMode.Disabled:
                        lblStartType.Text = "启动类型：禁用";
                        lblStartType.ForeColor = ColDanger;
                        break;
                    default:   // Boot / System：系统引导即启动，按「自动」口径显示
                        lblStartType.Text = "启动类型：" + _spooler.StartType;
                        lblStartType.ForeColor = ColOk;
                        break;
                }
            }
            catch
            {
                lblStartType.Text = "启动类型：无法读取";
                lblStartType.ForeColor = ColWarn;
            }
        }

        private void EnsureSpooler(out string msg)
        {
            msg = "";
            try
            {
                _spooler.Refresh();
                if (_spooler.StartType != ServiceStartMode.Automatic)
                {
                    ServiceHelper.SetStartupAutomatic();
                    Log("已将 Print Spooler 启动类型设为 自动。");
                }
                if (_spooler.Status != ServiceControllerStatus.Running)
                {
                    _spooler.Start();
                    _spooler.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    Log("✓ 已启动 Print Spooler。");
                }
            }
            catch (Exception ex)
            {
                msg = "操作服务失败：" + ex.Message;
            }
        }

        private void LoadPrinters(string selectName = null)
        {
            _loading = true;
            try
            {
                bool showAll = chkShowAll != null && chkShowAll.Checked;
                var all = Printers.Scan();
                _printers.Clear();
                foreach (var p in all)
                    if (p.IsNetwork || showAll) _printers.Add(p);

                grid.Rows.Clear();
                string defName = DefaultPrinter.Get();
                foreach (var p in _printers)
                    grid.Rows.Add(p.Name, p.PortName,
                        string.IsNullOrEmpty(p.Ip) ? "-" : p.Ip,
                        p.IsNetwork ? "网络" : "本地/不可改",
                        (!string.IsNullOrEmpty(defName) && defName.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) ? "★" : "");

                int netCount = 0;
                foreach (var p in all) if (p.IsNetwork) netCount++;
                Log(string.Format("扫描完成：本机共 {0} 台打印机，网络打印机 {1} 台{2}。",
                    all.Count, netCount,
                    showAll ? "（显示全部）" : "（仅显示网络；勾选复选框看全部）"));

                if (!string.IsNullOrEmpty(selectName))
                {
                    for (int i = 0; i < _printers.Count; i++)
                    {
                        if (_printers[i].Name == selectName)
                        {
                            grid.ClearSelection();
                            grid.Rows[i].Selected = true;
                            grid.CurrentCell = grid.Rows[i].Cells[0];
                            _selected = _printers[i];
                            break;
                        }
                    }
                }
                else if (_printers.Count > 0)
                {
                    // 默认选中第一台，让「新 IP」输入框自动填入它的当前 IP
                    grid.ClearSelection();
                    grid.Rows[0].Selected = true;
                    grid.CurrentCell = grid.Rows[0].Cells[0];
                    _selected = _printers[0];
                }
                else
                {
                    _selected = null;
                }
            }
            finally
            {
                _loading = false;
            }
            UpdateSaveState();
        }

        private void BtnDefault_Click(object s, EventArgs e)
        {
            if (_selected == null) { Log("⚠ 请先在列表中选择一台打印机。"); return; }

            string err;
            bool ok = DefaultPrinter.Set(_selected.Name, out err);
            if (!ok) { Log("⚠ 设置默认打印机失败：" + err); return; }

            Log("✓ 已将「" + _selected.Name + "」设为默认打印机。");
            LoadPrinters(_selected.Name);
        }

        private void UpdateSaveState()
        {
            bool ok = _selected != null && _selected.IsNetwork;
            btnApplyIp.Enabled = ok;
            btnDefault.Enabled = _selected != null;   // 任何打印机都可设为默认
            if (_selected != null)
            {
                // 每次切换选中都把原 IP 填入输入框，用户在此基础上改
                if (_selected.IsNetwork)
                {
                    this.Label3.Text = "新 IP（原 " + _selected.Ip + "）：";
                    txtNewIp.Text = _selected.Ip;
                }
                else
                {
                    this.Label3.Text = "新 IP 地址：";
                    txtNewIp.Text = "";
                }
            }
            else
            {
                this.Label3.Text = "新 IP 地址：";
                txtNewIp.Text = "";
            }
        }
        #endregion

        #region 工具
        // 操作日志只保留最新 4 条，界面更紧凑
        private const int MaxLogLines = 4;
        private struct LogEntry { public string Time; public string Text; }
        private readonly Queue<LogEntry> _logEntries = new Queue<LogEntry>(MaxLogLines);

        private void Log(string t)
        {
            _logEntries.Enqueue(new LogEntry { Time = DateTime.Now.ToString("HH:mm:ss"), Text = t });
            while (_logEntries.Count > MaxLogLines) _logEntries.Dequeue();
            RenderLog();
        }

        /// <summary>深色终端风渲染：时间戳弱化，✓ 绿 / ⚠ 黄，其余正文色</summary>
        private void RenderLog()
        {
            txtLog.Clear();
            foreach (LogEntry e in _logEntries)
            {
                AppendLog(e.Time + "  ", ColLogTime);
                Color c = e.Text.Length > 0 && e.Text[0] == '⚠' ? ColLogWarn
                        : e.Text.Length > 0 && e.Text[0] == '✓' ? ColLogOk
                        : ColLogBody;
                AppendLog(e.Text, c);
                AppendLog("\n", ColLogBody);
            }
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.ScrollToCaret();
        }

        private void AppendLog(string s, Color c)
        {
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.SelectionLength = 0;
            txtLog.SelectionColor = c;
            txtLog.AppendText(s);
        }

        static bool IsValidIp(string ip)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;
            var parts = ip.Split('.');
            if (parts.Length != 4) return false;
            foreach (var p in parts)
            {
                int n;
                if (!int.TryParse(p, out n) || n < 0 || n > 255) return false;
            }
            return true;
        }
        #endregion
    }

    /// <summary>
    /// 「关于」对话框：显示版本与功能信息，并带一行「检查更新」。
    /// 打开即自动请求 GitHub 最新 Release：一致→「已是最新版」（点击关闭）；不一致→「有新版本」（点击打开下载链接）；
    /// 失败→「检查更新失败，点击重试」。
    /// </summary>
    public class AboutForm : Form
    {
        private enum CheckState { Checking, UpToDate, HasUpdate, Failed }

        private CheckState _state = CheckState.Checking;
        private string _downloadUrl = "";
        private Label lblUpdateInfo;
        private Button btnUpdate;

        public AboutForm()
        {
            BuildUi();
            this.Load += (s, e) => BeginCheck();
        }

        private void BuildUi()
        {
            Icon appIcon = null;
            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (appIcon != null) this.Icon = appIcon;

            this.Text = "关于 - 网络打印机 IP 修改工具";
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.ClientSize = new Size(460, 436);
            this.BackColor = MainForm.ColBg;
            this.Font = new Font("微软雅黑", 9F);

            var pic = new PictureBox();
            pic.Location = new Point(24, 22);
            pic.Size = new Size(48, 48);
            pic.SizeMode = PictureBoxSizeMode.StretchImage;
            try { pic.Image = new Icon(appIcon ?? SystemIcons.Application, 48, 48).ToBitmap(); } catch { }

            var lblTitle = new Label();
            lblTitle.Text = "网络打印机 IP 修改工具";
            lblTitle.Font = new Font("微软雅黑", 13F, FontStyle.Bold);
            lblTitle.ForeColor = MainForm.ColInk;
            lblTitle.Location = new Point(86, 22);
            lblTitle.AutoSize = true;

            var lblVer = new Label();
            lblVer.Text = "当前版本：" + Application.ProductVersion;
            lblVer.ForeColor = MainForm.ColMuted;
            lblVer.Location = new Point(88, 56);
            lblVer.AutoSize = true;

            var lblFeat = new Label();
            lblFeat.Text = "功能：\n · 检查并启动 / 设为自动 Print Spooler\n · 列出本地打印机（默认仅显示 TCP/IP 网络打印机）\n · 修改并保存端口 IP（端口名保持原名）\n · 设为默认打印机、安装未列出打印机的驱动包\n · 检查更新（GitHub 发布的最新发行版）";
            lblFeat.Location = new Point(24, 88);
            lblFeat.Size = new Size(412, 122);
            lblFeat.ForeColor = MainForm.ColInk;

            var sep = new Panel();
            sep.Location = new Point(24, 220);
            sep.Size = new Size(412, 1);
            sep.BackColor = MainForm.ColBorder;

            var lblUpdate = new Label();
            lblUpdate.Text = "检查更新";
            lblUpdate.Font = new Font("微软雅黑", 9.75F, FontStyle.Bold);
            lblUpdate.ForeColor = MainForm.ColInk;
            lblUpdate.Location = new Point(24, 238);
            lblUpdate.AutoSize = true;

            btnUpdate = new Button();
            btnUpdate.Text = "检查更新中…";
            btnUpdate.Location = new Point(246, 240);
            MainForm.StyleButton(btnUpdate, false, 190, 36);
            btnUpdate.Enabled = false;
            btnUpdate.Click += BtnUpdate_Click;

            lblUpdateInfo = new Label();
            lblUpdateInfo.Text = "正在连接 GitHub 获取最新发行版…";
            lblUpdateInfo.ForeColor = MainForm.ColMuted;
            lblUpdateInfo.Location = new Point(24, 284);
            lblUpdateInfo.Size = new Size(412, 40);

            var lblCopy = new Label();
            lblCopy.Text = "© 2026 by 任我行电脑工作室 · 微信号：RWXPC8";
            lblCopy.ForeColor = MainForm.ColInk;
            lblCopy.Location = new Point(24, 332);
            lblCopy.AutoSize = true;

            var lblSys = new Label();
            lblSys.Text = "适用 Windows 7 SP1 ~ Windows 11 · 依赖 .NET Framework 4.8";
            lblSys.ForeColor = MainForm.ColMuted;
            lblSys.Location = new Point(24, 354);
            lblSys.AutoSize = true;

            var btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.Location = new Point(348, 382);
            MainForm.StyleButton(btnClose, false, 88, 32);
            btnClose.Click += (s, e) => this.Close();
            this.CancelButton = btnClose;

            this.Controls.AddRange(new Control[] {
                pic, lblTitle, lblVer, lblFeat, sep, lblUpdate, lblUpdateInfo, btnUpdate,
                lblCopy, lblSys, btnClose });
        }

        private async void BeginCheck()
        {
            _state = CheckState.Checking;
            _downloadUrl = "";
            lblUpdateInfo.ForeColor = MainForm.ColMuted;
            lblUpdateInfo.Text = "正在连接 GitHub 获取最新发行版…";
            btnUpdate.Text = "检查更新中…";
            btnUpdate.Enabled = false;
            MainForm.StyleButton(btnUpdate, false, 190, 36);

            UpdateChecker.Result r = await Task.Run(() => UpdateChecker.CheckLatest());
            if (this.IsDisposed || this.Disposing) return;

            if (!r.Success)
            {
                _state = CheckState.Failed;
                lblUpdateInfo.ForeColor = MainForm.ColDanger;
                lblUpdateInfo.Text = "未能获取最新版本：" + r.Error;
                btnUpdate.Text = "检查更新失败，点击重试";
                btnUpdate.Enabled = true;
                MainForm.StyleButton(btnUpdate, false, 190, 36);
                return;
            }

            _downloadUrl = r.DownloadUrl;
            if (UpdateChecker.IsNewer(r.Tag, Application.ProductVersion))
            {
                _state = CheckState.HasUpdate;
                lblUpdateInfo.ForeColor = MainForm.ColAccent;
                lblUpdateInfo.Text = "发现新版本 " + r.Tag + "（当前 " + Application.ProductVersion + "），点击右侧「有新版本」前往下载。";
                btnUpdate.Text = "有新版本";
                btnUpdate.Enabled = true;
                MainForm.StyleButton(btnUpdate, true, 190, 36);
            }
            else
            {
                _state = CheckState.UpToDate;
                lblUpdateInfo.ForeColor = MainForm.ColOk;
                lblUpdateInfo.Text = "当前已是最新版本（" + r.Tag + "）。";
                btnUpdate.Text = "已是最新版";
                btnUpdate.Enabled = true;
                MainForm.StyleButton(btnUpdate, false, 190, 36);
            }
        }

        private void BtnUpdate_Click(object s, EventArgs e)
        {
            switch (_state)
            {
                case CheckState.UpToDate:
                    this.Close();               // 已是最新版 → 关闭窗口
                    break;
                case CheckState.HasUpdate:
                    OpenUrl(_downloadUrl);      // 有新版本 → 打开下载链接
                    break;
                case CheckState.Failed:
                    BeginCheck();               // 失败 → 重试
                    break;
            }
        }

        private static void OpenUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch
            {
                try { Process.Start(url); } catch { }
            }
        }
    }

    /// <summary>
    /// 检查更新：请求 GitHub 最新 Release（10 秒超时），取 tag_name 作为最新版本号。
    /// 下载链接优先取发行版里的 .exe 附件；没有 exe 附件时回退到发行版页面。
    /// </summary>
    internal static class UpdateChecker
    {
        public const string DefaultApiUrl = "https://api.github.com/repos/rwxpc/printerIP/releases/latest";
        private const int TimeoutMs = 10000;

        public class Result
        {
            public bool Success;
            public string Tag = "";
            public string ReleaseUrl = "";
            public string DownloadUrl = "";
            public string Error = "";
        }

        /// <summary>GitHub API 地址；可用环境变量 PRINTERIP_UPDATE_API 覆盖（便于内网镜像 / 测试）</summary>
        private static string ApiUrl
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("PRINTERIP_UPDATE_API");
                if (!string.IsNullOrEmpty(env)) return env.Trim();
                return DefaultApiUrl;
            }
        }

        public static Result CheckLatest()
        {
            var r = new Result();
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(ApiUrl);
                req.Method = "GET";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                req.UserAgent = "PrinterIpTool/" + Application.ProductVersion + " (Windows)";
                req.Accept = "application/vnd.github+json";

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string body = sr.ReadToEnd();
                    var root = MiniJson.Parse(body) as Dictionary<string, object>;
                    if (root == null) { r.Error = "服务器返回了无法解析的数据"; return r; }

                    r.Tag = Str(root, "tag_name");
                    r.ReleaseUrl = Str(root, "html_url");
                    if (string.IsNullOrEmpty(r.Tag)) { r.Error = "返回数据缺少版本号 tag_name"; return r; }

                    // 找发行版里的 exe 附件（本项目的 PrinterIpTool.exe）
                    string exeUrl = "";
                    var assets = root.ContainsKey("assets") ? root["assets"] as List<object> : null;
                    if (assets != null)
                    {
                        foreach (object o in assets)
                        {
                            var a = o as Dictionary<string, object>;
                            if (a == null) continue;
                            string name = Str(a, "name");
                            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                exeUrl = Str(a, "browser_download_url");
                                if (!string.IsNullOrEmpty(exeUrl)) break;
                            }
                        }
                    }
                    // 有 exe 附件 → 直接下 exe；没有 exe 附件 → 回退到发行版页面
                    r.DownloadUrl = !string.IsNullOrEmpty(exeUrl) ? exeUrl : r.ReleaseUrl;
                    r.Success = true;
                }
            }
            catch (WebException wex)
            {
                r.Error = wex.Status == WebExceptionStatus.Timeout
                    ? "请求超时（10 秒），请检查网络后重试"
                    : "网络请求失败（" + wex.Status + "）";
            }
            catch (Exception ex)
            {
                r.Error = ex.Message;
            }
            return r;
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v is string ? (string)v : "";
        }

        /// <summary>远程版本是否比本机版本新（逐段数值比较，1.4.9 与 1.4.9.0 视为一致）</summary>
        public static bool IsNewer(string remoteTag, string localVersion)
        {
            int[] a = ParseVersion(remoteTag);
            int[] b = ParseVersion(localVersion);
            if (a == null || b == null) return false;
            for (int i = 0; i < 4; i++)
            {
                if (a[i] != b[i]) return a[i] > b[i];
            }
            return false;
        }

        internal static int[] ParseVersion(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            Match m = Regex.Match(s.Trim().TrimStart('v', 'V'), @"^\d+(\.\d+){0,3}");
            if (!m.Success) return null;
            string[] parts = m.Value.Split('.');
            int[] v = new int[4];
            for (int i = 0; i < parts.Length && i < 4; i++) int.TryParse(parts[i], out v[i]);
            return v;
        }
    }

    /// <summary>极简 JSON 解析器（.NET Framework 4.8 无内置 System.Text.Json，不引入额外依赖）</summary>
    internal static class MiniJson
    {
        public static object Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            int i = 0;
            return ParseValue(json, ref i);
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't') { i += 4; return true; }
            if (c == 'f') { i += 5; return false; }
            if (c == 'n') { i += 4; return null; }
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; // {
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"') break;
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                d[key] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; break; }
                break;
            }
            return d;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // [
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (i < s.Length)
            {
                list.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; break; }
                break;
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++; // opening quote
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 <= s.Length)
                        {
                            int code;
                            if (int.TryParse(s.Substring(i, 4), System.Globalization.NumberStyles.HexNumber,
                                    System.Globalization.CultureInfo.InvariantCulture, out code))
                                sb.Append((char)code);
                            i += 4;
                        }
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
            return sb.ToString();
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            double d;
            if (double.TryParse(s.Substring(start, i - start), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out d))
                return d;
            return null;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }
    }

    public class PrinterInfo
    {
        public string Name;
        public string PortName;
        public string Ip;
        public bool IsNetwork;
    }

    internal static class Reg
    {
        public const string PrintersKey = @"SYSTEM\CurrentControlSet\Control\Print\Printers";

        // 端口子键在不同 Windows 版本叫法不同：Win10/11 为 Ports，老版本为 Port List
        public static RegistryKey OpenPortsKey(bool writable = false)
        {
            var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            var k = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Monitors\Standard TCP/IP Port\Ports", writable);
            if (k == null)
                k = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Monitors\Standard TCP/IP Port\Port List", writable);
            return k;
        }

        public static RegistryKey Open(string path, bool writable = false)
        {
            var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            return b.OpenSubKey(path, writable);
        }
    }

    /// <summary>标准 TCP/IP 端口的实时信息（来自打印服务）</summary>
    public class TcpPortInfo
    {
        public string Name;
        public string HostAddress;
        public uint Protocol;    // 1=RAW 2=LPR
        public uint PortNumber;
        public string Queue;     // LPR 队列名
        public bool SNMPEnabled;
        public string SNMPCommunity;
    }

    /// <summary>
    /// WMI Win32_TCPIPPrinterPort 是端口配置的权威实时数据源（spooler 直接提供），
    /// 且 Put() 修改 HostAddress 时保留协议/队列等其余配置 —— 对 LPR 端口也安全。
    /// </summary>
    internal static class WmiPorts
    {
        public static List<TcpPortInfo> GetAll()
        {
            var list = new List<TcpPortInfo>();
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher(
                    "SELECT * FROM Win32_TCPIPPrinterPort"))
                {
                    foreach (System.Management.ManagementObject o in s.Get())
                    {
                        list.Add(new TcpPortInfo
                        {
                            Name = o["Name"] as string,
                            HostAddress = o["HostAddress"] as string,
                            Protocol = ToUint(o["Protocol"], 1),
                            PortNumber = ToUint(o["PortNumber"], 9100),
                            Queue = (o["Queue"] as string) ?? "",
                            SNMPEnabled = (o["SNMPEnabled"] as bool?) ?? false,
                            SNMPCommunity = (o["SNMPCommunity"] as string) ?? "public"
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        private static uint ToUint(object v, uint dflt)
        {
            try { return Convert.ToUInt32(v); } catch { return dflt; }
        }

        public static TcpPortInfo FindByAddress(List<TcpPortInfo> all, string ip)
        {
            foreach (var p in all)
                if (p.HostAddress != null && p.HostAddress.Trim().Equals(ip, StringComparison.OrdinalIgnoreCase))
                    return p;
            return null;
        }

        public static TcpPortInfo FindByName(List<TcpPortInfo> all, string name)
        {
            foreach (var p in all)
                if (p.Name != null && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return p;
            return null;
        }

        /// <summary>新建端口（继承模板端口的协议/队列，如 Brother 的 LPR+BINARY_P1）。
        /// 注意：HostAddress 建好后 WMI 里是只读的，改已有端口地址必须走 XcvPort.Configure。</summary>
        public static bool Create(string name, string ip, TcpPortInfo template, out string err)
        {
            err = "";
            try
            {
                using (var cls = new System.Management.ManagementClass("Win32_TCPIPPrinterPort"))
                using (var o = cls.CreateInstance())
                {
                    o["Name"] = name;
                    o["HostAddress"] = ip;
                    if (template != null && template.Protocol == 2)   // LPR
                    {
                        o["Protocol"] = 2u;
                        o["PortNumber"] = template.PortNumber == 0 ? 515u : template.PortNumber;
                        o["Queue"] = string.IsNullOrEmpty(template.Queue) ? "BINARY_P1" : template.Queue;
                        o["SNMPEnabled"] = template.SNMPEnabled;
                        if (!string.IsNullOrEmpty(template.SNMPCommunity))
                            o["SNMPCommunity"] = template.SNMPCommunity;
                    }
                    else                                              // RAW
                    {
                        o["Protocol"] = 1u;
                        o["PortNumber"] = 9100u;
                        o["Queue"] = "";
                        o["SNMPEnabled"] = false;
                    }
                    o.Put();
                }
                return true;
            }
            catch (Exception ex)
            {
                err = "WMI 建端口失败：" + ex.Message;
                return false;
            }
        }
    }

    public static class Printers
    {
        public static List<PrinterInfo> Scan()
        {
            var list = new List<PrinterInfo>();
            using (var root = Reg.Open(Reg.PrintersKey))
            {
                if (root == null) return list;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using (var k = root.OpenSubKey(sub))
                    {
                        if (k == null) continue;
                        var pv = k.GetValue("Port")?.ToString() ?? "";
                        string portName = "", ip = "";
                        foreach (var one in pv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var cand = one.Trim();
                            var found = ResolveIp(cand);
                            if (!string.IsNullOrEmpty(found))
                            {
                                portName = cand;
                                ip = found;
                                break;
                            }
                            if (string.IsNullOrEmpty(portName)) portName = cand;
                        }
                        list.Add(new PrinterInfo
                        {
                            Name = sub,
                            PortName = portName,
                            Ip = ip,
                            IsNetwork = !string.IsNullOrEmpty(ip)
                        });
                    }
                }
            }
            return list;
        }

        // 端口名与实际地址可能不一致（历史遗留/手工改过）：
        // 1) 优先读 WMI（spooler 实时数据）的 HostAddress；
        // 2) 再读注册表端口子键（Ports / Port List 自动兼容）；
        // 3) 都没有才退回「端口名本身含 IP」。
        public static string ResolveIp(string portName)
        {
            if (string.IsNullOrEmpty(portName)) return "";

            var all = WmiPorts.GetAll();
            var w = WmiPorts.FindByName(all, portName);
            if (w != null && IsValidIpStr(w.HostAddress)) return w.HostAddress.Trim();

            using (var pl = Reg.OpenPortsKey())
            {
                if (pl != null)
                using (var pk = pl.OpenSubKey(portName))
                {
                    if (pk != null)
                    {
                        foreach (var vn in new[] { "HostName", "IPAddress", "PName" })
                        {
                            var v = pk.GetValue(vn)?.ToString();
                            if (string.IsNullOrEmpty(v)) continue;
                            var m = Regex.Match(v.Trim(), @"^(\d{1,3}\.){3}\d{1,3}$");
                            if (m.Success) return m.Value;
                        }
                    }
                }
            }

            var m2 = Regex.Match(portName, @"(\d{1,3}\.){3}\d{1,3}");
            return m2.Success ? m2.Value : "";
        }

        private static bool IsValidIpStr(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            var parts = s.Trim().Split('.');
            if (parts.Length != 4) return false;
            foreach (var p in parts)
            {
                int n;
                if (!int.TryParse(p, out n) || n < 0 || n > 255) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// XcvDataW 的 AddPort 要求调用者「启用」SeLoadDriverPrivilege
    /// （管理员令牌里该特权默认存在但是禁用状态，必须显式打开，否则返回 status=5 拒绝访问）。
    /// </summary>
    internal static class TokenPrivilege
    {
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr h, uint acc, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string host, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll,
            ref TOKEN_PRIVILEGES tp, uint len, IntPtr prev, IntPtr retLen);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr buf, int len, out int ret);

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES { public LUID Luid; public uint Attr; }
        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES { public uint Count; public LUID_AND_ATTRIBUTES Priv; }

        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

        public static void EnableSeLoadDriver()
        {
            IntPtr token;
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle,
                    TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES, out token)) return;
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, "SeLoadDriverPrivilege", out luid)) return;
                var tp = new TOKEN_PRIVILEGES
                {
                    Count = 1,
                    Priv = new LUID_AND_ATTRIBUTES { Luid = luid, Attr = SE_PRIVILEGE_ENABLED }
                };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(token); }
        }

        /// <summary>当前进程是否处于已提升的管理员会话</summary>
        public static bool IsElevated()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                return new System.Security.Principal.WindowsPrincipal(id)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 兜底层：用系统自带的 PowerShell PrintManagement 指令建端口/换端口
    /// （XcvDataW 与注册表都失败时启用，Win8/Win10/Win11 及装了 RSAT 的 Win7 可用）
    /// </summary>
    internal static class PsHelper
    {
        public static bool Run(string script, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo("powershell.exe")
                {
                    Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" +
                                script.Replace("\"", "\\\"") + "\"",
                    UseShellExecute = false,          // 直接继承本进程已提升的令牌，不再弹 UAC
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    p.WaitForExit(60000);
                    output = (o ?? "").Trim();
                    if (string.IsNullOrEmpty(output)) output = (e ?? "").Trim();
                    return p.ExitCode == 0 && string.IsNullOrEmpty(output);
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return false;
            }
        }

        private static string Q(string s) { return "'" + (s ?? "").Replace("'", "''") + "'"; }

        public static bool AddPort(string portName, string hostAddress, out string output)
        {
            return Run("$ErrorActionPreference='Stop'; " +
                       "if (-not (Get-PrinterPort -Name " + Q(portName) + " -ErrorAction SilentlyContinue)) " +
                       "{ Add-PrinterPort -Name " + Q(portName) + " -PrinterHostAddress " + Q(hostAddress) + " }",
                       out output);
        }

        public static bool SetPrinterPort(string printerName, string portName, out string output)
        {
            return Run("$ErrorActionPreference='Stop'; Set-Printer -Name " + Q(printerName) +
                       " -PortName " + Q(portName), out output);
        }
    }

    /// <summary>默认打印机的读取与设置（WMI Win32_Printer 为主，winspool API 兜底）</summary>
    public static class DefaultPrinter
    {
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDefaultPrinter(string pszPrinter);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDefaultPrinter(StringBuilder pszBuffer, ref int pcchBuffer);

        public static string Get()
        {
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher(
                    "SELECT Name FROM Win32_Printer WHERE Default = True"))
                {
                    foreach (System.Management.ManagementObject o in s.Get())
                        return o["Name"] as string ?? "";
                }
            }
            catch { }
            return "";
        }

        public static bool Set(string printerName, out string err)
        {
            err = "";
            // 1) WMI：调 Win32_Printer 的 SetDefaultPrinter 方法
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher(
                    "SELECT * FROM Win32_Printer"))
                {
                    foreach (System.Management.ManagementObject o in s.Get())
                    {
                        var name = o["Name"] as string;
                        if (name != printerName) continue;
                        var ret = o.InvokeMethod("SetDefaultPrinter", null);
                        uint code = 0;
                        try { code = Convert.ToUInt32(ret); } catch { }
                        if (code == 0) return true;
                        err = "WMI 返回码 " + code;
                        break;
                    }
                }
            }
            catch (Exception ex) { err = ex.Message; }

            // 2) 兜底：winspool.drv!SetDefaultPrinter
            if (SetDefaultPrinter(printerName)) return true;

            int last = Marshal.GetLastWin32Error();
            err = err + (err.Length > 0 ? "；" : "") + "winspool 错误码 " + last;
            return false;
        }
    }

    /// <summary>
    /// 通过打印后台服务（spooler）原生 API 创建/删除标准 TCP/IP 端口。
    /// 注意：直接写注册表 Port List 键会被 ACL 拒绝（管理员也只有读权限），
    /// 正规做法是对 ",XcvMonitor Standard TCP/IP Port" 句柄调 XcvDataW。
    /// </summary>
    internal static class XcvPort
    {
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, ref PRINTER_DEFAULTS pDefault);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr hPrinter);

        // XcvDataW 要求句柄具备 SERVER_ACCESS_ADMINISTER
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PRINTER_DEFAULTS { public IntPtr pDatatype; public IntPtr pDevMode; public uint DesiredAccess; }
        private const uint SERVER_ALL_ACCESS = 0x000F0003;   // 含 SERVER_ACCESS_ADMINISTER

        private static bool OpenMonitorHandle(out IntPtr h, out string err)
        {
            err = "";
            const string monitor = ",XcvMonitor Standard TCP/IP Port";
            var dflt = new PRINTER_DEFAULTS { pDatatype = IntPtr.Zero, pDevMode = IntPtr.Zero, DesiredAccess = SERVER_ALL_ACCESS };
            if (OpenPrinter(monitor, out h, ref dflt)) return true;
            int e1 = Marshal.GetLastWin32Error();
            if (OpenPrinter(monitor, out h, IntPtr.Zero)) return true;   // 回退默认权限
            err = "无法连接打印监视器（错误码 " + e1 + "/" + Marshal.GetLastWin32Error() + "）";
            return false;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool XcvDataW(
            IntPtr hXcv, string pszDataName,
            IntPtr pInputData, uint cbInputData,
            IntPtr pOutputData, uint cbOutputData,
            out uint pcbNeeded, out uint pdwStatus);

        // PORT_DATA_1（tcpxcv.h），对齐按 8 字节封送
        [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
        private struct PORT_DATA_1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string pPortName;
            public uint dwVersion;      // 2
            public uint dwProtocol;     // 1 = RAW
            public uint cbSize;         // 结构大小
            public uint dwReserved;     // mon 就绪标志，1
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szHostAddress;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)]  public string szSNMPCommunity;
            public uint dwDoubleHop;    // 0
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPVQueueName;
            public uint dwPortNumber;   // 9100
            public uint dwSNMPEnabled;  // 0 = 关闭 SNMP（避免探测失败导致端口“脱机”）
            public uint dwSNMPDevIndex; // 1
        }

        public static bool PortExists(string portName, out string err)
        {
            err = "";
            IntPtr h;
            if (!OpenMonitorHandle(out h, out err)) return false;
            try
            {
                var buf = Marshal.StringToHGlobalUni(portName + "\0");
                try
                {
                    uint needed, status;
                    var outBuf = Marshal.AllocHGlobal(4);
                    try
                    {
                        bool ok = XcvDataW(h, "PortExists", buf,
                            (uint)((portName.Length + 1) * 2), outBuf, 4, out needed, out status);
                        if (!ok)
                        {
                            err = "查询端口失败（错误码 " + Marshal.GetLastWin32Error() + "）";
                            return false;
                        }
                        return Marshal.ReadInt32(outBuf) != 0 || status == 1802;
                    }
                    finally { Marshal.FreeHGlobal(outBuf); }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
        }

        // AddPort / ConfigPort 共用 PORT_DATA_1 输入；tpl 提供协议/队列/SNMP（LPR 端口必须带上，否则配置会被破坏）
        private static bool SendPortData(string command, string verb, string portName, string hostAddress, TcpPortInfo tpl, out string err)
        {
            err = "";
            // 关键：AddPort/ConfigPort 需要 SeLoadDriverPrivilege 处于「已启用」状态，否则返回 status=5
            TokenPrivilege.EnableSeLoadDriver();

            bool isLpr = tpl != null && tpl.Protocol == 2;
            uint protocol = isLpr ? 2u : 1u;
            uint portNumber = isLpr ? (tpl.PortNumber == 0 ? 515u : tpl.PortNumber) : 9100u;
            string queue = isLpr ? (string.IsNullOrEmpty(tpl.Queue) ? "BINARY_P1" : tpl.Queue) : "";
            bool snmp = tpl != null && tpl.SNMPEnabled;
            string snmpCommunity = (tpl != null && !string.IsNullOrEmpty(tpl.SNMPCommunity)) ? tpl.SNMPCommunity : "public";

            IntPtr h;
            if (!OpenMonitorHandle(out h, out err)) return false;
            try
            {
                var data = new PORT_DATA_1
                {
                    pPortName = portName,
                    dwVersion = 2,
                    dwProtocol = protocol,
                    cbSize = (uint)Marshal.SizeOf(typeof(PORT_DATA_1)),
                    dwReserved = 1,
                    szHostAddress = hostAddress,
                    szSNMPCommunity = snmpCommunity,
                    dwDoubleHop = 0,
                    szPVQueueName = queue,
                    dwPortNumber = portNumber,
                    dwSNMPEnabled = snmp ? 1u : 0u,
                    dwSNMPDevIndex = 1
                };
                IntPtr buf = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(PORT_DATA_1)));
                try
                {
                    Marshal.StructureToPtr(data, buf, false);
                    uint needed, status;
                    bool ok = XcvDataW(h, command, buf,
                        (uint)Marshal.SizeOf(typeof(PORT_DATA_1)), IntPtr.Zero, 0,
                        out needed, out status);
                    if (!ok || status != 0)
                    {
                        err = verb + "失败（status=" + status + "，" + DescribeStatus(status) + "）";
                        return false;
                    }
                    return true;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
        }

        public static bool Add(string portName, string hostAddress, out string err)
        {
            return SendPortData("AddPort", "创建端口", portName, hostAddress, null, out err);
        }

        public static bool Add(string portName, string hostAddress, TcpPortInfo tpl, out string err)
        {
            return SendPortData("AddPort", "创建端口", portName, hostAddress, tpl, out err);
        }

        /// <summary>就地修正已有端口的地址（端口名不变，必须带端口原配置以保留协议/队列/SNMP）</summary>
        public static bool Configure(string portName, string hostAddress, TcpPortInfo info, out string err)
        {
            return SendPortData("ConfigPort", "修正端口地址", portName, hostAddress, info, out err);
        }

        /// <summary>删除端口（输入为端口名字符串）</summary>
        public static bool Delete(string portName, out string err)
        {
            err = "";
            TokenPrivilege.EnableSeLoadDriver();
            IntPtr h;
            if (!OpenMonitorHandle(out h, out err)) return false;
            try
            {
                IntPtr buf = Marshal.StringToHGlobalUni(portName + "\0");
                try
                {
                    uint needed, status;
                    bool ok = XcvDataW(h, "DeletePort", buf,
                        (uint)((portName.Length + 1) * 2), IntPtr.Zero, 0,
                        out needed, out status);
                    if (!ok || status != 0)
                    {
                        err = "删除端口失败（status=" + status + "，" + DescribeStatus(status) + "）";
                        return false;
                    }
                    return true;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ClosePrinter(h); }
        }

        private static string DescribeStatus(uint s)
        {
            switch (s)
            {
                case 0: return "成功";
                case 5: return "拒绝访问";
                case 87: return "参数无效";
                case 1802: return "端口已存在";
                case 1801: return "打印机名无效";
                default: return "Win32 错误 " + s;
            }
        }
    }

    public static class IpChanger
    {
        /// <summary>
        /// 修改打印机 IP：优先「就地修改当前端口的地址」，端口名保持原名不变；
        /// 仅当原端口无法就地修改时，才退回「新建端口并切换」（端口名会变，日志中会注明）。
        /// </summary>
        public static void ChangePrinterIp(string printerName, string oldPortName, string newIp, out string via, out string err)
        {
            err = ""; via = "";
            if (string.IsNullOrEmpty(oldPortName)) { err = "打印机没有关联端口，无法修改 IP。"; return; }

            // 第一次：就地改址（端口名保持原名不变）
            if (TryChangeInPlace(printerName, oldPortName, newIp, out via, out err)) return;
            string first = err;

            // 第二次：重启 Print Spooler 后再试（spooler 会缓存端口配置，重启后常能改成功）
            ServiceHelper.RestartSpooler(out string rmsg);
            if (TryChangeInPlace(printerName, oldPortName, newIp, out via, out err))
            {
                via += "（Print Spooler 已重启后生效）";
                return;
            }

            err = "无法保持原端口名就地修改 — 第一次：" + first + "；重启服务后重试：" + err +
                  (string.IsNullOrEmpty(rmsg) ? "" : "；服务重启：" + rmsg);
        }

        /// <summary>保持原端口名不变地改地址：ConfigPort → 注册表 → 按原名重建，每步都复核</summary>
        private static bool TryChangeInPlace(string printerName, string oldPortName, string newIp,
            out string via, out string err)
        {
            via = ""; err = "";
            TcpPortInfo cur = WmiPorts.FindByName(WmiPorts.GetAll(), oldPortName);

            // 1) ConfigPort 就地改地址（端口名不变，协议/队列/SNMP 原样保留）
            //    注意：它可能「返回成功但实际未生效」，因此必须复核真实地址
            string cerr;
            if (XcvPort.Configure(oldPortName, newIp, cur, out cerr))
            {
                if (VerifyPortAddress(oldPortName, newIp))
                {
                    via = "端口 " + oldPortName + " 已就地指向新 IP（端口名保持不变）";
                    return true;
                }
                cerr = "ConfigPort 返回成功，但复核发现地址仍是 " + CurrentAddressOf(oldPortName);
            }

            // 2) 注册表直改 HostName/IPAddress（端口名不变）+ 复核
            string rerr;
            if (FixPortAddressRegistry(oldPortName, newIp, out rerr))
            {
                if (VerifyPortAddress(oldPortName, newIp))
                {
                    via = "端口 " + oldPortName + " 已就地指向新 IP（注册表路径，端口名保持不变）";
                    return true;
                }
                rerr = "注册表已写入，但打印服务读回的地址仍是 " + CurrentAddressOf(oldPortName);
            }

            // 3) 按原名重建端口（中转端口腾空 → 删旧 → 同名重建 → 切回）—— 端口名始终不变
            string berr;
            if (RebuildPortKeepName(printerName, oldPortName, newIp, cur, out berr))
            {
                if (VerifyPortAddress(oldPortName, newIp))
                {
                    via = "端口 " + oldPortName + " 已按原名重建并指向新 IP（端口名保持不变）";
                    return true;
                }
                berr = "重建后复核未生效，地址仍是 " + CurrentAddressOf(oldPortName);
            }

            err = "原生接口：" + cerr + "；注册表：" + rerr + "；原名重建：" + berr;
            return false;
        }

        /// <summary>
        /// 仅在用户明确同意后才调用：新建指向新 IP 的端口并切换打印机（端口名会变）。
        /// </summary>
        public static void ForceNewPortAndSwitch(string printerName, string oldPortName, string newIp,
            out string via, out string err)
        {
            err = ""; via = "";
            string newPort = EnsurePort(newIp, oldPortName, out string perr);
            if (newPort == null) { err = "新建端口失败：" + perr; return; }

            string werr;
            if (!SetPrinterPortWmi(printerName, newPort, out werr))
            {
                string po2;
                if (!PsHelper.SetPrinterPort(printerName, newPort, out po2))
                {
                    using (var pk = Reg.Open(Reg.PrintersKey + "\\" + printerName, true))
                    {
                        if (pk == null)
                        {
                            err = "新端口已建好（" + newPort + "），但切换打印机端口失败 — WMI：" + werr +
                                  "；PowerShell：" + po2 + "；注册表也不可写。";
                            return;
                        }
                        pk.SetValue("Port", newPort, RegistryValueKind.String);
                    }
                }
            }
            via = "已新建端口 " + newPort + " 并切换（经确认，端口名由 " + oldPortName + " 变更）";
        }

        /// <summary>
        /// 复核：从打印服务（WMI）读回端口的真实地址，确认它确实已指向 newIp。
        /// spooler 写回有短暂延迟，因此最多轮询约 1.5 秒。
        /// </summary>
        private static bool VerifyPortAddress(string portName, string ip)
        {
            for (int i = 0; i < 6; i++)
            {
                var p = WmiPorts.FindByName(WmiPorts.GetAll(), portName);
                if (p != null && !string.IsNullOrEmpty(p.HostAddress) &&
                    p.HostAddress.Trim().Equals(ip, StringComparison.OrdinalIgnoreCase))
                    return true;
                System.Threading.Thread.Sleep(250);
            }
            return false;
        }

        private static string CurrentAddressOf(string portName)
        {
            var p = WmiPorts.FindByName(WmiPorts.GetAll(), portName);
            return (p == null || string.IsNullOrEmpty(p.HostAddress)) ? "(未知)" : p.HostAddress;
        }

        /// <summary>
        /// 按原名重建端口（端口名保持绝对不变）：
        /// 建中转端口 → 打印机切到中转 → 删旧端口 → 按原名建指向新 IP 的端口 → 打印机切回原名 → 删中转。
        /// 这样既保证地址真的改掉（AddPort 已实测可用），又不会产生 x.x.x.x_2/_3 这类改名端口。
        /// </summary>
        private static bool RebuildPortKeepName(string printerName, string portName, string newIp,
            TcpPortInfo cur, out string err)
        {
            err = "";
            string tmp = portName + "_tmp";
            string fallbackAddress = cur != null ? cur.HostAddress : newIp;

            // 清掉可能残留的中转端口
            XcvPort.Delete(tmp, out string _);

            // 1) 建中转端口（继承原端口的协议/队列），并把打印机切过去腾空原端口
            if (!XcvPort.Add(tmp, newIp, cur, out string aerr))
            {
                err = "中转端口创建失败：" + aerr;
                return false;
            }

            SetPrinterPortWmi(printerName, tmp, out string _);
            PsHelper.SetPrinterPort(printerName, tmp, out string _);

            // 2) 删掉旧端口，再按原同名重建为指向新 IP
            bool deleted = XcvPort.Delete(portName, out string derr);
            if (!XcvPort.Add(portName, newIp, cur, out string aerr2))
            {
                // 建不回来就尽量恢复原状：按原地址重建同名端口并切回打印机
                if (deleted) XcvPort.Add(portName, fallbackAddress, cur, out string _);
                SetPrinterPortWmi(printerName, portName, out string _);
                PsHelper.SetPrinterPort(printerName, portName, out string _);
                XcvPort.Delete(tmp, out string _);
                err = "按原名重建失败" + (deleted ? "" : "（旧端口删除失败：" + derr + "）") + "：" + aerr2;
                return false;
            }

            // 3) 把打印机切回原端口名，并清掉中转端口
            if (!SetPrinterPortWmi(printerName, portName, out string werr))
                PsHelper.SetPrinterPort(printerName, portName, out string _);
            XcvPort.Delete(tmp, out string _);
            return true;
        }

        // 就地改址的注册表路径：只改 HostName/IPAddress 的值，端口子键名（即端口名）不动
        private static bool FixPortAddressRegistry(string portName, string newIp, out string err)
        {
            err = "";
            using (var pl = Reg.OpenPortsKey(true))
            {
                if (pl == null) { err = "注册表端口键不可写"; return false; }
                using (var pk = pl.OpenSubKey(portName, true))
                {
                    if (pk == null) { err = "注册表中未找到端口 " + portName; return false; }
                    try
                    {
                        // HostName 存实际地址；IPAddress 若存在（老系统字段）一并同步
                        pk.SetValue("HostName", newIp, RegistryValueKind.String);
                        if (Array.IndexOf(pk.GetValueNames(), "IPAddress") >= 0)
                            pk.SetValue("IPAddress", newIp, RegistryValueKind.String);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        err = "注册表写入失败：" + ex.Message;
                        return false;
                    }
                }
            }
        }

        /// <summary>找到一个实际地址 = newIp 的端口；没有则修正/新建，返回端口名</summary>
        private static string EnsurePort(string newIp, string templatePort, out string err)
        {
            err = "";
            var all = WmiPorts.GetAll();

            // 0) 模板端口信息（新建端口时继承协议/队列，如 Brother 的 LPR+BINARY_P1）
            TcpPortInfo tpl = null;
            if (!string.IsNullOrEmpty(templatePort))
                tpl = WmiPorts.FindByName(all, templatePort);

            // 1) 已有端口实际指向 newIp → 直接复用（不管端口名叫什么）
            var byAddr = WmiPorts.FindByAddress(all, newIp);
            if (byAddr != null) return byAddr.Name;

            // 2) 存在同名端口但地址不一致 → ConfigPort 就地改地址（保留协议/队列/SNMP）
            var byName = WmiPorts.FindByName(all, newIp);
            if (byName != null)
            {
                string cerr;
                if (XcvPort.Configure(newIp, newIp, byName, out cerr)) return newIp;

                // 修正失败 → 删了重建（端口被打印机占用时删除会失败）
                string derr;
                if (XcvPort.Delete(newIp, out derr))
                {
                    string aerr;
                    if (XcvPort.Add(newIp, newIp, byName, out aerr)) return newIp;
                }
                // 仍不行 → 走第 3 步用带序号的新名字
            }

            // 3) 新建端口：先 WMI（能继承 LPR 配置），再 Xcv → PowerShell → 注册表
            string name = newIp;
            for (int i = 2; WmiPorts.FindByName(all, name) != null; i++)
            {
                name = newIp + "_" + i;
                all = WmiPorts.GetAll();
            }

            string werr2;
            if (WmiPorts.Create(name, newIp, tpl, out werr2)) return name;

            string perr;
            if (XcvPort.Add(name, newIp, tpl, out perr)) return name;

            string pout;
            if (PsHelper.AddPort(name, newIp, out pout)) return name;

            string rerr;
            string regPort = CreatePortRegistry(name, templatePort, newIp, out rerr);
            if (regPort != null) return regPort;

            err = "创建端口失败 — WMI：" + werr2 + "；原生接口：" + perr +
                  "；PowerShell：" + pout + "；注册表：" + rerr;
            return null;
        }

        // 遍历端口列表，找实际地址 == ip 的端口名（只读，注册表允许）
        private static string FindPortByAddress(string ip)
        {
            using (var pl = Reg.OpenPortsKey())
            {
                if (pl == null) return null;
                foreach (var n in pl.GetSubKeyNames())
                {
                    using (var k = pl.OpenSubKey(n))
                    {
                        if (k == null) continue;
                        foreach (var vn in new[] { "HostName", "IPAddress" })
                        {
                            var v = k.GetValue(vn)?.ToString();
                            if (v != null && v.Trim().Equals(ip, StringComparison.OrdinalIgnoreCase)) return n;
                        }
                    }
                }
            }
            return null;
        }

        private static bool PortNameExists(string portName)
        {
            using (var pl = Reg.OpenPortsKey())
            {
                if (pl == null) return false;
                foreach (var n in pl.GetSubKeyNames())
                    if (string.Equals(n, portName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool SetPrinterPortWmi(string printerName, string portName, out string err)
        {
            err = "";
            try
            {
                using (var searcher = new System.Management.ManagementObjectSearcher(
                    "SELECT * FROM Win32_Printer"))
                {
                    foreach (System.Management.ManagementObject p in searcher.Get())
                    {
                        var name = p["Name"] as string;
                        if (name != printerName) continue;
                        p["PortName"] = portName;
                        p.Put();
                        return true;
                    }
                }
                err = "WMI 未找到打印机：" + printerName;
                return false;
            }
            catch (Exception ex)
            {
                err = "WMI 切换端口失败：" + ex.Message;
                return false;
            }
        }

        // 兜底路径：注册表直建端口（ACL 允许时才走得到），名字由调用方指定
        private static string CreatePortRegistry(string name, string templatePort, string ip, out string err)
        {
            err = "";
            using (var pl = Reg.OpenPortsKey(true))
            {
                if (pl == null)
                {
                    err = "无法打开标准 TCP/IP 端口列表（该键对管理员也是只读的，属正常限制）。";
                    return null;
                }

                RegistryKey src = null;
                if (!string.IsNullOrEmpty(templatePort)) src = pl.OpenSubKey(templatePort);
                using (src)
                using (var dst = pl.CreateSubKey(name))
                {
                    if (src != null)
                    {
                        foreach (var vn in src.GetValueNames())
                            dst.SetValue(vn, src.GetValue(vn), src.GetValueKind(vn));
                    }
                    dst.SetValue("HostName", ip, RegistryValueKind.String);
                    if (dst.GetValue("Protocol") == null) dst.SetValue("Protocol", 1, RegistryValueKind.DWord); // 1=RAW
                    if (dst.GetValue("PortNumber") == null) dst.SetValue("PortNumber", 9100, RegistryValueKind.DWord);
                }
                return name;
            }
        }
    }

    public static class Installer
    {
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool AddPrinterPackage(
            [MarshalAs(UnmanagedType.LPWStr)] string pkg,
            [In, Out] int[] requiredReboot);

        public static void InstallDriver(string path, out string msg)
        {
            msg = "";
            var ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            try
            {
                if (ext == ".exe")
                {
                    var psi = new ProcessStartInfo(path);
                    psi.UseShellExecute = true;
                    if (File.Exists(path)) psi.WorkingDirectory = Path.GetDirectoryName(path);
                    Process.Start(psi);
                    msg = "✓ 已启动安装程序：" + Path.GetFileName(path) + "。请在弹出的窗口中完成安装，然后点【刷新列表】。";
                }
                else if (ext == ".zip")
                {
                    int[] r = { 0 };
                    if (AddPrinterPackage(path, r))
                        msg = "✓ 驱动包已安装：" + Path.GetFileName(path);
                    else
                        msg = "⚠ 安装驱动包失败（错误码 " + Marshal.GetLastWin32Error() + "）。请确认文件为 v4 驱动包 .zip 且来源可信。";
                }
                else if (ext == ".inf")
                {
                    msg = "检测到 .inf：请通过 Windows【设置 → 打印机】→ 添加打印机 → 手动安装驱动 完成。";
                }
                else
                {
                    msg = "不支持的文件类型：" + ext;
                }
            }
            catch (Exception ex)
            {
                msg = "⚠ 启动失败：" + ex.Message;
            }
        }
    }

    public static class ServiceHelper
    {
        public static void SetStartupAutomatic()
        {
            using (var key = Reg.Open(@"SYSTEM\CurrentControlSet\Services\Spooler", true))
            {
                if (key != null) key.SetValue("Start", 2, RegistryValueKind.DWord);
            }
        }

        public static void RestartSpooler(out string msg)
        {
            msg = "";
            try
            {
                SetStartupAutomatic();   // 顺带确保启动类型为「自动」
                var sc = new ServiceController("Spooler");
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                }
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
            catch (Exception ex)
            {
                msg = "重启服务失败：" + ex.Message;
            }
        }
    }

    public static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // 诊断自测：PrinterIpTool.exe --check-update <输出文件>  → 执行一次检查更新并写出结果，不显示界面
            if (args != null && args.Length >= 2 && args[0] == "--check-update")
            {
                UpdateChecker.Result r = UpdateChecker.CheckLatest();
                try
                {
                    File.WriteAllText(args[1],
                        (r.Success ? "OK" : "FAIL") + "|" + r.Tag + "|" + r.DownloadUrl + "|" + r.ReleaseUrl + "|" + r.Error,
                        Encoding.UTF8);
                }
                catch { }
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
