# @geexcode/geex-extensions-authorization

Frontend counterpart of backend `Geex.Extensions.Authorization`.

Canonical runtime entry: `geex.authorization`.

Provides:

- `geex.authorization` — tenant claim check, ACL load/persist/sync
- `AuthorizeGuard` — thin route adapter delegating to `geex.authorization`
- `LocalStorageACLService` — thin Delon ACL adapter
- `provideGeexAuthorization()` — register module + adapters

```ts
import { provideGeexCommon, geex } from "@geexcode/geex-angular";
import { provideGeexAuthorization, AuthorizeGuard } from "@geexcode/geex-extensions-authorization";

providers: [
  ...provideGeexCommon(),
  ...provideGeexAuthorization(),
]

// routes (adapter)
canActivate: [AuthorizeGuard]

// business API
await geex.authorization.canActivate(route, state);
```

## 开发期检查

当管理员执行 `authorize` 后, 以被授权主体重新查询 `myPermissions`. 权限变更的保存计数和该主体的最终授权分别核对. [模块契约和诊断](https://docs.geexcode.com/docs/main/advanced/extensions/authorization) / [项目检查](https://docs.geexcode.com/docs/main/getting-started/environment-setup#geex-cli).
