using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Host.Wpf
{
    public partial class MainWindow
    {
        private List<PagePermissionEntry> _pagePermissionDraft;
        private long? _pagePermissionDraftRevision;
        private long? _pagePermissionDraftSessionVersion;

        /// <summary>展示页面权限快照；修改只生成草稿，保存交给身份服务校验。</summary>
        private void BuildPermissionPage(Panel root)
        {
            var body = new StackPanel();
            if (!_identityInitialized)
                body.Children.Add(PermissionHint("尚未建立正式账号库，当前显示默认页面权限；建立账号库后才能保存修改。",
                    new Thickness(0, 0, 0, 10)));

            bool editable = _identityInitialized && _identitySession != null
                && IdentityService.CanRole(_identitySession.Role, IdentityPermission.ManageUsers);
            if (_pagePermissionDraft != null && (!editable
                || _pagePermissionDraftSessionVersion != _identitySession.Version))
                ResetPagePermissionDraft();

            body.Children.Add(PermissionHint("勾选允许该角色操作页面；未勾选可只读查看。页面授权不能扩大角色原有的操作权限。登录、本人密码修改、停止和权限管理按各自规则处理。"));
            var entries = (_pagePermissionDraft ?? _pagePermissions).ToDictionary(item => item.PageId, StringComparer.Ordinal);
            var table = new Grid { MinWidth = 650 };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            for (int column = 0; column < 3; column++)
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string[] headers = { "页面名称", "技术员", "工程师", "管理员" };
            var definitions = IdentityService.PagePermissionDefinitions;
            for (int row = 0; row <= definitions.Count; row++)
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (row == 0)
                {
                    for (int column = 0; column < headers.Length; column++)
                        AddPermissionCell(table, row, column, new TextBlock { Text = headers[column],
                            FontSize = 12, FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(Color.FromRgb(65, 91, 118)),
                            HorizontalAlignment = column == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center }, true);
                    continue;
                }

                var definition = definitions[row - 1];
                if (!entries.TryGetValue(definition.Id, out var entry))
                {
                    body.Children.Add(PermissionHint("页面权限数据不完整，请重新读取身份信息。"));
                    root.Children.Add(Card("页面权限", body));
                    return;
                }
                AddPermissionCell(table, row, 0, new TextBlock { Text = definition.Name,
                    FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(38, 56, 77)),
                    VerticalAlignment = VerticalAlignment.Center }, false);
                for (int column = 1; column < 4; column++)
                {
                    var role = (IdentityRole)(column - 1);
                    bool allowed = RolePagePermission(entry, role);
                    var check = new CheckBox { IsChecked = allowed, IsEnabled = editable && !definition.Locked,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = definition.Locked ? "登录和权限管理入口不可修改。" : editable ? null : "仅管理员可修改页面权限。" };
                    AutomationProperties.SetName(check, definition.Name + " " + headers[column]);
                    string pageId = definition.Id;
                    IdentityRole selectedRole = role;
                    check.Checked += (sender, args) => SetPagePermissionDraft(pageId, selectedRole, true);
                    check.Unchecked += (sender, args) => SetPagePermissionDraft(pageId, selectedRole, false);
                    AddPermissionCell(table, row, column, check, false);
                }
            }

            body.Children.Add(new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 12, 0, 0) });
            if (editable)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                actions.Children.Add(ActionButton("保存权限", PreparePagePermissionSave, true,
                    IdentityPermission.ManageUsers, ResetPagePermissionDraft));
                var cancel = new Button { Content = "取消修改", Padding = new Thickness(13, 6, 13, 6),
                    Margin = new Thickness(0, 12, 8, 0), MinHeight = 34 };
                cancel.Click += (sender, args) =>
                {
                    ResetPagePermissionDraft();
                    _identityMessage = "已取消未保存的权限修改。";
                    _identityMessageIsError = false;
                    UpdatePageContent();
                };
                actions.Children.Add(cancel);
                body.Children.Add(actions);
            }
            body.Children.Add(PermissionHint("实际动作仍需满足设备状态、反馈与联锁条件。", new Thickness(0, 12, 0, 0)));
            root.Children.Add(Card("页面权限", body));
        }

        private static TextBlock PermissionHint(string message, Thickness? margin = null)
        {
            return new TextBlock { Text = message, Margin = margin ?? new Thickness(0), FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(106, 128, 150)), TextWrapping = TextWrapping.Wrap };
        }

        private static void AddPermissionCell(Grid table, int row, int column, UIElement content, bool header)
        {
            var cell = new Border { Child = content, Padding = new Thickness(9),
                Background = header ? new SolidColorBrush(Color.FromRgb(234, 241, 248)) : Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(225, 234, 243)),
                BorderThickness = new Thickness(0, 0, 0, 1) };
            Grid.SetRow(cell, row); Grid.SetColumn(cell, column); table.Children.Add(cell);
        }

        private static bool RolePagePermission(PagePermissionEntry entry, IdentityRole role)
        {
            return role == IdentityRole.Technician ? entry.Technician
                : role == IdentityRole.Engineer ? entry.Engineer : entry.Administrator;
        }

        private void SetPagePermissionDraft(string pageId, IdentityRole role, bool value)
        {
            if (_identitySession == null || !IdentityService.CanRole(_identitySession.Role, IdentityPermission.ManageUsers)) return;
            if (_pagePermissionDraft == null)
            {
                _pagePermissionDraft = _pagePermissions.Select(CopyPagePermission).ToList();
                _pagePermissionDraftRevision = _pagePermissionRevision;
                _pagePermissionDraftSessionVersion = _identitySession.Version;
            }
            var entry = _pagePermissionDraft.FirstOrDefault(item => item.PageId == pageId);
            if (entry == null) return;
            if (role == IdentityRole.Technician) entry.Technician = value;
            else if (role == IdentityRole.Engineer) entry.Engineer = value;
            else entry.Administrator = value;
        }

        private Action PreparePagePermissionSave()
        {
            var session = _identitySession;
            if (session == null) throw new InvalidOperationException("请先登录管理员账号。");
            if (_pagePermissionDraft != null && _pagePermissionDraftSessionVersion != session.Version)
                throw new InvalidOperationException("管理员会话已变化，请重新核对页面权限。");
            var matrix = (_pagePermissionDraft ?? _pagePermissions).Select(CopyPagePermission).ToList();
            long revision = _pagePermissionDraftRevision ?? _pagePermissionRevision;
            return () => IdentityService.SavePagePermissions(matrix, revision, session.Version);
        }

        private static PagePermissionEntry CopyPagePermission(PagePermissionEntry entry)
        {
            return new PagePermissionEntry { PageId = entry.PageId, Technician = entry.Technician,
                Engineer = entry.Engineer, Administrator = entry.Administrator };
        }

        private void ResetPagePermissionDraft()
        {
            _pagePermissionDraft = null;
            _pagePermissionDraftRevision = null;
            _pagePermissionDraftSessionVersion = null;
        }
    }
}
