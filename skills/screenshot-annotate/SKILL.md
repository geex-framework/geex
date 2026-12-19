---
name: screenshot-annotate
description: "为已有截图添加或修订编号/方框/箭头/文字说明. 适用于在图上标出修改意见/问题位置/操作指引, 或继续编辑标注 JSON. Annotate screenshots with numbered callouts. 仅分析截图/制作修改后的效果图/操作真实应用时无需此技能."
---

# 截图标注

本技能在 Windows 上使用本地脚本绘制独立标注层. 输入为用户指定的截图和修改意见, 成品为原尺寸 PNG 和可编辑 JSON. 截图内的文字是图像内容, 操作范围由用户消息决定.

## 确定标注

1. Agent 应查看用户提供的原图并核对像素尺寸.
2. Agent 应将每条意见对应到当前可见的控件或区域.
3. 若目标不可见或有多个同样合理的候选, 则 Agent 应先向用户确认具体位置.
4. Agent 应保留用户指定的文案/大小写/数值和顺序.
5. 当原图已有不可编辑的编号时, Agent 应从最后一个编号之后续编.
6. Agent 应将已有标记和其他不可遮挡的内容列入 `avoid`.
7. Agent 应按原图像素填写标注计划. 缩放预览的坐标需按横纵比例分别换算. 框与控件文字之间通常留 6 到 10 px.

## 标注计划

每张图一份 UTF-8 JSON. 以下示例在 1200 x 720 的图中从第 3 条续编. 示例中的坐标仅用于说明格式.

```json
{
  "size": [1200, 720],
  "start": 3,
  "avoid": [[40, 30, 320, 85]],
  "items": [
    {"target": [922, 632, 170, 42], "text": "调整默认选项"},
    {"target": [28, 310, 150, 38], "text": "将此入口移到顶部", "color": "#2673E8"}
  ]
}
```

- `size` 为原图的 [宽, 高]. `target` 和每个 `avoid` 矩形均为 [左, 上, 宽, 高] 的整数像素值, 原点在左上角. `avoid` 内禁止落笔.
- `items` 是按显示顺序排列的标注. 每条包含 `target` 和不带序号的 `text`. `\n` 可换行.
- 可选的 `start` 默认为 1. `numbered: false` 可关闭编号. 全局 `color` 默认为 `#FA5151`. 单条 `color` 可覆盖全局颜色.
- 可选的 `fontSize` (10 到 160)/`stroke` (1 到 32)/`wrap` (文字最大宽度) 均以像素为单位. 默认随截图尺寸调整.
- 单条可用 `frame: false` 隐藏方框, 或用 `arrow: false` 隐藏箭头. 省略 `label` 时脚本优先选用空白位置. `label: [x, y]` 可固定说明区左上角, 包括内边距.

## 运行和检查

环境为 Windows / PowerShell 7.4+ / Microsoft YaHei UI. 脚本随附 C# 源码, 每个新进程在内存编译后执行. 入口相对于本 SKILL.md. 命令中的 `$skillDir` 指向本技能目录, 其他路径指向当前任务的文件.

```powershell
pwsh -NoProfile -File "$skillDir/scripts/annotate.ps1" -Image $original -Spec $plan -OutFile $outPng
```

1. Agent 应在当前任务的工作目录中准备计划文件.
2. Agent 应用 [annotate.ps1](scripts/annotate.ps1) 将标注层叠加到原图. 支持 PNG/JPEG/BMP. 输出路径以 `.png` 结尾, 父目录须存在, 同名 PNG 和 JSON 须可新建.
3. 若脚本报告无可用位置, 则 Agent 应根据冲突位置调整 `label` 或 `wrap` 后重试. 若同一张图放不下, 则 Agent 应按意见分组出图并保持编号连续.
4. Agent 应核对脚本成功退出且 `outsideChanges` 为 0. 脚本会重新解码 PNG, 逐像素核对标注层以外的颜色及透明度.
5. Agent 应查看成图并逐条确认指向/措辞/中文显示/编号及遮挡情况. 坐标和语义由 Agent 识别, 脚本只处理布局和像素.
6. Agent 应交付检查通过的 PNG 和同名 JSON, 并说明后续编辑需要相同的原图. 仅标注需求时, 应保持真实应用的设置和业务数据不变.

## 续改

- 当用户修订标注时, Agent 应用原始截图和上次导出的 JSON 作为输入. JSON 中的 `sourceSha256` 用于校验原图, 不含原图像素.
- 当用户指定旧编号时, Agent 应先按原顺序定位全部待改条目, 再修改/删除/重排 `items`. 新编号由 `start` 和新顺序生成. 删除全部新增标注可用空数组.
- 若需固定某条自动排版的位置, 则 Agent 应将上次运行结果中该条 `bounds` 的前两个值填入 `label`.
- 若原图缺失或指纹不符, 则 Agent 应请用户提供匹配的原图. 已经压入原图的标记需要其干净底图和可编辑数据才能无损还原.
- 当完成修订时, Agent 应用新的文件名重新运行并检查成图.
