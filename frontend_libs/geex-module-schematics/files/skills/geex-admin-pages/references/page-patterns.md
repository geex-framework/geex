# 页面/表单/表格的组件范例

示例采用提供标准布局的 Geex v11 和支持 signal 的 Angular. 页面主操作放在 `#headerAction`, 所选行操作放在 `selectedActions`, 整表操作放在 `tableActions`. 组件导入/列定义/路由和服务由宿主提供. 片段使用订单作为示例, 业务名称和提示按项目的国际化约定提供.

## 异常页

- 在提供 `geexExceptionRoutes` 的版本, 将它挂在受保护布局之外的 `exception` 路由. 当个人中心路径有定制时, 核对 403 的 `GEEX_EXCEPTION_403_PROFILE_PATH`.
- 独立业务异常页导入 `GeexExceptionPageComponent`. 通过 `illustration` 复用 403/404/500 插画. 通过 `heading` 和 `description` 提供本地化标题及说明. 将记录标识作为文本放在 `<div context>` 中, 将可用操作投影到按钮区. 表单校验和局部加载错误留在原区域.
- 当页面负责展示请求失败时, 核对同一失败只出现一处提示. 若使用 `SilentApollo`, 则调用方应处理包括 401 在内的失败. 验证切换语言/取消/刷新和重试. 对 500 启动失败, 核对重试仅回到已记录的同源业务地址. 对租户深链, 按授权技能核对旧会话隔离和当前选择.

## 查询列表

按项目清单的安装名和路径找到源码. 完整项目模板已安装 Identity 和 Favorites, 按安装名运行 `geex sync identity` 或 `geex sync favorites`. 若项目尚未注册 Favorites, 则可用 `geex add starred --template=favorites --path=src/app/plugins` 安装, 用 `geex sync starred` 同步. 核对原模板的路由/菜单/语言和依赖. 如果同步补入缺少的包声明, 在 pnpm 工作区根运行 `pnpm install --no-frozen-lockfile`, 核对清单和锁文件后回到管理端运行 `pnpm exec geex check`. 升级路由时, 对每个路径只保留一个页签的场景, 用 `data: { tab: { reuse: "path" } }` 替换 `data.singleton`.

使用 `app-org-tree-select` 时, 区分列表的组织编码集合和业务引用的单个 `{ id, code }`. 列表按租户和查询可见范围加载, 检查无成员关系的用户仍能筛选可见组织. 对要求直接成员资格的引用指定 `mode="reference"`, 检查仅属于子组织的用户可以展开父级, 不能选中父级或异租户同码组织.

当组织树有缺层时, 应核对最近可见祖先. 使用提供 `withOrgParents` 的 Identity 版本时, 将筛选器/用户编辑控件/个人资料各自的可见集合传入该函数. 用只有 `HQ` / `HQ.A.B` / `HQ2` 的数据勾选 `HQ`, 核对查询只含前两个编码. 刷新后核对成员结果. 单项引用另查直接成员资格.

当页面扩展勾选逻辑时, 覆写 `onTableCheckbox(args)` 并先调用 `super.onTableCheckbox(args)`. 从共享 `selection` 取当前结果. 在本地分页和服务端分页各验证一次勾选仅触发一次回调, 其他页的已选记录仍在.

```html
<list-page-layout title="订单" [columns]="columns" [data]="rows()" [total]="total()"
                  [selection]="selection"
                  [pi]="params().pi" [ps]="params().ps" [loading]="loading()"
                  (refresh)="refresh()" (tableChange)="tableChange($event)">
  <form filters nz-form nzLayout="inline" [formGroup]="paramsForm" (ngSubmit)="search()">
    <geex-filter-bar [summary]="appliedSummary()" (resetFilters)="reset()">
      <nz-form-item>
        <nz-form-label nzFor="order-query">订单名称</nz-form-label>
        <nz-form-control><input nz-input id="order-query" formControlName="name"/></nz-form-control>
      </nz-form-item>
      <ng-template #extendedFilters>
        <input nz-input formControlName="code" aria-label="订单编码" />
      </ng-template>
    </geex-filter-bar>
  </form>
  <ng-template #headerAction><button nz-button (click)="openCreate()">新建订单</button></ng-template>
  <button selectedActions nz-button nzSize="small" type="button"
          [disabled]="!selectedData().length" (click)="archive()">归档所选</button>
</list-page-layout>
```

当已安装包提供 `GeexListSelection` 时, 路由列表应实现 `protected override async loadPage(params: Params)`, 按传入条件返回 `{ items, totalCount }`. 基类的 `onRouted` 负责更新当前页. 跨页全选会按相同的已提交条件再次调用 `loadPage`. 页面应使用稳定的记录 ID.

按业务操作所需的确认依据选择列表方法.

- 若归档所选订单取决于已审阅的订单状态, 则列表查询应包含 `id` 和 `revision`. 当操作人发起归档时, 页面应调用 `reviewedOperation(this.selectedData(), write, { title })`. `write` 应用 `mutation.run` 提交回调收到的 `targets`, 并按业务回执返回成功与否. 若版本已失效, 则页面应要求重新核对选择.
- 若业务操作仅按标识执行, 则页面可用 `batchOperation` 提交 `ids`.

ST 表头只勾选本页. 工具栏的全选覆盖查询结果. 内置导出使用同一份选择, 根据实际列顺序生成 XLSX. 渲染列可用 `exportValue: row => row.percent + "%"` 提供完整业务值. 从第二页取消一行后, 核对文件的列名/条数/单号前导零和批量操作确认范围.

`appliedSummary()` 从已提交的 `params()` 提取有效扩展条件, 每项一个可读字符串. 收起后按钮显示条件数, 悬停可查看摘要. 状态等筛选项使用下拉框. 当点击重置时, 页面应保留每页条数并回到第一页.

内置 ST 对完整本地集合可使用 `[page]="{ front: true }"`. 若投影原生 `st`, 则给布局声明 `#layout`, 在表格上接入 `[data]="layout.tableRows()"` / `[columns]="layout.tableColumns()"` / `[widthConfig]="layout.tableWidths()"` / `[scroll]="layout.tableScroll()"` / `(change)="layout.onChange($event)"`.

### 路由与分页

- 若继承 `RoutedListComponent`, 用 `routeParamsMappings` 对齐筛选项及 `pi`/`ps`/`sort` 默认值和 URL 位置. 在 `paramsForm` 初始化后渲染筛选表单. `search()` 提交表单草稿并回到第 1 页. `refresh()` 使用已生效的 `params()`, 保留尚未提交的筛选输入. 实现 `loadPage(params)` 并按传入参数返回 `items` 和 `totalCount`, 由基类处理路由加载和 `tableChange`.
- 若用页面自管数据源, 在筛选和 `STChange` 到达时更新同一份参数, 区分翻页/排序/勾选/加载完成. 用取消旧请求或请求序号防止慢响应覆盖新筛选. 返回结果时同步行数据/总数和当前选择.
- 对接偏移分页时, 从 1 起算的页码对应 `skip = (pi - 1) * ps` 和 `take = ps`. 若服务端按游标分页, 用实际游标契约. 排序名和值从目标 API 的操作类型获取.

宿主配置 `st.page.front` 为 `false` 时, 传入当前页的 `rows` 和筛选后的总条数. 搜索或更改筛选时回到第 1 页. `list-page-layout` 内置的 ST 接受 `STColumn.render` 传入的 `TemplateRef`, 可在单元格中使用 `<a [routerLink]="...">{{ row.name }}</a>`. 将普通文本列配置为 `safeType: "text"`, 可逐字显示原文中的 `<` 和 `>`.

用 21 条记录和每页 10 条复核. 第 3 页应只剩 1 条, 收窄到 2 条后应回到第 1 页并显示 2 条. 若服务响应正确但后续页为空, 检查宿主 ST 是否再次切片. 若相同筛选触发两次请求, 对照路由变化与按钮处理函数.

## 编辑器

使用 `ModalComponentBase` 时, 把依赖实际关闭的清理放在 `afterClose(result)`. 分别核对保存成功/原生取消/关闭按钮/导航离开返回的结果. 若取消被拒绝, 则打开中的弹窗应保留输入并等待真正关闭.

编辑页使用 `[title]="labels.editTitle" [recordName]="entity?.name"`. 页头顺序为上级菜单 > 编辑操作 > 记录名, 例如 `用户身份管理 > 角色管理 > 编辑角色 > user`. 末项为标题. 有详情路由时可追加 `[recordUrl]="detailUrl"` 链接记录名. 标签用于业务状态. 已保存的名称用来区分多页签. 当 `openForm` 支持 `form` 时, 模板弹窗可使用 `mutation.openForm({ nzTitle, nzContent, form, submit })`. 窄屏下 SF 可用 `grid: { xs: 24, md: 12 }`, 外置保存栏时使用 `button="none"`.

在 `RoutedEditComponent` 加载完整详情并创建表单后调用 `this.bindForm(form)`. 将回车和底栏保存接入同一个提交入口. 当提交编辑差量时, 页面应同时提交原详情的 `id` 和已核对的 `revision`. 存量记录的初始版本可以是空字符串.

当列表有独立查询权限时, 标准编辑页应将列表守卫使用的权限声明为 `listPermission`. 例如库存模块的编辑页可在类中声明 `protected override readonly listPermission = AppPermission.inventory_query_product;`.

- 当编辑页从已有页签打开时, 关闭后应回到来源的完整地址.
- 对没有来源的标准编辑页, 若操作人缺少已声明的列表权限, 则关闭后应返回宿主首页.
- 对没有来源的标准编辑页, 当具备列表查询权限的操作人关闭页面时, 应返回列表.

用仅能新增的账号从深链分别保存和取消. 再用可查列表但不能编辑的账号验证返回目标. 目标路由保留自己的权限守卫.

```html
@if (entityForm) {
  <edit-page-layout #editor [title]="labels.editTitle" [recordName]="entity?.name"
                    [form]="entityForm" [saveAction]="save" (saved)="onSaved()" (back)="close()">
    <form nz-form [formGroup]="entityForm" (ngSubmit)="editor.submit()">
      <input nz-input formControlName="name" />
    </form>
  </edit-page-layout>
}
```

用箭头函数定义 `save`, 接收当前表单并返回 `Promise<boolean>`. 差量编辑时用 `form.getChanges(editable)` 对原值和现值采用相同的可编辑字段映射. 无差异时提示 `I18N.Geex.editDraft.noChanges` 并返回 `false`. 调用类型化的 `mutation.run` 并核对返回的业务标识或目标状态. 创建成功后保留真实 ID. 只有确认成功才返回 `true`, 由布局更新基线并触发 `saved`.

页面应使用 `this.mutation.run(document, variables, confirmed)` 提交 GraphQL 操作. 当调用 SDK 时, 页面应使用 `this.mutation.run(execute, confirmed)`. 新增回调应将上下文直接传给 SDK, 例如 `context => geex.blobStorage.create(variables, context)`.

标准编辑页和表单弹窗由框架管理草稿. 若普通新增结果未确认, 则再次提交时框架应先请操作人核对原操作. 若操作人没有列表查询权限, 则提示应指引其请有权限的同事协助核实. 当操作人确认未创建时, 框架应等待下一次主动提交. 对已有请求号的操作, 页面应沿用原号核实.

布局在保存期间锁定输入和操作. 其他业务动作放在 `editActions`, 独立异步操作通过 `[busy]` 传入布尔信号. 若操作成功后停留原页, 可用 `this.invalidateOrigin()` 通知来源列表刷新. 固定底栏中的取消和页头返回都触发 `back`.

简单表单由 `modal.create(Editor, { record }, Editor.formOptions)` 打开. 在 `ModalComponentBase` 子类接收记录后初始化本地表单并配置原生页脚.

```ts
this.configureForm({
  title: this.record ? this.text.editTitle : this.text.createTitle,
  dirty: () => this.form.dirty,
  saving: this.mutation.pending,
  disabled: () => this.form.invalid,
  save: () => this.submit(),
});
```

保存成功时调用 `this.success()`. 验证取消/继续编辑/放弃/失败重试/成功后列表刷新. 对使用 Delon SF 的字段组可采用下面的配置.

```typescript
readonly schema: SFSchema = {
  type: "object",
  properties: {
    title: { title: "标题", type: "string", minLength: 1, pattern: "\\S" },
    note: { title: "说明", type: "string", ui: { widget: "textarea" } },
  },
  required: ["title"],
};
readonly buttons = { submit: "保存", reset: undefined };
```

```html
<sf layout="vertical" [schema]="schema" [formData]="initial"
    [button]="buttons" (formSubmit)="save($event)"/>
```

编辑已有数据时, 将 `initial` 绑定到本次打开记录的初值. 异步选项到达或父组件重算时保留已输入内容. 提交处理函数仍应核对业务前置条件. `sf` 的 `valid` 说明字段验证结果. `nz-select` 的表单标签通过 `nzId` 关联内部输入框. 普通输入框通过 `id` 和 `nzFor` 关联标签.

## 步骤与详情

```html
<detail-page-layout [title]="order.name" parentUrl="/orders" (back)="back()">
  <ng-template #headerInfo>v{{ order.revision }}</ng-template>
  <nz-steps [nzCurrent]="viewedIndex" nzSize="small" (nzIndexChange)="openStage($event)">
    @for (step of steps; track step.id) {
      <nz-step [nzTitle]="step.title" [nzStatus]="step.status"/>
    }
  </nz-steps>
  <nz-card sidebar nzSize="small" nzTitle="进度">{{ order.progress }}</nz-card>
</detail-page-layout>
```

`viewedIndex` 表示用户查看的步骤, `step.status` 来自订单实际进度. `openStage` 只切换视图. 当详情同时展示明细和历史时, 在 `#headerTab` 中使用 `<nz-tabs nzSize="small">` 切换, 保留订单与视图参数. 当同一订单的详情和编辑可并列打开时, 核对宿主的 `titleRender` 是否绑定 `tabs.prefixIcon(item)` 和 `tabs.suffixIcon(item)`. 标准布局按页面类型提供后缀, 新建表单传入 `[recordName]="null"`. 仅在有特殊图标需求时使用路由 `data.prefixIcon` 或 `data.suffixIcon` 覆盖对应端. 复核长标题省略后的悬停全名. 开发模式支持区域提示时按住 Alt 悬停, 单元格保留业务提示. [NG-ZORRO Steps](https://ng.ant.design/components/steps/en)
