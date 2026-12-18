# KeyTrace · 键迹

Windows 桌面按键统计工具。通过键盘热力图、常用键排行和趋势图，查看自己的按键习惯。

[下载 Windows 便携版](https://github.com/Hevenlunch/KeyTrace/raw/refs/heads/main/KeyTrace.exe) · [所有版本](https://github.com/Hevenlunch/KeyTrace/releases)

![98 配列界面，使用模拟数据](preview.png)

## 使用

在 Windows 10/11 上运行 KeyTrace.exe 即开始统计。点击 **−** 最小化到任务栏，点击 **×** 收到系统托盘。两种方式都继续统计。左键点击托盘图标恢复窗口，右键选择「退出并保存」彻底退出。默认不开机自启。

右上角的「开机自启」开关仅影响当前用户。开启后会在 Windows 启动文件夹中创建 KeyTraceCN.lnk，下次登录时打开主窗口并开始统计。关闭开关会移除该快捷方式。请先把程序放在固定位置，移动后请关闭并重新开启自启。

- 点击界面上方的色点切换蓝色（默认）、红色、粉色、绿色、紫色或鹅黄色（#F1EB93）。配色保存在统计目录下的 daily.csv.theme，重启后自动恢复。
- 拖动窗口边缘调整大小后，键迹会将宽高保存到 daily.csv.size。下次启动时恢复普通窗口大小，最小化或最大化不会覆盖已保存的尺寸。
- 点击本次、日、周、月、年查看统计。周一为一周起点，日均按有记录的天数计算。
- 在热力图右上角选择 104、87、84、68、61 键或两种 98 配列。悬停查看次数和占比，切换配列不会改变累计值。
- CSV 导出当前范围的非零键位计数。组合键分别计数，长按通常只计一次。按键数不等于输入字数。

## 数据与限制

使用 Windows Raw Input。运行时会统计其他应用中的按键，包括密码框，敏感输入前可暂停。只在本机保存每日各键位合计与配列、配色和窗口大小偏好，不保存输入顺序、逐键时间、窗口标题或文本，无联网功能。请妥善保管统计和导出文件。

数据位于 %LOCALAPPDATA%\KeyTraceCN\daily.csv，上一版备份为 daily.csv.bak。数据变化时约每 30 秒保存一次，暂停和退出时也会保存。

Fn 可能仅由固件处理。F1 仅收到松开事件时会补计一次，若按下和松开均未送达则无法统计。Snipaste 兼容性尚未实机确认。

## 从源码构建

在安装了 .NET Framework 4.8 的 Windows 上，在项目目录运行 PowerShell 命令。

~~~powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /win32icon:keyboard.ico /out:KeyTrace.exe KeyTrace.cs
Start-Process .\KeyTrace.exe -ArgumentList '--test' -Wait
Get-Content test-result.txt
~~~

测试使用模拟数据，会在程序目录生成预览、图标与测试结果。

## 参考项目

[KuroCat](https://github.com/qianyiai/KuroCat) · [keyboard-stats](https://github.com/Raffy23/keyboard-stats) · [TypeHeat](https://github.com/LittleBabyQ/TypeHeat)

[MIT License](LICENSE)
