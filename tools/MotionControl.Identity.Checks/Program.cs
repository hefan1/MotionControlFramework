using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Safety;
using System.Collections.Generic;
using System.Security.AccessControl;
using System.Security.Principal;

internal static class Program
{
    // 在独立临时目录验证本机认证，不读取或覆盖正式账号。
    private static void Main(string[] args)
    {
        try { if (args.Length == 1 && args[0] == "--sharing-probe") SharingProbe(); else if (args.Length == 1 && args[0] == "--sharing-tests") SharingTests(); else if (args.Length == 1 && args[0] == "--session-race") SessionRace(); else if (args.Length == 1 && args[0] == "--replacement-failures") ReplacementFailures(); else if (args.Length == 1 && args[0] == "--strict-path-tests") StrictPathTests(); else if (args.Length == 1 && args[0] == "--startup-admin") StartupAdministrator(); else if (args.Length == 1 && args[0] == "--page-permissions") PagePermissions(); else Run(); }
        catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode=1; }
    }

    // 隔离注入属性读取异常，并用真实 ACL 确认账号不可读时不会初始化新库。
    private static void StrictPathTests()
    {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var strict=typeof(LocalIdentityService).GetMethod("PathExistsStrict",flags,null,
            new[] {typeof(string),typeof(bool),typeof(Func<string,FileAttributes>)},null);
        Check(!(bool)strict.Invoke(null,new object[] {"missing",false,new Func<string,FileAttributes>(path=>throw new FileNotFoundException())}),"文件明确不存在");
        Check(!(bool)strict.Invoke(null,new object[] {"missing",true,new Func<string,FileAttributes>(path=>throw new DirectoryNotFoundException())}),"目录明确不存在");
        foreach(Exception failure in new Exception[] {new UnauthorizedAccessException("拒绝访问"),new IOException("设备故障")})
        {
            try { strict.Invoke(null,new object[] {"unknown",false,new Func<string,FileAttributes>(path=>throw failure)}); throw new Exception("路径读取错误被当作不存在"); }
            catch(TargetInvocationException error) { Check(ReferenceEquals(error.InnerException,failure),"访问错误原样向上报告"); }
        }
        var preserve=typeof(LocalIdentityService).GetMethod("ShouldPreserveCandidate",flags,null,
            new[] {typeof(Exception),typeof(string),typeof(Func<string,bool,bool>)},null);
        var original=new CodeIOException(0x80070020u);
        var denied=new UnauthorizedAccessException("目标状态无法读取");
        Check((bool)preserve.Invoke(null,new object[] {original,"target",new Func<string,bool,bool>((path,isDirectory)=>throw denied)})
            && ReferenceEquals(original.Data["IdentityTargetStatusError"],denied),"目标未知时保留候选与原始错误");

        string root=Path.Combine(Path.GetTempPath(),"motion-identity-acl-"+Guid.NewGuid().ToString("N"));
        var service=new LocalIdentityService(root);
        service.Setup("admin-check","test-password","test-recovery");
        string file=Path.Combine(root,"accounts.json"), before=File.ReadAllText(file);
        FileSecurity acl=File.GetAccessControl(file);
        var deny=new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,FileSystemRights.ReadData,AccessControlType.Deny);
        try
        {
            acl.AddAccessRule(deny);
            File.SetAccessControl(file,acl);
            try { new LocalIdentityService(root); throw new Exception("账号不可读时错误初始化或忽略错误"); }
            catch(UnauthorizedAccessException) { }
            catch(InvalidDataException error) { Check(error.InnerException is UnauthorizedAccessException,"账号读权限错误明确报告"); }
        }
        finally { acl.RemoveAccessRule(deny); File.SetAccessControl(file,acl); }
        Check(File.ReadAllText(file)==before && new LocalIdentityService(root).IsInitialized,"恢复权限后原账号文件完整");
        Console.WriteLine("PASS 账号路径严格探测与拒绝读取");
    }

    // 按 Windows 文档模拟替换失败后的文件状态，并确认重启不得覆盖残留证据。
    private static void ReplacementFailures()
    {
        foreach (uint code in new uint[] { 0x80070497u, 0x80070498u, 0x80070499u })
        {
            string root=Path.Combine(Path.GetTempPath(),"motion-replace-recovery-"+Guid.NewGuid().ToString("N"));
            var service=new LocalIdentityService(root);
            service.Setup("admin-check","test-password","test-recovery");
            service.Login("admin-check","test-password");
            string target=Path.Combine(root,"accounts.json"), backup=target+".backup";
            string original=File.ReadAllText(target);
            long version=service.CurrentSession.Version;
            var field=typeof(LocalIdentityService).GetField("replaceFile",BindingFlags.Instance|BindingFlags.NonPublic);
            Check(field!=null,"可控替换故障测试入口");
            field.SetValue(service,new Action<string,string,string>((source,destination,backupFile) =>
            {
                if (code==0x80070499u) File.Move(destination,backupFile);
                throw new CodeIOException(code);
            }));
            try { service.Login("admin-check","test-password"); throw new Exception("替换失败被错误报告成功"); }
            catch (IOException error) { Check(unchecked((uint)error.HResult)==code,"保留原替换错误码"); }
            Check(service.CurrentSession.Version==version,"替换失败保持原会话");
            string[] candidates=Directory.GetFiles(root,"accounts.json.*.tmp");
            Check(candidates.Length==1,"替换失败保留候选");
            string candidateBytes=File.ReadAllText(candidates[0]);
            if (code==0x80070499u) Check(!File.Exists(target) && File.ReadAllText(backup)==original,"旧文件仅在备份时予以保留");
            else Check(File.ReadAllText(target)==original,"原账号文件仍在");
            try { service.Login("admin-check","test-password"); throw new Exception("未核查残留时允许新事务"); }
            catch (InvalidDataException) { }
            Check(service.CurrentSession.Version==version && File.ReadAllText(candidates[0])==candidateBytes,
                "后续请求不能覆盖残留候选或切换会话");
            try { new LocalIdentityService(root); throw new Exception("未核对的残留被自动恢复或忽略"); }
            catch (InvalidDataException) { }
            if (code==0x80070499u)
            {
                // 这里只模拟维护人员检查后将副本移回，正式代码不自动恢复可能过期的权限。
                File.Move(backup,target);
            }
            File.Move(candidates[0],candidates[0]+".reviewed");
            Check(new LocalIdentityService(root).IsInitialized,"核对后账号文件可重新读取");
        }
        string cleanupRoot=Path.Combine(Path.GetTempPath(),"motion-replace-backup-"+Guid.NewGuid().ToString("N"));
        var cleanupService=new LocalIdentityService(cleanupRoot);
        cleanupService.Setup("admin-check","test-password","test-recovery");
        cleanupService.Login("admin-check","test-password");
        long oldVersion=cleanupService.CurrentSession.Version;
        FileStream heldBackup=null;
        var replaceField=typeof(LocalIdentityService).GetField("replaceFile",BindingFlags.Instance|BindingFlags.NonPublic);
        replaceField.SetValue(cleanupService,new Action<string,string,string>((source,destination,backupFile) =>
        {
            File.Replace(source,destination,backupFile);
            heldBackup=File.Open(backupFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        }));
        try
        {
            cleanupService.Login("admin-check","test-password");
            Check(cleanupService.CurrentSession.Version!=oldVersion && !string.IsNullOrEmpty(cleanupService.PersistenceWarning),
                "账号已提交但备份清理失败须报告已保存及核查提示");
            string saved=Path.Combine(cleanupRoot,"accounts.json"), backup=saved+".backup";
            Check(File.Exists(saved) && File.Exists(backup) && cleanupService.PersistenceWarning.Contains(backup),"清理失败保留备份路径");
            try { cleanupService.Login("admin-check","test-password"); throw new Exception("备份残留仍允许覆盖"); }
            catch(InvalidDataException) { }
        }
        finally { heldBackup?.Dispose(); }
        string committedRoot=Path.Combine(Path.GetTempPath(),"motion-replace-postcommit-"+Guid.NewGuid().ToString("N"));
        var committedService=new LocalIdentityService(committedRoot);
        committedService.Setup("admin-check","test-password","test-recovery");
        committedService.Login("admin-check","test-password");
        long committedVersion=committedService.CurrentSession.Version;
        typeof(LocalIdentityService).GetField("cleanupTemporaryFile",BindingFlags.Instance|BindingFlags.NonPublic)
            .SetValue(committedService,new Action<string,Exception>((path,originalFailure)=>throw new UnauthorizedAccessException("候选状态不可读")));
        committedService.Login("admin-check","test-password");
        Check(committedService.CurrentSession.Version!=committedVersion && committedService.PersistenceWarning.Contains("账号已保存")
            && committedService.PersistenceWarning.Contains("候选状态不可读"),"提交后候选状态读取失败不能误报登录失败");
        Check(new LocalIdentityService(committedRoot).IsInitialized,"提交后的账号文件可重启读取");

        string notificationRoot=Path.Combine(Path.GetTempPath(),"motion-identity-notify-"+Guid.NewGuid().ToString("N"));
        var notificationService=new LocalIdentityService(notificationRoot);
        notificationService.Setup("admin-check","test-password","test-recovery");
        int notifications=0;
        notificationService.Changed += (sender,args)=>throw new InvalidOperationException("测试通知故障");
        notificationService.Changed += (sender,args)=>notifications++;
        notificationService.Login("admin-check","test-password");
        Check(notificationService.CurrentSession!=null && notifications==1 && notificationService.PersistenceWarning.Contains("测试通知故障"),
            "通知失败不能撤销已保存的会话，其他订阅者仍需通知");
        string interrupted=Path.Combine(Path.GetTempPath(),"motion-replace-crash-"+Guid.NewGuid().ToString("N"));
        var normal=new LocalIdentityService(interrupted);
        normal.Setup("admin-check","test-password","test-recovery");
        normal.Login("admin-check","test-password");
        string account=Path.Combine(interrupted,"accounts.json");
        Check(!File.Exists(account+".backup"),"正常保存不残留备份");
        File.Copy(account,account+".backup");
        string accountBytes=File.ReadAllText(account), backupBytes=File.ReadAllText(account+".backup");
        long beforeVersion=normal.CurrentSession.Version;
        try { normal.Login("admin-check","test-password"); throw new Exception("残留备份被新事务覆盖"); }
        catch(InvalidDataException) { }
        Check(normal.CurrentSession.Version==beforeVersion && File.ReadAllText(account)==accountBytes && File.ReadAllText(account+".backup")==backupBytes,
            "连续操作遇备份残留时保留文件和原会话");
        try { new LocalIdentityService(interrupted); throw new Exception("未核对备份被忽略"); }
        catch(InvalidDataException) { }
        Check(File.Exists(account) && File.Exists(account+".backup"),"重启保留备份和原文件");
        string first=Path.Combine(Path.GetTempPath(),"motion-first-crash-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(first);
        string candidate=Path.Combine(first,"accounts.json.interrupted.tmp");
        File.WriteAllText(candidate,"not yet verified");
        try { new LocalIdentityService(first); throw new Exception("首次保存中断被视为全新账号库"); }
        catch(InvalidDataException) { }
        Check(File.Exists(candidate) && !File.Exists(Path.Combine(first,"accounts.json")),"首次保存中断保留唯一候选");
        Console.WriteLine("PASS 1175/1176/1177 残留保护与重启核对");
    }

    // 控制账号锁的确定性交错：旧管理员任务排队后切换为同角色新管理员，不得借用新身份创建账号。
    private static void SessionRace()
    {
        string root=Path.Combine(Path.GetTempPath(),"motion-identity-session-race-"+Guid.NewGuid().ToString("N"));
        var service=new LocalIdentityService(root);
        service.Setup("admin-a","test-password","test-recovery");
        service.Login("admin-a","test-password");
        service.CreateUser("admin-b","test-password",IdentityRole.Administrator,service.CurrentSession.Version);
        long oldVersion=service.CurrentSession.Version;
        object storageGate=typeof(LocalIdentityService).GetField("gate",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(service);
        Task stale;
        using (var queued=new ManualResetEventSlim())
        {
            lock (storageGate)
            {
                stale=Task.Run(() => { queued.Set(); service.CreateUser("stale-user","test-password",IdentityRole.Technician,oldVersion); });
                Check(queued.Wait(TimeSpan.FromSeconds(3)),"旧任务排队");
                service.Login("admin-b","test-password");
            }
            try { stale.GetAwaiter().GetResult(); throw new Exception("身份变化后旧任务错误执行"); }
            catch (InvalidOperationException error) { Check(error.Message.Contains("身份或权限已变化"),"旧身份拒绝原因"); }
        }
        Check(service.CurrentSession.Name=="admin-b" && !service.Users.Any(user=>user.Name=="stale-user"),"同角色切换不借用新身份");
        long current=service.CurrentSession.Version;
        service.CreateUser("current-user","test-password",IdentityRole.Technician,current);
        Check(service.Users.Any(user=>user.Name=="current-user"),"新身份可重新执行");
        Console.WriteLine("PASS 账号后台操作跨同角色会话切换");
    }

    // 在真实文件共享冲突下验证短暂占用可恢复，持续占用或权限错误不会更新文件和会话。
    private static void SharingTests()
    {
        CheckRetryClassification();
        string root=Path.Combine(Path.GetTempPath(),"motion-identity-share-check-"+Guid.NewGuid().ToString("N"));
        var service=new LocalIdentityService(root);
        service.Setup("admin-check","test-password","test-recovery");
        service.Login("admin-check","test-password");
        string file=Path.Combine(root,"accounts.json");
        long initialVersion=service.CurrentSession.Version;
        using (FileStream held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        using (var temporaryCreated=new ManualResetEventSlim())
        using (var watcher=new FileSystemWatcher(root,"*.tmp"))
        {
            watcher.Created += (sender, args) => temporaryCreated.Set();
            watcher.EnableRaisingEvents=true;
            Task login=Task.Run(() => service.Login("admin-check","test-password"));
            Check(temporaryCreated.Wait(TimeSpan.FromSeconds(10)),"写入临时文件");
            held.Dispose();
            login.GetAwaiter().GetResult();
        }
        Check(service.CurrentSession.Version!=initialVersion,"短暂共享占用解除后切换会话");
        Check(Directory.GetFiles(root,"*.tmp").Length==0,"共享重试成功后清理临时文件");
        string original=File.ReadAllText(file);
        long version=service.CurrentSession.Version;
        using (FileStream held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        using (var temporaryCreated=new ManualResetEventSlim())
        using (var watcher=new FileSystemWatcher(root,"*.tmp"))
        {
            watcher.Created += (sender, args) => temporaryCreated.Set();
            watcher.EnableRaisingEvents=true;
            Task login=Task.Run(() => service.Login("admin-check","test-password"));
            Check(temporaryCreated.Wait(TimeSpan.FromSeconds(10)),"持续占用测试已开始写入");
            bool published=false;
            Task permission=Task.Run(() => service.ExecuteIfCurrent(version,IdentityPermission.Run,()=>published=true));
            Check(permission.Wait(TimeSpan.FromSeconds(1)) && published,"文件等待期间会话内存许可不阻塞");
            try { login.GetAwaiter().GetResult(); throw new Exception("持续占用时错误登录"); }
            catch (IOException error) { Check(unchecked((uint)error.HResult)==0x80070020,"持续共享冲突保留错误码"); }
            Check(service.CurrentSession.Version==version && File.ReadAllText(file)==original,"重试耗尽后文件和会话保持不变");
        }
        File.SetAttributes(file,FileAttributes.ReadOnly);
        try
        {
            try { service.Login("admin-check","test-password"); throw new Exception("只读权限被错误接受"); }
            catch (UnauthorizedAccessException) { }
            Check(service.CurrentSession.Version==version && File.ReadAllText(file)==original,"权限拒绝后文件和会话保持不变");
        }
        finally { File.SetAttributes(file,FileAttributes.Normal); }
        Check(Directory.GetFiles(root,"*.tmp").Length==0,"失败后清理临时文件");
        CheckCleanupPreservesOriginal(root);
        Console.WriteLine("PASS 账号文件共享占用、重试耗尽与权限拒绝");
    }

    // 清理被占用的临时文件时，不能用清理错误遮蔽最初的保存错误。
    private static void CheckCleanupPreservesOriginal(string root)
    {
        string temporary=Path.Combine(root,"locked-cleanup.tmp");
        File.WriteAllText(temporary,"incomplete");
        var original=new CodeIOException(0x80070497u);
        MethodInfo cleanup=typeof(LocalIdentityService).GetMethod("CleanupTemporaryFile",BindingFlags.Static|BindingFlags.NonPublic);
        using (FileStream held=File.Open(temporary,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        {
            cleanup.Invoke(null,new object[] {temporary,original});
            Check(unchecked((uint)original.HResult)==0x80070497u,"清理失败保留原错误码");
            Check((string)original.Data["IdentityTemporaryFile"]==temporary && original.Data["IdentityTemporaryCleanupError"] is IOException,
                "清理失败保留临时文件路径与异常");
            Check(File.Exists(temporary),"被占用的临时文件不得假称已清理");
        }
        File.Delete(temporary);
    }

    // 确定性注入系统错误，验证重试次数和不应重试的错误；不依赖文件监听调度时序。
    private static void CheckRetryClassification()
    {
        MethodInfo retry=typeof(LocalIdentityService).GetMethod("ReplaceWithSharingRetry",BindingFlags.Static|BindingFlags.NonPublic);
        int attempts=0;
        retry.Invoke(null,new object[] { new Action(() => { attempts++; if(attempts==1) throw new CodeIOException(0x80070020u); }) });
        Check(attempts==2,"一次共享冲突后重试");
        foreach (uint code in new uint[] { 0x80070497u, 0x80070005u })
        {
            attempts=0;
            try { retry.Invoke(null,new object[] { new Action(() => { attempts++; throw new CodeIOException(code); }) }); throw new Exception("非共享错误被吞掉"); }
            catch(TargetInvocationException error) { Check(error.InnerException is CodeIOException && attempts==1,"非共享错误立即失败"); }
        }
        attempts=0;
        try { retry.Invoke(null,new object[] { new Action(() => { attempts++; throw new CodeIOException(0x80070020u); }) }); throw new Exception("持续共享错误被吞掉"); }
        catch(TargetInvocationException error) { Check(error.InnerException is CodeIOException && attempts==4,"共享错误最多四次尝试"); }
    }
    private sealed class CodeIOException : IOException
    { internal CodeIOException(uint code) { HResult=unchecked((int)code); } }

    // 固定共享方式占用账号文件，记录 .NET Framework 原始错误而非推测外部占用来源。
    private static void SharingProbe()
    {
        string root=Path.Combine(Path.GetTempPath(),"motion-identity-share-probe-"+Guid.NewGuid().ToString("N"));
        var service=new LocalIdentityService(root);
        service.Setup("admin-check","test-password","test-recovery");
        service.Login("admin-check","test-password");
        long version=service.CurrentSession.Version;
        string file=Path.Combine(root,"accounts.json"), original=File.ReadAllText(file);
        using (FileStream held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        {
            try { service.Login("admin-check","test-password"); throw new Exception("占用目标时意外成功"); }
            catch (IOException error)
            {
                Console.WriteLine("NET48 HRESULT=0x"+((uint)error.HResult).ToString("X8")+" "+error.Message);
                Check(File.ReadAllText(file)==original && service.CurrentSession.Version==version,"文件被占用时旧内容和会话保留");
            }
        }
        Check(Directory.GetFiles(root,"*.tmp").Length==0,"失败清理临时文件");
    }
    // 正式 Host 的默认调试身份只驻留本进程；不制造默认密码或覆盖账号库。
    private static void StartupAdministrator()
    {
        string root=Path.Combine(Path.GetTempPath(),"motion-startup-admin-"+Guid.NewGuid().ToString("N"));
        string file=Path.Combine(root,"accounts.json");
        var service=new LocalIdentityService(root);
        service.BeginLocalAdministratorSession();
        var current=service.CurrentSession;
        Check(current!=null && current.IsLocalAdministrator && current.Role==IdentityRole.Administrator
            && service.IsCurrent(current.Version,IdentityPermission.Configure)
            && service.IsCurrent(current.Version,IdentityPermission.Run),"本机调试管理员会话及设备权限");
        Check(!File.Exists(file) && !service.IsInitialized,"默认调试身份不得创建账号文件");
        try { service.BeginLocalAdministratorSession(); throw new Exception("重复创建调试会话"); }
        catch(InvalidOperationException) { }
        try { service.Login("missing","password"); throw new Exception("未建库时接受密码登录"); }
        catch(InvalidOperationException) { }
        try { service.CardLogin("card"); throw new Exception("未建库时接受刷卡登录"); }
        catch(InvalidOperationException) { }
        try { service.CreateUser("other","password",IdentityRole.Technician); throw new Exception("未建库时创建普通账号"); }
        catch(InvalidOperationException) { }
        Check(!File.Exists(file),"未初始化账号库时失败操作不得写入无效文件");
        service.Logout(current.Version);
        Check(service.CurrentSession==null && !service.IsCurrent(current.Version,IdentityPermission.Configure)
            && !File.Exists(file),"调试身份退出后旧许可失效且不写入账号文件");
        Check(new LocalIdentityService(root).CurrentSession==null,"调试身份不得跨进程延续");

        service.Setup("admin-check","password","recovery");
        string before=File.ReadAllText(file);
        var reopened=new LocalIdentityService(root);
        reopened.BeginLocalAdministratorSession();
        Check(reopened.CurrentSession.IsLocalAdministrator && reopened.Can(IdentityPermission.ManageUsers),"已建库后仍可进入调试管理员");
        reopened.Logout(reopened.CurrentSession.Version);
        Check(File.ReadAllText(file)==before,"临时管理员退出不改写原账号库");
        reopened.Login("admin-check","password");
        Check(!reopened.CurrentSession.IsLocalAdministrator,"正式账号登录必须替换调试身份");
        Console.WriteLine("PASS 本机调试管理员仅驻留进程、权限有效且账号库保持完整");
    }

    private static void PagePermissions()
    {
        string root=Path.Combine(Path.GetTempPath(),"motion-page-permissions-"+Guid.NewGuid().ToString("N"));
        var service=new LocalIdentityService(root);
        Check(service.PagePermissionDefinitions.Count==25 && service.PagePermissionDefinitions.Count(x=>x.Locked)==3,"25 个稳定页面及 3 个固定入口");
        Check(service.CanPageRole(IdentityRole.Technician,"station") && !service.CanPageRole(IdentityRole.Technician,"project")
            && service.CanPageRole(IdentityRole.Engineer,"project") && !service.CanPageRole(IdentityRole.Engineer,"permissions")
            && service.CanPageRole(IdentityRole.Administrator,"permissions") && !service.CanPageRole(IdentityRole.Administrator,"missing"),"原型默认矩阵及未知页面拒绝");
        service.BeginLocalAdministratorSession();
        Check(service.CanPage("project") && OperatorPermissionCheck.Capture(service,IdentityPermission.Configure,"project")
            ==service.CurrentSession.Version,"未建正式账号时本机调试管理员仍可使用默认权限");
        service.Logout(service.CurrentSession.Version);
        service.Setup("admin-check","test-password","test-recovery");
        service.Login("admin-check","test-password");
        long session=service.CurrentSession.Version;
        int changed=0;service.Changed+=(sender,args)=>changed++;
        var matrix=service.GetPagePermissions().ToList();
        matrix.Single(x=>x.PageId=="station").Technician=false;
        Check(service.CanPageRole(IdentityRole.Technician,"station"),"外部修改快照不得修改现行权限");
        service.SavePagePermissions(matrix,0,session);
        long afterSave=service.CurrentSession.Version;
        Check(service.PagePermissionRevision==1 && !service.CanPageRole(IdentityRole.Technician,"station")
            && service.CanPageRole(IdentityRole.Administrator,"station") && changed==1
            && service.Events[0].Action=="修改页面权限" && afterSave!=session
            && !service.IsCurrent(session,IdentityPermission.Run,"station"),"保存后更新版本、事件及通知并撤销在途许可");
        Check(OperatorPermissionCheck.Capture(service,IdentityPermission.Run,"station")==afterSave,"动作和页面联合准入");
        OperatorPermissionCheck.Ensure(service,afterSave,IdentityPermission.Run,"station");
        try { OperatorPermissionCheck.Ensure(service,session,IdentityPermission.Run,"station");throw new Exception("旧页面许可仍有效"); } catch(InvalidOperationException) { }
        var reopened=new LocalIdentityService(root);
        Check(reopened.PagePermissionRevision==1 && !reopened.CanPageRole(IdentityRole.Technician,"station")
            && reopened.CanPageRole(IdentityRole.Administrator,"permissions"),"页面权限持久化与固定入口");
        try { service.SavePagePermissions(matrix,0,afterSave);throw new Exception("旧权限版本被接受"); } catch(InvalidOperationException) { }
        Check(service.PagePermissionRevision==1,"版本冲突不写入");
        var invalid=service.GetPagePermissions().ToList();
        invalid.Single(x=>x.PageId=="permissions").Technician=true;
        try { service.SavePagePermissions(invalid,1,afterSave);throw new Exception("固定入口被修改"); } catch(InvalidOperationException) { }
        try { service.SavePagePermissions(matrix.Take(24).ToList(),1,afterSave);throw new Exception("不完整矩阵被接受"); } catch(InvalidOperationException) { }
        service.Login("admin-check","test-password");
        try { service.SavePagePermissions(matrix,1,afterSave);throw new Exception("旧登录会话被接受"); } catch(InvalidOperationException) { }
        Check(service.PagePermissionRevision==1 && changed==2,"拒绝操作不改动权限；重新登录仅产生身份通知");
        Console.WriteLine("PASS 页面权限默认值、快照、持久化、固定入口与并发版本："+root);
    }

    private static void Run()
    {
        string root=Path.Combine(Path.GetTempPath(),"motion-identity-check-"+Guid.NewGuid().ToString("N"));
        var service=new LocalIdentityService(root);
        Check(!service.IsInitialized && service.Can(IdentityPermission.Stop) && !service.Can(IdentityPermission.Run),"初始权限");
        service.Setup("admin-check","test-password","test-recovery");
        service.Login("admin-check","test-password");
        Check(service.Can(IdentityPermission.ManageUsers),"管理员");
        service.CreateUser("tech-check","test-pass-2",IdentityRole.Technician);
        VerifySessionPermitDoesNotWaitForCredentialStorage(service);
        string tech=service.Users.Single(x=>x.Name=="tech-check").Id;
        service.BindCard(tech,"test-card");
        long previous=service.CurrentSession.Version;
        try { service.Login("tech-check","wrong"); throw new Exception("错误密码被接受"); } catch(InvalidOperationException) { }
        Check(service.CurrentSession.Version==previous,"失败后保持会话");
        Check(!service.Events.Any(x=>x.Action=="切换退出"),"失败的切换不能记录退出");
        service.CardLogin("test-card");
        Check(service.Can(IdentityPermission.Manual) && !service.Can(IdentityPermission.Configure) && !service.IsCurrent(previous,IdentityPermission.Run),"卡登录与会话切换");
        bool stalePublished = false;
        try { service.ExecuteIfCurrent(previous, IdentityPermission.Run, () => stalePublished = true); throw new Exception("旧会话仍发布许可"); } catch (InvalidOperationException) { }
        Check(!stalePublished, "账号切换后旧身份不得发布许可");
        try { OperatorPermissionCheck.Ensure(service, previous, IdentityPermission.Run); throw new Exception("旧会话被接受"); } catch (InvalidOperationException) { }
        try { OperatorPermissionCheck.Capture(service, IdentityPermission.Configure); throw new Exception("技术员取得配置权限"); } catch (InvalidOperationException) { }
        try { OperatorPermissionCheck.Capture(null, IdentityPermission.Manual); throw new Exception("缺失身份服务被接受"); } catch (InvalidOperationException) { }
        long manualVersion = OperatorPermissionCheck.Capture(service, IdentityPermission.Manual);
        OperatorPermissionCheck.Ensure(service, manualVersion, IdentityPermission.Manual);
        Check(service.Events[0].Action=="刷卡登录" && service.Events[0].Name=="tech-check"
            && service.Events[1].Action=="切换退出" && service.Events[1].Name=="admin-check","成功切换应同时记录退出与登录");
        service.Login("admin-check","test-password");
        try { OperatorPermissionCheck.Ensure(service, manualVersion, IdentityPermission.Manual); throw new Exception("切换账号后旧操作仍获准"); } catch (InvalidOperationException) { }
        service.UnbindCard(tech);
        try { service.CardLogin("test-card"); throw new Exception("解绑卡仍可登录"); } catch(InvalidOperationException) { }
        service.SetEnabled(tech,false);
        try { service.SetEnabled(service.CurrentSession.Id,false); throw new Exception("最后管理员被停用"); } catch(InvalidOperationException) { }
        string text=File.ReadAllText(Path.Combine(root,"accounts.json"));
        Check(!text.Contains("test-password") && !text.Contains("test-card") && !text.Contains("test-recovery"),"不保存明文");
        var reopened=new LocalIdentityService(root);
        Check(reopened.IsInitialized && reopened.CurrentSession==null,"独立重启及会话");
        reopened.Recover("admin-check","test-recovery","new-password");
        reopened.Login("admin-check","new-password");
        for (int i=0; i<5; i++) { try { reopened.Login("admin-check","bad-password"); } catch(InvalidOperationException) { } }
        try { reopened.Login("admin-check","new-password"); throw new Exception("错误次数限制未生效"); } catch(InvalidOperationException) { }
        Check(reopened.CurrentSession != null && reopened.CurrentSession.Name=="admin-check","锁定时保留原会话");
        string corrupt=Path.Combine(root,"corrupt"); Directory.CreateDirectory(corrupt); File.WriteAllText(Path.Combine(corrupt,"accounts.json"),"{}");
        try { new LocalIdentityService(corrupt); throw new Exception("损坏账号库被重建"); } catch(InvalidDataException) { }
        Console.WriteLine("PASS 本机身份、会话切换、角色、刷卡、恢复与隔离存储："+root);
    }
    // 账号文件锁模拟认证或磁盘迟滞；内存许可不应被这把锁拖住。
    private static void VerifySessionPermitDoesNotWaitForCredentialStorage(LocalIdentityService service)
    {
        var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { new IdleCard() }),
            new MachineAlarmService(), new IdleSafety()) { OperatorIdentity = service };
        object storageGate = typeof(LocalIdentityService).GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(service);
        using (var held = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            Task holder = Task.Run(() => { lock (storageGate) { held.Set(); release.Wait(); } });
            if (!held.Wait(TimeSpan.FromSeconds(3))) throw new Exception("账号存储锁测试未就绪");
            long version = service.CurrentSession.Version;
            Task permitted = Task.Run(() => service.ExecuteIfCurrent(version, IdentityPermission.Run, () => { }));
            bool timely = permitted.Wait(TimeSpan.FromSeconds(2));
            Task<Task> stopRequest = Task.Factory.StartNew(() => runtime.StopAutomaticProductionAsync(CancellationToken.None),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            bool stopEntered = stopRequest.Wait(TimeSpan.FromSeconds(2));
            release.Set();
            holder.GetAwaiter().GetResult();
            permitted.GetAwaiter().GetResult();
            try { stopRequest.GetAwaiter().GetResult().GetAwaiter().GetResult(); }
            catch (InvalidOperationException error) { Check(error.Message.Contains("连接"),"未连接时停止反馈明确"); }
            Check(timely, "内存许可不等待账号存储锁");
            Check(stopEntered, "停止登记不等待账号存储锁");
        }
    }
    // 不连接设备，仅提供 Runtime 所需的空卡和安全状态。
    private sealed class IdleCard : IMotionCard
    {
        public string ControllerId => "identity-check";
        public bool IsConnected => false;
        public IReadOnlyCollection<IAxis> Axes => new IAxis[0];
        public Task ConnectAsync(CancellationToken token) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken token) => Task.CompletedTask;
    }
    private sealed class IdleSafety : IMachineSafetyStatus
    { public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token) => Task.FromResult(false); }
    // 失败时保留测试目录作为证据。
    private static void Check(bool condition,string description) { if(!condition) throw new Exception("失败："+description); }
}
