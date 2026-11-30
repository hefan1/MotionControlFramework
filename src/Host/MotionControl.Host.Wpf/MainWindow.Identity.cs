using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Host.Wpf
{
    /// <summary>人员身份页面和应用内共享会话。</summary>
    public partial class MainWindow
    {
        /// <summary>独立于设备工程的本机身份服务。</summary>
        internal LocalIdentityService IdentityService { get; private set; }
        /// <summary>身份服务初始化错误，不能自动回退为已登录。</summary>
        private string _identityError;
        /// <summary>读卡器回车时使用的预选用途，页面重绘后保持选择。</summary>
        private bool _cardLogoutMode;
        /// <summary>界面使用的身份快照；读取账号库只在后台进行。</summary>
        private IdentitySession _identitySession;
        private IReadOnlyList<IdentityUser> _identityUsers = new IdentityUser[0];
        private IReadOnlyList<IdentityEvent> _identityEvents = new IdentityEvent[0];
        private bool _identityInitialized;
        private bool _identitySnapshotReady;
        private bool _identityBusy;
        private bool _identityUsersExpanded;
        private string _identityMessage = "";
        /// <summary>后台读取的账号保存警告；保存成功与后续清理失败分别呈现。</summary>
        private string _identityPersistenceWarning = "";
        private TextBlock _identityProgress;
        private int _identityRefreshVersion;

        /// <summary>初始化本机身份服务，账号损坏时保持未登录并提示。</summary>
        private void InitializeIdentity(bool startAsAdministrator)
        {
            try
            {
                IdentityService = new LocalIdentityService();
                if (startAsAdministrator) IdentityService.BeginLocalAdministratorSession();
                IdentityService.Changed += IdentityChanged;
                _identitySession = IdentityService.CurrentSession;
                _ = RefreshIdentitySnapshotAsync();
            }
            catch (Exception error) { _identityError = error.Message; }
            UpdateIdentityFooter();
        }

        /// <summary>会话变化后更新状态栏及当前身份页面。</summary>
        private void IdentityChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() => { _ = RefreshIdentitySnapshotAsync(); }));
        }

        /// <summary>在后台等待账号库并取得快照，避免文件操作或认证阻塞停止按钮。</summary>
        private async Task RefreshIdentitySnapshotAsync()
        {
            var service = IdentityService;
            if (service == null) return;
            int version = Interlocked.Increment(ref _identityRefreshVersion);
            try
            {
                var snapshot = await Task.Run(() => new { Initialized = service.IsInitialized,
                    Session = service.CurrentSession, Users = service.Users, Events = service.Events,
                    Warning = service.PersistenceWarning });
                if (version != _identityRefreshVersion) return;
                _identityInitialized = snapshot.Initialized;
                _identitySession = snapshot.Session;
                _identityUsers = snapshot.Users;
                _identityEvents = snapshot.Events;
                _identityPersistenceWarning = snapshot.Warning ?? "";
                _identitySnapshotReady = true;
                UpdateIdentityFooter();
                if (IsIdentityPage() && !_identityBusy) UpdatePageContent();
            }
            catch (Exception error)
            {
                if (version != _identityRefreshVersion) return;
                _identityError = error.Message;
                _identitySnapshotReady = false;
                if (IsIdentityPage() && !_identityBusy) UpdatePageContent();
            }
        }

        /// <summary>在原状态栏位置显示真实账号及角色。</summary>
        private void UpdateIdentityFooter()
        {
            var session = _identitySession;
            CurrentIdentityText.Text = session == null ? "未登录" : session.Name + " · " + RoleName(session.Role);
        }

        /// <summary>使用页面资源键识别三个身份页面。</summary>
        private bool IsIdentityPage()
        { return _currentPageResourceKey == "密码登录" || _currentPageResourceKey == "刷卡登录" || _currentPageResourceKey == "权限说明"; }

        /// <summary>将身份页面放入现有内容区域，不改变主窗口骨架。</summary>
        private bool TryShowIdentityPage()
        {
            if (!IsIdentityPage()) return false;
            var content = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            content.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/MotionControl.Framework.Wpf;component/Styles/PrototypeStyles.xaml", UriKind.Relative) });
            _identityProgress = new TextBlock { Text = _identityBusy ? "身份操作处理中，请稍候。" : IdentityNotice(),
                Margin = new Thickness(0, 0, 0, 8), Foreground = Brushes.SteelBlue, TextWrapping = TextWrapping.Wrap };
            content.Children.Add(_identityProgress);
            if (IdentityService == null) content.Children.Add(Card("身份服务不可用", new TextBlock { Text = _identityError ?? "未初始化", TextWrapping = TextWrapping.Wrap }));
            else if (!_identitySnapshotReady) content.Children.Add(Card("身份信息", new TextBlock { Text = _identityError ?? "正在读取身份信息，请稍候。" }));
            else if (_currentPageResourceKey == "密码登录") BuildPasswordPage(content);
            else if (_currentPageResourceKey == "刷卡登录") BuildCardPage(content);
            else BuildPermissionPage(content);
            ManualDebugContent.Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Color.FromRgb(243, 246, 250)), Padding = new Thickness(12) };
            ManualDebugContent.Visibility = Visibility.Visible;
            PagePlaceholder.Visibility = Visibility.Collapsed;
            PageDescription.Text = "人员身份与操作权限";
            return true;
        }

        /// <summary>创建与原型一致的白色分组卡片。</summary>
        private static Border Card(string title, UIElement body)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = (Brush)new BrushConverter().ConvertFromString("#24415F"), Margin = new Thickness(0, 0, 0, 16) });
            panel.Children.Add(body);
            return new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(211, 223, 236)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), VerticalAlignment = VerticalAlignment.Top, Child = panel };
        }

        /// <summary>向表单添加名称和输入控件。</summary>
        private static void Field(Panel panel, string label, UIElement input)
        {
            panel.Children.Add(new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 12, 0, 5), Foreground = new SolidColorBrush(Color.FromRgb(65, 91, 118)) });
            panel.Children.Add(input);
        }

        /// <summary>创建统一尺寸的输入框。</summary>
        private static TextBox CreateTextInput() { return new TextBox { MinHeight = 34, Padding = new Thickness(8, 5, 8, 5) }; }
        /// <summary>创建不展示明文的密码框。</summary>
        private static PasswordBox PasswordInput()
        {
            var surface = new FrameworkElementFactory(typeof(Border));
            surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            surface.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            surface.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            surface.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(FrameworkElement.MarginProperty, new Thickness(9, 6, 9, 6));
            surface.AppendChild(host);
            return new PasswordBox { MinHeight = 34, FontSize = 12, Background = Brushes.White,
                Foreground = new SolidColorBrush(Color.FromRgb(24, 54, 83)), BorderBrush = new SolidColorBrush(Color.FromRgb(199, 216, 235)),
                BorderThickness = new Thickness(1), Template = new ControlTemplate(typeof(PasswordBox)) { VisualTree = surface } };
        }
        /// <summary>创建可点击的身份操作按钮。</summary>
        private Button ActionButton(string title, Func<Action> prepare, bool primary = false, IdentityPermission? required = null)
        {
            var button = new Button { Content = title, Padding = new Thickness(13, 6, 13, 6), Margin = new Thickness(0, 12, 8, 0), MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Left };
            if (primary) { button.Background = new SolidColorBrush(Color.FromRgb(38, 117, 203)); button.BorderBrush = button.Background; button.Foreground = Brushes.White; }
            button.Click += async (sender, args) => await RunIdentityActionAsync(title, prepare, required);
            return button;
        }

        /// <summary>先在界面线程快照输入，再在后台执行身份操作，重复提交直接提示。</summary>
        private async Task RunIdentityActionAsync(string title, Func<Action> prepare, IdentityPermission? required = null)
        {
            if (_identityBusy) { if (_identityProgress != null) _identityProgress.Text = "身份操作处理中，请勿重复提交。"; return; }
            Action action;
            long? version = _identitySession?.Version;
            try
            {
                if (required.HasValue && !version.HasValue) throw new InvalidOperationException("请先登录。");
                action = prepare();
            }
            catch (Exception error) { MessageBox.Show(error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            _identityBusy = true;
            if (_identityProgress != null) _identityProgress.Text = "身份操作处理中，请稍候。";
            try
            {
                await Task.Run(() =>
                {
                    if (required.HasValue && !IdentityService.IsCurrent(version.Value, required.Value))
                        throw new InvalidOperationException("操作身份或权限已变化，请重新操作。");
                    action();
                });
                _identityMessage = title + "完成。";
                if (_identityProgress != null) _identityProgress.Text = _identityMessage;
            }
            catch (Exception error) { _identityMessage = IdentityFailure(title, error); if (_identityProgress != null) _identityProgress.Text = _identityMessage; }
            finally { _identityBusy = false; await RefreshIdentitySnapshotAsync(); }
        }

        /// <summary>将当前操作结果与持久化警告分别显示，避免把保存成功误报为失败。</summary>
        private string IdentityNotice()
        {
            if (string.IsNullOrWhiteSpace(_identityPersistenceWarning)) return _identityMessage;
            return string.IsNullOrWhiteSpace(_identityMessage) ? _identityPersistenceWarning
                : _identityMessage + Environment.NewLine + _identityPersistenceWarning;
        }

        /// <summary>保留原错误，并说明账号文件候选或备份的核查位置。</summary>
        private static string IdentityFailure(string title, Exception error)
        {
            string result = title + "失败：" + error.Message;
            var candidate = error.Data["IdentityTemporaryFile"] as string;
            var backup = error.Data["IdentityBackupFile"] as string;
            bool retained = error.Data["IdentityTemporaryRetained"] is bool exists && exists;
            var cleanup = error.Data["IdentityTemporaryCleanupError"] as Exception;
            if (!string.IsNullOrWhiteSpace(candidate) && retained)
                result += Environment.NewLine + "账号候选文件已保留，请核查：" + candidate;
            else if (!string.IsNullOrWhiteSpace(candidate) && cleanup != null)
                result += Environment.NewLine + "账号候选文件可能未清理，请核查：" + candidate;
            if (!string.IsNullOrWhiteSpace(backup))
                result += Environment.NewLine + "账号备份文件已保留，请核查：" + backup;
            if (cleanup != null)
                result += Environment.NewLine + "候选文件清理失败：" + cleanup.Message;
            return result;
        }
        /// <summary>返回角色的现场显示名称。</summary>
        private static string RoleName(IdentityRole role)
        { return role == IdentityRole.Administrator ? "管理员" : role == IdentityRole.Engineer ? "工程师" : "技术员"; }

        /// <summary>显示与浏览器一致的当前身份提示。</summary>
        private static Border IdentityStatus(string text)
        {
            return new Border { Background = new SolidColorBrush(Color.FromRgb(243, 247, 251)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(214, 227, 240)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 10, 12, 10),
                Child = new TextBlock { Text = text, Foreground = new SolidColorBrush(Color.FromRgb(54, 90, 122)), FontSize = 12 } };
        }

        /// <summary>显示登录、首次创建管理员、修改密码及账号管理。</summary>
        private void BuildPasswordPage(Panel root)
        {
            var columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            var login = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            var session = _identitySession;
            login.Children.Add(IdentityStatus("当前用户：" + (session == null ? "未登录" : session.Name + " · " + RoleName(session.Role))));
            var name = CreateTextInput(); var password = PasswordInput();
            if (!_identityInitialized)
            {
                if (session != null && session.IsLocalAdministrator)
                    login.Children.Add(new TextBlock { Text = "当前已具有管理员权限。仅在需要正式人员账号时创建下方账号。",
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) });
                var confirm = PasswordInput(); var recovery = PasswordInput(); var recoveryConfirm = PasswordInput();
                Field(login, "管理员用户名", name); Field(login, "管理员密码", password); Field(login, "确认管理员密码", confirm);
                Field(login, "恢复码", recovery); Field(login, "确认恢复码", recoveryConfirm);
                login.Children.Add(ActionButton("创建管理员", () => {
                    var n = name.Text; var p = password.Password; var c = confirm.Password; var r = recovery.Password; var rc = recoveryConfirm.Password;
                    if (p != c || r != rc) throw new InvalidOperationException("两次输入不一致。");
                    return () => IdentityService.Setup(n, p, r);
                }, true));
                if (session != null)
                    login.Children.Add(ActionButton("退出登录", () => { var v = _identitySession.Version; return () => IdentityService.Logout(v); }, required: IdentityPermission.View));
            }
            else
            {
                Field(login, "用户名", name); Field(login, "密码", password);
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                actions.Children.Add(ActionButton("登录", () => { var n = name.Text; var p = password.Password; return () => IdentityService.Login(n, p); }, true));
                if (session != null)
                    actions.Children.Add(ActionButton("退出登录", () => { var v = _identitySession.Version; return () => IdentityService.Logout(v); }, required: IdentityPermission.View));
                login.Children.Add(actions);
                var recoveryPanel = new StackPanel(); var recoverName = CreateTextInput(); var recovery = PasswordInput(); var newPassword = PasswordInput();
                Field(recoveryPanel, "用户名", recoverName); Field(recoveryPanel, "恢复码", recovery); Field(recoveryPanel, "新密码", newPassword);
                recoveryPanel.Children.Add(ActionButton("恢复密码", () => { var n = recoverName.Text; var r = recovery.Password; var p = newPassword.Password; return () => IdentityService.Recover(n, r, p); }));
                login.Children.Add(new Expander { Header = "忘记密码", Content = recoveryPanel, Margin = new Thickness(0, 12, 0, 0) });
            }
            var loginCard = Card("用户登录", login); loginCard.Margin = new Thickness(0, 0, 6, 12); Grid.SetColumn(loginCard, 0); columns.Children.Add(loginCard);
            var change = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
            if (session == null) change.Children.Add(new TextBlock { Text = "登录后可修改当前账号密码。" });
            else if (session.IsLocalAdministrator)
                change.Children.Add(new TextBlock { Text = "本机调试管理员没有密码。需要修改密码时，请登录正式账号。", TextWrapping = TextWrapping.Wrap });
            else
            {
                var old = PasswordInput(); var next = PasswordInput(); var confirm = PasswordInput();
                Field(change, "当前密码", old); Field(change, "新密码", next); Field(change, "确认新密码", confirm);
                change.Children.Add(ActionButton("确认修改密码", () => { var o = old.Password; var n = next.Password; var c = confirm.Password; var v = _identitySession.Version; if (n != c) throw new InvalidOperationException("两次输入的新密码不一致。"); return () => IdentityService.ChangePassword(o, n, v); }, true, IdentityPermission.View));
            }
            var changeCard = Card("密码修改", change); changeCard.Margin = new Thickness(6, 0, 0, 12); Grid.SetColumn(changeCard, 1); columns.Children.Add(changeCard);
            root.Children.Add(columns);
            if (session != null && _identityInitialized && IdentityService.CanRole(session.Role, IdentityPermission.ManageUsers)) BuildUserManagement(root);
        }

        /// <summary>管理员创建、禁用、改角色及绑定卡片。</summary>
        private void BuildUserManagement(Panel root)
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = "管理员维护个人账号与读卡绑定。", Margin = new Thickness(0, 0, 0, 12) });
            var table = new Grid { MinWidth = 850 };
            foreach (double width in new[] { 1.0, 1.4, 0.7, 0.8, 3.2 }) table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] headers = { "用户名", "角色", "状态", "卡", "操作" };
            for (int col = 0; col < headers.Length; col++)
            {
                var header = new Border { Background = new SolidColorBrush(Color.FromRgb(234, 241, 248)), Padding = new Thickness(9), Child = new TextBlock { Text = headers[col], FontSize = 12 } };
                Grid.SetColumn(header, col); table.Children.Add(header);
            }
            int row = 0;
            foreach (var user in _identityUsers)
            {
                row++; table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var nameCell = new TextBlock { Text = user.Name, Margin = new Thickness(9), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(nameCell, row); table.Children.Add(nameCell);
                var roleBox = CreateRoleSelector(user.Role);
                var roleCell = new StackPanel();
                roleCell.Children.Add(roleBox);
                roleCell.Children.Add(ActionButton("保存角色", () => { var r = (IdentityRole)((ComboBoxItem)roleBox.SelectedItem).Tag; var v = _identitySession.Version; return () => IdentityService.SetRole(user.Id, r, v); }, required: IdentityPermission.ManageUsers));
                Grid.SetRow(roleCell, row); Grid.SetColumn(roleCell, 1); table.Children.Add(roleCell);
                var state = new TextBlock { Text = user.Enabled ? "启用" : "停用", Margin = new Thickness(9) }; Grid.SetRow(state, row); Grid.SetColumn(state, 2); table.Children.Add(state);
                var cardState = new TextBlock { Text = user.HasCard ? "已绑定" : "未绑定", Margin = new Thickness(9) }; Grid.SetRow(cardState, row); Grid.SetColumn(cardState, 3); table.Children.Add(cardState);
                var operations = new StackPanel();
                var top = new WrapPanel();
                top.Children.Add(ActionButton(user.Enabled ? "停用" : "启用", () => { var v = _identitySession.Version; return () => IdentityService.SetEnabled(user.Id, !user.Enabled, v); }, required: IdentityPermission.ManageUsers));
                top.Children.Add(ActionButton("解绑卡", () => { var v = _identitySession.Version; return () => IdentityService.UnbindCard(user.Id, v); }, required: IdentityPermission.ManageUsers));
                operations.Children.Add(top);
                var cardInput = PasswordInput(); cardInput.Width = 140;
                var bind = new WrapPanel(); bind.Children.Add(cardInput);
                bind.Children.Add(ActionButton("绑定卡", () => { var c = cardInput.Password; var v = _identitySession.Version; return () => IdentityService.BindCard(user.Id, c, v); }, required: IdentityPermission.ManageUsers)); operations.Children.Add(bind);
                var resetInput = PasswordInput(); resetInput.Width = 140;
                var reset = new WrapPanel(); reset.Children.Add(resetInput);
                reset.Children.Add(ActionButton("重设密码", () => { var p = resetInput.Password; var v = _identitySession.Version; return () => IdentityService.ResetPassword(user.Id, p, v); }, required: IdentityPermission.ManageUsers)); operations.Children.Add(reset);
                Grid.SetRow(operations, row); Grid.SetColumn(operations, 4); table.Children.Add(operations);
            }
            body.Children.Add(new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            body.Children.Add(new TextBlock { Text = "新增账号", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 0) });
            var name = CreateTextInput(); var password = PasswordInput(); var role = CreateRoleSelector(IdentityRole.Technician);
            Field(body, "用户名", name); Field(body, "初始密码", password); Field(body, "角色", role);
            body.Children.Add(ActionButton("创建账号", () => { var n = name.Text; var p = password.Password; var r = (IdentityRole)((ComboBoxItem)role.SelectedItem).Tag; var v = _identitySession.Version; return () => IdentityService.CreateUser(n, p, r, v); }, true, IdentityPermission.ManageUsers));
            var expander = new Expander { Header = "账号管理", Content = Card("账号管理", body), Margin = new Thickness(0, 4, 0, 0), IsExpanded = _identityUsersExpanded };
            expander.Expanded += (sender, e) => _identityUsersExpanded = true;
            expander.Collapsed += (sender, e) => _identityUsersExpanded = false;
            root.Children.Add(expander);
        }

        /// <summary>创建中文角色选择器并设置已有角色。</summary>
        private static ComboBox CreateRoleSelector(IdentityRole selected)
        {
            var role = new ComboBox { MinHeight = 34 };
            foreach (var value in new[] { IdentityRole.Technician, IdentityRole.Engineer, IdentityRole.Administrator })
            {
                var item = new ComboBoxItem { Content = RoleName(value), Tag = value };
                role.Items.Add(item);
                if (value == selected) role.SelectedItem = item;
            }
            return role;
        }

        /// <summary>键盘型读卡器以回车提交，显示本机会话记录。</summary>
        private void BuildCardPage(Panel root)
        {
            var body = new StackPanel(); var card = PasswordInput();
            body.Children.Add(IdentityStatus("当前用户：" + (_identitySession == null ? "未登录" : _identitySession.Name + " · " + RoleName(_identitySession.Role))));
            var mode = new ComboBox { MinHeight = 34 };
            mode.Items.Add("登录"); mode.Items.Add("登出"); mode.SelectedIndex = _cardLogoutMode ? 1 : 0;
            mode.SelectionChanged += (sender, e) => { _cardLogoutMode = mode.SelectedIndex == 1; card.Focus(); };
            Field(body, "刷卡用途", mode);
            Field(body, "请刷卡", card);
            Func<bool, Action> prepare = logout =>
            {
                // 无论是否已登录，都先清除读卡输入，再判断本次登出会话。
                var c = card.Password;
                card.Clear();
                if (!logout) return () => IdentityService.CardLogin(c);
                var session = _identitySession;
                if (session == null) throw new InvalidOperationException("请先登录。");
                return () => IdentityService.CardLogout(c, session.Version);
            };
            card.KeyDown += async (sender, e) => { if (e.Key != Key.Enter) return; e.Handled = true; var logout = _cardLogoutMode; await RunIdentityActionAsync(logout ? "刷卡登出" : "刷卡登录", () => prepare(logout)); };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(ActionButton("刷卡登录", () => prepare(false), true));
            actions.Children.Add(ActionButton("刷卡登出", () => prepare(true)));
            body.Children.Add(actions); root.Children.Add(Card("刷卡登录", body));
            var events = _identityEvents.Where(entry => entry.Action.Contains("登录") || entry.Action.Contains("登出") || entry.Action == "切换退出").Select(entry => new { entry.Time, entry.Name, entry.Action, Result = entry.Success ? "成功" : "失败" }).ToList();
            var rows = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, MinHeight = 180, BorderThickness = new Thickness(0), ItemsSource = events };
            rows.Columns.Add(new DataGridTextColumn { Header = "时间", Binding = new System.Windows.Data.Binding("Time") });
            rows.Columns.Add(new DataGridTextColumn { Header = "用户", Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            rows.Columns.Add(new DataGridTextColumn { Header = "操作", Binding = new System.Windows.Data.Binding("Action"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            rows.Columns.Add(new DataGridTextColumn { Header = "结果", Binding = new System.Windows.Data.Binding("Result"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            var records = new Grid(); records.Children.Add(rows);
            if (events.Count == 0) records.Children.Add(new TextBlock { Text = "暂无登录记录", Margin = new Thickness(9, 48, 0, 0), VerticalAlignment = VerticalAlignment.Top, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)), IsHitTestVisible = false });
            root.Children.Add(Card("登录／登出记录", records));
        }

        /// <summary>从身份服务的同一权限规则生成只读权限表。</summary>
        private void BuildPermissionPage(Panel root)
        {
            var table = new Grid();
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            for (int i = 0; i < 3; i++) table.ColumnDefinitions.Add(new ColumnDefinition());
            string[] labels = { "功能", "技术员", "工程师", "管理员", "查看设备、轴、IO 与报警", "启动和复位", "受控手动调试", "流程单步", "示教位置保存", "设备映射、联锁与任务配置", "账号、角色和读卡管理", "停止" };
            var permissions = new[] { IdentityPermission.View, IdentityPermission.Run, IdentityPermission.Manual, IdentityPermission.FlowDebug, IdentityPermission.Teach, IdentityPermission.Configure, IdentityPermission.ManageUsers, IdentityPermission.Stop };
            var roles = new[] { IdentityRole.Technician, IdentityRole.Engineer, IdentityRole.Administrator };
            for (int row = 0; row <= permissions.Length; row++)
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int col = 0; col < 4; col++)
                {
                    string text = row == 0 ? labels[col] : col == 0 ? labels[row + 3] : IdentityService.CanRole(roles[col - 1], permissions[row - 1]) ? "✓" : "—";
                    var cell = new TextBlock { Text = text, FontSize = 12,
                        FontWeight = row > 0 && col > 0 && text == "✓" ? FontWeights.Bold : FontWeights.Normal,
                        Foreground = row > 0 && col > 0 && text == "✓"
                            ? new SolidColorBrush(Color.FromRgb(37, 131, 90)) : new SolidColorBrush(Color.FromRgb(81, 107, 133)) };
                    var surface = new Border { Background = row == 0 ? new SolidColorBrush(Color.FromRgb(234, 241, 248)) : Brushes.White,
                        BorderBrush = new SolidColorBrush(Color.FromRgb(225, 234, 243)), BorderThickness = new Thickness(0, 0, 0, 1),
                        Padding = new Thickness(9), Child = cell };
                    Grid.SetRow(surface, row); Grid.SetColumn(surface, col); table.Children.Add(surface);
                }
            }
            var body = new StackPanel(); body.Children.Add(table);
            body.Children.Add(new TextBlock { Text = "执行设备动作仍需满足当前状态、有效反馈及安全联锁。急停由设备独立安全回路执行，不受账号权限控制。",
                Margin = new Thickness(0, 12, 0, 0), FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)), TextWrapping = TextWrapping.Wrap });
            root.Children.Add(Card("角色权限说明", body));
        }
    }
}
