# 工位配置页：本地原型对照与正式 Host 验证

## 对照来源

- 使用用户确认的本地浏览器原型源码快照：`F:\Work\运动控制框架\backups\browser-prototype\second-round-f01-f02-f06-worktree`，提交 `73e5b5de5038fde1325a47c1cec3a007ea14daaa`。
- 本轮内置浏览器不可用，因此未把实时浏览器画面标为已验收；对照依据是上述源码中的工位配置页面及交互。

## 落地范围

- 正式 WPF 工位页保持原有应用骨架，顶部主操作、状态卡、工位列表和所选工位草稿设置按原型组织。列表支持搜索、无结果提示、筛选时保留右侧所选工位，以及任务编辑入口。新增工位默认不参与运行、单次执行、周期 20 ms。
- 单独显示工位操作按钮的候选表单和现有按钮。候选排除初始化与所有自动生产任务；新增时根据最新草稿再校验一次，避免先改主任务后误绑定。
- 请求触发工位可配置多个自动任务及各自的请求、完成布尔变量。同一工位顺序处理不同请求，完成信号分别发布与复归；旧的单任务配置继续按原结构装载。运行监控跟随实际执行的任务切换步骤树。
- 保留工程所需的保存检查、来源与运行会话详情，放入对应折叠区。轴映射、IO 映射、轴手动、IO 监控以及应用顶栏和状态栏未修改。

## 检查结果

- `dotnet build src/Host/MotionControl.Host.Wpf/MotionControl.Host.Wpf.csproj -c Release --no-restore`：成功，0 警告、0 错误。
- 验证工具 `MotionControl.TaskEditing.Checks` Release 全套：46/46 通过，覆盖工位原型布局、搜索、权限、草稿保存、追加任务与操作按钮冲突。
- 验证工具 `MotionControl.TaskEngine.Checks --machine-checks`：41/41 通过，包含 7 项多请求握手、暂停与异常收尾检查。
- 验证工具 `MotionControl.TaskMonitor.Checks --station-multi-monitor`：1/1 通过；整套旧监控检查仍有历史断言与当前页面不一致，未计为通过。旧 `MotionControl.OperatorPages.Checks --task-config-layout` 因验证仓库 Demo 依赖已移除接口而无法构建，其工位筛选行为由新的任务编辑检查覆盖。
- 启动 Release 正式 `MotionControl.Host.Wpf.exe` 并使用隔离测试配置，实际检查标题、工位列表、顶部按钮、搜索无结果、右侧草稿保留、折叠区保存入口；测试窗口已关闭。控制器未连接，本轮未声称轴或真实设备运行验收。
