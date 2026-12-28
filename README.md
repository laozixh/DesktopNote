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
- 想给某个数值单独用不同公式：双击该 `usdt` 行后面的结果数字（或任意普通数字），便签底部会直接打开**内联公式栏**，写自己的公式（如 `121500/奶` 或 `104000/奶/U`），按 Enter 或点“确定”后这个数字变成带自身公式的公式单元格，之后改汇率时只按它自己的公式重算，其他行仍按默认规则。双击公式结果则编辑该公式单元格的公式。
- 类 Excel 单元格地址：正文中每个数字（含公式结果）都有自己的地址 =「段落行号 + 段内第几个数字」，列用 `A、B、C…`，如第 1 段第 1 个数字是 `A1`、第 1 段第 3 个数字是 `C1`、第 2 段第 2 个数字是 `B2`。公式里可以直接引用别的数字，例如 `=A1+B1`、`=B2/奶`、`=C1*B2+0.5`；修改被引用的数字或汇率后，所有依赖它的公式自动重算（支持多级链式引用；互相引用会显示 `#CIRC!`）。
- 给任意数字设置公式：双击便签里的任意数字（或选中数字后按 `Ctrl+Alt+鼠标左键`，或点格式栏的 `ƒx` 按钮），便签底部会出现内联公式栏；**写公式时直接用鼠标点击便签里的其他数字，会自动把它的单元格地址（如 `B2`）插入到公式光标处；点击汇率 `奶=220` 里的变量名会插入 `奶`**，不用先输地址。按 Enter 应用、Esc 取消。窗口顶部显示当前编辑的单元格地址。点 `ƒx` 按钮或按住 `Ctrl+Alt` 左键点击空白处可插入独立公式单元格。
- 公式提示：公式结果的悬停提示会显示公式本身；公式单元格用 XamlPackage 保存，重新打开便签后公式和地址引用仍有效并自动重算。
- 实时汇率（数据源：游盛186 `https://m186.yousheng186.com/api/currencyRate/info`）：启动时自动拉取一次，之后每天 00:30、08:30、16:30 各刷新一次，缓存到程序目录的 `rates_cache.json`。每次刷新（含启动时）在屏幕右下角弹出小框提示本次数据来自哪条接口（游盛186 / Google / open.er-api.com），10 秒后自动关闭，标题为「全球汇率已更新」；可在托盘图标右键菜单里关闭/开启该提示（默认开启）。所有币种代码（如 `USD`、`EUR`、`CNY`、`GBP`、`JPY`、`HKD`、`CAD`、`AUD`、`KRW`、`SGD`、`CHF`、`RUB`、`MYR`、`THB` 等）和常见别名（`USA`、`UK`、`EU`、`RMB`、中文币种名如 `美元`、`欧元`、`人民币`）都可直接作为公式变量，值是“1 单位该币种值多少美元”：例如 `=570*EUR`、`=121500/奶*USD`。
- 正文自动换算：写 `Steam(EUR)= 570EUR兑 USA`（或 `570EUR兑 USD`、`570 美元 兑 人民币`、`570EUR兑USA`），会自动在后面追加换算结果（如 `570EUR兑 USA 610.06`），改正文或汇率刷新后自动更新；重复重算结果稳定。正文/额外变量里同名汇率（如写 `EUR=2`）优先于实时汇率，并同时作用于公式和“兑”换算。
- 公式内类 Excel 币种换算：运算符 `兑` 是后缀换算，写法 `=A1 EUR兑 USA`（把 A1 从 EUR 换算成 USA/USD，等价于 `A1*EUR/USA`），`=570 EUR兑 USA`、`=570 美元兑 人民币` 同样有效，支持链式 `=100 EUR兑 USA兑 EUR`；乘除加减括号优先于原表达式（`A1+100 EUR兑 USA` = `A1+(100*EUR/USA)`，`(A1+100) EUR兑 USA` 则整体换算）。缺少币种或汇率时报 `#NAME?`，汇率为 0 时报 `#VALUE!`。单元格地址（包括结果为公式/函数的格子）后面可以直接紧跟币种代码，不需要空格，例如 `=floor(B4EUR兑USA*A32,500)` 与 `=floor(B4 EUR兑USA*A32,500)` 等价；通过点击数字/变量插入到公式栏时，如果前一个字符是字母/数字/下划线会自动补一个空格。
- 汇率源失效兜底：游盛186 接口失效、超时或返回异常时，自动改用 **Google 实时搜索**（`1 CODE to USD`）和 **Google Finance 行情页** 逐币种拉取美元汇率；Google 被拦截/不可用时再用开放汇率接口 `https://open.er-api.com/v6/latest/USD` 兜底。每一层都与本地已有缓存合并（拿不到的币种沿用缓存值），全部失败时继续使用 `rates_cache.json` 缓存，不会清空已有汇率。
- 双击编辑开关：右键弹出的格式栏底部新增「双击编辑数值/公式」开关（每个便签单独保存，默认开启）。打开时左键双击数字/公式可打开内联公式栏；关闭时左键双击只做文本选中，方便复制内容；`Ctrl+Alt+鼠标左键` 与 `ƒx` 按钮仍可手动打开公式栏。
- 双击选词按空格边界：左键双击（无论开关打开还是关闭）都按空白字符选中整段内容（前后空格之间），数字和单词都一样，不再只选中单个英文单词。
- 位置变化自动继承公式：带公式/函数的数字在前面增删数字、文字或整行导致地址移动时，公式会跟着数字保留下来，并按 Excel 的方式自动更新公式里的单元格引用（引用仍指向原来那些格子）；被引用的数字被删掉时该引用变成 `#REF!`（内部保留原地址 `#REF!(A1)`）；在原来的格位重新填入或修改数值后，引用会自动恢复、错误消失。
- 公式结果正常时颜色与普通文字保持一致（不加蓝色），只保留悬停提示中的公式；公式或函数失效（`#REF!`、`#NAME?`、`#DIV/0!`、`#VALUE!`、`#NUM!`、`#CIRC!`、`#SYNTAX` 等）时，对应格子显示错误码并把内容标红，修好后自动恢复普通颜色。
- 分区：右键弹出的格式栏底部新增「添加分区」按钮，把当前便签分割成并排的独立分区（再次点击继续增加一列；每个笔记的分区随该笔记一起保存）。「关闭分区」会关闭光标所在分区并把其内容合并到相邻分区；光标放在某个分区后用「分区变窄 / 分区加宽」单独调整该分区宽度（其他分区按比例自动分配剩余宽度）。每个分区各自排版，一边的数值/文字变长变短不再挤动另一边的文字；公式、汇率自动换算与复制选中在所有分区中同样有效。
- Excel / 全球汇率模块开关（按便签单独控制）：右键格式栏底部「启用 Excel / 全球汇率功能」开关只作用于当前便签（旧笔记默认沿用原全局开关状态）。关闭后该便签的 `ƒx` 公式栏、`Ctrl+Alt+鼠标左键`、双击编辑数字/公式、公式重算与汇率自动换算都会暂停（已有公式单元格编码保留），重新开启后立即重算该便签。全局汇率数据仍会共享拉取和缓存。
- 复制纯净内容：在便签里选中内容后按 `Ctrl+C` 复制到剪贴板时，会自动去掉公式单元格的隐藏编码，只复制用户看到的普通文字、数值和公式结果；粘贴到记事本、其他书签软件或聊天窗口里不会出现乱码小方块。便签内部保存的公式不受影响。
- 彩色 Emoji 图标（所有模式）：普通模式、Excel 模式和自由排版文本容器中的 Emoji 会以系统 Segoe UI Emoji 的彩色图标显示（覆盖在原有字符上，文档里仍保存普通 Emoji 字符，复制/保存/搜索/编辑不受影响）。
- 自由排版模式（实验分支）：右键格式栏底部新增「自由排版模式（文本容器）」开关（每个便签单独保存，新笔记默认关闭，不会继承参照笔记的状态）。打开后便签正文进入画布；在画布任意空白位置单击并直接输入或粘贴，内容为空时不显示容器窗口；有内容后鼠标悬停或聚焦时显示边框与标题栏，拖动标题栏可移动整个容器，按住左右边框线拖动可调整宽度，高度随文字自动延长/缩短（不显示 8 格缩放手柄）；双击标题栏可设置容器标题，单击标题栏会选中容器内全部文字方便替换；容器内支持 `Ctrl+C / Ctrl+X / Ctrl+V` 及右键菜单复制/剪切/粘贴/全选，点右上角 `×` 删除容器；再次取消勾选会把所有容器按从上到下、从左到右的顺序合并回普通排版。切回普通排版后可继续使用公式、分区、汇率等功能（自由排版模式中的文本容器不参与实时汇率/公式重算，退出合并回普通排版时才会重算）。同一条便签的 Excel 模式与自由排版模式不能同时开启；不同便签互不影响（例如一条便签用自由排版，另一条便签用 Excel 模式），旧数据同时开启时以自由排版模式优先。

## 原作者信息
- 原作者：Bowen Chang（GitHub：[@changbowen](https://github.com/changbowen)）
- 原项目：[changbowen/DesktopNote](https://github.com/changbowen/DesktopNote)
- 本仓库（[laozixh/DesktopNote](https://github.com/laozixh/DesktopNote)）是在原项目基础上修改和扩展的版本，新增功能见上文。
- 支持原作者：[PayPal](https://www.paypal.me/BowenChang)
