# 从真实操作录制分支

## 把时间留给可观察的结果

从用户日常使用的入口录制. 当界面操作改变页面时, 录制者应先等目标内容稳定可见, 校验业务结果, 再补足下表中的可见时间. 已经看得见的时间计入间隔. 同一时刻满足多项时取最长的一项. 加载/轮询时长和固定延时均不能证明业务完成.

| 稳定画面 | 默认最短可见时间 | 录制时应能看见 |
| --- | ---: | --- |
| 指针定位 / 普通操作 / 单字段输入 | 各 0.3 秒 | 目标位置/选择反馈或完整字段值. 连续输入按字段计时. |
| 整张表单填完 / 页面切换完成 | 0.8 秒 | 提交前的值或新页面的操作入口 |
| 成功或失败提示 / 片尾 | 1 秒 | 完整提示或最后状态 |
| 关键业务结果 | 1.5 秒 | 拒绝原因/状态变化/回读结果等判定依据 |

当录制普通演示时, 执行者应让指针平滑移到目标, 用短暂描边/点击波纹指示位置. 提示不得拦截交互或挡住业务内容. 对无法从画面辨认的差异, 如半角/全角空格, 在章节标签中点明. 敏感输入在取证前遮挡. 避免只为录屏修改产品代码.

当验收性能/超时/并发或依赖焦点/悬停的操作时, 执行者应保留原始时序与操作方式, 直接记录可观察结果及时间. 需要保护时序的录像在清单标记 `"realtime":true`, 播放器进入时按 1× 展示, 保留手动精看.

## Playwright 可选辅助工具

Node.js 脚本可从技能的 [recording.mjs](../scripts/recording.mjs) 导入 `recordingGuide`. 该工具复用调用方的 Playwright Page, 录像的起止/业务断言/文件路径由调用方管理. 录制前先核实实际页面与授权范围. 示例中的控件和预期来自待测流程.

```js
const start = performance.now() // 首帧开始时记录
const guide = recordingGuide(page, {role: '项目负责人', start})
guide.mark('核对填写内容并提交')
await guide.dwell('form', formVisibleAt)
await guide.click(submit, {
  ready: () => savedStatus.waitFor({state: 'visible'}),
  kind: 'prompt'
})
guide.mark('刷新并回读已保存的结果', {highlight: true})
await page.reload()
await verifyPersistedValue()
await guide.dwell('result')
```

- `guide.mark(label, {actor, highlight})` 在操作开始前调用. 第一章从 0 开始, 后续章节用录屏经过的秒数. 将 `guide.chapters` 作为清单的 `chapters`. 交付前以实际媒体时间复核.
- `point(locator)` 负责定位, `click(locator, {ready, kind})` 定位后点击并等待调用方验证, 再按 `kind` 补足可见时间. `cues:false` 关闭页面上的指示标记. 时序敏感的操作直接调用原始测试步骤.
- `dwell(kind, since)` 的 `since` 为目标首次稳定可见时的 `performance.now()`. 类型为 `target/action/field/form/page/prompt/end/result`. 末帧已作为关键结果展示时, 用同一起点计算即可.

## 静止候选与原件

当录像包含长时间静止时, 录制者可用 FFmpeg 和 ffprobe 对实际成片检测. 以下命令只输出候选 JSON, `$skill` 指向技能目录. 省略 `--chapters` 可分析没有章节文件的录像.

```powershell
py -3 -B "$skill/scripts/detect_waits.py" ./deliver/approval.mp4 --chapters ./work/approval-chapters.json
```

工具每秒采样 4 帧, 按章节切分 5 秒及以上的静止区间, 在首尾各留 1.5 秒和 1 秒. 小范围变化可能漏检. 录制者应核对原片/声音/操作轨迹及对应回执, 排除阅读/细小进度变化/无障碍提示和需要保留的观察时间. 只将已确认的范围写入[清单](review.md)的 `waits`. 可以缩小范围. 无法确认时保留完整播放. 跳过只在播放器内生效, 不改原片/摘要/章节时间.

## 多角色与多镜头

当同一分支涉及不同角色时, 按角色使用隔离会话并按实际顺序记录. 例如打开提交表单/管理员撤权/原表单被拒/恢复授权后再提交. 回读拒绝前后的计数或回执. 当页面只显示就绪状态时, 用独立后台证据核实执行结果. 导出前检查票据/登录字段/其他项目数据和画面边缘.

已有成片可直接作为 `videos[].file`. 仅当同一分支需要组合多个真实镜头时, 以 JSON 数组按顺序给出 `file`/`role`/`label` 和可选 `highlight`. 路径相对于该 JSON. 脚本保留原画幅, 用独立字幕栏显示角色和动作. 输入相同画幅有利于文字清晰. 指定新的成片和章节文件名. 需要 Python/Pillow/FFmpeg/ffprobe. 系统字体无法显示字幕时用 `--font` 指定中文字体.

```powershell
py -3 -B "$skill/scripts/compose_video.py" ./work/shots.json ./deliver/approval.mp4 --chapters ./work/approval-chapters.json
```

在审阅清单中引用成片和生成的章节文件. 按最终时间轴核对首尾/角色切换/关键提示及跳转位置. 仅将仍影响审阅判断的失败和未覆盖项写入说明.
