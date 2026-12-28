# DesktopNote
The only **simple** yet **rich-featured** desktop note app you'll ever need for your PC.

## Download
[![GitHub release (latest SemVer)](https://img.shields.io/github/v/release/changbowen/DesktopNote)](https://github.com/changbowen/DesktopNote/releases/latest/download/DesktopNote.zip)

If you really like it [![PayPal](https://img.shields.io/badge/%24-PayPal-blue.svg)](https://www.paypal.me/BowenChang) or [支付宝](https://user-images.githubusercontent.com/15975872/29361889-175fef58-82bc-11e7-9e3b-ed3c748456b8.png)


## Screenshot
<img src="https://i.imgur.com/1DdJ4Sr.png" alt=""/>

## Features
- Supports re-opening closed notes.
- Multiple note windows supported.
- Auto saving note contents to application root folder.
- Supports images as content.
- Search function.
- Auto docking.
- Pretty much every editing & formatting features you'll ever need
  - Changing font, font size
  - Bold, italic, underline, strike-through
  - Paste as text.
  - Bullets & Numbering list.
- Reset formats & settings in case it gets too wild.

## Requirements
- Windows desktop with .Net 4.5 or above.

## 本仓库新增功能（v2.1.0）
- 彩色 Emoji 图标（所有模式）：普通模式、Excel 模式和自由排版文本容器中的 Emoji 会以系统 Segoe UI Emoji 的彩色图标显示（覆盖在原有字符上，文档里仍保存普通 Emoji 字符，复制/保存/搜索/编辑不受影响）。
- 自由排版模式：右键格式栏底部新增「自由排版模式（文本容器）」开关（每个便签单独保存，新笔记默认关闭，不会继承参照笔记的状态）。打开后便签正文进入画布；在画布任意空白位置单击并直接输入或粘贴，内容为空时不显示容器窗口；有内容后鼠标悬停或聚焦时显示边框与标题栏，拖动标题栏可移动整个容器，按住左右边框线拖动可调整宽度，高度随文字自动延长/缩短（不显示 8 格缩放手柄）；双击标题栏可设置容器标题，单击标题栏会选中容器内全部文字方便替换；容器内支持 `Ctrl+C / Ctrl+X / Ctrl+V` 及右键菜单复制/剪切/粘贴/全选，点右上角 `×` 删除容器；再次取消勾选会把所有容器按从上到下、从左到右的顺序合并回普通排版。切回普通排版后可继续使用公式、分区、汇率等功能（自由排版模式中的文本容器不参与实时汇率/公式重算，退出合并回普通排版时才会重算）。同一条便签的 Excel 模式与自由排版模式不能同时开启；不同便签互不影响（例如一条便签用自由排版，另一条便签用 Excel 模式），旧数据同时开启时以自由排版模式优先。
- 便签内搜索（所有模式）：按 `Ctrl+F` 打开画布右上角的搜索框，输入关键字后所有匹配内容以黄色背景高亮；再次按 `Ctrl+F`（或点击搜索框右侧 `×`）关闭搜索框。没有匹配结果时不弹出任何提示。搜索只修改显示层，不改变文档内容与公式编码；普通模式、Excel 模式和自由排版模式的文本容器均可使用。
- 停靠收起快捷键：右键格式栏底部新增「停靠展开快捷键」下拉框，可为每条便签单独设置一个全局快捷键（`Alt+1`~`Alt+5`、`Alt+Q/W/E/R` 或单独的 `F1`~`F8`，默认无）。设置后把便签拖到屏幕边缘收起：按一次快捷键展开该笔记，再按一次会让该笔记重新停靠到原来的边缘（作用与按 `Esc` 相同，但只控制设置了该快捷键的这条笔记，不影响其他笔记）；如果快捷键已被其他程序占用会提示重新选择。
- 边缘停靠按 ESC 收起：屏幕边缘停靠的笔记展开后，按 `Esc` 可快速恢复到原来的边缘停靠位置；多个笔记同时展开时按一次 `Esc` 会让所有已展开的笔记一起收起，未展开/未停靠的笔记不受影响。

## 原作者信息
- 原作者：Bowen Chang（GitHub：[@changbowen](https://github.com/changbowen)）
- 原项目：[changbowen/DesktopNote](https://github.com/changbowen/DesktopNote)
- 本仓库（[laozixh/DesktopNote](https://github.com/laozixh/DesktopNote)）是在原项目基础上修改和扩展的版本，新增功能见上文。
- 支持原作者：[PayPal](https://www.paypal.me/BowenChang)
