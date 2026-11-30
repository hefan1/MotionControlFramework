using System;
using System.Collections.Generic;
using System.Linq;

namespace MotionControl.Framework.Runtime.Identity
{
    /// <summary>一个可配置页面的稳定标识、名称及是否固定。</summary>
    public sealed class PagePermissionDefinition
    {
        internal PagePermissionDefinition(string id, string name, IdentityPermission basePermission, bool locked = false)
        { Id = id; Name = name; BasePermission = basePermission; Locked = locked; }

        public string Id { get; }
        public string Name { get; }
        public IdentityPermission BasePermission { get; }
        public bool Locked { get; }
    }

    /// <summary>页面允许各角色操作的快照；未授权的角色仍可只读查看页面。</summary>
    public sealed class PagePermissionEntry
    {
        public string PageId { get; set; }
        public bool Technician { get; set; }
        public bool Engineer { get; set; }
        public bool Administrator { get; set; }
    }

    public sealed partial class LocalIdentityService
    {
        private sealed class PagePermissionGrant
        {
            public bool Technician { get; set; }
            public bool Engineer { get; set; }
            public bool Administrator { get; set; }
        }

        /// <summary>提交后的内存授权快照；与会话版本一起受 sessionGate 保护。</summary>
        private Dictionary<string, PagePermissionGrant> publishedPagePermissions;

        // 标识与浏览器原型的页面入口一致；页面名称仅供界面显示，不参与授权。
        private static readonly IReadOnlyList<PagePermissionDefinition> pagePermissionDefinitions = Array.AsReadOnly(new[]
        {
            new PagePermissionDefinition("station", "运行工作台", IdentityPermission.Run),
            new PagePermissionDefinition("preparation", "设备准备", IdentityPermission.Run),
            new PagePermissionDefinition("stationActions", "工位操作", IdentityPermission.Run),
            new PagePermissionDefinition("axisMonitor", "轴监控", IdentityPermission.View),
            new PagePermissionDefinition("io", "IO监控", IdentityPermission.Manual),
            new PagePermissionDefinition("alarms", "当前报警", IdentityPermission.View),
            new PagePermissionDefinition("axis", "轴手动", IdentityPermission.Manual),
            new PagePermissionDefinition("flowDebug", "流程调试", IdentityPermission.FlowDebug),
            new PagePermissionDefinition("moduleDebug", "模组调试", IdentityPermission.FlowDebug),
            new PagePermissionDefinition("axisMapping", "轴映射配置", IdentityPermission.Configure),
            new PagePermissionDefinition("ioMapping", "IO映射", IdentityPermission.Configure),
            new PagePermissionDefinition("interlocks", "安全联锁", IdentityPermission.Configure),
            new PagePermissionDefinition("communication", "通讯配置", IdentityPermission.Configure),
            new PagePermissionDefinition("taskStations", "工位配置", IdentityPermission.Configure),
            new PagePermissionDefinition("taskOperations", "工位操作配置", IdentityPermission.Configure),
            new PagePermissionDefinition("taskLibrary", "任务库", IdentityPermission.Configure),
            new PagePermissionDefinition("taskPreparations", "设备准备配置", IdentityPermission.Configure),
            new PagePermissionDefinition("taskResources", "变量与共享资源 · 共享资源", IdentityPermission.Configure),
            new PagePermissionDefinition("variables", "变量与共享资源 · 设备变量", IdentityPermission.Configure),
            new PagePermissionDefinition("alarmCatalog", "报警库", IdentityPermission.Configure),
            new PagePermissionDefinition("project", "设备工程", IdentityPermission.Configure),
            new PagePermissionDefinition("log", "运行日志", IdentityPermission.View),
            new PagePermissionDefinition("passwordLogin", "密码登录", IdentityPermission.View, true),
            new PagePermissionDefinition("cardLogin", "刷卡登录", IdentityPermission.View, true),
            new PagePermissionDefinition("permissions", "权限说明", IdentityPermission.ManageUsers, true)
        });

        public IReadOnlyList<PagePermissionDefinition> PagePermissionDefinitions => pagePermissionDefinitions;

        public long PagePermissionRevision { get { lock (gate) return store.PagePermissionRevision; } }

        /// <summary>读取完整页面矩阵。旧账号文件尚无矩阵时使用角色默认值。</summary>
        public IReadOnlyList<PagePermissionEntry> GetPagePermissions()
        {
            lock (gate) return pagePermissionDefinitions.Select(definition => ResolvePagePermission(store, definition)).ToList().AsReadOnly();
        }

        public bool CanPageRole(IdentityRole role, string pageId)
        {
            if (!Enum.IsDefined(typeof(IdentityRole), role)) return false;
            lock (sessionGate) return PageGranted(role, pageId);
        }

        public bool CanPage(string pageId)
        {
            lock (sessionGate) return session != null && PageGranted(session.Role, pageId);
        }

        /// <summary>动作权限与页面权限在同一会话版本下核对。</summary>
        public bool IsCurrent(long expectedVersion, IdentityPermission permission, string pageId)
        {
            lock (sessionGate) return session != null && session.Version == expectedVersion
                && CanRole(session.Role, permission) && PageGranted(session.Role, pageId);
        }

        /// <summary>在同一会话锁内核对动作与页面权限并发布短时许可。</summary>
        public void ExecuteIfCurrent(long expectedVersion, IdentityPermission permission, string pageId, Action publish)
        {
            if (publish == null) throw new ArgumentNullException(nameof(publish));
            lock (sessionGate)
            {
                if (session == null || session.Version != expectedVersion
                    || !CanRole(session.Role, permission) || !PageGranted(session.Role, pageId))
                    throw new InvalidOperationException("操作身份或页面权限已变化，请重新确认后再操作。");
                publish();
            }
        }

        /// <summary>管理员按完整矩阵和读取版本保存；提交前重新核对原会话。</summary>
        public void SavePagePermissions(IReadOnlyList<PagePermissionEntry> matrix, long expectedRevision, long expectedSessionVersion)
        {
            if (matrix == null) throw new ArgumentNullException(nameof(matrix));
            lock (gate)
            {
                RequireExpectedSession(expectedSessionVersion, IdentityPermission.ManageUsers);
                if (!IsInitialized) throw new InvalidOperationException("请先创建正式管理员账号，再保存页面权限。");
                if (expectedRevision < 0 || store.PagePermissionRevision != expectedRevision)
                    throw new InvalidOperationException("页面权限已变化，请重新读取后再保存。");
                if (store.PagePermissionRevision == long.MaxValue)
                    throw new InvalidOperationException("页面权限版本已达到上限，未保存。");
                if (matrix.Count != pagePermissionDefinitions.Count)
                    throw new InvalidOperationException("页面权限矩阵不完整。");

                var submitted = new Dictionary<string, PagePermissionEntry>(StringComparer.Ordinal);
                foreach (var entry in matrix)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.PageId) || submitted.ContainsKey(entry.PageId))
                        throw new InvalidOperationException("页面权限包含空标识或重复页面。");
                    submitted.Add(entry.PageId, entry);
                }
                var next = new Dictionary<string, PagePermissionGrant>(StringComparer.Ordinal);
                foreach (var definition in pagePermissionDefinitions)
                {
                    if (!submitted.TryGetValue(definition.Id, out var entry))
                        throw new InvalidOperationException("页面权限不完整：" + definition.Name);
                    if (definition.Locked && (entry.Technician != CanRole(IdentityRole.Technician, definition.BasePermission)
                        || entry.Engineer != CanRole(IdentityRole.Engineer, definition.BasePermission)
                        || entry.Administrator != CanRole(IdentityRole.Administrator, definition.BasePermission)))
                        throw new InvalidOperationException("登录和权限管理入口不可修改。");
                    next.Add(definition.Id, new PagePermissionGrant
                    { Technician = entry.Technician, Engineer = entry.Engineer, Administrator = entry.Administrator });
                }
                var actor = CurrentSession;
                var updated = Copy();
                updated.PagePermissions = next;
                updated.PagePermissionRevision++;
                Log(updated, actor.Name, "修改页面权限", true);
                Save(updated);
                lock (sessionGate)
                {
                    publishedPagePermissions = CreatePagePermissionSnapshot(updated);
                    if (session != null) session.Version = ++version;
                }
                Notify();
            }
        }

        private void InitializePagePermissions()
        {
            publishedPagePermissions = CreatePagePermissionSnapshot(store);
        }

        private Dictionary<string, PagePermissionGrant> CreatePagePermissionSnapshot(Store current)
        {
            var result = new Dictionary<string, PagePermissionGrant>(StringComparer.Ordinal);
            foreach (var definition in pagePermissionDefinitions)
            {
                var entry = ResolvePagePermission(current, definition);
                result.Add(definition.Id, new PagePermissionGrant
                { Technician = entry.Technician, Engineer = entry.Engineer, Administrator = entry.Administrator });
            }
            return result;
        }

        private bool PageGranted(IdentityRole role, string pageId)
        {
            PagePermissionGrant entry;
            if (string.IsNullOrWhiteSpace(pageId) || publishedPagePermissions == null
                || !publishedPagePermissions.TryGetValue(pageId, out entry)) return false;
            switch (role)
            {
                case IdentityRole.Technician: return entry.Technician;
                case IdentityRole.Engineer: return entry.Engineer;
                case IdentityRole.Administrator: return entry.Administrator;
                default: return false;
            }
        }

        private PagePermissionEntry ResolvePagePermission(Store current, PagePermissionDefinition definition)
        {
            PagePermissionGrant saved;
            if (definition.Locked || current.PagePermissionRevision == 0 && current.PagePermissions.Count == 0)
                return DefaultPagePermission(definition);
            if (!current.PagePermissions.TryGetValue(definition.Id, out saved) || saved == null)
                return new PagePermissionEntry { PageId = definition.Id };
            return new PagePermissionEntry { PageId = definition.Id,
                Technician = saved.Technician, Engineer = saved.Engineer, Administrator = saved.Administrator };
        }

        private PagePermissionEntry DefaultPagePermission(PagePermissionDefinition definition)
        {
            return new PagePermissionEntry { PageId = definition.Id,
                Technician = CanRole(IdentityRole.Technician, definition.BasePermission),
                Engineer = CanRole(IdentityRole.Engineer, definition.BasePermission),
                Administrator = CanRole(IdentityRole.Administrator, definition.BasePermission) };
        }

    }
}
