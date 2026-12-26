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

## 公式与自动汇率（本仓库新增）
- 在便签正文里直接写汇率行，一行可写多个：`奶=220 、 U=6`（用 `、` `,` `;` 或空格分隔）。
- 正文里 `121500 usdt 82` 这样的行，`usdt` 后面的数值会自动重算为 `usdt` 前金额 ÷ 正文里的全部汇率变量（四舍五入到 2 位小数）；改汇率或改金额后立即刷新并自动保存。
- 想给某个数值单独用不同公式：双击该 `usdt` 行后面的结果数字，在弹出的窗口里从公式模板中选择或直接写自己的公式（如 `121500/奶` 或 `104000/奶/U`），确定后这个数字变成带自身公式的公式单元格，之后改汇率时只按它自己的公式重算，其他行仍按默认规则。双击蓝色公式结果则编辑该公式单元格的公式。
- 其他任意数字也可以单独设置公式：选中该数字后按 `Ctrl+Shift+=`（或点 `ƒx` 按钮），同样会打开带公式模板的窗口，确定后这个数字就按自己的公式重算。
- 也可以按 `Ctrl+Shift+=` 或点格式栏的 `ƒx` 按钮插入/编辑公式单元格（如 `121500/奶/U`）；双击蓝色公式结果可再次编辑，改汇率后所有公式单元格与 above 行跟随重算。
