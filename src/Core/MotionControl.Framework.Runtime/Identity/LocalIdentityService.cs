using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json;

namespace MotionControl.Framework.Runtime.Identity
{
    /// <summary>本机身份级别。</summary>
    public enum IdentityRole { Technician, Engineer, Administrator }
    /// <summary>设备界面允许的操作类别；停止不依赖身份。</summary>
    public enum IdentityPermission { View, Run, Manual, Teach, FlowDebug, Configure, ManageUsers, Stop }
    /// <summary>当前认证会话的只读快照。</summary>
    public sealed class IdentitySession
    {
        /// <summary>账号标识。</summary>
        public string Id { get; internal set; }
        /// <summary>账号名称。</summary>
        public string Name { get; internal set; }
        /// <summary>当前角色。</summary>
        public IdentityRole Role { get; internal set; }
        /// <summary>本进程内单调递增的会话版本。</summary>
        public long Version { get; internal set; }
        /// <summary>本次会话由 Host 为本机调试创建，没有对应的持久账号和密码。</summary>
        public bool IsLocalAdministrator { get; internal set; }
    }
    /// <summary>不包含凭据的账号显示信息。</summary>
    public sealed class IdentityUser
    {
        /// <summary>账号标识。</summary>
        public string Id { get; set; }
        /// <summary>登录名。</summary>
        public string Name { get; set; }
        /// <summary>角色。</summary>
        public IdentityRole Role { get; set; }
        /// <summary>是否启用。</summary>
        public bool Enabled { get; set; }
        /// <summary>是否已绑定卡。</summary>
        public bool HasCard { get; set; }
    }
    /// <summary>不含密码或卡号的本机认证记录。</summary>
    public sealed class IdentityEvent
    {
        /// <summary>本机时间。</summary>
        public DateTime Time { get; set; }
        /// <summary>账号名称。</summary>
        public string Name { get; set; }
        /// <summary>操作名称。</summary>
        public string Action { get; set; }
        /// <summary>是否成功。</summary>
        public bool Success { get; set; }
    }
    /// <summary>独立于设备工程保存本机账号；Host 可显式启用不写入账号库的本机调试管理员会话。</summary>
    public sealed partial class LocalIdentityService
    {
        private const string LocalAdministratorId = "local-development-administrator";
        private sealed class Secret { public string Salt { get; set; } public string Hash { get; set; } }
        private sealed class UserRecord
        {
            public string Id { get; set; } public string Name { get; set; } public IdentityRole Role { get; set; }
            public bool Enabled { get; set; } public Secret Password { get; set; } public Secret Card { get; set; }
        }
        private sealed class Store
        {
            public int Format { get; set; } = 1;
            public Secret Recovery { get; set; }
            public List<UserRecord> Users { get; set; } = new List<UserRecord>();
            public List<IdentityEvent> Events { get; set; } = new List<IdentityEvent>();
            public int FailedAttempts { get; set; }
            public DateTime LockedUntilUtc { get; set; }
            public long PagePermissionRevision { get; set; }
            public Dictionary<string, PagePermissionGrant> PagePermissions { get; set; } = new Dictionary<string, PagePermissionGrant>(StringComparer.Ordinal);
        }
        private readonly object gate = new object();
        /// <summary>只保护当前会话和内存许可发布；不得持此锁执行凭据计算、文件读写或界面通知。</summary>
        private readonly object sessionGate = new object();
        private readonly string file;
        /// <summary>替换时由系统保留的原账号文件；有残留时必须先人工核查。</summary>
        private readonly string backupFile;
        private Store store;
        private IdentitySession session;
        private long version;
        private string persistenceWarning;
        /// <summary>账号或会话变化时通知界面。</summary>
        public event EventHandler Changed;
        /// <summary>打开本机账号库；调用者可传入独立测试目录。</summary>
        public LocalIdentityService(string directory = null)
        {
            string root = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MotionControlFramework", "Identity");
            file = Path.Combine(Path.GetFullPath(root), "accounts.json");
            backupFile = file + ".backup";
            EnsureNoPendingIdentityFiles();
            if (!PathExistsStrict(file, false)) { store = new Store(); InitializePagePermissions(); return; }
            try
            {
                store = JsonConvert.DeserializeObject<Store>(File.ReadAllText(file));
                if (store == null || store.Format != 1 || store.Recovery == null || store.Users == null || store.Events == null ||
                    store.PagePermissionRevision < 0 || store.PagePermissions == null ||
                    !store.Users.Any(x => x.Enabled && x.Role == IdentityRole.Administrator) ||
                    store.Users.Any(x => x.Id == null || x.Name == null || x.Password == null))
                    throw new InvalidDataException("账号文件内容不完整。");
            }
            catch (Exception ex) { throw new InvalidDataException("无法读取本机账号文件，未创建新账号库。", ex); }
            InitializePagePermissions();
        }
        /// <summary>是否已创建初始管理员。</summary>
        public bool IsInitialized { get { lock (gate) return store.Recovery != null; } }
        /// <summary>账号已保存但备份未清理时的核查说明；不代表保存失败。</summary>
        public string PersistenceWarning { get { lock (gate) return persistenceWarning; } }
        /// <summary>返回当前会话快照；未登录时为空。</summary>
        public IdentitySession CurrentSession { get { lock (sessionGate) return session == null ? null : new IdentitySession { Id = session.Id, Name = session.Name, Role = session.Role, Version = session.Version, IsLocalAdministrator = session.IsLocalAdministrator }; } }
        /// <summary>仅在当前进程建立调试身份；不创建账号、保存密码或接管已有会话。</summary>
        public void BeginLocalAdministratorSession()
        {
            lock (gate)
            {
                lock (sessionGate)
                {
                    if (session != null) throw new InvalidOperationException("当前已有登录会话，不能启用本机调试管理员。");
                    session = new IdentitySession { Id = LocalAdministratorId, Name = "本机调试管理员",
                        Role = IdentityRole.Administrator, Version = ++version, IsLocalAdministrator = true };
                }
            }
            Notify();
        }
        /// <summary>返回不包含凭据的账号列表。</summary>
        public IReadOnlyList<IdentityUser> Users { get { lock (gate) return store.Users.Select(x => new IdentityUser { Id=x.Id, Name=x.Name, Role=x.Role, Enabled=x.Enabled, HasCard=x.Card != null }).ToList(); } }
        /// <summary>返回登录记录快照。</summary>
        public IReadOnlyList<IdentityEvent> Events { get { lock (gate) return store.Events.Select(x => new IdentityEvent { Time=x.Time, Name=x.Name, Action=x.Action, Success=x.Success }).ToList(); } }
        /// <summary>查询某角色是否拥有指定权限。</summary>
        public bool CanRole(IdentityRole role, IdentityPermission permission)
        {
            if (!Enum.IsDefined(typeof(IdentityRole), role) || !Enum.IsDefined(typeof(IdentityPermission), permission)) return false;
            if (permission == IdentityPermission.Stop || permission == IdentityPermission.View) return true;
            if (permission == IdentityPermission.ManageUsers) return role == IdentityRole.Administrator;
            if (permission == IdentityPermission.Configure) return role == IdentityRole.Engineer || role == IdentityRole.Administrator;
            return true;
        }
        /// <summary>按当前会话查询权限；查看和停止不需要登录。</summary>
        public bool Can(IdentityPermission permission) { lock (sessionGate) return permission == IdentityPermission.Stop || permission == IdentityPermission.View || session != null && CanRole(session.Role, permission); }
        /// <summary>等待后下发前重新检查会话版本和权限。</summary>
        public bool IsCurrent(long expectedVersion, IdentityPermission permission) { lock (sessionGate) return session != null && session.Version == expectedVersion && CanRole(session.Role, permission); }

        /// <summary>在同一身份锁内核对会话并发布短时内存许可；回调不得等待或访问设备。</summary>
        public void ExecuteIfCurrent(long expectedVersion, IdentityPermission permission, Action publish)
        {
            if (publish == null) throw new ArgumentNullException(nameof(publish));
            lock (sessionGate)
            {
                if (session == null || session.Version != expectedVersion || !CanRole(session.Role, permission))
                    throw new InvalidOperationException("操作身份或权限已变化，请重新确认后再操作。");
                publish();
            }
        }
        private static void Required(string value, string label) { if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException(label + "不能为空。"); }
        private static Secret MakeSecret(string value)
        {
            var salt = new byte[16]; using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            using (var pbkdf = new Rfc2898DeriveBytes(value, salt, 100000, HashAlgorithmName.SHA256))
                return new Secret { Salt=Convert.ToBase64String(salt), Hash=Convert.ToBase64String(pbkdf.GetBytes(32)) };
        }
        private static bool Verify(string value, Secret secret)
        {
            if (secret == null || value == null) return false;
            var expected = Convert.FromBase64String(secret.Hash);
            using (var pbkdf = new Rfc2898DeriveBytes(value, Convert.FromBase64String(secret.Salt), 100000, HashAlgorithmName.SHA256))
            { var actual=pbkdf.GetBytes(expected.Length); int difference=0; for(int i=0;i<actual.Length;i++) difference |= actual[i]^expected[i]; return difference==0; }
        }
        /// <summary>通知故障只作为诊断保留，不能把已经完成的保存或会话切换误报为失败。</summary>
        private void Notify()
        {
            EventHandler handlers = Changed;
            if (handlers == null) return;
            foreach (EventHandler handler in handlers.GetInvocationList())
            {
                try { handler(this, EventArgs.Empty); }
                catch (Exception error) { AppendPersistenceWarning("身份状态已更新，但界面通知失败：" + error.Message); }
            }
        }
        private void Save(Store next)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            EnsureNoPendingIdentityFiles();
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Exception failure = null;
            bool committed = false;
            try
            {
                // 先完整写入并请求刷新到存储，再开始替换；临时文件不得复用。
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), 4096, true))
                    {
                        writer.Write(JsonConvert.SerializeObject(next, Formatting.Indented));
                        writer.Flush();
                    }
                    stream.Flush(true);
                }
                if (PathExistsStrict(file, false))
#if MOTIONCONTROL_OFFLINE_SUPPORT
                    ReplaceWithSharingRetry(() => replaceFile(temporary, file, backupFile));
#else
                    ReplaceWithSharingRetry(() => File.Replace(temporary, file, backupFile));
#endif
                else File.Move(temporary, file);
                store=next;
                committed = true;
                persistenceWarning = null;
                try
                {
                    if (PathExistsStrict(backupFile, false)) File.Delete(backupFile);
                }
                catch (Exception cleanupError)
                {
                    AppendPersistenceWarning("账号已保存，但备份清理失败或状态未确认；请核查文件：" + backupFile + "。原因：" + cleanupError.Message);
                }
            }
            catch (Exception error) { failure = error; throw; }
            finally
            {
                if (committed)
                {
                    try {
#if MOTIONCONTROL_OFFLINE_SUPPORT
                        cleanupTemporaryFile(temporary, null);
#else
                        CleanupTemporaryFile(temporary, null);
#endif
                    }
                    catch (Exception cleanupError)
                    { AppendPersistenceWarning("账号已保存，但候选文件清理失败或状态未确认；请核查文件：" + temporary + "。原因：" + cleanupError.Message); }
                }
                else if (failure != null && ShouldPreserveCandidate(failure, file))
                {
                    failure.Data["IdentityTemporaryFile"] = temporary;
                    try { failure.Data["IdentityTemporaryRetained"] = PathExistsStrict(temporary, false); }
                    catch (Exception statusError) { failure.Data["IdentityTemporaryStatusError"] = statusError; }
                    try { if (PathExistsStrict(backupFile, false)) failure.Data["IdentityBackupFile"] = backupFile; }
                    catch (Exception statusError) { failure.Data["IdentityBackupFile"] = backupFile; failure.Data["IdentityBackupStatusError"] = statusError; }
                    System.Diagnostics.Trace.TraceError("身份保存中断，候选路径 {0}（状态：{1}），备份路径 {2}。",
                        temporary, failure.Data["IdentityTemporaryRetained"] ?? "未确认", backupFile);
                }
                else
#if MOTIONCONTROL_OFFLINE_SUPPORT
                    cleanupTemporaryFile(temporary, failure);
#else
                    CleanupTemporaryFile(temporary, failure);
#endif
            }
        }
        /// <summary>合并已提交操作的文件清理提示，避免把成功保存错误报告为失败。</summary>
        private void AppendPersistenceWarning(string warning)
        {
            persistenceWarning = string.IsNullOrEmpty(persistenceWarning) ? warning : persistenceWarning + Environment.NewLine + warning;
            System.Diagnostics.Trace.TraceError("{0}", warning);
        }
        /// <summary>未核查的备份或候选不能被当作首次初始化，也不能被后续事务覆盖。</summary>
        private void EnsureNoPendingIdentityFiles()
        {
            string directory = Path.GetDirectoryName(file);
            if (!PathExistsStrict(directory, true)) return;
            var pending = Directory.GetFiles(directory, Path.GetFileName(file) + ".*.tmp").ToList();
            if (PathExistsStrict(backupFile, false)) pending.Add(backupFile);
            if (pending.Count != 0)
                throw new InvalidDataException("检测到未核查的账号保存文件；未初始化或覆盖账号，请核对：" + string.Join("；", pending));
        }
        /// <summary>系统报告替换中断或目标缺失时，保留可能是唯一有效副本的候选。</summary>
        private static bool ShouldPreserveCandidate(Exception failure, string target)
        { return ShouldPreserveCandidate(failure, target, PathExistsStrict); }

        /// <summary>目标状态读取失败时保守保留候选，并附上无法核实的原因。</summary>
        private static bool ShouldPreserveCandidate(Exception failure, string target, Func<string, bool, bool> pathExists)
        {
            try { if (!pathExists(target, false)) return true; }
            catch (Exception statusError) { failure.Data["IdentityTargetStatusError"] = statusError; return true; }
            var io = failure as IOException;
            if (io == null) return false;
            uint code = unchecked((uint)io.HResult);
            return code == 0x80070497u || code == 0x80070498u || code == 0x80070499u;
        }
        /// <summary>清理失败不能覆盖原保存错误；保留附加信息以便排查残留临时文件。</summary>
        private static void CleanupTemporaryFile(string temporary, Exception originalFailure)
        {
            try { if (PathExistsStrict(temporary, false)) File.Delete(temporary); }
            catch (Exception cleanupError)
            {
                if (originalFailure == null) throw;
                originalFailure.Data["IdentityTemporaryCleanupError"] = cleanupError;
                originalFailure.Data["IdentityTemporaryFile"] = temporary;
                System.Diagnostics.Trace.TraceError("身份临时文件 {0} 清理失败：{1}", temporary, cleanupError);
            }
        }
        /// <summary>仅明确不存在才返回 false；访问拒绝、设备故障和错误路径必须向上报告。</summary>
        private static bool PathExistsStrict(string path, bool directory)
        { return PathExistsStrict(path, directory, File.GetAttributes); }

        /// <summary>使用指定属性读取入口区分不存在、文件类型错误和读取异常。</summary>
        private static bool PathExistsStrict(string path, bool directory, Func<string, FileAttributes> readAttributes)
        {
            try
            {
                bool isDirectory = (readAttributes(path) & FileAttributes.Directory) != 0;
                if (isDirectory != directory) throw new IOException("身份数据路径类型不正确：" + path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
        /// <summary>仅对明确的共享冲突或文件锁做三次短暂重试；权限和其他替换错误立即上报。</summary>
        private static void ReplaceWithSharingRetry(Action replace)
        {
            const int maximumRetries = 3;
            for (int attempt = 0; ; attempt++)
            {
                try { replace(); return; }
                catch (IOException error) when (attempt < maximumRetries
                    && (unchecked((uint)error.HResult) == 0x80070020u || unchecked((uint)error.HResult) == 0x80070021u))
                {
                    // 不持会话许可锁等待；重试失败仍保留原文件与原会话。
                    System.Threading.Thread.Sleep(50);
                }
            }
        }
        private Store Copy() { return JsonConvert.DeserializeObject<Store>(JsonConvert.SerializeObject(store)); }
        private void Manager()
        {
            if (!IsInitialized) throw new InvalidOperationException("请先创建正式管理员账号，再管理账号。");
            if (!Can(IdentityPermission.ManageUsers)) throw new InvalidOperationException("当前账号没有账号管理权限。");
        }
        /// <summary>在账号操作锁内核对提交时会话；等待期间更换账号时不使用新账号代替确认。</summary>
        private void RequireExpectedSession(long expectedVersion, IdentityPermission permission)
        { if (!IsCurrent(expectedVersion, permission)) throw new InvalidOperationException("操作身份或权限已变化，请重新确认后再操作。"); }

        /// <summary>按原会话退出，排队期间身份变化则拒绝。</summary>
        public void Logout(long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.View); Logout(); } }
        /// <summary>按原会话核对卡并退出。</summary>
        public void CardLogout(string card, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.View); CardLogout(card); } }
        /// <summary>仅允许原会话修改自己的密码。</summary>
        public void ChangePassword(string currentPassword, string newPassword, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.View); ChangePassword(currentPassword, newPassword); } }
        /// <summary>管理员按原会话创建账号。</summary>
        public void CreateUser(string name, string password, IdentityRole role, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.ManageUsers); CreateUser(name, password, role); } }
        /// <summary>管理员按原会话启停账号。</summary>
        public void SetEnabled(string id, bool enabled, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.ManageUsers); SetEnabled(id, enabled); } }
        /// <summary>管理员按原会话分配角色。</summary>
        public void SetRole(string id, IdentityRole role, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.ManageUsers); SetRole(id, role); } }
        /// <summary>管理员按原会话绑定卡片。</summary>
        public void BindCard(string id, string card, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.ManageUsers); BindCard(id, card); } }
        /// <summary>管理员按原会话解除卡片绑定。</summary>
        public void UnbindCard(string id, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.ManageUsers); UnbindCard(id); } }
        /// <summary>管理员按原会话重置账号密码。</summary>
        public void ResetPassword(string id, string newPassword, long expectedVersion) { lock (gate) { RequireExpectedSession(expectedVersion, IdentityPermission.ManageUsers); ResetPassword(id, newPassword); } }
        private static UserRecord Find(Store s, string id) { return s.Users.FirstOrDefault(x => x.Id == id) ?? throw new InvalidOperationException("账号不存在。"); }
        private static void Log(Store s, string name, string action, bool success) { s.Events.Insert(0, new IdentityEvent { Time=DateTime.Now, Name=name ?? "", Action=action, Success=success }); if(s.Events.Count>500) s.Events.RemoveRange(500,s.Events.Count-500); }
        private void CheckLock() { if (DateTime.UtcNow < store.LockedUntilUtc) throw new InvalidOperationException("认证失败次数过多，请稍后重试。"); }
        private void Failed(string name, string action)
        { var s=Copy(); s.FailedAttempts++; if(s.FailedAttempts>=5) { s.LockedUntilUtc=DateTime.UtcNow.AddMinutes(1); s.FailedAttempts=0; } Log(s,name,action,false); Save(s); Notify(); throw new InvalidOperationException("身份验证失败，请检查账号或凭据。"); }
        private void SignedIn(UserRecord user, string action)
        {
            var s=Copy(); s.FailedAttempts=0; s.LockedUntilUtc=DateTime.MinValue;
            // 新身份验证成功后，同一次持久化同时记录原身份退出和新身份登录。
            if (session != null) Log(s,session.Name,"切换退出",true);
            Log(s,user.Name,action,true); Save(s);
            lock (sessionGate) session=new IdentitySession { Id=user.Id, Name=user.Name, Role=user.Role, Version=++version }; Notify();
        }
        /// <summary>首次创建管理员并保存用户输入的恢复码，不自动登录。</summary>
        public void Setup(string name, string password, string recoveryCode)
        { lock(gate) { if(IsInitialized) throw new InvalidOperationException("账号库已经初始化。"); Required(name,"用户名"); Required(password,"密码"); Required(recoveryCode,"恢复码"); var s=Copy(); s.Recovery=MakeSecret(recoveryCode); s.Users.Add(new UserRecord { Id=Guid.NewGuid().ToString("N"),Name=name.Trim(),Role=IdentityRole.Administrator,Enabled=true,Password=MakeSecret(password) }); Save(s); Notify(); } }
        /// <summary>密码登录成功才替换原会话。</summary>
        public void Login(string name, string password)
        { lock(gate) { if(!IsInitialized) throw new InvalidOperationException("请先创建正式管理员账号。"); CheckLock(); var u=store.Users.FirstOrDefault(x => string.Equals(x.Name,name?.Trim(),StringComparison.OrdinalIgnoreCase)); if(u==null || !u.Enabled || !Verify(password,u.Password)) Failed(name,"密码登录"); SignedIn(u,"密码登录"); } }
        /// <summary>退出当前身份。</summary>
        public void Logout() { lock(gate) { if(session==null) return; if(session.IsLocalAdministrator) { lock(sessionGate) { session=null; version++; } Notify(); return; } var s=Copy(); Log(s,session.Name,"登出",true); Save(s); lock(sessionGate) { session=null; version++; } Notify(); } }
        /// <summary>读取卡号并登录；无匹配时保留原会话。</summary>
        public void CardLogin(string card)
        { lock(gate) { if(!IsInitialized) throw new InvalidOperationException("请先创建正式管理员账号。"); CheckLock(); var u=store.Users.FirstOrDefault(x => x.Enabled && x.Card != null && Verify(card,x.Card)); if(u==null) Failed("","刷卡登录"); SignedIn(u,"刷卡登录"); } }
        /// <summary>当前账号绑定卡匹配时登出。</summary>
        public void CardLogout(string card)
        { lock(gate) { if(!IsInitialized) throw new InvalidOperationException("请先创建正式管理员账号。"); CheckLock(); var u=session==null?null:store.Users.FirstOrDefault(x => x.Id==session.Id && x.Enabled); if(u==null || !Verify(card,u.Card)) Failed("","刷卡登出"); var s=Copy(); Log(s,u.Name,"刷卡登出",true); Save(s); lock(sessionGate) { session=null; version++; } Notify(); } }
        /// <summary>验证旧密码后修改自己的密码，并结束旧会话。</summary>
        public void ChangePassword(string currentPassword, string newPassword)
        { lock(gate) { CheckLock(); if(session==null) throw new InvalidOperationException("请先登录。"); if(session.IsLocalAdministrator) throw new InvalidOperationException("本机调试管理员没有密码，请先登录正式账号再修改密码。"); var u=Find(store,session.Id); if(!Verify(currentPassword,u.Password)) Failed(u.Name,"修改密码"); Required(newPassword,"新密码"); var s=Copy(); Find(s,u.Id).Password=MakeSecret(newPassword); Log(s,u.Name,"修改密码",true); Save(s); lock(sessionGate) { session=null; version++; } Notify(); } }
        /// <summary>以恢复码重设管理员密码，并使当前会话失效。</summary>
        public void Recover(string name, string recoveryCode, string newPassword)
        { lock(gate) { if(!IsInitialized) throw new InvalidOperationException("请先创建正式管理员账号。"); CheckLock(); var u=store.Users.FirstOrDefault(x=>x.Enabled && x.Role==IdentityRole.Administrator && string.Equals(x.Name,name?.Trim(),StringComparison.OrdinalIgnoreCase)); if(u==null || !Verify(recoveryCode,store.Recovery)) Failed(name,"管理员恢复"); Required(newPassword,"新密码"); var s=Copy(); Find(s,u.Id).Password=MakeSecret(newPassword); s.FailedAttempts=0; s.LockedUntilUtc=DateTime.MinValue; Log(s,u.Name,"管理员恢复",true); Save(s); lock(sessionGate) { session=null; version++; } Notify(); } }
        /// <summary>管理员创建独立账号。</summary>
        public void CreateUser(string name,string password,IdentityRole role)
        { lock(gate) { Manager(); Required(name,"用户名"); Required(password,"密码"); if(!Enum.IsDefined(typeof(IdentityRole),role)) throw new InvalidOperationException("角色无效。"); if(store.Users.Any(x=>string.Equals(x.Name,name.Trim(),StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("用户名已存在。"); var s=Copy(); s.Users.Add(new UserRecord { Id=Guid.NewGuid().ToString("N"),Name=name.Trim(),Role=role,Enabled=true,Password=MakeSecret(password) }); Save(s); Notify(); } }
        private void RetainAdministrator(Store s) { if(!s.Users.Any(x=>x.Enabled && x.Role==IdentityRole.Administrator)) throw new InvalidOperationException("必须保留至少一个启用的管理员。"); }
        private void Invalidate(string id) { lock(sessionGate) { if(session!=null && session.Id==id) { session=null; version++; } } }
        /// <summary>启用或停用账号；不能停用最后一个管理员。</summary>
        public void SetEnabled(string id,bool enabled) { lock(gate) { Manager(); var s=Copy(); Find(s,id).Enabled=enabled; RetainAdministrator(s); Save(s); if(!enabled) Invalidate(id); Notify(); } }
        /// <summary>修改账号角色；修改当前身份会结束会话。</summary>
        public void SetRole(string id,IdentityRole role) { lock(gate) { Manager(); if(!Enum.IsDefined(typeof(IdentityRole),role)) throw new InvalidOperationException("角色无效。"); var s=Copy(); Find(s,id).Role=role; RetainAdministrator(s); Save(s); Invalidate(id); Notify(); } }
        /// <summary>绑定卡并拒绝重复卡号。</summary>
        public void BindCard(string id,string card) { lock(gate) { Manager(); Required(card,"卡号"); if(store.Users.Any(x=>x.Card!=null && Verify(card,x.Card))) throw new InvalidOperationException("该卡已绑定账号。"); var s=Copy(); Find(s,id).Card=MakeSecret(card); Save(s); Notify(); } }
        /// <summary>解除卡片绑定。</summary>
        public void UnbindCard(string id) { lock(gate) { Manager(); var s=Copy(); Find(s,id).Card=null; Save(s); Notify(); } }
        /// <summary>管理员重置账号密码并使受影响的会话失效。</summary>
        public void ResetPassword(string id,string newPassword) { lock(gate) { Manager(); Required(newPassword,"新密码"); var s=Copy(); Find(s,id).Password=MakeSecret(newPassword); Save(s); Invalidate(id); Notify(); } }
    }
}
