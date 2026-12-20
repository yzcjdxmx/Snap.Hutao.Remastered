# 合成台组合快捷键（个人测试构建）

参考 ky3 的“无 / Ctrl / Alt / Shift”选择方式，在胡桃自己的原生模块中实现。
没有使用 ky3 的二进制文件；隐藏 UID 等既有实现保留。

原生源码固定为 SnapHutaoRemasteringProject/Snap.Hutao.Remastered.UnlockerIsland
7.1 使用提交 270016179ea5c01ad9b76ea9331739c200ac3eb7；
7.2 使用提交 1188db98fcc8cab2a349ba3962b48ac249c2fc80（支持运行时关闭旧版派蒙菜单）。
7.3 使用上游 7.3 提交 e65e6454cc7857d21bb650f951f25b740e273fd5，沿用该版本的奖励处理逻辑。
三个版本均按 MIT 许可证使用，各自应用同一份组合键补丁并编译，运行时按游戏版本选择。
CI 下载该源码，应用 island.patch 和 CraftHotkeyBinding.h，再编译并打包 DLL。
7.2 另外应用 resin-7.2.patch，保留个人第 15 包实测通过的读取逻辑，从奖励函数的 0x27 取字段，并检查指令 48 8B 8B / 48 85 C9。
个人模块按发行 DLL 的行为校正；不匹配或字段为零时不安装该奖励钩子。
7.1 继续使用原来的 0x1A，不应用此补丁。ResinListOffset.h 的生产解析函数
由现有 C++ Release 测试直接验证，覆盖正确字段、错误指令、短输入和空值。
启动游戏前先把 DLL 复制到数据目录 Repository/PersonalNative/CraftHotkey/，
再向游戏加载该副本。不得直接加载 WindowsApps 内的 DLL：
未打包的游戏进程可能被拒绝映像加载（Win32 错误 5），即使文件可读取。
缓存文件名包含内容 SHA-256，更新时不会覆盖已经被游戏加载的旧 DLL。
原共享内存字段 CombineHotkey 的低 16 位为主键，高 16 位为修饰键编号，
未增加字段或修改结构布局。Windows 的 Alt 按键通过 WM_SYSKEYDOWN 处理。
精确匹配一种修饰键；长按产生的重复消息不会重复打开。

已限定为游戏 7.1.0 / 7.2.0 / 7.3.0。游戏升级后应先核对新版原生源码、更新固定提交、
适配范围与补丁，然后重新编译。不要直接扩展版本白名单。
尚未选择主键或修饰键为“无”时使用正常自动更新的原生模块。
更改主键或修饰键后重新启动游戏。新设置默认 Alt，原主键保留。

云端编译：手动运行个人 alpha.yml，包含 C++ 匹配测试、托管编码测试和 MSIX 打包。
本地编译该模块需要 Windows、Visual C++ v145、Windows SDK、vcpkg。

