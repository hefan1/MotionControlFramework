using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MotionControl.EquipmentProjects.Communications;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.MachineProject.Checks
{
    internal static partial class Program
    {
        private static int RunCommunicationConfigurationChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "MotionCommunicationConfig-" + Guid.NewGuid().ToString("N"));
            try
            {
                const string machineId = "Machine01";
                var files = new MachineConfigurationStore(root);
                var service = new MachineCommunicationConfigurationStore(files);
                MachineCommunicationConfiguration draft = service.Load(machineId);
                CommunicationCheck(draft.Revision == 0 && draft.Connections.Count == 0
                    && !File.Exists(Path.Combine(files.GetMachineDirectory(machineId), "Parameters", "Communication.json")),
                    "空设备配置被误认为已经保存。");

                draft.Connections.Add(new CommunicationConnectionConfiguration
                {
                    Id = "Server", Name = "相机测试对端", Transport = "tcp-server", Host = "127.0.0.1", Port = 5030
                });
                draft.Connections.Add(new CommunicationConnectionConfiguration
                {
                    Id = "Camera", Name = "相机", Transport = "tcp-client", Host = "127.0.0.1", Port = 5030,
                    LocalPeerId = "Server"
                });
                draft.Templates.Add(new CommunicationTemplateConfiguration
                {
                    Id = "Trigger", Name = "触发", ConnectionId = "Camera", Request = "TRG {RequestId}", Response = "OK"
                });
                CommunicationCheck(MachineCommunicationConfigurationValidator.Validate(draft).Count == 0,
                    "有效连接与模板被拒绝。");
                draft.Connections[0].Port = 70000;
                CommunicationCheck(MachineCommunicationConfigurationValidator.Validate(draft)
                    .Any(issue => issue.Contains("端口") && issue.Contains("1–65535")),
                    "无效端口没有显示具体范围。");
                draft.Connections[0].Port = 5030;
                draft.Connections[0].Host = "";
                CommunicationCheck(MachineCommunicationConfigurationValidator.Validate(draft)
                    .Any(issue => issue.Contains("地址") && !issue.Contains("端口")),
                    "无效地址没有单独说明。");
                draft.Connections[0].Host = "127.0.0.1";
                CommunicationCheck(service.Save(machineId, draft) == null, "首次保存不应产生旧文件备份。");
                MachineCommunicationConfiguration saved = service.Load(machineId);
                CommunicationCheck(saved.Revision == 1 && saved.Connections.Count == 2
                    && saved.Templates.Single().ConnectionId == "Camera", "保存后重开丢失配置或版本。");

                draft.Templates[0].ConnectionId = "Missing";
                CommunicationFailure(() => service.Save(machineId, draft), "所属连接不存在");
                draft.Templates[0].ConnectionId = "Camera";
                CommunicationFailure(() => service.Save(machineId, draft), "重新读取");
                saved.Connections[1].LocalPeerId = "Missing";
                CommunicationFailure(() => service.Save(machineId, saved), "本地对端不存在");
                saved.Connections[1].LocalPeerId = "Server";
                saved.Connections[1].Port = 5031;
                CommunicationFailure(() => service.Save(machineId, saved), "本地对端类型");
                saved.Connections[1].Port = 5030;
                saved.Connections.Add(new CommunicationConnectionConfiguration
                {
                    Id = "ModbusServer", Name = "Modbus 本地服务端", Transport = "modbus-tcp",
                    Host = "127.0.0.1", Port = 1502, Role = "server", UnitId = 1
                });
                saved.Connections.Add(new CommunicationConnectionConfiguration
                {
                    Id = "ModbusClient", Name = "Modbus 本地客户端", Transport = "modbus-tcp",
                    Host = "127.0.0.1", Port = 502, Role = "client", UnitId = 1,
                    LocalPeerId = "ModbusServer"
                });
                CommunicationFailure(() => service.Save(machineId, saved), "本地对端类型");
                saved.Connections[3].Port = 1502;
                string lockPath = Path.Combine(files.GetMachineDirectory(machineId), "Runtime", "Communication.save.lock");
                using (new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    CommunicationFailure(() => service.Save(machineId, saved), "另一窗口正在保存");
                string backup = service.Save(machineId, saved);
                CommunicationCheck(File.Exists(backup) && service.Load(machineId).Revision == 2,
                    "再次保存未生成备份或递增版本。");

                string path = Path.Combine(files.GetMachineDirectory(machineId), "Parameters", "Communication.json");
                File.WriteAllText(path, "{\"schemaVersion\":1,\"revision\":2,\"connections\":[],\"templates\":[],\"unrecognized\":true}", Encoding.UTF8);
                CommunicationFailure(() => service.Load(machineId), "不支持的字段");
                CommunicationFailure(() => service.Save(machineId, saved), "不支持的字段");
                CommunicationCheck(File.ReadAllText(path).Contains("unrecognized"), "坏配置被静默覆盖。");
                File.WriteAllText(path, "{\"revision\":2,\"connections\":[],\"templates\":[]}", Encoding.UTF8);
                CommunicationFailure(() => service.Load(machineId), "缺少整数 schemaVersion");
                File.WriteAllText(path, "{\"schemaVersion\":2,\"revision\":2,\"connections\":[],\"templates\":[]}", Encoding.UTF8);
                CommunicationFailure(() => service.Load(machineId), "只支持通讯配置 schemaVersion=1");
                Console.WriteLine("[通过] 通讯配置校验、引用、版本、备份和损坏拒绝。未建立协议连接。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("[失败] 通讯工程配置：" + error);
                return 1;
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static void CommunicationCheck(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void CommunicationFailure(Action action, string expected)
        {
            try { action(); }
            catch (Exception error)
            {
                if (error.Message.Contains(expected)) return;
                throw new InvalidOperationException("拒绝原因不符：" + error.Message, error);
            }
            throw new InvalidOperationException("应拒绝但已经接受：" + expected);
        }
    }
}
