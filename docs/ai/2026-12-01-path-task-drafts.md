# 多段轨迹任务草稿与正式执行

日期：2026-12-01。批准基线为 `backups/browser-prototype/second-round-f01-f02-f06-worktree/interpolation-page.js` 中“保存到任务库草稿 / 更新任务中的轨迹”。此次仅扩展插补、任务配置和相应契约；未修改四个保护页面、MainWindow.xaml、十三轴专用模型或夹位流程。窗口观察由主会话统一完成。

## 实现与操作

插补页填写任务名称及起点允许误差，添加并确认轨迹段后保存。首次保存创建任务库草稿；后续可更新该草稿，或另存为新任务。选择已发布任务中的轨迹时，可“读取所选任务轨迹”，修改已添加段后更新原工步草稿。旧单段直线可以被真实路径节点替换；变量/示教绑定不会猜测转换为本页数值。读取入口在没有任何本地段时仍显示。

保存服务为 `CoordinatedPathTaskDraftStore`，复用 `TaskWorkspaceStore` 的编辑锁与草稿签名，同时核对来源文件签名、原任务修订和所选节点内容。只局部替换目标节点，保留其他节点、任务与清单，同时沿用原节点名称、时限与超时报警关联；原资源范围缺少新轴/DO时明确拒绝，要求先核对任务配置。后台保存前再次核对权限、原连接、当前工程与保存服务。保存不改变运行文件或已发布会话；须在任务配置检查、应用并重新读取后才进入正式执行。

新增 `CoordinatedPath` 真实任务节点，严格JSON格式、静态几何与范围检查、实际后端能力检查、轴/DO资源声明和工程引用投影均已接入。任务监控及编辑器显示明确中文类型、起点、段数和不可重放说明；完整段参数在插补页编辑。自动端口与手动页复用 `MachineTaskDevice.CoordinatedPath`，自动流程不依赖持续登录的屏幕人员令牌；执行器仍须取得正式整机会话和完整路径资源。仅Virtual后端明确声明支持，未知后端不能保存为当前可执行路径。

能力为同卡有序两根毫米轴，直线、圆弧、空移，绝对/相对终点及圆心，段起点和停稳终点的逻辑DO。每段到位停稳，不提供连续缓冲或段间平滑。空移使用同组直线与所填参数，不自动改变DO。保存起点和允许误差在任何运动/DO前核对，不自动移动到起点。圆弧、极值范围、真实反馈、硬限位、实时急停及输出写后回读沿用本轮同一核心。

## 停止与中断证据

执行器整段持有两根轴和所有边界DO资源。取消、终止、暂停或报警先停止/结算当前段与在途输出，阻止后段；无法确认时保留原安全隔离。即使受控停稳，部分运动和DO可能已发生，中断路径也不能自动重放，明确保留整条资源组及核查原因。顶栏对这种状态显示“资源继续保留”和具体不可重放原因，不冒充可继续暂停。现场核查与资源恢复仍走既有正式入口，旧路径会话不可直接重用。

同字段复核另补两项明确缺陷：路径节点原来校验/投影了超时报警代码却未实际上报；轨迹更新也会丢掉页面未编辑的原报警关联。均用失败检查确认后修复。现在本路径节点自己的活动时限到期时先结算运动/输出并隔离资源，再由现有同源报警入口上报指定代码；更新保留原任务已配置的时限与报警列表，包括从旧单段直线改为路径的情况。

追加检查复现了暂停竞态：同会话较早的停止回调同步等待1.2秒，旧路径在暂停意图已冻结后继续进入后段圆弧。修复使用 `TaskPathStopRequest`：任务冻结时仅同步写内存标记，不调用设备或取消回调；路径在各边界和实际派发前核对该标记，执行器在锁外轮询取消当前段并等待真实停止。修复前红、修复后绿，并未放宽恢复/资源检查。

执行图形在实际提交时冻结。完成后实时坐标变化不再重建历史起点，并显示“上次执行路径”；仅选中查看某段保留历史，真正编辑后按新草稿重画。执行按钮同时使用现有设备准备阻断原因以及模式、资源与起点提示，实际入口继续实时复核。

## 已运行检查

- 路径专项最终完整26组，失败0；其中原运动17组、任务草稿/执行9组。覆盖保存→应用→正式自动直线/相对圆弧/空移/DO、运行中退出登录、并发草稿及来源/修订拒绝、JSON/能力/资源/投影、起点不符零动作、暂停/报警不重放、在途DO/迟到圆弧终止、暂停意图竞态和超时报警上报/保留。
- MachineDevice默认56组，失败0。保留原在途派发、资源隔离、反馈未知、停止失败、急停和到位容差检查；未据此宣称独立历史暂停取消专项已修复。
- 现有OperatorPages `--interpolation-page` 通过，随后默认77组集成检查0失败（77条“运行”，82条“通过”记录；内部关闭检查另有通过记录，不能计作82个独立组）。新增真实保存按钮落盘、历史起点不随反馈改变、仅查看段不丢几何、编辑清历史、旧页面拒绝覆盖以及首次读取入口可达的实际控件断言。该项不打开桌面窗口，不能代替正式Host视觉验收。
- 最新正式Host Release最终集成构建通过，0警告0错误，包含停止意图、超时关联报警及保存保留修复，也纳入同伴共享机构null配置保留/名称显示两项窄修。产品源码已冻结；正式窗口观察由主会话汇总。
- 统一构建后按主会话要求仅复验路径26组与共享机构专项，均通过，未重复默认整套。共享机构首次专项失败于名称切换，原负责人确认标准UI、Host、检查目录仍为同一旧DLL（SHA256 `FA61DD2271ABEAA9E705392D551A0DB4537185593A692A5F1AED18FC29F87890`），与修复后独立绿色产物不同。未改源码/断言，仅强制重编译标准TaskEngine.Wpf Release，再刷新Host与检查依赖后，原专项通过；包括null保留、名称切换及原资源互斥/停止检查。
  刷新后三处标准DLL SHA256均为 `23C7C9F429CA60513A3D0EF6D29323ABECFCEF3BC9C3CB0581EDE0B5EEC4E8E4`。原负责人另确认刷新前后的Capture方法IL不同，排除仅PDB或输出路径造成整DLL哈希差异的解释。

```powershell
# 验证仓库
dotnet build tools/MotionControl.VirtualController/MotionControl.VirtualController.csproj -c Release
dotnet run --project tools/MotionControl.CoordinatedPath.Checks/MotionControl.CoordinatedPath.Checks.csproj -c Release -p:MotionControlIncludeOfflineSupport=true
dotnet run --project tools/MotionControl.MachineDevice.Checks/MotionControl.MachineDevice.Checks.csproj -c Release -p:MotionControlIncludeOfflineSupport=true
# 先构建过最新正式Host后，复用已构建产品依赖
dotnet run --project tools/MotionControl.OperatorPages.Checks/MotionControl.OperatorPages.Checks.csproj -c Release -p:BuildProjectReferences=false -- --interpolation-page
# 产品仓库，正式窗口关闭后
dotnet build src/Host/MotionControl.Host.Wpf/MotionControl.Host.Wpf.csproj -c Release --no-restore
```

忽略目录的完整日志：`artifacts/coordinated-path-with-task-drafts-final.log`、`path-task-machine-device-regression.log`、`interpolation-page-task-drafts.log`、`operator-pages-with-path-drafts.log`。最新统一构建与指定分支复验日志为 `host-release-path-and-shared-final.log`、`task-engine-wpf-release-forced-final.log`、`coordinated-path-release-final-26.log`、`shared-mechanisms-release-final.log`，不重复默认整套。暂停竞态红绿证据为 `path-task-pause-intent-red.log` 与 `path-task-pause-intent-green.log`；超时字段红绿证据为 `path-task-timeout-alarm-red.log`、`path-task-timeout-alarm-green.log`、`path-task-timeout-metadata-red.log` 和通过9组的 `path-task-drafts-final-nine.log`。测试设备目录、身份与草稿均保留供核查；每个本工具启动的控制器在逐轴停止并回读确认后关闭。软件结果不替代实物卡、机械安全回路或现场时序验收。
