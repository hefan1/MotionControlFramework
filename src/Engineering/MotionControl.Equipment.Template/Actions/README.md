# 设备专属具名动作

工艺顺序、等待和工位协作写在任务列表中。任务需要调用设备专属代码时，设备项目提供一个稳定动作 ID、参数声明和处理函数，Host 在 `HostDeviceActionRegistration.Create()` 中显式登记。工程包只保存动作 ID 与参数，不包含或加载 C# 程序集；缺少登记的动作会在工程预检时拒绝。

下面是只读反馈的最小示意。实际设备应把输入名改为工程中的逻辑 DI，并让确认结果基于真实有效反馈：

```csharp
using System.Threading.Tasks;
using MotionControl.TaskEngine.Device.Actions;

// 放在 HostDeviceActionRegistration.Create() 的 var actions = new DeviceActionRegistry() 之后。
actions.Register(
    new DeviceActionDescriptor(
        "device.verifyPartPresent", "确认工位有料",
        new DeviceActionParameterDescriptor[0],
        new string[0], new string[0]),
    (context, cancellationToken) =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool? present = context.Device.ReadInput("PartPresent");
        return Task.FromResult(present == true
            ? DeviceActionResult.Confirmed
            : DeviceActionResult.Unconfirmed("PartPresent 输入未确认有料。"));
    });
```

任务中的单个节点引用这个 ID：

```json
{
  "kind": "DeviceAction",
  "id": "verify-part",
  "name": "确认工位有料",
  "timeoutMs": 1000,
  "actionId": "device.verifyPartPresent",
  "parameters": {}
}
```

需要运动或写 IO 的动作，应通过 `context.Device` 进入实际设备控制口，遵循当前状态、控制权、互锁及反馈检查。取消时等停止与收尾得到确认，再返回 `Stopped`；反馈未知或收尾失败返回 `Unconfirmed` 或抛出包含原因的异常，不能报告 `Confirmed`。动作之间的顺序仍由任务列表表达，不在具名动作中建立另一套工位流程。
