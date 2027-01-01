namespace Geex;

/// <summary>宿主启用 pims 旧身份/组织成员直接分配契约的选项；仅由 PIMS 宿主注册，Geex 默认无此注册。</summary>
public sealed class LegacyIdentityBehaviorOptions
{
    public bool Enabled { get; set; }
}
