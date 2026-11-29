using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Collections.Generic;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Host.Wpf
{
    // 只编入正式身份页面代码，用隔离控件承接窗口依赖；不连接控制器或读取正式账号。
    public partial class MainWindow : Window
    {
        private string _currentPageResourceKey = "密码登录";
        private readonly TextBlock CurrentIdentityText = new TextBlock();
        private readonly ContentControl ManualDebugContent = new ContentControl();
        private readonly Border PagePlaceholder = new Border();
        private readonly TextBlock PageDescription = new TextBlock();
        private void UpdatePageContent() { }
        internal void UseIdentity(LocalIdentityService service)
        { IdentityService=service; _identitySession=service.CurrentSession; _identityInitialized=true; _identitySnapshotReady=true; }
        internal Task Execute(string title, Func<Action> prepare, IdentityPermission? required = null)
        { return RunIdentityActionAsync(title,prepare,required); }
        internal string ResultMessage => _identityMessage;
        internal void SnapshotSession() { _identitySession=IdentityService.CurrentSession; }
        internal Panel MakeCardPage() { var panel=new StackPanel(); BuildCardPage(panel); return panel; }
        internal bool Busy => _identityBusy;
    }

    internal static class Program
    {
        // 在 Dispatcher 消息循环中等待异步任务，避免测试自身阻塞界面线程。
        private static void Wait(Task task)
        {
            var frame=new DispatcherFrame();
            task.ContinueWith(_=>Dispatcher.CurrentDispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }
        private static void Check(bool value,string description) { if(!value) throw new Exception("失败："+description); }
        [STAThread]
        private static void Main()
        {
            try { Run(); Console.WriteLine("PASS 身份页面后台调度、重复提交、失败和会话切换"); }
            catch(Exception error) { Console.Error.WriteLine(error.ToString()); Environment.ExitCode=1; }
        }
        private static void Run()
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            string root=Path.Combine(Path.GetTempPath(),"motion-identity-ui-check-"+Guid.NewGuid().ToString("N"));
            var service=new LocalIdentityService(root); service.Setup("admin-a","password-a","recovery-code");
            service.Login("admin-a","password-a"); service.CreateUser("admin-b","password-b",IdentityRole.Administrator);
            var window=new MainWindow(); window.UseIdentity(service);
            object gate=typeof(LocalIdentityService).GetField("gate",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(service);
            int prepared=0; bool stopHandled=false; long version=service.CurrentSession.Version;
            Monitor.Enter(gate);
            Task running;
            try
            {
                running=window.Execute("保存账号",()=>{prepared++;return ()=>service.CreateUser("queued-user","password-c",IdentityRole.Technician,version);},IdentityPermission.ManageUsers);
                Task duplicate=window.Execute("保存账号",()=>{prepared++;return ()=>{};},IdentityPermission.ManageUsers);
                Wait(duplicate);
                Dispatcher.CurrentDispatcher.BeginInvoke(new Action(()=>stopHandled=true),DispatcherPriority.Send);
                var frame=new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(new Action(()=>frame.Continue=false),DispatcherPriority.Background); Dispatcher.PushFrame(frame);
                Check(stopHandled,"账号后台排队时 Dispatcher 仍处理停止入口");
                Check(prepared==1,"重复点击不重复准备和提交");
                service.Login("admin-b","password-b");
            }
            finally { Monitor.Exit(gate); }
            Wait(running);
            Check(service.CurrentSession.Name=="admin-b" && !service.Users.Any(x=>x.Name=="queued-user"),"排队旧身份不可借用新身份");
            Check(window.ResultMessage.Contains("失败"),"过期身份后台操作返回失败提示");
            window.SnapshotSession(); long current=service.CurrentSession.Version;
            Task failed=window.Execute("账号管理",()=>()=>service.CreateUser("admin-b","password-c",IdentityRole.Technician,current),IdentityPermission.ManageUsers);
            Wait(failed);
            Check(service.CurrentSession.Version==current && window.ResultMessage.Contains("失败"),"后台异常保留原会话");
            Panel cardPage=window.MakeCardPage();
            var card=Find<PasswordBox>(cardPage).Single();
            var cardLogout=Find<Button>(cardPage).Single(x => (string)x.Content=="刷卡登出");
            card.Password="unbound-test-card";
            cardLogout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(card.Password=="","刷卡登出立即清空输入");
            var timeout=DateTime.UtcNow.AddSeconds(15);
            while(window.Busy && DateTime.UtcNow<timeout)
            {
                var frame=new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(new Action(()=>frame.Continue=false),DispatcherPriority.Background); Dispatcher.PushFrame(frame);
                Thread.Sleep(10);
            }
            Check(!window.Busy && service.CurrentSession.Version==current && window.ResultMessage.Contains("失败"),"错误卡登出保留原会话");
            service.Logout(current); window.SnapshotSession();
            var loggedOutPage=window.MakeCardPage();
            var loggedOutCard=Find<PasswordBox>(loggedOutPage).Single();
            var loggedOutButton=Find<Button>(loggedOutPage).Single(x=>(string)x.Content=="刷卡登出");
            loggedOutCard.Password="unbound-test-card";
            var eventStore=typeof(UIElement).GetProperty("EventHandlersStore",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(loggedOutButton);
            var getHandlers=eventStore.GetType().GetMethod("GetRoutedEventHandlers",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
            var handlers=(RoutedEventHandlerInfo[])getHandlers.Invoke(eventStore,new object[] { Button.ClickEvent });
            var handlerTarget=handlers.Single().Handler.Target;
            var prepare=(Func<Action>)handlerTarget.GetType().GetFields(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)
                .Single(field=>field.FieldType==typeof(Func<Action>)).GetValue(handlerTarget);
            try { prepare(); throw new Exception("未登录刷卡登出未被拒绝"); }
            catch (InvalidOperationException error) { Check(error.Message.Contains("登录"),"未登录提示"); }
            Check(loggedOutCard.Password=="","未登录刷卡登出清空输入");
            Console.WriteLine("隔离账号目录："+root);
        }
        private static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T result) yield return result;
            foreach (object child in LogicalTreeHelper.GetChildren(root))
                if(child is DependencyObject element) foreach(var item in Find<T>(element)) yield return item;
        }
    }
}
