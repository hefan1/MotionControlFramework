using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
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
        private bool _identityCreateUserExpanded;
        private string _identitySelectedLoginName;
        private string _identityManagedUserId;
        private bool _identityMessageIsError;
        private string _identityMessage = "";
        /// <summary>后台读取的账号保存警告；保存成功与后续清理失败分别呈现。</summary>
        private string _identityPersistenceWarning = "";
        private TextBlock _identityProgress;
        private Border _identityProgressPanel;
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
            _identityProgress = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            _identityProgressPanel = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12), Child = _identityProgress };
            ShowIdentityProgress(_identityBusy ? "身份操作处理中，请稍候。" : IdentityNotice(),
                _identityMessageIsError || !string.IsNullOrWhiteSpace(_identityPersistenceWarning));
            content.Children.Add(_identityProgressPanel);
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
            if (_identityBusy) { ShowIdentityProgress("身份操作处理中，请勿重复提交。", false); return; }
            Action action;
            long? version = _identitySession?.Version;
            try
            {
                if (required.HasValue && !version.HasValue) throw new InvalidOperationException("请先登录。");
                action = prepare();
            }
            catch (Exception error)
            {
                _identityMessage = IdentityFailure(title, error);
                _identityMessageIsError = true;
                ShowIdentityProgress(_identityMessage, true);
                return;
            }
            _identityBusy = true;
            ShowIdentityProgress("身份操作处理中，请稍候。", false);
            try
            {
                await Task.Run(() =>
                {
                    if (required.HasValue && !IdentityService.IsCurrent(version.Value, required.Value))
                        throw new InvalidOperationException("操作身份或权限已变化，请重新操作。");
                    action();
                });
                _identityMessage = title + "完成。";
                _identityMessageIsError = false;
                ShowIdentityProgress(_identityMessage, false);
            }
            catch (Exception error)
            {
                _identityMessage = IdentityFailure(title, error);
                _identityMessageIsError = true;
                ShowIdentityProgress(_identityMessage, true);
            }
            finally { _identityBusy = false; await RefreshIdentitySnapshotAsync(); }
        }

        /// <summary>在页面顶部显示身份操作的成功、失败和处理中反馈。</summary>
        private void ShowIdentityProgress(string message, bool error)
        {
            if (_identityProgress == null || _identityProgressPanel == null) return;
            _identityProgress.Text = message ?? "";
            _identityProgressPanel.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
            _identityProgressPanel.Background = new SolidColorBrush(error ? Color.FromRgb(255, 245, 243) : Color.FromRgb(243, 247, 251));
            _identityProgressPanel.BorderBrush = new SolidColorBrush(error ? Color.FromRgb(225, 180, 173) : Color.FromRgb(214, 227, 240));
            _identityProgress.Foreground = new SolidColorBrush(error ? Color.FromRgb(168, 63, 52) : Color.FromRgb(54, 90, 122));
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
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            var login = new StackPanel();
            var session = _identitySession;
            login.Children.Add(IdentityStatus("当前用户：" + (session == null ? "未登录" : session.Name + " · " + RoleName(session.Role))));
            if (!_identityInitialized)
            {
                var name = CreateTextInput(); var password = PasswordInput();
                if (session != null && session.IsLocalAdministrator)
                    login.Children.Add(new TextBlock { Text = "当前已具有管理员权限。仅在需要正式人员账号时创建下方账号。",
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) });
                var setupConfirm = PasswordInput(); var recovery = PasswordInput(); var recoveryConfirm = PasswordInput();
                Field(login, "管理员用户名", name); Field(login, "管理员密码", password); Field(login, "确认管理员密码", setupConfirm);
                Field(login, "恢复码", recovery); Field(login, "确认恢复码", recoveryConfirm);
                login.Children.Add(ActionButton("创建管理员", () => {
                    var n = name.Text; var p = password.Password; var c = setupConfirm.Password; var r = recovery.Password; var rc = recoveryConfirm.Password;
                    if (p != c || r != rc) throw new InvalidOperationException("两次输入不一致。");
                    return () => IdentityService.Setup(n, p, r);
                }, true));
                if (session != null)
                    login.Children.Add(ActionButton("退出登录", () => { var v = _identitySession.Version; return () => IdentityService.Logout(v); }, required: IdentityPermission.View));
            }
            else
            {
                var accounts = _identityUsers.Where(user => user.Enabled).ToList();
                var name = new ComboBox { MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var account in accounts)
                    name.Items.Add(new ComboBoxItem { Content = account.Name, Tag = account.Name });
                var selectedName = _identitySelectedLoginName;
                if (!accounts.Any(user => user.Name == selectedName))
                    selectedName = accounts.Any(user => user.Name == session?.Name) ? session.Name : accounts.FirstOrDefault()?.Name;
                for (int index = 0; index < name.Items.Count; index++)
                    if ((string)((ComboBoxItem)name.Items[index]).Tag == selectedName) { name.SelectedIndex = index; break; }
                name.SelectionChanged += (sender, args) =>
                    _identitySelectedLoginName = (name.SelectedItem as ComboBoxItem)?.Tag as string;
                var password = PasswordInput();
                Field(login, "用户名", name); Field(login, "密码", password);
                if (accounts.Count == 0)
                    login.Children.Add(new TextBlock { Text = "没有可用账号，请由管理员核查账号库。", TextWrapping = TextWrapping.Wrap });
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var loginButton = ActionButton("登录", () => {
                    var n = (name.SelectedItem as ComboBoxItem)?.Tag as string;
                    if (string.IsNullOrWhiteSpace(n)) throw new InvalidOperationException("请选择用户名。");
                    var p = password.Password;
                    if (string.IsNullOrEmpty(p)) throw new InvalidOperationException("请输入密码。");
                    return () => IdentityService.Login(n, p);
                }, true);
                loginButton.MinWidth = 96;
                actions.Children.Add(loginButton);
                var logoutButton = ActionButton("退出登录", () => {
                    var current = _identitySession;
                    if (current == null) throw new InvalidOperationException("当前未登录。");
                    return () => IdentityService.Logout(current.Version);
                });
                logoutButton.MinWidth = 96;
                actions.Children.Add(logoutButton);
                login.Children.Add(actions);
            }
            var loginCard = Card("用户权限", login); Grid.SetColumn(loginCard, 0); columns.Children.Add(loginCard);
            var change = new StackPanel();
            change.Children.Add(IdentityStatus("修改账号：" + (session == null ? "未登录" : session.Name + " · " + RoleName(session.Role))));
            if (session == null)
                change.Children.Add(new TextBlock { Text = "请先登录需要修改密码的账号。", FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)), Margin = new Thickness(0, 0, 0, 4) });
            else if (session.IsLocalAdministrator)
                change.Children.Add(new TextBlock { Text = "本机调试管理员没有密码。需要修改密码时，请登录正式账号。",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)), Margin = new Thickness(0, 0, 0, 4) });
            var old = PasswordInput(); var next = PasswordInput(); var confirm = PasswordInput();
            Field(change, "当前密码", old); Field(change, "新密码", next); Field(change, "确认新密码", confirm);
            change.Children.Add(ActionButton("确认修改", () => {
                var current = _identitySession;
                if (current == null) throw new InvalidOperationException("请先登录需要修改密码的账号。");
                if (current.IsLocalAdministrator) throw new InvalidOperationException("本机调试管理员没有密码，请先登录正式账号。");
                var o = old.Password; var n = next.Password; var c = confirm.Password;
                if (string.IsNullOrEmpty(o) || string.IsNullOrEmpty(n) || string.IsNullOrEmpty(c))
                    throw new InvalidOperationException("请填写当前密码、新密码和确认新密码。");
                if (n != c) throw new InvalidOperationException("两次输入的新密码不一致。");
                return () => IdentityService.ChangePassword(o, n, current.Version);
            }, true, IdentityPermission.View));
            var changeCard = Card("密码修改", change); Grid.SetColumn(changeCard, 2); columns.Children.Add(changeCard);
            bool stacked = false;
            columns.SizeChanged += (sender, args) =>
            {
                bool shouldStack = args.NewSize.Width < 900;
                if (shouldStack == stacked) return;
                stacked = shouldStack;
                columns.RowDefinitions.Clear(); columns.ColumnDefinitions.Clear();
                if (stacked)
                {
                    columns.ColumnDefinitions.Add(new ColumnDefinition());
                    columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    Grid.SetRow(changeCard, 1); Grid.SetColumn(changeCard, 0);
                }
                else
                {
                    columns.ColumnDefinitions.Add(new ColumnDefinition());
                    columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                    columns.ColumnDefinitions.Add(new ColumnDefinition());
                    Grid.SetRow(changeCard, 0); Grid.SetColumn(changeCard, 2);
                }
            };
            root.Children.Add(columns);
            if (_identityInitialized && session == null)
            {
                var recoveryPanel = new StackPanel(); var recoverName = CreateTextInput(); var recovery = PasswordInput(); var newPassword = PasswordInput();
                Field(recoveryPanel, "用户名", recoverName); Field(recoveryPanel, "恢复码", recovery); Field(recoveryPanel, "新密码", newPassword);
                recoveryPanel.Children.Add(ActionButton("恢复密码", () => { var n = recoverName.Text; var r = recovery.Password; var p = newPassword.Password; return () => IdentityService.Recover(n, r, p); }));
                root.Children.Add(new Expander { Header = "忘记密码", Content = Card("密码恢复", recoveryPanel), Margin = new Thickness(0, 0, 0, 12) });
            }
            if (session != null && _identityInitialized && IdentityService.CanRole(session.Role, IdentityPermission.ManageUsers)) BuildUserManagement(root);
        }

        /// <summary>管理员先选择账号，再维护角色、状态、卡片和密码。</summary>
        private void BuildUserManagement(Panel root)
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = "选择账号进行管理，或新增个人账号。", FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)) });
            var table = new StackPanel { MinWidth = 650 };
            string[] headers = { "用户名", "角色", "状态", "卡", "操作" };
            var header = new Grid { Background = new SolidColorBrush(Color.FromRgb(234, 241, 248)) };
            foreach (double width in new[] { 1.6, 1.0, 0.8, 0.8, 0.9 })
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            for (int column = 0; column < headers.Length; column++)
            {
                var label = new TextBlock { Text = headers[column], FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(81, 107, 133)), Margin = new Thickness(9) };
                Grid.SetColumn(label, column); header.Children.Add(label);
            }
            table.Children.Add(header);
            foreach (var user in _identityUsers)
            {
                var selected = user.Id == _identityManagedUserId;
                var row = new Grid { Background = new SolidColorBrush(selected ? Color.FromRgb(231, 242, 255) : Colors.White) };
                foreach (double width in new[] { 1.6, 1.0, 0.8, 0.8, 0.9 })
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
                string[] values = { user.Name, RoleName(user.Role), user.Enabled ? "启用" : "停用", user.HasCard ? "已绑定" : "未绑定" };
                for (int column = 0; column < values.Length; column++)
                {
                    var value = new TextBlock { Text = values[column], Margin = new Thickness(9), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(value, column); row.Children.Add(value);
                }
                var select = new Button { Content = selected ? "已选择" : "管理", MinHeight = 29, Padding = new Thickness(10, 3, 10, 3),
                    Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left };
                select.Click += (sender, args) => { _identityManagedUserId = user.Id; _identityUsersExpanded = true; UpdatePageContent(); };
                Grid.SetColumn(select, 4); row.Children.Add(select);
                table.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(225, 234, 243)),
                    BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
            }
            body.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(220, 230, 240)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 12, 0, 0),
                Child = new ScrollViewer { Content = table, MaxHeight = 300, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
            var selectedUser = _identityUsers.FirstOrDefault(user => user.Id == _identityManagedUserId);
            if (selectedUser == null)
                body.Children.Add(new TextBlock { Text = "选择一个账号，查看角色、刷卡和密码操作。", Margin = new Thickness(0, 12, 0, 0),
                    Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)), FontSize = 12 });
            else
            {
                var detail = new StackPanel();
                detail.Children.Add(new TextBlock { Text = "管理账号：" + selectedUser.Name, FontWeight = FontWeights.SemiBold, FontSize = 13 });
                detail.Children.Add(new TextBlock { Text = RoleName(selectedUser.Role) + " · " + (selectedUser.Enabled ? "已启用" : "已停用") +
                    " · " + (selectedUser.HasCard ? "卡已绑定" : "卡未绑定"), Margin = new Thickness(0, 4, 0, 0), FontSize = 12 });
                detail.Children.Add(new TextBlock { Text = "切换账号不会保存尚未提交的内容。", Margin = new Thickness(0, 4, 0, 12),
                    Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)), FontSize = 12 });
                var actions = new Grid();
                for (int column = 0; column < 3; column++) actions.ColumnDefinitions.Add(new ColumnDefinition());
                var rolePanel = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                rolePanel.Children.Add(new TextBlock { Text = "角色与状态", FontWeight = FontWeights.SemiBold });
                var roleBox = CreateRoleSelector(selectedUser.Role);
                Field(rolePanel, "角色", roleBox);
                rolePanel.Children.Add(ActionButton("保存角色", () => { var r = (IdentityRole)((ComboBoxItem)roleBox.SelectedItem).Tag; var v = _identitySession.Version; return () => IdentityService.SetRole(selectedUser.Id, r, v); }, required: IdentityPermission.ManageUsers));
                rolePanel.Children.Add(ActionButton(selectedUser.Enabled ? "停用账号" : "启用账号", () => { var v = _identitySession.Version; return () => IdentityService.SetEnabled(selectedUser.Id, !selectedUser.Enabled, v); }, required: IdentityPermission.ManageUsers));
                actions.Children.Add(rolePanel);
                var card = new StackPanel { Margin = new Thickness(5, 0, 5, 0) };
                card.Children.Add(new TextBlock { Text = "刷卡", FontWeight = FontWeights.SemiBold });
                var cardInput = PasswordInput();
                Field(card, "刷入卡号", cardInput);
                card.Children.Add(ActionButton(selectedUser.HasCard ? "更换卡" : "绑定卡", () => { var c = cardInput.Password; var v = _identitySession.Version; return () => IdentityService.BindCard(selectedUser.Id, c, v); }, required: IdentityPermission.ManageUsers));
                if (selectedUser.HasCard)
                    card.Children.Add(ActionButton("解绑卡", () => { var v = _identitySession.Version; return () => IdentityService.UnbindCard(selectedUser.Id, v); }, required: IdentityPermission.ManageUsers));
                Grid.SetColumn(card, 1); actions.Children.Add(card);
                var resetPasswordPanel = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
                resetPasswordPanel.Children.Add(new TextBlock { Text = "重设密码", FontWeight = FontWeights.SemiBold });
                var resetInput = PasswordInput();
                Field(resetPasswordPanel, "账号新密码", resetInput);
                resetPasswordPanel.Children.Add(ActionButton("重设密码", () => { var p = resetInput.Password; var v = _identitySession.Version; return () => IdentityService.ResetPassword(selectedUser.Id, p, v); }, required: IdentityPermission.ManageUsers));
                Grid.SetColumn(resetPasswordPanel, 2); actions.Children.Add(resetPasswordPanel);
                detail.Children.Add(actions);
                body.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(248, 251, 254)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(214, 227, 240)), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(14), Margin = new Thickness(0, 12, 0, 0), Child = detail });
            }
            var createBody = new StackPanel();
            var name = CreateTextInput(); var password = PasswordInput(); var role = CreateRoleSelector(IdentityRole.Technician);
            Field(createBody, "用户名", name); Field(createBody, "初始密码", password); Field(createBody, "角色", role);
            createBody.Children.Add(ActionButton("创建账号", () => { var n = name.Text; var p = password.Password; var r = (IdentityRole)((ComboBoxItem)role.SelectedItem).Tag; var v = _identitySession.Version; return () => IdentityService.CreateUser(n, p, r, v); }, true, IdentityPermission.ManageUsers));
            var create = new Expander { Header = "＋ 新增账号", Content = createBody, Margin = new Thickness(0, 12, 0, 0),
                IsExpanded = _identityCreateUserExpanded };
            create.Expanded += (sender, args) => _identityCreateUserExpanded = true;
            create.Collapsed += (sender, args) => _identityCreateUserExpanded = false;
            body.Children.Add(create);
            var expander = new Expander { Header = "账号管理", Content = new Border { Padding = new Thickness(8), Child = body },
                Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(211, 223, 236)),
                BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 12), IsExpanded = _identityUsersExpanded };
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
            AutomationProperties.SetName(mode, "刷卡用途");
            AutomationProperties.SetName(card, "请刷卡");
            Field(body, "刷卡用途", mode);
            var cardInput = new Grid();
            cardInput.Children.Add(card);
            var placeholder = new TextBlock { Text = "请在此处刷卡", Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(101, 119, 139)) };
            cardInput.Children.Add(placeholder);
            card.PasswordChanged += (sender, e) =>
                placeholder.Visibility = string.IsNullOrEmpty(card.Password) ? Visibility.Visible : Visibility.Collapsed;
            Field(body, "请刷卡", cardInput);
            Func<bool, Action> prepare = logout =>
            {
                // 无论是否已登录，都先清除读卡输入，再判断本次登出会话。
                var c = card.Password;
                card.Clear();
                if (string.IsNullOrWhiteSpace(c)) throw new InvalidOperationException("请先刷卡。");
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
            var loginActions = new HashSet<string>(StringComparer.Ordinal)
                { "密码登录", "刷卡登录", "切换退出", "登出", "退出登录", "刷卡登出" };
            var events = _identityEvents.Where(entry => loginActions.Contains(entry.Action))
                .Select(entry => new { Time = entry.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                    Name = string.IsNullOrWhiteSpace(entry.Name) ? "—" : entry.Name,
                    Action = entry.Action == "登出" ? "退出登录" : entry.Action,
                    Result = entry.Success ? "成功" : "失败" }).ToList();
            var rows = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, MinHeight = 180, MaxHeight = 430,
                BorderThickness = new Thickness(0), ItemsSource = events };
            ScrollViewer.SetVerticalScrollBarVisibility(rows, ScrollBarVisibility.Auto);
            rows.Columns.Add(new DataGridTextColumn { Header = "时间", Binding = new System.Windows.Data.Binding("Time"), Width = new DataGridLength(190) });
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
