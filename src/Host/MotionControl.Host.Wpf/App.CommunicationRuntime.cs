using System;
using System.Linq;
using MotionControl.Communications;
using MotionControl.EquipmentProjects.Communications;
using MotionControl.EquipmentProjects.Wpf.Communications;
using MotionControl.Framework.Runtime.Identity;
using Newtonsoft.Json;

namespace MotionControl.Host.Wpf
{
    /// <summary>Host 拥有通讯会话；页面仅调用独立运行时。状态读取回到 UI 线程，实际发送前重新核对。</summary>
    public partial class App
    {
        private CommunicationRuntime _communicationRuntime;
        private LocalIdentityService _communicationIdentityService;
        private long? _communicationIdentityVersion;
        private long _communicationPermissionRevision;

        private CommunicationConfigurationView CreateCommunicationConfigurationPage()
        {
            DisposeCommunicationRuntime();
            _communicationIdentityService = _mainWindow.IdentityService;
            _communicationIdentityVersion = _communicationIdentityService.CurrentSession?.Version;
            _communicationPermissionRevision = _communicationIdentityService.PagePermissionRevision;
            _communicationIdentityService.Changed += CommunicationIdentity_Changed;
            _communicationRuntime = new CommunicationRuntime(GetCommunicationOperationBlockReason, GetCommunicationConfigurationBlockReason);
            return new CommunicationConfigurationView(new CommunicationConfigurationWorkspace(this), _communicationRuntime);
        }

        private string GetCommunicationOperationBlockReason()
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return "软件正在关闭，不能建立或使用通讯连接。";
            if (!Dispatcher.CheckAccess())
                return Dispatcher.Invoke(new Func<string>(GetCommunicationOperationBlockReason));
            InvalidateCommunicationIfIdentityChanged();
            if (_mainWindow?.IdentityService?.Can(IdentityPermission.Configure) != true)
                return "当前用户没有通讯工程操作权限。";
            if (!_mainWindow.IdentityService.CanPage("communication"))
                return "当前用户没有通讯配置页面的操作权限。";
            // 当前入口为工程联机调试，沿用配置页的设备停止、断连和恢复门禁。
            // 设备任务的通讯动作应由任务运行时提供自己的动作准入，不能借用调试入口绕开。
            return GetPreparationUpdateBlockedReason();
        }

        private void InvalidateCommunicationRuntime(string reason)
            => _communicationRuntime?.InvalidateAll(reason);

        private string GetCommunicationConfigurationBlockReason(CommunicationConnectionConfiguration expected)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return "软件正在关闭，不能复核通讯配置。";
            if (!Dispatcher.CheckAccess())
                return Dispatcher.Invoke(new Func<string>(() => GetCommunicationConfigurationBlockReason(expected)));
            try
            {
                var saved = new MachineCommunicationConfigurationStore(_configurationStore).Load(MachineId)
                    .Connections.SingleOrDefault(item => string.Equals(item.Id, expected.Id, StringComparison.OrdinalIgnoreCase));
                if (saved == null) return "已保存通讯连接已删除，请重新读取配置。";
                if (!string.Equals(JsonConvert.SerializeObject(saved), JsonConvert.SerializeObject(expected), StringComparison.Ordinal))
                    return "已保存通讯配置已变化，请重新读取并连接，禁止向旧端点发送。";
                return null;
            }
            catch (Exception error) { return "无法复核已保存通讯配置：" + error.Message; }
        }

        private void DisposeCommunicationRuntime()
        {
            if (_communicationIdentityService != null)
                _communicationIdentityService.Changed -= CommunicationIdentity_Changed;
            _communicationIdentityService = null;
            _communicationIdentityVersion = null;
            _communicationRuntime?.Dispose();
            _communicationRuntime = null;
        }

        private void CommunicationIdentity_Changed(object sender, EventArgs e)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(InvalidateCommunicationIfIdentityChanged));
                return;
            }
            InvalidateCommunicationIfIdentityChanged();
        }

        private void InvalidateCommunicationIfIdentityChanged()
        {
            if (_communicationIdentityService == null) return;
            long? version = _communicationIdentityService.CurrentSession?.Version;
            long revision = _communicationIdentityService.PagePermissionRevision;
            if (version == _communicationIdentityVersion && revision == _communicationPermissionRevision) return;
            _communicationIdentityVersion = version;
            _communicationPermissionRevision = revision;
            InvalidateCommunicationRuntime("操作身份或页面授权已变化，请重新连接通讯设备。");
        }
    }
}
