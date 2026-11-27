# 自动化工具与环境差异（过程资料）

本文件集中记录在设计/验收过程中出现的“工具/运行环境差异”类细节。

这些内容不影响框架本身的功能边界与验收结论，但会影响复现路径，因此保留于此。

## 1. 配置根目录差异（容器/自动化上下文）

曾观察到：同一台机器在不同启动上下文下，`Environment.SpecialFolder.LocalApplicationData` 解析的根目录不同。

- 一类上下文会解析到带包名的缓存目录（例如 `...\\Packages\\...\\LocalCache\\Local\\MotionControlFramework\\Configurations\\Machine01`）。
- 普通用户会话启动则解析到 `C:\\Users\\<User>\\AppData\\Local\\MotionControlFramework\\Configurations\\Machine01`。

处理原则：

- 以“普通用户会话”的 `%LOCALAPPDATA%\\MotionControlFramework\\Configurations` 作为现场配置根。
- 带包名缓存目录只作为历史残留，不作为生产配置来源。

## 2. 浏览器原型核对的自动化工具说明

验收/对照记录中可能出现“内置浏览器/自动化操作工具”的描述。它们仅用于提升对照效率：

- 不代表生产功能依赖这些工具。
- 不代表 WPF 页面已完成逐页像素级一致性验收；以实际窗口观察为准。

如需要复现对照：以本地原型 URL、具体页面与操作步骤为准，工具实现细节无需成为生产文档的一部分。
