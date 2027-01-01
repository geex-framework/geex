using HotChocolate.Types;
using Geex.Extensions.Settings.Core.Handlers;

using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Geex.Extensions.Settings.Core;

public partial class Setting
{
    public class SettingBsonConfig : BsonConfig<Setting>
    {
        internal static IndexKeysDefinition<Setting> OverrideKey(IndexKeysDefinitionBuilder<Setting> keys) =>
            keys.Ascending(x => x.Scope).Ascending(x => x.ScopedKey).Ascending(x => x.Name);

        protected override void Map(BsonClassMap<Setting> map, BsonIndexConfig<Setting> indexConfig)
        {
            map.Inherit<ISetting>();
            map.AutoMap();
            indexConfig.MapEntityDefaultIndex();
            indexConfig.MapIndex(OverrideKey, options => options.Unique = true);
        }
    }

    public class SettingGqlConfig : GqlConfig.Object<Setting>
    {
        /// <inheritdoc />
        protected override void Configure(IObjectTypeDescriptor<Setting> descriptor)
        {
            descriptor.BindFieldsImplicitly();
            descriptor.Implements<InterfaceType<ISetting>>();

            descriptor.Field(x => x.Id).Resolve(x =>
            {
                var setting = x.Parent<Setting>();
                if (string.IsNullOrEmpty(setting.Id))
                {
                    return $"{setting.Name}@{setting.Scope}{(string.IsNullOrEmpty(setting.ScopedKey) ? "" : "@" + setting.ScopedKey)}";
                }
                return setting.Id;
            }).Type<NonNullType<StringType>>();

            // pims 旧契约：当前租户是否存在可删除的租户级覆盖以恢复全局继承（PIMS 设置页“恢复继承”按钮可见性）。
            descriptor.Field("canRestoreTenantInheritance").Type<NonNullType<BooleanType>>()
                .Resolve(context => context.Service<SettingHandler>().CanRestoreTenantInheritance(context.Parent<Setting>().Name));
        }
    }
}
