# 命名目的地目标页事实共享前置

## 第366条：命名目标一跳视图模式名（2026-12-06，已完成）

接续第365条，依据PDF Reference第63页间接对象定义和582–583页标准视图语法，支持模式槽位引用一个真实名称对象。对象必须绑定号/generation/文件偏移、原始名称正文（含合法十六进制转义）、完整endobj及分隔符；只接受Fit/FitB/FitH/FitV/FitBH/FitBV/FitR/XYZ。候选收集不读取对象，完整键索引之后才解引用一次，先确认模式及精确数组长度，再按既有方式读取坐标参数。未知模式、非名称、缺对象、错误身份、更多引用链、非法转义均未知，不改页面引用或解析器数组。

先32项真实红测（索引16、两规则各8），再实现、原始名称与封装/参数边界回归、限定自审、台账及独立提交。备份 `backups/pdf-view-mode-20261206/`；两规则仍Partial、剩余80不变。

红测32项全部失败（构建0/测试1）。首候选977/979，两项错误generation/缺失对象的名称树被PdfPig提前拒绝，测试原先错误地要求仍有完整索引。改为明确断言全管线ParseError且不发布索引；新读取器自身的缺对象/错误身份拒绝由回调测试独立覆盖，生产实现不变。

最终核心979/979、三个项目构建0、零警告/错误、测试0。96项模式/封装/命名空间矩阵，每项结合直接与间接参数、正常页/缺页/错generation；另覆盖原始名称转义/非法转义、对象头与终止符、错误身份/偏移/窗口/字节预算、未知模式/非名称/链、长度与数值约束、模式资格前不读取参数、回调取消/输入变化、工作预算和解析器数组不变性。9个实现/测试/目录输入与final2 manifest匹配；最终同构建8组直接业务94/94，与核心979合计1073个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `c5d42a28a9007f7fb99cc6ab9358417a08299d3d31ed4ddc9f2498eeba1a45ed`，manifest `d6c52afdbe976bdcc0e742778dc704f59757fbd5f55dd2cca85d838f07231ce8`，核心TRX `b2c1e382877242d12a3b9e31db88c0b9e736308b16a8a1ce2709431716aa6764`。9个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `313616876c1305337f2a82fb8c69971176ba99c978254696cf2304e3c229b2a1`，仅5102/5202说明与范围变化，状态/计数不变。PdfPig-v115、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-view-mode-{red,final,final2,consumer-00至07}-20261206/`；聚合 `.artifacts/local-check/pdf-view-mode-helper-20261206/aggregate.json`，副本 `backups/pdf-view-mode-20261206/evidence/`。构建26/26、测试5/5受保护且停止；红测、首候选失败及最终成功回执分别保留，产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格。模式名及坐标参数各只解引用一跳，缺失对象/更多链、非null Next、未知属性、内部导航、历史源及原队列其他依赖继续留队。

## 第365条：命名目标一跳坐标/缩放参数（2026-12-06，已完成）

接续第364条，依据已保存PDF Reference第63页间接对象定义和582–583页表8.2，支持标准视图坐标/缩放槽位的一跳真实数字或null对象。模式名仍须直接名称，数组长度仍精确；各参数对象须匹配对象号/generation、文件偏移、完整原始标量与endobj。数字仅有限值，XYZ缩放非负，FitR仍要求四个有限数与正面积矩形；null只能用于允许保留坐标/缩放的模式，FitR null不授权。缺对象、压缩对象、链、间接模式、错误类型/非有限数均未知。

参数读取仅在完整键索引之后进行，各读取与原始资格回调计预算并检查取消。先24项真实红测（索引12、两类业务各6），再实现、封装/参数边界回归、限定自审、台账及独立提交。备份 `backups/pdf-view-parameters-20261206/`，两规则仍Partial、剩余80不变。

24项真实PDF红测全部失败（构建0/测试1）。实现后核心820/820通过，三个项目构建0、零警告/错误、测试0。六种含参数视图×六种封装×两名称空间72项矩阵，每项检查正常页/缺页/错generation；参数包括有限数字与真实null。另覆盖原始数字正负号/小数/完整endobj、原始值不符、错身份/偏移、窗口/字节/工作预算、位置恢复、间接模式不支持、缺对象/链/非数值/非有限数、FitR null或退化矩形、XYZ负缩放、读取/资格回调取消与输入变化、补充事实撤销及不修改解析器数组。最终同构建8组直接业务90/90，与核心820合计910个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `d4f578cfab21fadbf20fa570bc851270b31c5cd69b4e05ec1d9a087716d248c0`，manifest `558dcc3f3fc9a58c9e840b1fdc9fd6a076fa6c22b083e728c9ab98c4ab109d41`，核心TRX `269c8d65a3ae69a2a52b1cebce1f7b32214a4b7c749e5fb28703fe73f5615a92`。9个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `49445ab891d26a8d10624dd4514d563f64bb46635d250d4546df048b591c8a50`，仅5102/5202说明与范围变化，状态/计数不变。PdfPig-v114、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-view-parameters-{red,final,consumer-00至07}-20261206/`；聚合 `.artifacts/local-check/pdf-view-parameters-helper-20261206/aggregate.json`，副本 `backups/pdf-view-parameters-20261206/evidence/`。构建26/26、测试5/5受保护且停止；红测和成功回执分别保留，产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格；仍不解析间接模式名、缺失对象或额外引用链，非null Next动作链、未知属性、内部导航、历史源及原队列其余依赖继续留队。

## 第364条：目的地S原始null的省略语义（2026-12-06，已完成）

接续第363条，依据已保存PDF Reference第63页字典null等同省略，支持目的地字典的原始直接S null及一跳真实原始null对象；省略S后仅视为普通D字典。Type/Action仍必须伴随原始直接S/GoTo，不能由S null授权。Type/Next原有直接或一跳null资格保留，S引用必须在原始字典唯一键与引用值通过后再校验真实null对象；缺对象、错误身份、引用链、非null名称对象不视为省略。

仅扩展目标目的地字典，不改变源书签/超链接动作S门槛。先24项真实红测（索引8、两规则各8），再实现、直接消费者回归、限定自审、台账和独立提交。备份 `backups/pdf-destination-s-null-20261206/`；两规则仍Partial，剩余80不变。

红测24项全部失败，构建0/测试1。实现后核心686/686通过，三个项目构建0、零警告/错误、测试0。矩阵覆盖独立/内嵌、两命名空间、直接/间接D和直接/一跳null S，组合直接或一跳null Type/Next，每种组合检查正常页/缺页/错generation。边界覆盖S null搭配Type/Action、重复/转义重复S、冲突后置null、间接GoTo名称或引用链、缺对象/错generation、同值不同原始位置、真实原始字节非null、工作预算、原始资格失败不访问对象、回调取消/输入变化和失败撤销。旧S null未知夹具改为false或错误generation，合法null由新矩阵覆盖；最终同构建8组直接业务118/118，与核心686合计804个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `f436484fb2249f732d79710bb6ecf932983ac925aa69fa112a421ebaddb1660f`，manifest `295cdc93be4ab5be78583b32ef86d8f31a75ee96a8473a03bb935796bb2310d4`，核心TRX `f6f3a8b05f8f6e43cb45bd70c68858958e9e45bacefc18b54b45369f7b393a2c`。8个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `a9c2252ac01456ad8f07de67e756b207418ff27d22602d51edbcb2fe77ea63bd`，仅5102/5202说明与范围改变，状态和计数不变。PdfPig-v113、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-destination-s-null-{red,final,consumer-00至07}-20261206/`；聚合 `.artifacts/local-check/pdf-destination-s-null-helper-20261206/aggregate.json`，副本 `backups/pdf-destination-s-null-20261206/evidence/`。构建26/26、测试5/5受保护且停止；红测和成功回执分别保留，产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格。后续仍有非null Next动作链、未知属性、缺失对象/更多引用链、内部导航、历史源及间接视图参数等缺口。

## 第363条：可选Type/Next的一跳原始null对象（2026-12-06，已完成）

接续第362条，依据已保存PDF Reference第63页null与间接对象定义，扩展Type/Next引用一跳真实存在的null对象。必须先证明目的地字典原始唯一键与引用号/generation，再核对所指对象身份、文件偏移、原始null正文及完整endobj；读取失败/不存在对象、压缩对象、额外引用链、自引用、非null目标不授权。仅Type/Next可引用null，S及其他字段不扩展。读取及资格回调各计预算并检查取消，原始扫描保留位置恢复与终态异常传播。

先24项真实PDF红测（索引8、两规则各8），再实现、定向回归、自审、台账及独立提交。备份 `backups/pdf-optional-indirect-null-20261206/`；两规则仍Partial、剩余80不变。

红测24项全部失败（构建0/测试1）。首候选601/627、26项失败：原始null校验错误地要求扫描器token起止差等于4；受保护最小字节探针确认固定PdfPig的NullToken位置包含已消费的分隔符，合法null的起止差为5。改为从token起点核对四字节null及其合法分隔符，再独立校验完整endobj，未放宽对象身份或终止符。探针 `scan-null.log` 与进程回执保留在本项helper证据目录。

修正后的核心627/627、三个项目构建0、零警告/错误、测试0。覆盖普通D/GoTo、独立/内嵌、两命名空间、直接/间接D、Type/Next独立或共享一跳null对象；每种组合验证正常页、缺页和错generation。边界覆盖原始null正文/对象头/终止符、错误对象身份/偏移、窗口/字节/工作预算、位置恢复、缺对象/额外链/非null目标、重复键、原始字典资格失败不读取null对象、回调取消/输入变化和后部失败撤销。最终同构建8组直接业务106/106，与核心627合计733个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `5e91d39a4ebf54b29b237d11a5b4d55d5ff0fd4f852d726c5293eb30631b7832`，manifest `984bb0398d1c0ee29f4532d28221ff3325c53a0830dcad691870ae4ca2e2b52f`，核心TRX `a7d5fe98a600f4702c4ec32d2db2a203b2133b3dbee71debecd29d7df29e600d`。9个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `ad938860118328649db082170aaff3757c58ba3f6985637321d82c6c62e383f7`，仅5102/5202说明和范围变化，状态/计数不变。PdfPig-v112、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-optional-indirect-null-{red,final,final2,consumer-00至07}-20261206/`；聚合及标量位置探针 `.artifacts/local-check/pdf-optional-indirect-null-helper-20261206/`，副本 `backups/pdf-optional-indirect-null-20261206/evidence/`。构建26/26、测试5/5受保护且停止；红测、首候选失败、探针及最终成功回执分别保留，产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格。缺失对象与更多引用链仍未知；后续S null、非null Next动作链、未知属性、内部导航、历史源和间接视图参数继续留队。

## 第362条：目的地可选Type/Next的直接null（2026-12-06，已完成）

接续第361条，实际读取PDF Reference第63页“字典项值为null等同省略”。只允许原始唯一键资格通过的直接Type null与Next null，适用于普通D字典或已支持GoTo字典；原始键仍完整保留并校验，重复/冲突键不能因最后值null而放行。非null Next、间接null、S null及未知属性继续未知。保留Type/Action需S/GoTo、完整目标页树、预算与取消资格。本项修正先前刻意保留的null语义缺口，不改变规则Partial状态。

先24项真实红测（索引8、两规则各8），再实现与定向回归、限定自审、台账和独立提交。备份 `backups/pdf-destination-null-20261205/`，规范读取 `.artifacts/local-check/pdf-destination-null-helper-20261205/null-spec.log` 与进程回执；剩余80不变。

2026-12-06恢复时核对确认：中断前失败补丁未修改生产代码，只有计划和业务红测已写入。补齐索引红测后24项全部失败，构建0/测试1；随后按固定D/S/Type/Next字段集合实现直接null省略，不跳过原始null字段扫描。旧Type/Next null负面夹具改为false，合法null由新增矩阵覆盖。

核心559/559通过，三个项目构建0、零警告/错误、测试0。矩阵覆盖独立/内嵌、两命名空间、直接/间接D、普通D/GoTo以及Type/Next单独或组合null，每种组合检查正常页、缺页和错误generation。另覆盖重复/转义重复键、冲突后置null、同值不同原始位置、真实原始字节不是null、间接null、false、非null Next、S null、未知null属性和原始扫描预算。最终同构建8组直接业务100/100，与核心559合计659个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。本次回归和聚合存于20261206目录，原20261205备份及规范读取证据保留。

最终程序集SHA256 `0efa66e6a3014459c281d8847556d226de34eb647b277785bac0cb62d7f632e0`，manifest `a87bbc25b9dc05e1d2c7ea108270ff2b068aa8c3870977cbe292a25c5227c925`，核心TRX `505fdcfe18e5fb6048df2376303c3b2c035c78ffcf9534244859e64944e204d5`。8个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `6d7de9cfa9fec50a8b7d6195c698b73e369f223179c23a8ae79938190fb03bed`，仅5102/5202说明和范围变化，状态/计数不变。PdfPig-v111、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-destination-null-{red,final,consumer-00至07}-20261206/`；聚合 `.artifacts/local-check/pdf-destination-null-helper-20261206/aggregate.json`，证据副本 `backups/pdf-destination-null-20261206/evidence/`。原始备份仍在 `backups/pdf-destination-null-20261205/`，规范读取来自20261205 helper并复制到本次证据目录。构建26/26、测试5/5受保护且停止；产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格；非null Next、间接null、S null、未知属性、内部导航、历史源及间接视图参数等继续留队。

## 第361条：GoTo动作形式的命名目的地字典（2026-12-05，已完成）

接续第360条。实际读取归档PDF Reference1.7第584、648、654页：命名目标可使用GoTo动作字典，S必须为GoTo，可选Type若存在必须为Action；Next表示动作链。本项仅允许D、直接S/GoTo及可选直接Type/Action，D继续采用已资格化的直接或独立间接标准视图数组。独立与内嵌字典均须原始所有键唯一，内嵌值按所属对象精确路径定位；重复S/Type/D、Next（含null）、其他动作类型、间接S/Type、未知属性继续不推断。

先24项真实PDF红测（索引8、两规则各8），再实现、边界回归、限定自审、台账和独立提交。备份 `backups/pdf-named-goto-20261205/`。规范提取日志与回执 `.artifacts/local-check/pdf-named-goto-helper-20261205/`；第647/652页定位过程未作为字段定义依据，最终以648和654页为准。两规则仍Partial，剩余80条不变。

红测24项全部失败，构建0/测试1；实现后核心511/511通过，三个项目构建0、零警告/错误，测试0。16项形式矩阵覆盖独立/内嵌、两命名空间、直接/间接D、可选Type，每项验证正确页/缺页/错generation；原始扫描覆盖不同键顺序、转义S/Type/GoTo、重复或冲突D/S/Type、同值相邻动作字典的确切位置、Next/F/未知键、错误/间接字段、Type无S及工作预算。旧GoTo未知夹具改为GoToR，新合法形式由新增矩阵覆盖。最终同构建8组直接业务118/118，与核心511合计629个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `265caf5e7226bfc4b74889f666c774c00826a77a0eb43674adb678c8349611ca`，manifest `5e603edec53b789761b07973b0bf8267651e2cd29c8b397be893e528e9e9fe43`，核心TRX `02ec72835ad5676f29f897a57006f6f32dc899f4cdc167a16ce2864dd06c9331`。9个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `b29de008677354bee76dd48e7dcb6a9541290bd346fff0186fd8116abdc3f401`，仅5102/5202说明和范围变化，状态/计数不变。PdfPig-v110、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-named-goto-{red,final,consumer-00至07}-20261205/`；聚合及规范页提取日志 `.artifacts/local-check/pdf-named-goto-helper-20261205/`，副本 `backups/pdf-named-goto-20261205/evidence/`。构建26/26、测试5/5受保护且已停止，规范探针成功退出且进程停止；产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格。未知/自定义字典属性、Next动作链、内部导航、历史源和间接视图参数等继续留队。

## 第360条：命名目的地其他标准视图（2026-12-05，已完成）

接续第359条，按已保存PDF Reference1.7第582–583页表8.2，将命名目标缺页检查扩展至FitB、FitH/FitV/FitBH/FitBV、FitR和XYZ。模式与参数必须为直接值、长度精确；轴坐标允许null或有限数，FitR要求四个有限数且矩形非退化/方向一致，XYZ允许有限坐标或null，缩放为null或非负有限数。模糊/非法参数继续未知，不以页引用存在与否绕过语法资格。所有已完成的六种值封装沿用原始字节、唯一键、路径、预算及取消资格。

先28项真实PDF红测（索引14，两类业务各7），再实现、六种封装和合法/非法参数边界回归、限定自审、台账和独立提交。备份 `backups/pdf-named-views-20261205/`。本项不改变规则Partial状态；额外字典属性、内部导航、历史源与其余规范依赖继续留队。

红测28项全部失败，构建0/测试1。实现后核心465/465通过，三个项目构建0、零警告/错误、测试0。八种视图×六种封装×两命名空间的96项矩阵，每项检查正常页、缺页及错误generation；另覆盖精确参数数量、错误类型、间接参数、null矩形、退化/反向矩形、XYZ负缩放、合法null/零/有限小数及非有限数不授权。旧XYZ未知夹具调整为负缩放以保留非法参数未知断言，合法XYZ由新增矩阵验证。最终同构建8组直接业务136/136，与核心465合计601个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `0bf6d0785cf20239a1796d19ad619930f551449072c4ea311953310a87839953`，manifest `14ab770cf0a9f871eea3674e81e22bb692dbf493b75389ec585480a7e4f5ddde`，核心TRX `3f8d9bc89bf61315ccf1da6a89556d84790d71ded4d0ea58fb6676f2c138891a`。8个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `d98085ce2dda16a77b7f2d79c47f60b333b83570181c0484bcc80ed5736de977`，仅5102/5202说明和范围变化，状态/计数不变。PdfPig-v109、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-named-views-{red,final,consumer-00至07}-20261205/`；聚合 `.artifacts/local-check/pdf-named-views-helper-20261205/aggregate.json`，副本 `backups/pdf-named-views-20261205/evidence/`。构建26/26、测试5/5受保护且停止，产物在回执核对后回收。只证明符合限定语法的命名目标页不存在，不证明呈现/特性合规；本机定向构建/测试不等于全仓、成功NuGet restore或Formal资格。后续仍有额外字典属性、内部导航、历史源、间接视图参数及原队列其他依赖。

## 第359条：内嵌目的地字典间接D数组（2026-12-05，已完成）

接续第358条，内嵌字典仍按所属对象、字典键/Names数组位置及原始唯一D键校验；允许D为一个间接引用，再独立校验所指数组的对象身份与完整原始字节。仅接受一个数组，不继续解析引用链或另一字典，额外属性/非Fit仍未知。原始定位准确证明D引用值，禁止由解析器合并键授权。先20项真实PDF红测，再实现、定向回归、自审、台账和独立提交；备份 `backups/pdf-inline-d-array-20261205/`，两规则仍Partial、剩余80不变。

20项真实PDF红测全部失败（索引4、5102/5202各8），构建0/测试1。实现后核心312/312通过，三个项目构建0、零警告/错误，测试0。新增覆盖原始D引用号/generation与预期不同、同值重复D的精确位置、正常页/非Fit/额外链或字典未知、数组原始窗口不足、两步工作预算、内嵌资格失败不读数组、缺数组资格、数组身份不符、回调取消/输入变化及后部异常撤销。最终同构建8组直接受影响业务106/106，与核心312合计418个唯一testId，全部计划方法执行、零失败/跳过，各组测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `82512174d1261dbd86bd0f68ffac12d763b6b7749745ba94da9a9283c7ef14f7`，manifest `38bbb0c7f49e0b9d742eaa5141f4b160272d7831c42ec1f28090af0305cbfb23`，核心TRX `54ceb5be90d38e4d39e44e0ec7aca30d1d2b742fb6d7da1f3924015f25f28be8`。9个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `d0fa01a42c6fe44ff28befae21806b99bfd283b604726f272ca87b17690760ed`，仅5102/5202说明和范围变化，状态/计数不变。PdfPig-v108、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-inline-d-array-{red,final,consumer-00至07}-20261205/`；聚合 `.artifacts/local-check/pdf-inline-d-array-helper-20261205/aggregate.json`，副本 `backups/pdf-inline-d-array-20261205/evidence/`。构建26/26、测试5/5受保护且停止，产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格；后续仍有额外字典属性、其他视图、内部导航、历史源及原队列其他依赖。

## 第358条：内嵌目的地字典直接D数组（2026-12-05，已完成）

接续第357条，覆盖Dests字典中的内嵌目的地字典及Names名称树叶节点数组中的内嵌目的地字典，只支持唯一D键与直接Fit数组。按所属独立对象、字典键或Names数组位置绑定原始字节，再检查内嵌D唯一性；不能用解析器已合并的键或别处内容相等的字典证明资格。所属对象保持原始对象号/generation/偏移与完整endobj资格，窗口/字节/工作/深度预算、位置恢复及取消/输入变化沿用既有机制。

依据已保存PDF Reference第584页命名目的地字典定义。先20项真实PDF红测（索引4、两规则各8），再实现、定向回归、限定自审、台账与独立提交。备份 `backups/pdf-named-inline-20261205/`。内嵌间接D、额外属性和其他视图仍未知，两规则仍Partial、剩余80不变。

20项真实PDF红测全败，构建0/测试1；实现后核心284/284通过，三个项目构建0、零警告/错误、测试0。新增测试覆盖两名称空间、两观察顺序及历史目标的缺页；原始定位覆盖相邻同值但重复D不同的字典、Names数组中前置间接引用计数、转义D与注释、错误键/下标、重复D、额外属性、间接D及非Fit数组未知、所属对象窗口不足、补充工作预算、回调取消/输入变化与异常撤销。最终同构建15组业务321/321，与核心284合计605个唯一testId，全部计划方法执行、零失败/跳过，所有测试退出0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `d1076a9d6c07db1a75fe707a88f5fa4617c6c0a3159f6e2c1aeb4447d49003ec`，manifest `525a2efc591a164602036cccb48a104a62add0d6d14890a9eed18cf4102bb0f9`，核心TRX `ff2ae7818de21b870d2cd2ab3ec9664edab2d26d504da1fc2d81047b1ba41f64`。9个实现/测试/目录输入与manifest匹配，inventory/sidecar单独核对；目录167条canonical `0a4a66dc8c689e588e7c0b17d5f8a5cb6643986d5becc4581fd8c0040483ffeb`，仅5102/5202说明和范围变化，状态与计数未变。PdfPig-v107、PDF-validator-v95；剩余80条。

证据 `.artifacts/local-check/pdf-named-inline-{red,final,consumer-00至14}-20261205/`；聚合 `.artifacts/local-check/pdf-named-inline-helper-20261205/aggregate.json`，副本 `backups/pdf-named-inline-20261205/evidence/`。构建26/26、测试5/5受保护且已停止；红测和成功回执分别保留，产物在回执核对后回收。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格。后续仍有内嵌间接D、额外字典属性、其他视图、内部导航、历史源及原队列其他依赖。

## 第357条：独立目的地字典的间接D数组（2026-12-05，已完成）

接续第356条，只支持命名键指向独立、仅含D的目的地字典，再由D引用独立Fit数组。字典和数组分别绑定原始对象号/generation/偏移/完整字节内容，复用既有原始唯一键与数组资格。只增加此一个固定结构，数组后不继续解析引用；自环、交叉循环、额外引用链、D指向另一字典、内嵌字典、额外属性及其他视图仍未知。两个读取/资格回调均消耗预算并检查取消，异常仍撤销该名称空间的补充缺页事实，完整键清单保留。

先20项真实PDF红测（索引4、两业务规则各8），再实现与定向回归、限定自审、台账和独立提交。备份 `backups/pdf-named-d-array-20261205/`；不提升两规则Partial状态或减少剩余80条。

红测20/20失败，构建0/测试1。实现后核心251/251通过，三个项目构建0、零警告/错误、测试0；包括第二层数组对象号/generation不符、空读取、字典资格失败不访问数组、缺数组资格、回调取消/输入变化、I/O/预算失败撤销补充事实、真实原始D重复键、数组窗口不足、链与循环拒绝。原直接数组、独立数组和直接D字典回归同时保留。最终同构建13组业务289/289，与核心251项合计540个唯一testId，全部计划方法执行、零失败/跳过，所有测试退出0。主代理限定只读自审完成，无子代理。

最终程序集SHA256 `a7a57e2cc3da8e133696ec882207bab16a10715d61eb6d981d187dc4c474275e`，manifest `26b3db9d9a5a2dcfa13693ffd8e340edbfee2f08db46b31ef7e52d3c7df29520`，核心TRX `2a9f5cbb6975f0b26c6109886e70c6c99b16f6dcde51c46582035fcf072d4c51`。8个实现/测试/目录输入与manifest匹配；inventory/sidecar单独核对。167条目录canonical `8035fd44326e040575837463628ca94fc4d6be525babe50d8e7db0020e042eaa`，仅5102/5202说明和范围变化，状态与计数不变。PdfPig-v106、PDF-validator-v95，仍有80条未完整关闭。

证据 `.artifacts/local-check/pdf-named-d-array-{red,final,consumer-00至12}-20261205/`，聚合 `.artifacts/local-check/pdf-named-d-array-helper-20261205/aggregate.json`，副本 `backups/pdf-named-d-array-20261205/evidence/`。红测与最终结果分别留证；构建26/26、测试5/5受保护且已停止，产物在回执核对后送回收站。验证为本机定向构建/测试，不代表全仓、成功NuGet restore或Formal资格。后续仍有内嵌字典、额外字典属性、其他视图、内部导航、历史源与原队列其他依赖。

## 第356条：独立间接数组（2026-12-05，已完成）

接续一跳D字典，覆盖命名键直接引用一跳独立 `[page-ref /Fit]` 数组。原始字节资格必须绑定对象号/generation/文件偏移，完整数组与解析事实相等且后接完整endobj；使用4096字节窗口、共享字节/工作/深度预算，并保留取消及输入变化。字典内部间接D数组、引用链、其他视图和内嵌字典仍未知。先20项真实PDF红测，再实现及限定回归、自审、台账和独立提交；备份 `backups/pdf-named-array-20261205/`。

20项真实PDF红测全败（索引4、5102/5202各8），构建0/测试1。首次候选218/219：旧“其他值未知”夹具换成错误generation后，被PdfPig提前拒绝而无法取得索引；该身份行为已有独立测试，本用例改为合法引用的非Fit数组，继续验证不支持视图未知，生产校验未放宽。

最终核心219/219、构建/测试0。原始数组测试覆盖正确对象、对象头/对象号/generation/偏移或数据不匹配、截断终止符、额外对象内容、窗口/字节预算、位置恢复、回调取消/输入变化和失败撤销；原有字典及直接数组回归同时保留。最终同构建13组业务255/255，与核心219合计474个唯一testId，全部计划方法执行、零失败/跳过。三个项目构建0、零警告/错误，各组测试0；主代理限定只读自审完成，无子代理。

最终程序集SHA256 `1ccc3811ddf2ee1955fdf5bfd3895b4f56e3775c070119f558e08d4be7464f37`；manifest `5bfe3a70b9056049002d2c807138010e7afa8be89eb0c53dd6a1c7d4e071f987`；核心TRX `85e26aefd040be069d84c9c94e4d7c04f69e1ce7e5b53209e8124661881678c5`。9个实现/测试/目录输入与manifest一致，inventory/sidecar单独核对；目录167条canonical `7a87b28be0bee8716cc46234dec04789fac26b9966eba322194b845a21f3760b`，仅5102/5202说明变化，状态与完成数未变。PdfPig-v105、PDF-validator-v95；剩余80条。聚合 `.artifacts/local-check/pdf-named-array-helper-20261205/aggregate.json`，证据副本 `backups/pdf-named-array-20261205/evidence/`。三轮构建和13组业务证据分别保留，产物在进程停止后回收。本机定向回归不等于全仓、成功NuGet restore或Formal资格；后续仍有内嵌字典、字典内间接D、其他视图和原台账其他依赖。

## 第355条：一跳目的地字典（2026-12-05，已完成）

接续第354条，扩展命名键指向一跳独立目的地字典且该字典仅含直接 `/D [page-ref /Fit]` 的缺页检查。依据已保存PDF Reference第584页数组或D字典的定义；独立字典复用对象号/generation/文件偏移/原始唯一键资格。先红测，再实现、定向回归、限定自审、台账及独立提交。两种命名空间均支持，5102/5202消费已有冻结事实，无须改变规则资格门槛。

字典读取延迟到键索引完成之后；链式引用、内嵌字典、间接D数组、额外字典属性及其他视图保持未知。失败、预算和取消沿用现有补充事实策略，不让目标值读取失败撤销已完整的名称键清单。备份 `backups/pdf-named-dictionary-20261205/`。本项不提升规则Partial状态。

20项真实PDF红测全部失败（索引4、5102/5202各8），构建0/测试1。实现后首候选181/183：两项错误对象/generation的名称树先被PdfPig拒绝，尚未进入索引读取器。测试改为分别验证全管线ParseError且不发布索引，以及绑定原始对象字节的读取器拒绝该引用；生产资格未放宽。

最终同构建核心183/183、11组两类业务回归223/223，共406个唯一testId，全部计划方法执行、零失败/跳过；三个项目构建0、零警告/错误，各组测试0。覆盖两命名空间、两观察顺序、历史目标、正常页、重复/转义重复D、错generation、链/循环引用、额外属性、窗口不足、预算、回调取消/输入变化、失败撤销、额度及Partial报告。主代理限定只读自审完成，无子代理。

程序集SHA256 `be08ec2830bc61c2f5a430212177f1bd1474e7ec1707adb25cf45ba9834f234d`；manifest `e59d35c2d9a7b30eb587ea6a39073964ad2b9d0627c678af9a4c0fcaf840cb39`。8个实现/测试/目录输入与构建manifest一致；inventory和sidecar单独核对。167条目录canonical `0ccf002e17ff30d634ff3233676829fc598881400ecc580413137da928b2740d`，仅5102/5202说明和范围更新，状态未变。PdfPig-v104，PDF-validator-v95；仍有80条未完整关闭。

证据 `.artifacts/local-check/pdf-named-dictionary-{red,final,final2,consumer-00至10}-20261205/`；聚合 `.artifacts/local-check/pdf-named-dictionary-helper-20261205/aggregate.json`，副本 `backups/pdf-named-dictionary-20261205/evidence/`。原始失败与成功回执分别保留，验证仅为本机定向构建/测试，不代表完整仓库、成功NuGet restore或Formal资格。下一项是独立间接数组，之后仍有内嵌字典等形式。

## 第352条历史前置范围

接续第351条固定PdfPig升级。当前名称索引只证明键存在，不能证明对应目标页有效。

## 本项范围

依据Adobe PDF Reference 1.7第582页表8.2与第584页命名目的地说明，先覆盖完整原始名称索引中的直接 `[page-ref /Fit]` 数组。当完整、原始唯一键资格通过的页树证明该间接引用不是本文件页面时，冻结对应名称键的“目标页不存在”事实。名称对象与字节字符串仍分开保存。

本项是共享事实前置，不改变FDA5102/5202规则判定或完成状态。字典`/D`、间接数组、其他视图参数、未知或不完整页树保持未知；存在页面不等于目标的全部内容有效。仅在对应名称空间完整时发布事实，取消与输入变化必须传播，所有扫描消耗既有预算。

## 执行顺序与证据

1. 备份事实定义、读取器、检查器、测试及台账。
2. 新增默认空的不可变事实集合；真实PDF缺页/错误generation用例先红。
3. 接入原始页树资格回调，覆盖正确页、未知形式、不完整索引、预算与取消。
4. 定向回归、主代理限定只读自审、台账、独立提交；已结束产物回收。

规范原件：<https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/pdfreference1.7old.pdf>，SHA256 `4aa598e7e2cc88867565fae793db38c140a10ca2b5551dccdb45e2124282ce29`。本轮实际下载并用固定PdfPig受保护读取第582–584页，证据 `.artifacts/local-check/pdf-named-page-facts-20261205/spec-pages.log` 与进程回执。Python缺少fitz/pypdf的失败不算读取成功；最终PdfPig读取退出0。

状态：共享事实前置已完成，限定只读自审通过；尚未计入规则完整关闭，下一项接入FDA5102/5202消费。

## 执行记录

- 四项真实PDF红测（两种名称空间、缺失引用与错误generation）构建0/测试1、0/4，证据 `pdf-named-page-red-20261205/`。
- 首候选因CA1859要求私有方法返回具体List类型而构建1，未运行测试；修正后重新构建，失败证据 `pdf-named-page-final-20261205/` 保留。
- `pdf-named-page-final2-20261205/` 三项目构建0、零警告/错误，核心150/150通过（名称索引93、包检查器17、发布检查器5、PDF管线23、报告12）。覆盖正确页/错误generation、非Fit与间接/字典值保持未知、原始页字典重复键、名称树后部冲突、回调取消/输入变化、后部I/O/预算失败撤销新增事实及防御性复制。
- 页资格采用可空结果：只有false证明目标引用不在完整原始页树；null不推断。两个名称空间的键清单先独立完成，新增页值扫描失败不撤销已有键清单，但撤销该批新增缺页事实。新增预算扫描与所有回调均保留取消检查。
- 程序集SHA256 `5f7d526c251c25112c25201654cef3623e998e9627d326a0e842161ad8de9806`，manifest `8d10dd54d978611a4a08cbfdf8cffbc9253c4fa342b6040bc86134b74cc8aa74`，核心TRX `b071dedb5f08dccd62128efc95704cca986a8f9eacf105f14bd178e89de31437`。同构建7组命名消费者仍在执行，终态前不计通过。
- 最终同构建核心150/150及7组命名消费者143/143，共293个唯一testId、一个程序集摘要，零失败/跳过；所有测试退出0，进程树5/5受保护且停止。四个实现/测试输入与manifest匹配，PdfPig-v103。聚合 `.artifacts/local-check/pdf-named-page-facts-20261205/aggregate.json`；原始失败、成功回执及规范提取日志均保留，备份 `backups/pdf-named-page-facts-20261205/evidence/`。主代理限定只读自审完成，无子代理；规则目录未改。
